using CUE4Parse.UE4.Assets.Exports.Nanite;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace CUE4Parse.UE4.Assets.Exports.StaticMesh;

[JsonConverter(typeof(FStaticMeshRenderDataConverter))]
public class FStaticMeshRenderData
{
    protected const int MAX_STATIC_UV_SETS_UE4 = 8;
    protected const int MAX_STATIC_LODS_UE4 = 8;

    public FStaticMeshLODResources[]? LODs;
    public FNaniteResources? NaniteResources;
    public FBoxSphereBounds? Bounds;
    public bool bLODsShareStaticLighting;
    public float[] ScreenSize = [];

    public FStaticMeshRenderData() { }

    private static int _emiRdDumpCount;

    public FStaticMeshRenderData(FAssetArchive Ar)
    {
        var _km = Ar.Versions["StaticMesh.KeepMobileMinLODSettingOnDesktop"];
        var _nc = Ar.Versions["StaticMesh.UseNewCookedFormat"];
        System.Console.WriteLine("[trace-rd] start pos=" + Ar.Position + " game=" + Ar.Game + " ver=" + Ar.Ver + " keepMin=" + _km + " newCooked=" + _nc);
        if (Ar.Versions["StaticMesh.KeepMobileMinLODSettingOnDesktop"])
            _ = Ar.Read<int>(); // minMobileLODIdx

        var _emiDump = (System.Environment.GetEnvironmentVariable("EMI_RD_DUMP") ?? "") == "1";
        if (_emiDump && _emiRdDumpCount < 3)
        {
            _emiRdDumpCount++;
            var _p0 = Ar.Position;
            try
            {
                var _b = Ar.ReadBytes(512);
                for (var _k = 0; _k < _b.Length; _k += 32)
                {
                    var _n = System.Math.Min(32, _b.Length - _k);
                    System.Console.WriteLine("[rd'" + "'hex] @" + (_p0 + _k) + " " + System.Convert.ToHexString(_b, _k, _n));
                }
            }
            catch (System.Exception _e) { System.Console.WriteLine("[rd-hex] fail " + _e.Message); }
            Ar.Position = _p0;
        }

        if (Ar.Game == GAME_TonyHawkProSkater34 && !Ar.ReadBoolean()) return;

        Ar.Position += Ar.Game switch
        {
            GAME_HYENAS => 1,
            GAME_DuneAwakening or GAME_Squad => 4,
            GAME_DaysGone => Ar.Read<int>() * 4 + 4,
            _ => 0
        };

        if (Ar.Game is GAME_Undawn or GAME_PUBGLite)
        {
            var size = Ar.Read<int>();
            LODs = new FStaticMeshLODResources[size];
            for (var i = 0; i < size; i++)
            {
                var savedPos = Ar.Position;
                var bulkData = new FByteBulkData(Ar);
                if (bulkData.Header.ElementCount > 0 && bulkData.Data != null && bulkData.Data.Length > 0)
                {
                    using var tempAr = new FByteArchive("StaticMeshLODResources", bulkData.Data, Ar.Versions);
                    LODs[i] = new FStaticMeshLODResources(tempAr);
                }
                else
                {
                    Ar.Position = savedPos;
                    LODs[i] = new FStaticMeshLODResources(Ar);
                }
            }
        }
        else
        {
            var _lp = Ar.Position;
            var _lc = Ar.Read<int>();
            Ar.Position = _lp;
            System.Console.WriteLine("[rd-lod] countPos=" + _lp + " count=" + _lc);
            LODs = Ar.ReadArray(() => new FStaticMeshLODResources(Ar));
            System.Console.WriteLine("[rd-lod] end=@" + Ar.Position + " lods=" + (LODs?.Length ?? -1));
            if (Ar.Game < GAME_UE4_0) return;
            if (Ar.Game >= GAME_UE5_0 && System.Environment.GetEnvironmentVariable("EMI_LOD_MODE") == "emilod")
            {
                var lod0 = LODs.Length > 0 ? LODs[0] : null;
                var evs = lod0?.PositionVertexBuffer?.Verts;
                if (lod0 != null && lod0.IndexBuffer != null && evs is { Length: > 0 })
                {
                    double x0 = evs[0].X, y0 = evs[0].Y, z0 = evs[0].Z;
                    double x1 = x0, y1 = y0, z1 = z0;
                    foreach (var v in evs)
                    {
                        if (v.X < x0) x0 = v.X; else if (v.X > x1) x1 = v.X;
                        if (v.Y < y0) y0 = v.Y; else if (v.Y > y1) y1 = v.Y;
                        if (v.Z < z0) z0 = v.Z; else if (v.Z > z1) z1 = v.Z;
                    }
                    var eo = new FVector((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2);
                    var ee = new FVector((x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2);
                    Bounds = new FBoxSphereBounds(eo, ee, (float) System.Math.Sqrt(ee.X * ee.X + ee.Y * ee.Y + ee.Z * ee.Z));
                    bLODsShareStaticLighting = false;
                    var ess = new float[MAX_STATIC_LODS_UE4];
                    for (var si = 0; si < ess.Length; si++) ess[si] = si < LODs.Length ? (si == 0 ? 1f : 0.5f) : 0f;
                    ScreenSize = ess;
                    System.Console.WriteLine("[rd] emilod-tail-skip @" + Ar.Position + " lods=" + LODs.Length + " verts=" + evs.Length);
                    return;
                }
            }
        }

        // In Fortnite S8, engine is 4.22, but has static mesh from 4.23.
        // Comment this check out to fix.
        if (Ar.Game >= GAME_UE4_23)
        {
            var numInlinedLODs = Ar.Read<byte>();
        }

        if (Ar.Game >= GAME_UE5_0)
        {
            System.Console.WriteLine("[rd-nanite] start=@" + Ar.Position);
            NaniteResources = new FNaniteResources(Ar);
            System.Console.WriteLine("[rd-nanite] end=@" + Ar.Position);

            if (Ar.Game is >= GAME_UE5_5 or GAME_SilverPalace)
            {
                var bHasRayTracingProxy = Ar.ReadBoolean();
                if (bHasRayTracingProxy)
                {
                    _ = new FStaticMeshRayTracingProxy(Ar); // RayTracingProxy
                }
            }

            if (Ar.Game is not (GAME_UE5_EA_Legacy or GAME_UE5_EA)) SerializeInlineDataRepresentations(Ar);
        }

        if (Ar.Game is GAME_HonorofKingsWorld &&
            LODs.Any(x => x.Sections.Length > 0 && x.Sections[0] is { CustomData: 1 }))
        {
            Ar.SkipMultipleFixedArrays(Ar.Read<int>(), 41);
        }

        if (Ar.Ver >= EUnrealEngineObjectUE4Version.RENAME_CROUCHMOVESCHARACTERDOWN)
        {
            var stripped = false;
            if (Ar.Ver >= EUnrealEngineObjectUE4Version.RENAME_WIDGET_VISIBILITY)
            {
                var stripDataFlags = new FStripDataFlags(Ar);
                stripped = stripDataFlags.IsAudioVisualDataStripped();
                if (Ar.Game >= GAME_UE4_21)
                {
                    stripped |= stripDataFlags.IsClassDataStripped(0x01);
                }
            }

            if (Ar.Game is GAME_UE5_EA_Legacy or GAME_UE5_EA)
            {
                var vs = LODs.Length > 0 ? LODs[0].PositionVertexBuffer?.Verts : null;
                if (vs is { Length: > 0 })
                {
                    double x0 = vs[0].X, y0 = vs[0].Y, z0 = vs[0].Z;
                    double x1 = x0, y1 = y0, z1 = z0;
                    foreach (var v in vs)
                    {
                        if (v.X < x0) x0 = v.X; else if (v.X > x1) x1 = v.X;
                        if (v.Y < y0) y0 = v.Y; else if (v.Y > y1) y1 = v.Y;
                        if (v.Z < z0) z0 = v.Z; else if (v.Z > z1) z1 = v.Z;
                    }
                    var _o = new FVector((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2);
                    var _e = new FVector((x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2);
                    Bounds = new FBoxSphereBounds(_o, _e, (float) System.Math.Sqrt(_e.X * _e.X + _e.Y * _e.Y + _e.Z * _e.Z));
                }
                else
                {
                    Bounds = new FBoxSphereBounds(new FVector(0, 0, 0), new FVector(1, 1, 1), 1f);
                }
                Serilog.Log.Information("[trace] rd.eaTailSkip bounds={B} pos={P}", Bounds, Ar.Position);
                return;
            }
            if (!stripped)
            {
                for (var i = 0; i < LODs.Length; i++)
                {
                    var bValid = Ar.ReadBoolean();
                    if (bValid)
                    {
                        if (Ar.Game is >= GAME_UE5_0 or GAME_TerminullBrigade or GAME_WutheringWaves)
                        {
                            _ = new FDistanceFieldVolumeData5(Ar);
                        }
                        else
                        {
                            _ = new FDistanceFieldVolumeData(Ar);
                        }
                    }

                    if (Ar.Game is GAME_TheFinals or GAME_TheFinalsTencent or GAME_ArcRaiders)
                        _ = Ar.ReadArray(() => new FDistanceFieldVolumeData5(Ar));
                }
            }
        }

        if (Ar.Game is GAME_ArenaBreakoutInfinite)
        {
            var flags = new FStripDataFlags(Ar);
            if (Ar.ReadBoolean())
            {
                _ = new FBox(Ar);
                Ar.Position += 4+3*56;
                Ar.SkipFixedArray(1); // SDF array??
                for (var i = 0; i < LODs.Length; i++)
                {
                    var idk2 = Ar.Read<int>(); // some flags
                    if (idk2 != 0) _ = new FByteBulkData(Ar);
                }
            }
        }

        Bounds = new FBoxSphereBounds(Ar);
        foreach (var lod in LODs)
        {
            lod.PositionVertexBuffer?.ApplyBounds(Bounds);
        }

        if (Ar.Versions["StaticMesh.HasLODsShareStaticLighting"])
        {
            if (Ar.Game is >= GAME_UE5_6 or GAME_GrayZoneWarfare or GAME_HighOnLife2 or GAME_Gothic1Remake or GAME_TheBloodofDawnwalker)
            {
                var bRenderDataFlags = Ar.Read<byte>();
                bLODsShareStaticLighting = (bRenderDataFlags & 1) != 0;
            }
            else
            {
                bLODsShareStaticLighting = Ar.ReadBoolean();
            }
        }

        if (Ar.Game < GAME_UE4_14 || Ar.Game is GAME_DeltaForceMobile)
            _ = Ar.ReadBoolean();

        if (FRenderingObjectVersion.Get(Ar) < FRenderingObjectVersion.Type.TextureStreamingMeshUVChannelData)
        {
            var uvsets = Ar.Game is not GAME_Abzu ? MAX_STATIC_UV_SETS_UE4 : 4;
            Ar.Position += 4 * uvsets; // StreamingTextureFactor for each UV set
            Ar.Position += 4; // MaxStreamingTextureFactor
        }

        if (Ar.Game is GAME_DeadzoneRogue) Ar.Position += 4;
        if (Ar.Game is GAME_InfinityNikki or GAME_RogueCompany) Ar.Position += 8;

        var screenSizeLength = Ar.Game switch
        {
            GAME_FragPunk or GAME_RocoKingdomWorld => 16,
            GAME_Stalker2 => 14,
            GAME_TheBloodofDawnwalker => 2,
            >= GAME_UE4_9 => MAX_STATIC_LODS_UE4,
            _ => 4
        };
        ScreenSize = new float[screenSizeLength];
        for (var i = 0; i < ScreenSize.Length; ++i)
        {
            if (Ar.Game >= GAME_UE4_20)
            {
                ScreenSize[i] = new FPerPlatformFloat(Ar).Value;
            }
            else
            {
                ScreenSize[i] = Ar.Read<float>();
            }

            Ar.Position += Ar.Game switch
            {
                GAME_HogwartsLegacy => 8,
                GAME_VisionsofMana or GAME_ValorantSource => 4,
                _ => 0
            };
        }

        if (Ar.Game == GAME_Borderlands3)
        {
            var count = Ar.Read<int>();
            for (var i = 0; i < count; i++)
            {
                var count2 = Ar.Read<byte>();
                Ar.Position += count2 * 12; // bool, bool, float
            }
        }

        if (Ar.Game >= GAME_UE5_4) _ = new FStripDataFlags(Ar);
    }

    private void SerializeInlineDataRepresentations(FAssetArchive Ar)
    {
        // Defined class flags for possible stripping
        const byte CardRepresentationDataStripFlag = 2;

        var stripFlags = new FStripDataFlags(Ar);
        if (!stripFlags.IsAudioVisualDataStripped() && !stripFlags.IsClassDataStripped(CardRepresentationDataStripFlag))
        {
            foreach (var lod in LODs ?? [])
            {
                var bValid = Ar.ReadBoolean();
                if (bValid)
                {
                    lod.CardRepresentationData = new FCardRepresentationData(Ar);
                }
            }
        }
    }
}
