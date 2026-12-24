using CUE4Parse.GameTypes.FF7.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Meshes;
using CUE4Parse.UE4.Objects.RenderCore;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace CUE4Parse.UE4.Assets.Exports.StaticMesh;

[JsonConverter(typeof(FStaticMeshLODResourcesConverter))]
public class FStaticMeshLODResources
{
    public FStaticMeshSection[] Sections { get; protected set; } = [];
    public FBoxSphereBounds? SourceMeshBounds;
    public FCardRepresentationData? CardRepresentationData { get; set; }
    public float MaxDeviation { get; protected set; }
    public int NumVertices { get; set; }
    public FPositionVertexBuffer? PositionVertexBuffer { get; set; }
    public FStaticMeshVertexBuffer? VertexBuffer { get; private set; }
    public FColorVertexBuffer? ColorVertexBuffer { get; set; }
    public FRawStaticIndexBuffer? IndexBuffer { get; private set; }
    public FRawStaticIndexBuffer? ReversedIndexBuffer { get; private set; }
    public FRawStaticIndexBuffer? DepthOnlyIndexBuffer { get; private set; }
    public FRawStaticIndexBuffer? ReversedDepthOnlyIndexBuffer { get; private set; }
    public FRawStaticIndexBuffer? WireframeIndexBuffer { get; private set; }
    public FRawStaticIndexBuffer? AdjacencyIndexBuffer { get; private set; }
    public bool SkipLod => VertexBuffer == null || IndexBuffer?.Buffer == null || PositionVertexBuffer == null;

    public enum EClassDataStripFlag : byte
    {
        CDSF_AdjacencyData = 1,
        CDSF_MinLodData = 2,
        CDSF_ReversedIndexBuffer = 4,
        CDSF_RayTracingResources = 8,

        // PUBG all 3 bits set, no idea what indicates what, they're just always set.
        CDSF_StripIndexBuffers = 128 | 64 | 32
    }

