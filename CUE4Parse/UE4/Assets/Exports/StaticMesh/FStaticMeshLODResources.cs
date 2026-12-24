using CUE4Parse.GameTypes.FF7.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Meshes;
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

        Sections = Ar.ReadArray(() => new FStaticMeshSection(Ar));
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

        var emiMode = (System.Environment.GetEnvironmentVariable("EMI_LOD_MODE") ?? "").Trim().ToLowerInvariant();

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
        if (Ar.Game != GAME_Splitgate && emiMode != "skip0")
            bIsLODCookedOut = Ar.ReadBoolean();
        if (emiMode == "skip1") Ar.Position += 4;
        if (emiMode == "nostrip") bIsLODCookedOut = false;
        var bInlined = Ar.ReadBoolean() || Ar.Game == GAME_RogueCompany;
        System.Console.WriteLine("[lod] cookedOut=" + bIsLODCookedOut + " inlined=" + bInlined + " @" + Ar.Position
            + " mode=" + (emiMode.Length == 0 ? "default" : emiMode));

        if (Ar.Game is GAME_LordOfMysteries) Ar.Position += 4;

        var emiAvStripped = emiMode == "nostrip" ? false : stripDataFlags.IsAudioVisualDataStripped();

        if (!emiAvStripped && !bIsLODCookedOut)
        {
            if (Ar.Game is >= GAME_UE5_5 or GAME_MetalGearSolidDelta or GAME_SilverPalace) Ar.Position += 4; // bHasRayTracingGeometry

            if (bInlined)
            {
                SerializeBuffers(Ar);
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