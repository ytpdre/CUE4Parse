using System.Diagnostics.CodeAnalysis;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace CUE4Parse.UE4.Assets.Exports.Animation;

public class UMorphTarget : UObject
{
    public FMorphTargetLODModel[] MorphLODModels = [new()];
    private FMorphTargetCompressedLODModel[] _compressedLODModels = [];

    public override void Deserialize(FAssetArchive Ar, long validPos)
    {
        if (Ar.Game == GAME_WorldofJadeDynasty) Ar.Position += 4;
        base.Deserialize(Ar, validPos);

        var dbg = System.Environment.GetEnvironmentVariable("MORPH_DEBUG") == "1";
        if (dbg) System.Console.WriteLine($"[mdbg] entry name={Name} pos={Ar.Position} valid={validPos} game={Ar.Game} len={Ar.Length}");

        if (!Ar.Versions["MorphTarget"])
        {
            if (dbg) System.Console.WriteLine($"[mdbg] early: version MorphTarget=false");
            Ar.Position = validPos;
            return;
        }

        var sfpos = Ar.Position;
        var stripFlags = new FStripDataFlags(Ar);
        if (dbg) System.Console.WriteLine($"[mdbg] strip at={sfpos} global={stripFlags.GlobalStripFlags} class={stripFlags.ClassStripFlags} avStripped={stripFlags.IsAudioVisualDataStripped()} pos={Ar.Position}");
        if (stripFlags.IsAudioVisualDataStripped())
            return;

        var bCooked = FFortniteMainBranchObjectVersion.Get(Ar) >= FFortniteMainBranchObjectVersion.Type.MorphTargetCookedCPUDataCompressed && Ar.ReadBoolean();
        if (Ar.Game is GAME_NevernessToEverness) bCooked = Ar.ReadBoolean();
        if (Ar.Game == GAME_MortalKombat1 && Ar.ReadArray<int>()[^1] != 0) return;
        if (dbg) System.Console.WriteLine($"[mdbg] bCooked={bCooked} fnver={FFortniteMainBranchObjectVersion.Get(Ar)} need={(int)FFortniteMainBranchObjectVersion.Type.MorphTargetCookedCPUDataCompressed} pos={Ar.Position}");

        if (dbg)
        {
            var save = Ar.Position;
            try { var bytes = Ar.ReadBytes(System.Math.Min(96, (int) System.Math.Max(0, validPos - save))); System.Console.WriteLine($"[mraw] n={bytes.Length} " + System.Convert.ToHexString(bytes)); }
            catch (System.Exception ex) { System.Console.WriteLine("[mraw] err " + ex.Message); }
            Ar.Position = save;
        }

        MorphLODModels = Ar.ReadArray(() => new FMorphTargetLODModel(Ar));
        if (dbg)
        {
            var tot = 0; foreach (var m in MorphLODModels) tot += m.Vertices?.Length ?? 0;
            System.Console.WriteLine($"[mdbg] models={MorphLODModels.Length} verts={tot} pos={Ar.Position}");
        }

        if (Ar.Game is GAME_RocoKingdomWorld)
        {
            var posscales = GetOrDefault<float[]>("MorphPosDeltaCompressExtent", []);
            var tanscales = GetOrDefault<float[]>("MorphTanDeltaCompressExtent", []);
            var scales = posscales.Zip(tanscales).ToArray();

            if (scales.Length > 0)
            {
                for (int i = 0; i < scales.Length; i++)
                {
                    var (posscale, tanscale) = scales[i];
                    for (int j = 0; j < MorphLODModels[i].Vertices.Length; j++)
                    {
                        var delta = MorphLODModels[i].Vertices[j];
                        delta.PositionDelta *= posscale;
                        delta.TangentZDelta *= tanscale;
                    }
                }
            }
        }

        if (bCooked)
        {
            var bStoreCompressedVertices = Ar.ReadBoolean();

            if (bStoreCompressedVertices)
            {
                var numLODs = Ar.Read<int>();
                _compressedLODModels = new FMorphTargetCompressedLODModel[numLODs];

                for (int lodIndex = 0; lodIndex < numLODs; lodIndex++)
                {
                    var packedDeltaHeaders = Ar.ReadArray(() => new FDeltaBatchHeader(Ar));
                    var packedDeltaData = Ar.ReadArray<uint>();
                    var positionPrecision = Ar.Read<float>();
                    var tangentPrecision = Ar.Read<float>();

                    _compressedLODModels[lodIndex] = new FMorphTargetCompressedLODModel(packedDeltaHeaders, packedDeltaData, positionPrecision, tangentPrecision);
                    if (MorphLODModels.Length <= 0)
                        throw new NotSupportedException("CPU Based MorphModels decoding is currently not supported");
                }
            }
        }
    }

    public bool TryGetCompressedLODModel(int index, [MaybeNullWhen(false)] out FMorphTargetCompressedLODModel compressedLodModel)
    {
        if (index >= 0 && index < _compressedLODModels.Length)
        {
            compressedLodModel = _compressedLODModels[index];
            return true;
        }

        compressedLodModel = null;
        return false;
    }

    protected internal override void WriteJson(JsonWriter writer, JsonSerializer serializer)
    {
        base.WriteJson(writer, serializer);

        writer.WritePropertyName(nameof(MorphLODModels));
        serializer.Serialize(writer, MorphLODModels);
    }
}