    protected FStaticMeshLODResources() { }
    public FStaticMeshLODResources(FArchive Ar)
    {
        var emiMode = (System.Environment.GetEnvironmentVariable("EMI_LOD_MODE") ?? "").Trim().ToLowerInvariant();
        var stripDataFlags = new FStripDataFlags(Ar);
        System.Console.WriteLine("[lod] strip@" + Ar.Position + " g=" + stripDataFlags.GlobalStripFlags + " c=" + stripDataFlags.ClassStripFlags);

        if (Ar.Game == GAME_APBReloaded)
        {
            Ar.Position += 8;
        }
        else if (Ar.Ver >= EUnrealEngineObjectUE3Version.AddedRawTriangles && Ar.Game < GAME_UE4_0)
        {
            new FByteBulkData((FAssetArchive)Ar); // RawTriangles
        }

        if (Ar.Game == GAME_TheDivisionResurgence) Ar.Position += 4;

        if (emiMode == "emilod")
        {
            // Cooked UE5.1 section array: the stock reader assumes 5 int32 + 5 bool (40B) per
            // section with no padding, which is exact for single-section meshes only. Multi
            // section meshes in this batch are 4B shorter, so probe (pad, secLen) candidates and
            // arbitrate with the fields that follow: float MaxDeviation, 4-byte bInlined (0/1)
            // and the 2-byte SerializeBuffers entry flags.
            var secCount = Ar.Read<int>();
            var secStart = Ar.Position;
            var secPad = 0;
            var secLen = 40;
            long secEnd = -1;
            if (secCount < 0 || secCount > 8192)
            {
                System.Console.WriteLine("[lod] emi-sections REJECT count=" + secCount + " @" + Ar.Position);
            }
            else
            {
                var pads = new[] { 0, 4 };
                var lens = new[] { 40, 36 };
                foreach (var pad in pads)
                {
                    foreach (var len in lens)
                    {
                        var end = secStart + pad + (long) secCount * len;
                        if (end + 16 > Ar.Length) continue;
                        Ar.Position = end;
                        var md = Ar.Read<float>();
                        var inl = Ar.Read<int>();
                        var g = Ar.ReadByte();
                        var c = Ar.ReadByte();
                        if (!float.IsFinite(md) || Math.Abs(md) > 1e6f) continue;
                        if (inl is not (0 or 1)) continue;
                        if (g > 1 || c > 7) continue;
                        secPad = pad;
                        secLen = len;
                        secEnd = end;
                        break;
                    }
                    if (secEnd >= 0) break;
                }
                if (secEnd >= 0)
                {
                    Ar.Position = secStart + secPad;
                    Sections = new FStaticMeshSection[secCount];
                    for (var si = 0; si < secCount; si++)
                    {
                        var sec = new FStaticMeshSection
                        {
                            MaterialIndex = Ar.Read<int>(),
                            FirstIndex = Ar.Read<int>(),
                            NumTriangles = Ar.Read<int>(),
                            MinVertexIndex = Ar.Read<int>(),
                            MaxVertexIndex = Ar.Read<int>(),
                            bEnableCollision = Ar.Read<int>() != 0,
                            bCastShadow = Ar.Read<int>() != 0,
                            bForceOpaque = Ar.Read<int>() != 0,
                            bVisibleInRayTracing = Ar.Read<int>() != 0
                        };
                        if (secLen == 40) sec.bAffectDistanceFieldLighting = Ar.Read<int>() != 0;
                        Sections[si] = sec;
                    }
                    Ar.Position = secEnd;
                }
                else
                {
                    Ar.Position = secStart;
                    System.Console.WriteLine("[lod] emi-sections REJECT probe count=" + secCount + " @" + secStart);
                    Sections = [];
                }
            }
            System.Console.WriteLine("[lod] emi-sections=" + Sections.Length + " pad=" + secPad + " len=" + secLen + " @" + Ar.Position);
        }
        else
        {
            Sections = Ar.ReadArray(() => new FStaticMeshSection(Ar));
        }
        System.Console.WriteLine("[lod] sections=" + Sections.Length + " @" + Ar.Position);

        if (Ar.Game >= GAME_UE5_6)
        {
            SourceMeshBounds = new FBoxSphereBounds(Ar);
        }
        if (Ar.Game >= GAME_UE4_0)
        {
            MaxDeviation = Ar.Read<float>();
            System.Console.WriteLine("[lod] maxDev=" + MaxDeviation + " @" + Ar.Position);
        }


        if (emiMode == "scan")
        {
            var emiBase = Ar.Position;
            var emiExpect = Sections.Length > 0 ? Sections[0].MaxVertexIndex + 1 : 0;
            System.Console.WriteLine("[lodscan] base=" + emiBase + " expectVerts=" + emiExpect + " sections=" + Sections.Length);
            var emiHit = false;
            var emiCand = 0;
            for (var emiDelta = 0; emiDelta <= 2048 && !emiHit; emiDelta++)
            {
                foreach (var emiPre in new[] { 0, 1, 4, 5, 8, 9, 12, 16 })
                {
                    if (emiHit) break;
                    var emiPos = emiBase + emiDelta + emiPre;
                    try
                    {
                        Ar.Position = emiPos;
                        var emiStride = Ar.Read<int>();
                        var emiNv = Ar.Read<int>();
                        if (emiNv <= 0 || emiNv > 2000000) continue;
                        if (emiExpect > 0 && emiNv != emiExpect) continue;
                        if (emiStride is not (8 or 12 or 16 or 20 or 24)) continue;
                        Ar.Position = emiPos;
                        try
                        {
                            SerializeBuffers(Ar);
                        }
                        catch (System.Exception emiE2)
                        {
                            if (emiCand++ < 6)
                            {
                                System.Console.WriteLine("[lodscan] CAND delta=" + emiDelta + " pre=" + emiPre + " abs=" + emiPos
                                    + " stride=" + emiStride + " nv=" + emiNv + " ERR " + emiE2.GetType().Name + ": " + emiE2.Message);
                                var _after = emiPos + 8L + (long)emiNv * emiStride;
                                if (_after + 384 < Ar.Length)
                                {
                                    var _save = Ar.Position;
                                    Ar.Position = _after;
                                    var _b2 = Ar.ReadBytes(384);
                                    for (var _k2 = 0; _k2 < _b2.Length; _k2 += 16)
                                        System.Console.WriteLine("[lodafter] C" + emiCand + " @" + (_after + _k2) + " " + System.Convert.ToHexString(_b2, _k2, System.Math.Min(16, _b2.Length - _k2)));
                                    Ar.Position = _save;
                                }
                            }
                            continue;
                        }
                        if (PositionVertexBuffer?.Verts is { Length: > 0 } emiVerts)
                        {
                            System.Console.WriteLine("[lodscan] HIT delta=" + emiDelta + " pre=" + emiPre + " abs=" + emiPos
                                + " stride=" + emiStride + " verts=" + emiVerts.Length
                                + " v0=(" + emiVerts[0].X + "," + emiVerts[0].Y + "," + emiVerts[0].Z + ")"
                                + " idx=" + (IndexBuffer?.Buffer?.Length ?? -1) + " end@" + Ar.Position);
                            emiHit = true;
                        }
                    }
                    catch (System.Exception emiE)
                    {
                        if (emiDelta == 0 && emiPre == 0) System.Console.WriteLine("[lodscan] probe0 " + emiE.GetType().Name + ": " + emiE.Message);
                    }
                }
            }
            if (!emiHit) System.Console.WriteLine("[lodscan] MISS base=" + emiBase + " expect=" + emiExpect);
            return;
        }

        if (Ar.Game is GAME_ThePathless or GAME_ARKSurvivalAscended or GAME_MonsterHunterOutlanders) Ar.Position += 4;
        if (Ar.Game == GAME_NeedForSpeedMobile)
        {
            Ar.SkipFixedArray(36);
            Ar.SkipFixedArray(28);
            Ar.Position += 8;
        }

        if (emiMode == "legacy" || !Ar.Versions["StaticMesh.UseNewCookedFormat"])
        {
            if (!stripDataFlags.IsAudioVisualDataStripped() && !stripDataFlags.IsClassDataStripped((byte)EClassDataStripFlag.CDSF_MinLodData))
            {
                SerializeBuffersLegacy(Ar, stripDataFlags);
            }

            return;
        }

        if (Ar.Game is GAME_ArenaBreakoutMobile) Ar.SkipFixedArray(28);

        var bIsLODCookedOut = false;
        bool bInlined;
        if (emiMode == "emilod")
        {
            // Cooked UE5.1 layout: after MaxDeviation the bool count varies between assets.
            // Sphere/EditorSkySphere has a single 4-byte bInlined, while game meshes such as
            // SM_Bed_09/FBX_book carry bIsLODCookedOut + bInlined before the 2-byte
            // SerializeBuffers entry flag (1, 0). Probe both layouts and accept the one whose
            // entry flag plus Stride/NumVertices pair is self-consistent, so a wrongly consumed
            // bool can no longer push the parser into a bogus FByteBulkData header.
            var emiHeadPos = Ar.Position;
            if (EmiHeadValid(Ar, emiHeadPos, true, out var emiCookedOut, out var emiInlined, out var emiEntry))
            {
                bIsLODCookedOut = emiCookedOut;
                bInlined = emiInlined;
                Ar.Position = emiEntry;
                System.Console.WriteLine("[lod] emilod-head two-bools @" + emiHeadPos + " entry=" + emiEntry + " inlined=" + emiInlined);
            }
            else if (EmiHeadValid(Ar, emiHeadPos, false, out _, out emiInlined, out emiEntry))
            {
                bInlined = emiInlined;
                Ar.Position = emiEntry;
                System.Console.WriteLine("[lod] emilod-head one-bool @" + emiHeadPos + " entry=" + emiEntry + " inlined=" + emiInlined);
            }
            else
            {
                bInlined = Ar.ReadBoolean();
                System.Console.WriteLine("[lod] emilod-head fallback @" + Ar.Position + " p=" + emiHeadPos + " inlined=" + bInlined);
            }
        }
        else
        {
            if (Ar.Game != GAME_Splitgate && emiMode != "skip0")
                bIsLODCookedOut = Ar.ReadBoolean();
            if (emiMode == "skip1") Ar.Position += 4;
            if (emiMode == "nostrip") bIsLODCookedOut = false;
            bInlined = Ar.ReadBoolean() || Ar.Game == GAME_RogueCompany;
        }
        System.Console.WriteLine("[lod] cookedOut=" + bIsLODCookedOut + " inlined=" + bInlined + " @" + Ar.Position
            + " mode=" + (emiMode.Length == 0 ? "default" : emiMode));

        if (Ar.Game is GAME_LordOfMysteries) Ar.Position += 4;

        var emiAvStripped = emiMode == "nostrip" ? false : stripDataFlags.IsAudioVisualDataStripped();

        if (!emiAvStripped && !bIsLODCookedOut)
        {
            if (Ar.Game is >= GAME_UE5_5 or GAME_MetalGearSolidDelta or GAME_SilverPalace) Ar.Position += 4; // bHasRayTracingGeometry

            if (bInlined)
            {
                if (emiMode == "emilod" && SerializeBuffersEmi(Ar))
                {
                    System.Console.WriteLine("[lod] inlined-emilod @" + Ar.Position);
                }
                else
                {
                    SerializeBuffers(Ar);
                }
                switch (Ar.Game)
                {
                    case GAME_RogueCompany:
                        Ar.Position += 10;
                        break;
                    case GAME_TheDivisionResurgence:
                        Ar.Position += 12;
                        break;
                    case GAME_PUBGBlackBudget:
                        Ar.Position += 4;
                        if (Ar.Read<int>() > 0) Ar.SkipBulkArrayData();
                        break;
                    case GAME_HonorofKingsWorld:
                        _ = Ar.ReadArray(2, () => new FRawStaticIndexBuffer(Ar));
                        Ar.Position += 4;
                        var additionalBuffers = Ar.ReadArray(4, () => new FRawStaticIndexBuffer(Ar));
                        if (additionalBuffers[0] is { Buffer: {Length: > 0 }}) Sections[0].CustomData = 1; // flag for custom serialization in FStaticMeshRenderData
                        break;
                    case GAME_InfinityNikki when Sections.Any(x => x.CustomData is 1):
                        _ = Ar.ReadArray(4, () => new FRawStaticIndexBuffer(Ar));
                        break;
                }
            }
            else if (Ar is FAssetArchive assetArchive)
            {
                if (emiMode == "emilod" || emiMode == "emibulk")
                {
                    EmiBulkDiag(assetArchive, bInlined);
                }
                var bulkData = new FByteBulkData(assetArchive);
                if (bulkData.Header.ElementCount > 0 && bulkData.Data != null)
                {
                    using var tempAr = new FByteArchive("StaticMeshBufferReader", bulkData.Data, Ar.Versions);
                    SerializeBuffers(tempAr);
                }

                if (Ar.Game is GAME_HonorofKingsWorld)
                {
                    Ar.Position += 8;
                    Ar.Position += Ar.Read<int>() == 32 ? 64 : 40;
                }

                // https://github.com/EpicGames/UnrealEngine/blob/4.27/Engine/Source/Runtime/Engine/Private/StaticMesh.cpp#L560
                Ar.Position += 8; // DepthOnlyNumTriangles + Packed
                Ar.Position += 4 * 4 + 2 * 4 + 2 * 4 + 5 * 2 * 4;
                // StaticMeshVertexBuffer = 2x int32, 2x bool
                // PositionVertexBuffer = 2x int32
                // ColorVertexBuffer = 2x int32
                // IndexBuffer = int32 + bool
                // ReversedIndexBuffer
                // DepthOnlyIndexBuffer
                // ReversedDepthOnlyIndexBuffer
                // WireframeIndexBuffer

                if (FUE5ReleaseStreamObjectVersion.Get(Ar) < FUE5ReleaseStreamObjectVersion.Type.RemovingTessellation)
                {
                    Ar.Position += 2 * 4; // AdjacencyIndexBuffer
                }

                var rawDataHeaderSize = Ar.Game is >= GAME_UE5_6 or GAME_SilverPalace ? 6 * sizeof(uint) : 0; // RawDataHeader = 6x uint32
                Ar.Position += rawDataHeaderSize + Ar.Game switch
                {
                    GAME_TheFinals or GAME_TheFinalsTencent or GAME_ArcRaiders => 12,
                    GAME_ArenaBreakoutMobile or GAME_GangstarMirageCity or GAME_ArenaBreakoutInfinite => 44,
                    GAME_NeedForSpeedMobile => 32,
                    GAME_SuicideSquad => 29,
                    GAME_StarWarsJediSurvivor or GAME_DeltaForce or GAME_DeltaForceMobile => 4, // bDropNormals
                    GAME_FateTrigger => 5,
                    GAME_Splitgate2 or GAME_Empulse => 1,
                    _ => 0
                };
            }

            // FStaticMeshBuffersSize
            // uint32 SerializedBuffersSize = 0;
            // uint32 DepthOnlyIBSize       = 0;
            // uint32 ReversedIBsSize       = 0;
            Ar.Position += 12;

            if (Ar.Game is GAME_StarWarsJediSurvivor or GAME_TheFinals or GAME_TheFinalsTencent or GAME_ArcRaiders) Ar.Position += 4;
            if (Ar.Game is GAME_NeedForSpeedMobile)
            {
                var count = Ar.Read<int>();
                for (var i = 0; i < count; i++)
                {
                    Ar.Position += 4;
                    Ar.SkipMultipleFixedArrays(2, 4);
                }
            }
        }
    }

