using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Nanite;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Meshes;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace CUE4Parse.UE4.Assets.Exports.SkeletalMesh;

public partial class USkeletalMesh : USkinnedAsset, IAssetUserData
{
    private static int _skmDumpCount;

    private static long FindRawStart(FAssetArchive Ar, long begin, long validPos)
    {
        var save = Ar.Position;
        var end = Math.Min(begin + 8192, validPos - 120);
        for (var p = begin; p < end; p++)
        {
            try
            {
                Ar.Position = p;
                var b0 = Ar.Read<byte>();
                var b1 = Ar.Read<byte>();
                if (b0 != 0 || b1 != 0) continue;
                var vals = new double[7];
                var bad = false;
                for (var i = 0; i < 7; i++)
                {
                    vals[i] = Ar.Read<double>();
                    if (double.IsNaN(vals[i]) || double.IsInfinity(vals[i])) { bad = true; break; }
                }
                if (bad) continue;
                var ox = vals[0]; var oy = vals[1]; var oz = vals[2];
                var ex = vals[3]; var ey = vals[4]; var ez = vals[5]; var rr = vals[6];
                if (Math.Abs(ox) > 1e5 || Math.Abs(oy) > 1e5 || Math.Abs(oz) > 1e5) continue;
                if (ex < 0.1 || ey < 0.1 || ez < 0.1) continue;
                if (ex > 5e4 || ey > 5e4 || ez > 5e4) continue;
                if (!(rr > 0.1 && rr < 5e4)) continue;
                var el = Math.Sqrt(ex * ex + ey * ey + ez * ez);
                if (Math.Abs(rr - el) / rr > 0.01) continue;
                var cnt = Ar.Read<int>();
                if (cnt < 0 || cnt > 64) continue;
                Ar.Position = save;
                Console.WriteLine($"[skm] rawstart candidate p={p} begin={begin} mats={cnt} radius={rr:F2}");
                return p;
            }
            catch { }
        }
        Ar.Position = save;
        Console.WriteLine($"[skm] rawstart NOT found in [{begin},{end})");
        return -1;
    }

    private static string DumpRefSkel(object o)
    {
        if (o == null) return "refskel=null";
        var sb = new System.Text.StringBuilder();
        foreach (var f in o.GetType().GetFields())
        {
            object v = null;
            try { v = f.GetValue(o); } catch { }
            if (v is System.Array a) sb.Append(f.Name + "[" + a.Length + "] ");
            else sb.Append(f.Name + "=" + (v == null ? "null" : v.ToString()) + " ");
        }
        return sb.ToString();
    }

    public FBoxSphereBounds ImportedBounds { get; private set; }
    public byte NumVertexColorChannels { get; private set; }
    public bool bEnablePerPolyCollision { get; private set; }
    public FPackageIndex?[]? AssetUserData { get; private set; }