    // Pre-UE4.23 code
    public void SerializeBuffersLegacy(FArchive Ar, FStripDataFlags stripDataFlags)
    {

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.STATICMESH_VERTEXBUFFER_MERGE)
        {
            if (Ar.Game is GAME_Abzu) Ar.Position += 4;
            if (Ar.Ver >= EUnrealEngineObjectUE3Version.SEPARATED_STATIC_MESH_POSITIONS)
            {
                PositionVertexBuffer = new FPositionVertexBuffer(Ar);
            }
            VertexBuffer = new FStaticMeshVertexBuffer(Ar);
            if (Ar.Ver < EUnrealEngineObjectUE3Version.SEPARATED_STATIC_MESH_POSITIONS || Ar.Ver >= EUnrealEngineObjectUE3Version.SEPARATED_STATIC_MESH_POSITIONS && Ar.Ver < EUnrealEngineObjectUE3Version.MovedColorFromUVItem) goto skipStreams;

            if (Ar.Game == GAME_Borderlands3)
            {
                var numColorStreams = Ar.Read<int>();
                if (numColorStreams != 0)
                {
                    ColorVertexBuffer = new FColorVertexBuffer(Ar);
                    for (var i = 0; i < numColorStreams - 1; i++)
                    {
                        _ = new FColorVertexBuffer(Ar);
                    }
                }
                else
                {
                    ColorVertexBuffer = new FColorVertexBuffer();
                }
            }
            else if (Ar.Ver >= EUnrealEngineObjectUE3Version.MESH_PAINT_SYSTEM)
            {
                ColorVertexBuffer = new FColorVertexBuffer(Ar);
            }

            if (Ar.Ver < EUnrealEngineObjectUE3Version.REMOVED_SHADOW_VOLUMES)
            {
                // FStaticMeshShadowVolumeStream - ShadowExtrusionVertexBuffer (FColorVertexBuffer but uses floats)
                Ar.Position += sizeof(int); // int - Stride
                if (Ar.Read<int>() > 0) Ar.SkipBulkArrayData(sizeof(float)); // NumVertices, VertexData
            }

            skipStreams:
            if (Ar.Game < GAME_UE4_0) NumVertices = Ar.Read<int>();
        }
        else
        {
            Ar.SkipArray<FQuat>();
            if (Ar.Ver >= EUnrealEngineObjectUE3Version.USE_UMA_RESOURCE_ARRAY_MESH_DATA)
            {
                Ar.SkipArray<int>();
            }
            Ar.SkipArray(() => Ar.SkipFixedArray(8));
        }

        IndexBuffer = new FRawStaticIndexBuffer(Ar);

        if (Ar.Game == GAME_NarutotoBorutoShinobiStriker)
        {
            if (!stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_AdjacencyData))
                AdjacencyIndexBuffer = new FRawStaticIndexBuffer(Ar);
            Ar.ReadArray(Sections.Length + 1, () => new FWeightedRandomSampler(Ar));
            return;
        }

        if (Ar.Game != GAME_PlayerUnknownsBattlegrounds || !stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_StripIndexBuffers))
        {
            if (Ar.Ver >= EUnrealEngineObjectUE4Version.SOUND_CONCURRENCY_PACKAGE && !stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_ReversedIndexBuffer))
            {
                ReversedIndexBuffer = new FRawStaticIndexBuffer(Ar);
                DepthOnlyIndexBuffer = new FRawStaticIndexBuffer(Ar);
                ReversedDepthOnlyIndexBuffer = new FRawStaticIndexBuffer(Ar);
            }
            else if (Ar.Game >= GAME_UE4_0)
            {
                // UE4.8 or older, or when has CDSF_ReversedIndexBuffer
                DepthOnlyIndexBuffer = new FRawStaticIndexBuffer(Ar);
            }

            if (Ar.Game is GAME_Abzu)
            {
                Ar.Position += 4;
                Ar.SkipMultipleFixedArrays([8, 4, 24, 4]);
            }

            if (Ar.Ver >= EUnrealEngineObjectUE4Version.FTEXT_HISTORY && Ar.Ver < EUnrealEngineObjectUE4Version.RENAME_CROUCHMOVESCHARACTERDOWN)
            {
                _ = new FDistanceFieldVolumeData(Ar); // distanceFieldData
            }

            if (Ar.Game == GAME_APBReloaded)
            {
                Ar.Position += 8; // bulkdata
            }
            else if (!stripDataFlags.IsEditorDataStripped())
                WireframeIndexBuffer = new FRawStaticIndexBuffer(Ar);

            if (Ar.Ver < EUnrealEngineObjectUE3Version.REMOVED_SHADOW_VOLUMES)
            {
                Ar.SkipBulkArrayData(16); // LegacyEdges
                Ar.SkipArray<byte>(); // LegacyShadowTriangleDoubleSided
            }

            if (!stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_AdjacencyData) && Ar.Ver > EUnrealEngineObjectUE3Version.CRACK_FREE_DISPLACEMENT_SUPPORT)
                AdjacencyIndexBuffer = new FRawStaticIndexBuffer(Ar);
        }

        if (Ar.Game > GAME_UE4_16)
        {
            for (var i = 0; i < Sections.Length; i++)
            {
                _ = new FWeightedRandomSampler(Ar);
            }

            _ = new FWeightedRandomSampler(Ar);
        }

        if (Ar.Game == GAME_SeaOfThieves) Ar.Position += 17;
    }

    // ===== EMI cooked UE5.1 layout (scheme B) =====
    // Actual layout decoded from Engine/Content/EngineMeshes/Sphere.uasset @34326:
    //   +  0  FStripDataFlags 2B
    //   +  2  Position.Stride(12) NumVertices(323) itemSize(12) itemCount(323) then payload
    //        VertexBuffer: FStripDataFlags 2B, NumTexCoords, NumVertices, UseFullPrecisionUVs(4B bool),
    //        UseHighPrecisionTangentBasis(4B bool), tangent itemSize(8)+itemCount, tangent payload,
    //        texcoord itemSize(4)+itemCount, texcoord payload (half2)
    //        ColorVertexBuffer: standard FColorVertexBuffer (may be empty)
    //        Index x4: marker(1) + byteLength + payload
    //   end  FStaticMeshBuffersSize (SerializedBuffersSize == sum of payload bytes)
    private static bool EmiHeadValid(FArchive ar, long p, bool twoBools, out bool cookedOut, out bool inlined, out long entryPos)
    {
        cookedOut = false;
        inlined = false;
        entryPos = p;
        var save = ar.Position;
        try
        {
            ar.Position = p;
            if (twoBools)
            {
                var a = ar.Read<int>();
                var b = ar.Read<int>();
                if (a is not (0 or 1) || b is not (0 or 1) || b != 1) return false;
                cookedOut = a != 0;
                inlined = true;
            }
            else
            {
                var a = ar.Read<int>();
                if (a is not (0 or 1) || a != 1) return false;
                inlined = true;
            }

            entryPos = ar.Position;
            if (ar.Read<byte>() != 1 || ar.Read<byte>() != 0) return false;
            var stride = ar.Read<int>();
            var count = ar.Read<int>();
            var stride2 = ar.Read<int>();
            var count2 = ar.Read<int>();
            if (stride is < 4 or > 64 || stride % 4 != 0) return false;
            if (count is <= 0 or > 4000000) return false;
            if (stride2 != stride || count2 != count) return false;
            if (entryPos + 18L + (long) stride * count > ar.Length) return false;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            ar.Position = save;
        }
    }

    private void EmiBulkDiag(FAssetArchive ar, bool inlined)
    {
        var p = ar.Position;
        try
        {
            var n = 128;
            if (p + n > ar.Length) n = (int) System.Math.Max(0, ar.Length - p);
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < n; i++) sb.Append(ar.Read<byte>().ToString("x2"));
            System.Console.WriteLine("[emibulk] pos=" + p + " len=" + ar.Length + " inlined=" + inlined
                + " mapLen=" + (ar.BulkDataMap?.Length ?? -1)
                + " owner=" + (ar.Owner == null ? "null" : ar.Owner.GetType().Name));
            System.Console.WriteLine("[emibulk] hex=" + sb);
        }
        catch (System.Exception e) { System.Console.WriteLine("[emibulk] hexEXC " + e.GetType().Name + ": " + e.Message); }
        ar.Position = p;
        for (var off = 0; off <= 16; off += 4)
        {
            ar.Position = p + off;
            try
            {
                var flags = ar.Read<uint>();
                var cnt = ar.Read<int>();
                var sod = ar.Read<uint>();
                var oif = ar.Read<long>();
                var ci = ar.Read<byte>();
                System.Console.WriteLine("[emibulk] cand off=" + off + " flags=0x" + flags.ToString("x8")
                    + " cnt=" + cnt + " sod=" + sod + " off64=" + oif + " ci=" + ci);
            }
            catch (System.Exception e) { System.Console.WriteLine("[emibulk] cand off=" + off + " EXC " + e.GetType().Name + ": " + e.Message); }
        }
        ar.Position = p;
        try
        {
            var bulk = new FByteBulkData(ar);
            System.Console.WriteLine("[emibulk] bulk flags=0x" + ((uint) bulk.Header.BulkDataFlags).ToString("x8")
                + " cnt=" + bulk.Header.ElementCount + " sod=" + bulk.Header.SizeOnDisk
                + " off=" + bulk.Header.OffsetInFile);
            var data = bulk.Data;
            System.Console.WriteLine("[emibulk] data " + (data == null ? "null" : data.Length.ToString()));
            if (data != null)
            {
                var sb2 = new System.Text.StringBuilder();
                var m = System.Math.Min(96, data.Length);
                for (var i = 0; i < m; i++) sb2.Append(data[i].ToString("x2"));
                System.Console.WriteLine("[emibulk] datahex=" + sb2);
                var okB = false;
                try
                {
                    using var tempAr = new FByteArchive("EmiBulkReader", data, ar.Versions);
                    okB = SerializeBuffersEmi(tempAr);
                    System.Console.WriteLine("[emibulk] emilod-on-bulk ok=" + okB + " @" + tempAr.Position);
                }
                catch (System.Exception e) { System.Console.WriteLine("[emibulk] emilod-on-bulk EXC " + e.GetType().Name + ": " + e.Message); }
            }
        }
        catch (System.Exception e) { System.Console.WriteLine("[emibulk] bulkEXC " + e.GetType().Name + ": " + e.Message); }
        ar.Position = p;
    }

    public bool SerializeBuffersEmi(FArchive Ar)
    {
        var start = Ar.Position;
        var ok = false;
        try
        {
            ok = SerializeBuffersEmiCore(Ar);
        }
        catch (System.Exception e)
        {
            System.Console.WriteLine("[emilod] EXC @" + start + " " + e.GetType().Name + ": " + e.Message);
        }
        if (!ok) Ar.Position = start;
        return ok;
    }

    private bool SerializeBuffersEmiCore(FArchive Ar)
    {
        var tag = "[emilod] @" + Ar.Position;
        var gFlag = Ar.Read<byte>();
        var cFlag = Ar.Read<byte>();
        if (gFlag > 7 || cFlag > 7)
        {
            System.Console.WriteLine(tag + " REJECT stripflags g=" + gFlag + " c=" + cFlag);
            return false;
        }

        var posStride = Ar.Read<int>();
        var posCount = Ar.Read<int>();
        var posItemSize = Ar.Read<int>();
        var posItemCount = Ar.Read<int>();
        if (posStride < 12 || posStride > 32 || posItemSize != posStride || posItemCount != posCount
            || posCount <= 0 || posCount > 4000000)
        {
            System.Console.WriteLine(tag + " REJECT pos stride=" + posStride + " nv=" + posCount + " isz=" + posItemSize + " icnt=" + posItemCount);
            return false;
        }

        var verts = new FVector[posCount];
        double rMin = double.MaxValue, rMax = 0d;
        for (var i = 0; i < posCount; i++)
        {
            var x = Ar.Read<float>();
            var y = Ar.Read<float>();
            var z = Ar.Read<float>();
            if (posStride > 12) Ar.Position += posStride - 12;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                System.Console.WriteLine(tag + " REJECT pos nonfinite i=" + i);
                return false;
            }
            verts[i] = new FVector(x, y, z);
            var r = System.Math.Sqrt((double) x * x + (double) y * y + (double) z * z);
            if (r < rMin) rMin = r;
            if (r > rMax) rMax = r;
        }

        var vbG = Ar.Read<byte>();
        var vbC = Ar.Read<byte>();
        if (vbG > 7 || vbC > 7)
        {
            System.Console.WriteLine(tag + " REJECT vb stripflags g=" + vbG + " c=" + vbC);
            return false;
        }

        var numTexCoords = Ar.Read<int>();
        var numVertices = Ar.Read<int>();
        var fullPrecUv = Ar.Read<int>() != 0;
        var highPrecTan = Ar.Read<int>() != 0;
        if (numVertices != posCount || numTexCoords <= 0 || numTexCoords > 8)
        {
            System.Console.WriteLine(tag + " REJECT vb meta ntc=" + numTexCoords + " nv=" + numVertices + " full=" + fullPrecUv + " high=" + highPrecTan);
            return false;
        }

        var tanItemSize = Ar.Read<int>();
        var tanItemCount = Ar.Read<int>();
        if (highPrecTan && tanItemSize < 32)
        {
            System.Console.WriteLine(tag + " REJECT vb hightan tanSize=" + tanItemSize + " ntc=" + numTexCoords);
            return false;
        }
        if (tanItemCount != numVertices || tanItemSize < 8 || tanItemSize > 96)
        {
            System.Console.WriteLine(tag + " REJECT tangent isz=" + tanItemSize + " icnt=" + tanItemCount);
            return false;
        }

        var tanRaw = Ar.ReadBytes(tanItemSize * tanItemCount);

        var uvItemSize = Ar.Read<int>();   // bytes for ONE texcoord (4 = half2, 8 = float2)
        var uvItemCount = Ar.Read<int>();  // numVertices * numTexCoords
        if (uvItemCount != numVertices * numTexCoords || (uvItemSize != 4 && uvItemSize != 8))
        {
            System.Console.WriteLine(tag + " REJECT texcoord isz=" + uvItemSize + " icnt=" + uvItemCount
                + " ntc=" + numTexCoords + " nv=" + numVertices);
            return false;
        }

        var uvRaw = Ar.ReadBytes(uvItemSize * uvItemCount);

        var uvItems = new FStaticMeshUVItem[numVertices];
        for (var i = 0; i < numVertices; i++)
        {
            var tOff = i * tanItemSize;
            FPackedNormal n0;
            FPackedNormal n1;
            if (highPrecTan)
            {
                n0 = new FPackedNormal(new FVector(
                    System.BitConverter.ToSingle(tanRaw, tOff),
                    System.BitConverter.ToSingle(tanRaw, tOff + 4),
                    System.BitConverter.ToSingle(tanRaw, tOff + 8)));
                n1 = new FPackedNormal(new FVector(
                    System.BitConverter.ToSingle(tanRaw, tOff + 16),
                    System.BitConverter.ToSingle(tanRaw, tOff + 20),
                    System.BitConverter.ToSingle(tanRaw, tOff + 24)));
            }
            else
            {
                n0 = new FPackedNormal(System.BitConverter.ToUInt32(tanRaw, tOff) ^ 0x80808080u);
                n1 = new FPackedNormal(System.BitConverter.ToUInt32(tanRaw, tOff + 4) ^ 0x80808080u);
            }
            var uv = new FMeshUVFloat[numTexCoords];
            for (var t = 0; t < numTexCoords; t++)
            {
                var uOff = (i * numTexCoords + t) * uvItemSize;
                uv[t] = uvItemSize == 8
                    ? new FMeshUVFloat(
                        System.BitConverter.ToSingle(uvRaw, uOff),
                        System.BitConverter.ToSingle(uvRaw, uOff + 4))
                    : new FMeshUVFloat(
                        (float) System.BitConverter.ToHalf(uvRaw, uOff),
                        (float) System.BitConverter.ToHalf(uvRaw, uOff + 2));
            }
            uvItems[i] = new FStaticMeshUVItem([n0, n0, n1], uv);
        }

        ColorVertexBuffer = new FColorVertexBuffer(Ar);
        var colorBytes = ColorVertexBuffer.NumVertices * ColorVertexBuffer.Stride;

        var triTotal = 0;
        foreach (var s in Sections) triTotal += s.NumTriangles;
        var expectLen = triTotal * 6;
        if (expectLen <= 0)
        {
            System.Console.WriteLine(tag + " REJECT sections tri=" + triTotal);
            return false;
        }

        var idx = new FRawStaticIndexBuffer[4];
        var lens = new int[4];
        for (var seg = 0; seg < 4; seg++)
        {
            var want = seg == 0 ? expectLen : lens[0];
            if (!TryScanEmiIndexSegment(Ar, want, 160, out var indices, out var gotLen))
            {
                System.Console.WriteLine(tag + " REJECT index seg=" + seg + " want=" + want + " at=" + Ar.Position);
                return false;
            }
            var ib = new FRawStaticIndexBuffer();
            ib.SetIndices(indices.AsSpan());
            idx[seg] = ib;
            lens[seg] = gotLen;
        }

        var maxIdx = 0;
        var mainBuf = idx[0].Buffer;
        if (mainBuf is not null)
        {
            foreach (var v in mainBuf)
                if ((int) v > maxIdx) maxIdx = (int) v;
        }
        if (maxIdx >= numVertices)
        {
            System.Console.WriteLine(tag + " REJECT idx max=" + maxIdx + " nv=" + numVertices);
            return false;
        }
        if (Sections.Length > 0 && Sections[0].MaxVertexIndex >= numVertices)
        {
            System.Console.WriteLine(tag + " REJECT section max=" + Sections[0].MaxVertexIndex + " nv=" + numVertices);
            return false;
        }

        var computed = posItemSize * posItemCount + tanItemSize * tanItemCount + uvItemSize * uvItemCount
                       + colorBytes + lens[0] + lens[1] + lens[2] + lens[3];
        if (!TryScanEmiU32(Ar, (uint) computed, 2048, out var sizeAt))
        {
            System.Console.WriteLine(tag + " REJECT buffersize computed=" + computed + " at=" + Ar.Position);
            return false;
        }

        var pvb = new FPositionVertexBuffer();
        pvb.Verts = verts;
        pvb.Stride = posStride;
        pvb.NumVertices = posCount;
        PositionVertexBuffer = pvb;

        var vb = new FStaticMeshVertexBuffer();
        vb.NumTexCoords = numTexCoords;
        vb.NumVertices = numVertices;
        vb.Strides = tanItemSize;
        vb.UseFullPrecisionUVs = fullPrecUv;
        vb.UseHighPrecisionTangentBasis = highPrecTan;
        vb.UV = uvItems;
        VertexBuffer = vb;

        NumVertices = posCount;
        IndexBuffer = idx[0];
        ReversedIndexBuffer = idx[1];
        DepthOnlyIndexBuffer = idx[2];
        ReversedDepthOnlyIndexBuffer = idx[3];

        Ar.Position = sizeAt;
        System.Console.WriteLine(tag + " OK nv=" + posCount + " tri=" + triTotal + " len=" + lens[0]
            + " color=" + colorBytes + " bufSize=" + computed + " r=[" + rMin.ToString("F3") + "," + rMax.ToString("F3") + "]");
        return true;
    }

    private static bool TryScanEmiIndexSegment(FArchive Ar, int expectLen, int maxGap, out ushort[] indices, out int gotLen)
    {
        indices = [];
        gotLen = 0;
        var save = Ar.Position;
        for (var d = 0; d <= maxGap; d += 2)
        {
            var pos = save + d;
            if (pos + 8L + expectLen > Ar.Length) break;
            Ar.Position = pos;
            if (Ar.Read<int>() != 1) continue;
            var len = Ar.Read<int>();
            if (len != expectLen || len % 2 != 0) continue;
            var raw = Ar.ReadBytes(len);
            indices = new ushort[len / 2];
            System.Buffer.BlockCopy(raw, 0, indices, 0, len);
            gotLen = len;
            return true;
        }
        Ar.Position = save;
        return false;
    }

    private static bool TryScanEmiU32(FArchive Ar, uint expect, int maxGap, out long at)
    {
        at = 0;
        var save = Ar.Position;
        for (var d = 0; d <= maxGap; d += 4)
        {
            var pos = save + d;
            if (pos + 4L > Ar.Length) break;
            Ar.Position = pos;
            if (Ar.Read<uint>() != expect) continue;
            at = pos;
            Ar.Position = save;
            return true;
        }
        Ar.Position = save;
        return false;
    }

    public void SerializeBuffers(FArchive Ar)
    {
        var stripDataFlags = new FStripDataFlags(Ar);

        PositionVertexBuffer = new FPositionVertexBuffer(Ar);
        VertexBuffer = new FStaticMeshVertexBuffer(Ar);
        ColorVertexBuffer = new FColorVertexBuffer(Ar);

        if (Ar.Game is GAME_RogueCompany)
        {
            _ = new FColorVertexBuffer(Ar);
        }
        if (Ar.Game == GAME_ThePathless) Ar.Position += 20;

        IndexBuffer = new FRawStaticIndexBuffer(Ar);

        if (!stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_ReversedIndexBuffer))
        {
            ReversedIndexBuffer = new FRawStaticIndexBuffer(Ar);
        }

        if (Ar.Game is GAME_OutlastTrials) Ar.Position += 4;

        DepthOnlyIndexBuffer = new FRawStaticIndexBuffer(Ar);

        if (!stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_ReversedIndexBuffer))
            ReversedDepthOnlyIndexBuffer = new FRawStaticIndexBuffer(Ar);

        if (!stripDataFlags.IsEditorDataStripped())
            WireframeIndexBuffer = new FRawStaticIndexBuffer(Ar);

        if (FUE5ReleaseStreamObjectVersion.Get(Ar) < FUE5ReleaseStreamObjectVersion.Type.RemovingTessellation &&
            !stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_AdjacencyData))
        {
            if (Ar.Game != GAME_GTATheTrilogyDefinitiveEdition && Ar.Game != GAME_FinalFantasy7Rebirth)
                AdjacencyIndexBuffer = new FRawStaticIndexBuffer(Ar);
        }

        if (Ar.Game == GAME_OutlastTrials) Ar.Position += 4;

        if (Ar.Game is GAME_ArenaBreakoutInfinite)
        {
            _ = new FRawStaticIndexBuffer(Ar);
            _ = new FRawStaticIndexBuffer(Ar);
        }
        if (Ar.Game is GAME_ArenaBreakoutMobile)
        {
            Ar.SkipMultipleBulkArrayData(4);
        }
        if (Ar.Game is GAME_TheFinals or GAME_TheFinalsTencent or GAME_ArcRaiders)
        {
            _ = new FRawStaticIndexBuffer(Ar);
            Ar.Position += 4; // Vert count
        }

        if (Ar.Game == GAME_FinalFantasy7Rebirth)
        {
            if (FF7FStaticMeshLODResources.SerializeIndexBuffer(Ar, out var sections, out var indexBuffer))
            {
                var len = Math.Min(sections.Length, Sections.Length);
                for (var i = 0; i < len; i++)
                {
                    Sections[i].NumTriangles = sections[i];
                }
                IndexBuffer.SetIndices(indexBuffer);
            }
        }

        if (Ar.Versions["StaticMesh.HasRayTracingGeometry"] && !stripDataFlags.IsClassDataStripped((byte) EClassDataStripFlag.CDSF_RayTracingResources))
        {
            if (Ar.Game is >= GAME_UE5_6 or GAME_SilverPalace)
                Ar.Position += 6 * sizeof(uint); // RawDataHeader = 6x uint32

            Ar.SkipBulkArrayData(); // rayTracingGeometry
        }

        // https://github.com/EpicGames/UnrealEngine/blob/4.27/Engine/Source/Runtime/Engine/Private/StaticMesh.cpp#L547
        _ = Ar.ReadArray(Sections.Length, () => new FWeightedRandomSampler(Ar)); // areaWeightedSectionSamplers
        _ = new FWeightedRandomSampler(Ar); // areaWeightedSampler
    }
}