    public override void Deserialize(FAssetArchive Ar, long validPos)
    {
        Console.WriteLine($"[skm] start {Name} game={Ar.Game} pos={Ar.Position} valid={validPos}");
        try
        {
            var p0 = Ar.Position;
            var dl = (int) (validPos - p0);
            if (dl > 0 && dl < 4000000 && _skmDumpCount < 2)
            {
                _skmDumpCount++;
                var dir = Environment.GetEnvironmentVariable("SKMDUMP_DIR") ?? ".";
                try { System.IO.Directory.CreateDirectory(dir); } catch { }
                var safe = new System.Text.StringBuilder();
                foreach (var ch in Name.ToString()) if (char.IsLetterOrDigit(ch)) safe.Append(ch);
                var fn = System.IO.Path.Combine(dir, "skm_" + safe + ".bin");
                var bytes = Ar.ReadBytes(dl);
                System.IO.File.WriteAllBytes(fn, bytes);
                Ar.Position = p0;
                Console.WriteLine($"[skmdump] {fn} len={dl}");
            }
        }
        catch (Exception e) { Console.WriteLine("[skmdump] fail " + e.GetType().Name + ":" + e.Message); }
        if (Ar.Game == GAME_WorldofJadeDynasty) Ar.Position += 8;
        var __begin = Ar.Position;
        var __failed = false;
        try { base.Deserialize(Ar, validPos); }
        catch (System.Exception be) { __failed = true; Console.WriteLine("[skm] base-throw " + be.GetType().Name + ": " + be.Message); }
        if (__failed || LODModels == null)
        {
            var rs = FindRawStart(Ar, __begin, validPos);
            if (rs > 0) { Ar.Position = rs; Console.WriteLine($"[skm] relocated to {rs}"); }
        }
        Console.WriteLine($"[skm] after-base {Name} pos={Ar.Position} props={Properties?.Count}");

        LODInfo = GetOrDefault<FSkeletalMeshLODGroupSettings[]?>(nameof(LODInfo)) ?? GetOrDefault<FSkeletalMeshLODGroupSettings[]>("SourceModels");
        bHasVertexColors = GetOrDefault<bool>(nameof(bHasVertexColors));
        NumVertexColorChannels = GetOrDefault<byte>(nameof(NumVertexColorChannels));
        MorphTargets = GetOrDefault(nameof(MorphTargets), Array.Empty<FPackageIndex>());
        Sockets = GetOrDefault(nameof(Sockets), Array.Empty<FPackageIndex>());
        Skeleton = GetOrDefault(nameof(Skeleton), new FPackageIndex());
        bEnablePerPolyCollision = GetOrDefault<bool>(nameof(bEnablePerPolyCollision));
        PhysicsAsset = GetOrDefault(nameof(PhysicsAsset), new FPackageIndex());
        AssetUserData = GetOrDefault<FPackageIndex?[]?>(nameof(AssetUserData));

        var stripDataFlags = new FStripDataFlags(Ar);
        Console.WriteLine($"[skm] stripflags pos={Ar.Position} edStripped={stripDataFlags.IsEditorDataStripped()}");

        if (Ar.Game == GAME_Dishonored && Ar.Ver >= EUnrealEngineObjectUE3Version.ADDED_SCALES2)
        {
            Ar.SkipFName(); // m_BoneName
            if (Ar.Ver >= EUnrealEngineObjectUE3Version.OPTIMIZED_ANIMSEQ) Ar.Position += sizeof(float) * 3; // FVector - m_Offset
            Ar.Position += sizeof(float); // float - m_fRadius
        }

        ImportedBounds = new FBoxSphereBounds(Ar);
        Bounds = ImportedBounds;
        Console.WriteLine($"[skm] bounds pos={Ar.Position} b={ImportedBounds}");

        if (Ar.Ver < EUnrealEngineObjectUE3Version.DeprecatedPointer)
        {
            Ar.Position += sizeof(int); // FPackageIndex
        }

        if (Ar.Game < GAME_UE4_0)
        {
            Materials = Ar.ReadArray(() => new FPackageIndex(Ar));

            SkeletalMaterials = new FSkeletalMaterial[Materials.Length];
            for (var i = 0; i < Materials.Length; i++)
            {
                SkeletalMaterials[i] = new FSkeletalMaterial(Materials[i]);
            }

            Ar.Position += sizeof(float) * 3; // FVector - MeshOrigin
            Ar.Position += sizeof(float) * 3; // FRotator - RotOrigin
            if (Ar.Game == GAME_Dishonored && Ar.Ver >= EUnrealEngineObjectUE3Version.FIXCLAMP_NON_TONEMAP)
            {
                Ar.SkipArray<byte>();
            }
        }
        else
        {
            SkeletalMaterials = Ar.ReadArray(() => new FSkeletalMaterial(Ar));
            Materials = new FPackageIndex?[SkeletalMaterials.Length];
            for (var i = 0; i < Materials.Length; i++)
            {
                Materials[i] = SkeletalMaterials[i].MaterialInterface;
            }
        }

        if (Ar.Game is GAME_LordOfMysteries) CustomGameData = Ar.ReadArray(() => new FSkeletalMaterial(Ar));

        ReferenceSkeleton = new FReferenceSkeleton(Ar);
        Console.WriteLine($"[skm] refskel pos={Ar.Position} " + DumpRefSkel(ReferenceSkeleton));
        try { Console.WriteLine($"[skm] custver skm={FSkeletalMeshCustomVersion.Get(Ar)} fmain={FFortniteMainBranchObjectVersion.Get(Ar)} ue5={FUE5MainStreamObjectVersion.Get(Ar)}"); } catch (Exception e) { Console.WriteLine("[skm] custver throw " + e.GetType().Name); }
        if (Ar.Game < GAME_UE4_0)
        {
            Ar.Position += sizeof(int); // int - SkeletalDepth
        }

        if (FSkeletalMeshCustomVersion.Get(Ar) < FSkeletalMeshCustomVersion.Type.SplitModelAndRenderData)
        {
            LODModels = Ar.Game switch
            {
                GAME_GameForPeace => GFPSerializeLODModels(Ar),
                _ => Ar.ReadArray(() => new FStaticLODModel(Ar, bHasVertexColors)),
            };
        }
        else // this part is actually FSkeletalMeshRenderData::Serialize
        {
            if (!stripDataFlags.IsEditorDataStripped())
            {
                bool bIsEditorDataStripped = false;
                if (FFortniteMainBranchObjectVersion.Get(Ar) >= FFortniteMainBranchObjectVersion.Type.AllowSkeletalMeshToReduceTheBaseLOD)
                {
                    var _stripflags = new FStripDataFlags(Ar);
                    bIsEditorDataStripped = _stripflags.IsEditorDataStripped();
                }
                LODModels = Ar.ReadArray(() => new FStaticLODModel(Ar, bHasVertexColors));
                Console.WriteLine($"[skm] lodmodels pos={Ar.Position} n={LODModels?.Length}");

                if (FSkeletalMeshCustomVersion.Get(Ar) < FSkeletalMeshCustomVersion.Type.SplitModelAndRenderData)
                {
                    //GenerateGUIDFromHash(Owner);
                }
                else
                {
                    var SkeletalMeshModelGUID = Ar.Read<FGuid>();
                    var bGuidIsHash = Ar.ReadBoolean();
                }

                if (!bIsEditorDataStripped)
                {
                    if (FFortniteMainBranchObjectVersion.Get(Ar) >= FFortniteMainBranchObjectVersion.Type.AllowSkeletalMeshToReduceTheBaseLOD
                        && FUE5MainStreamObjectVersion.Get(Ar) < FUE5MainStreamObjectVersion.Type.ConvertReductionBaseSkeletalMeshBulkDataToInlineReductionCacheData)
                    {
                        // actually it should be FReductionBaseSkeletalMeshBulkData, but it's serialized as bulk data
                        var OriginalReductionSourceMeshData_DEPRECATED = Ar.ReadArray(() => new FByteBulkData(Ar));
                    }

                    if (FUE5MainStreamObjectVersion.Get(Ar) >= FUE5MainStreamObjectVersion.Type.ConvertReductionBaseSkeletalMeshBulkDataToInlineReductionCacheData)
                    {
                        Ar.SkipArray<FInlineReductionCacheData>(); //InlineReductionCacheDatas
                    }
                }
            }

            var bCooked = Ar.ReadBoolean();
            if (Ar.Versions["SkeletalMesh.KeepMobileMinLODSettingOnDesktop"])
            {
                var minMobileLODIdx = Ar.Read<int>();
            }

            if (Ar.Game is GAME_GearsofWarEDay)
            {
                Ar.SkipBulkArrayData();
                Ar.SkipArray<uint>();
                var count = Ar.Read<int>();
                for (var i = 0; i < count; i++)
                {
                    Ar.Position += 8;
                    Ar.SkipArray<uint>();
                    Ar.Position += 4;
                }
                Ar.Position += 32;
            }

            if (bCooked && LODModels == null)
            {
                var useNewCookedFormat = Ar.Versions["SkeletalMesh.UseNewCookedFormat"];
                LODModels = new FStaticLODModel[Ar.Read<int>()];
                for (var i = 0; i < LODModels.Length; i++)
                {
                    LODModels[i] = new FStaticLODModel();
                    if (useNewCookedFormat)
                    {
                        LODModels[i].SerializeRenderItem(Ar, bHasVertexColors, NumVertexColorChannels);
                    }
                    else
                    {
                        LODModels[i].SerializeRenderItem_Legacy(Ar, bHasVertexColors, NumVertexColorChannels);
                    }
                }

                if (Ar.Game == GAME_Stalker2)
                {
                    var fallbackLODModels = new FStaticLODModel[Ar.Read<int>()];
                    for (var i = 0; i < fallbackLODModels.Length; i++)
                    {
                        fallbackLODModels[i] = new FStaticLODModel();
                        fallbackLODModels[i].SerializeRenderItem(Ar, bHasVertexColors, NumVertexColorChannels);
                    }

                    LODModels = [.. LODModels, .. fallbackLODModels];
                }

                switch (Ar.Game)
                {
                    case GAME_GangstarMirageCity:
                        foreach (var lod in LODModels)
                        {
                            if (lod.AdditionalBuffer is not FPositionVertexBuffer positions || lod.VertexBufferGPUSkin?.VertsFloat == null)
                                continue;

                            positions.ApplyBounds(ImportedBounds);
                            for (var i = 0; i < lod.VertexBufferGPUSkin.VertsFloat.Length; i++)
                            {
                                lod.VertexBufferGPUSkin.VertsFloat[i].Pos = positions.Verts[i];
                            }
                        }
                        break;
                    case GAME_RocoKingdomWorld:
                        foreach (var lod in LODModels)
                        {
                            if (lod.VertexBufferGPUSkin?.VertsFloat == null)
                                continue;

                            for (var i = 0; i < lod.VertexBufferGPUSkin.VertsFloat.Length; i++)
                            {
                                var vert = lod.VertexBufferGPUSkin.VertsFloat[i];
                                vert.Pos = ImportedBounds.BoxExtent * vert.Pos + ImportedBounds.Origin;
                            }
                        }
                        break;
                }
                if (Ar.Game is GAME_DeadzoneRogue2) Ar.Position += 4;

                if (Ar.Game >= GAME_UE5_5 || Ar.Game is GAME_SilverPalace)
                {
                    NaniteResources = new FNaniteResources(Ar);
                }

                if (Ar.Game is GAME_DeadzoneRogue) Ar.Position += 4;

                if (useNewCookedFormat)
                {
                    var numInlinedLODs = Ar.Read<byte>();
                    var numNonOptionalLODs = Ar.Read<byte>();
                }
            }
        }

        if (Ar.Game == GAME_WorldofJadeDynasty)
        {
            _ = new FStripDataFlags(Ar);
            for (var i = 0; i < LODModels?.Length; i++)
            {
                if (Ar.ReadBoolean() && GetOrDefault<bool>("bGenerateMeshDistanceField")) _ = new FDistanceFieldVolumeData5(Ar);
            }
        }

        if (Ar.Game is GAME_GearsofWarEDay && Ar.ReadBoolean())
        {
            Ar.Position += 16;
            Ar.SkipMultipleFixedArrays(Ar.Read<int>(), 3);
            Ar.SkipMultipleFixedArrays(Ar.Read<int>(), 32);
        }

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.ADD_SKELMESH_NAMEINDEXMAP && Ar.Ver < EUnrealEngineObjectUE4Version.REFERENCE_SKELETON_REFACTOR)
        {
            var length = Ar.Read<int>();
            Ar.Position += 12 * length; // TMap<FName, int32> DummyNameIndexMap
        }

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.SKELMESH_BONE_KDOP && Ar.Game < GAME_UE4_0)
        {
            // this is not an array of ints, it's a complex FPerPolyBoneCollisionData struct
            Ar.SkipArray<int>(); // PerPolyBoneKDOPs
        }

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.ADDED_EXTRA_SKELMESH_VERTEX_INFLUENCE_MAPPING && Ar.Game < GAME_UE4_0)
        {
            Ar.SkipArray(Ar.SkipFString); // BoneBreakNames
            if (Ar.Ver >= EUnrealEngineObjectUE3Version.ADDED_EXTRA_SKELMESH_VERTEX_INFLUENCE_CUSTOM_MAPPING)
            {
                Ar.SkipArray<int>(); // BoneBreakOptions
            }
        }

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.APEX_CLOTHING && Ar.Game < GAME_UE4_0)
        {
            var ApexClothingAssets = Ar.Read<int>();
            for (var i = 0; i < ApexClothingAssets; i++)
            {
                var bAssetValid = Ar.ReadBoolean();

                if (bAssetValid)
                {
                    Ar.SkipArray<byte>(); // NameBuffer
                    Ar.SkipArray<byte>(); // Buffer
                }
            }
        }

        switch (Ar.Game)
        {
            case GAME_Back4Blood:
                Ar.Position += 8;
                break;
            case >= GAME_UE4_0:
                if (Ar.Game is GAME_MonsterHunterOutlanders) Ar.Position += 8;
                _ = Ar.ReadArray(() => new FPackageIndex(Ar)); // dummyObjs
                break;
        }

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.DYNAMICTEXTUREINSTANCES && FRenderingObjectVersion.Get(Ar) < FRenderingObjectVersion.Type.TextureStreamingMeshUVChannelData)
        {
            Ar.SkipFixedArray(sizeof(float));
        }

        if ((Ar.Game >= GAME_UE4_19 && !Ar.IsFilterEditorOnly) || Ar.Game < GAME_UE4_19)
        {
            if (Ar.Ver >= EUnrealEngineObjectUE4Version.APEX_CLOTH)
            {
                if (FSkeletalMeshCustomVersion.Get(Ar) < FSkeletalMeshCustomVersion.Type.NewClothingSystemAdded)
                {
                    var num = GetOrDefault("ClothingAssets", Array.Empty<StructProperty>()).Length;
                    Ar.SkipMultipleFixedArrays(num, 1);
                }
            }
        }

        if (Ar.Ver >= EUnrealEngineObjectUE3Version.SKELETAL_MESH_SIMPLIFICATION && Ar.Game < GAME_UE4_0)
        {
            var bHaveSourceData = Ar.ReadBoolean();
            if (bHaveSourceData)
            {
                _ = new FStaticLODModel(Ar, bHasVertexColors);
            }
        }

        if (Ar.Game >= GAME_UE4_0 && bEnablePerPolyCollision)
        {
            _ = new FPackageIndex(Ar); // BodySetup
        }

        if (Ar.Game == GAME_OutlastTrials) Ar.Position += 1;
        if (Ar.Game == GAME_WeHappyFew) Ar.Position += 20;

        if (TryGetValue(out FStructFallback[] lodInfos, "LODInfo") || TryGetValue(out lodInfos, "SourceModels"))
        {
            for (var i = 0; i < LODModels?.Length; i++)
            {
                var lodInfo = i < lodInfos.Length ? lodInfos[i] : null;
                if (lodInfo is null || !lodInfo.TryGetValue(out int[] lodMatMap, "LODMaterialMap")) continue;

                var lodModel = LODModels[i];
                for (var j = 0; j < lodModel.Sections.Length; j++)
                {
                    if (j < lodMatMap.Length && lodMatMap[j] >= 0 && lodMatMap[j] < SkeletalMaterials.Length)
                    {
                        lodModel.Sections[j].MaterialIndex = (short) Math.Clamp((ushort) lodMatMap[j], 0, SkeletalMaterials.Length);
                    }
                }
            }
        }
    }

    public sealed override void PopulateMorphTargetVerticesData()
    {
        if (LODModels is null || MorphTargets.Length == 0) return;

        if (Owner?.Provider?.Versions.Game is GAME_MortalKombat1)
        {
            PopulateMorphTargetVerticesDataMK1();
            return;
        }

        var maxLodLevel = -1;
        for (int i = 0; i < LODModels.Length; i++)
        {
            if (LODModels[i].MorphTargetVertexInfoBuffers is not null)
            {
                maxLodLevel = i + 1;
            }
        }

        if (maxLodLevel == -1) return;

        for (int index = 0; index < MorphTargets.Length; index++)
        {
            if (!MorphTargets[index].TryLoad<UMorphTarget>(out var morphTarget))
                continue;

            var morphLODModels = morphTarget.MorphLODModels;
            if (morphLODModels.Length == 0)
            {
                var morphTargetLODModels = new FMorphTargetLODModel[maxLodLevel];
                for (var i = 0; i < maxLodLevel; i++)
                {
                    if (LODModels[i].MorphTargetVertexInfoBuffers is null || LODModels[i].MorphTargetVertexInfoBuffers!.BatchesPerMorph[index] == 0)
                        morphTargetLODModels[i] = new FMorphTargetLODModel();

                    morphTargetLODModels[i] = new FMorphTargetLODModel(LODModels[i].MorphTargetVertexInfoBuffers!, index, []);
                }

                morphTarget.MorphLODModels = morphTargetLODModels;
                continue;
            }

            for (int j = 0; j < morphLODModels.Length; j++)
            {
                if (morphTarget.TryGetCompressedLODModel(j, out var compressedLodModel))
                {
                    morphLODModels[j] = new FMorphTargetLODModel(morphLODModels[j].SectionIndices, compressedLodModel.PackedDeltaHeaders, compressedLodModel.PackedDeltaData, compressedLodModel.PositionPrecision, compressedLodModel.TangentPrecision);
                }
                else
                {
                    if (morphLODModels[j].Vertices.Length > 0 || morphLODModels[j].NumBaseMeshVerts == 0 || morphLODModels[j].SectionIndices.Length == 0 || j >= LODModels.Length || LODModels[j].MorphTargetVertexInfoBuffers is null) continue;
                    morphLODModels[j] = new FMorphTargetLODModel(LODModels[j].MorphTargetVertexInfoBuffers!, index, morphLODModels[j].SectionIndices);
                }
            }

            if (morphLODModels.Length >= maxLodLevel) continue;

            var newMorphLods = new FMorphTargetLODModel[maxLodLevel];
            Array.Copy(morphLODModels, newMorphLods, morphLODModels.Length);
            for (int j = morphLODModels.Length; j < maxLodLevel; j++)
            {
                if (j < LODModels.Length && LODModels[j].MorphTargetVertexInfoBuffers is not null)
                    newMorphLods[j] = new FMorphTargetLODModel(LODModels[j].MorphTargetVertexInfoBuffers!, index, []);
                else
                    newMorphLods[j] = new FMorphTargetLODModel();
            }

            morphTarget.MorphLODModels = newMorphLods;
        }
    }

    protected internal override void WriteJson(JsonWriter writer, JsonSerializer serializer)
    {
        base.WriteJson(writer, serializer);

        writer.WritePropertyName(nameof(ImportedBounds));
        serializer.Serialize(writer, ImportedBounds);

        writer.WritePropertyName(nameof(SkeletalMaterials));
        serializer.Serialize(writer, SkeletalMaterials);

        writer.WritePropertyName(nameof(LODModels));
        serializer.Serialize(writer, LODModels);

        writer.WritePropertyName(nameof(NaniteResources));
        serializer.Serialize(writer, NaniteResources);
    }
}
