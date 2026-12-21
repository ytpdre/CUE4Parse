using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CUE4Parse;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
using Serilog;

internal static class Program
{
    private static readonly string[] Targets = { "HARUNA", "MOMO", "YUI" };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: Ue5eaExport <pakDir> <usmapPath> <outDir>");
            return 2;
        }

        Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();
        CUE4ParseLog.UseLogger(Log.Logger);

        var pakDir = Path.GetFullPath(args[0]);
        var usmapPath = Path.GetFullPath(args[1]);
        var outDir = Path.GetFullPath(args[2]);
        Directory.CreateDirectory(outDir);

        Console.WriteLine($"[cfg] pakDir={pakDir}");
        foreach (var f in Directory.GetFiles(pakDir).Take(20)) Console.WriteLine("  raw: " + Path.GetFileName(f));

        var provider = new DefaultFileProvider(pakDir, SearchOption.TopDirectoryOnly, true,
            new VersionContainer(EGame.GAME_UE5_EA_Legacy));

        if (File.Exists(usmapPath))
        {
            provider.MappingsContainer = new FileUsmapTypeMappingsProvider(usmapPath);
            Console.WriteLine($"[usmap] attached {usmapPath} ({new FileInfo(usmapPath).Length} bytes)");
        }
        else
        {
            Console.WriteLine("[usmap] NOT FOUND, falling back to internal mappings");
        }

        provider.Initialize();
        var keys = provider.Files.Keys.ToList();
        Console.WriteLine($"[files] total={keys.Count}");

        foreach (var t in Targets)
        {
            var hits = keys.Where(k => k.IndexOf("/" + t + "/", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Console.WriteLine($"=== {t} candidates: {hits.Count} ===");
            foreach (var h in hits.Take(20)) Console.WriteLine("  " + h);
        }

        var anyHits = keys.Where(k => Targets.Any(t => k.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        if (anyHits.Count == 0)
        {
            Console.WriteLine("[warn] no target path matched; dumping first 40 keys for inspection");
            foreach (var k in keys.Take(40)) Console.WriteLine("  sample: " + k);
            return 3;
        }

        var session = new ExportSession();
        var queued = new List<string>();

        foreach (var t in Targets)
        {
            var preferred = $"/{t}/{t}.uasset";
            var pkgKey = keys.FirstOrDefault(k => k.EndsWith(preferred, StringComparison.OrdinalIgnoreCase))
                         ?? keys.FirstOrDefault(k => k.IndexOf("/" + t + "/", StringComparison.OrdinalIgnoreCase) >= 0
                                                     && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase));
            if (pkgKey == null)
            {
                Console.WriteLine($"[skip] {t}: no uasset package found");
                continue;
            }

            try
            {
                var exports = provider.LoadPackage(pkgKey).GetExports();
                var meshes = exports.OfType<UStaticMesh>().ToList();
                Console.WriteLine($"[load] {t} <- {pkgKey} exports={exports.Count} staticMeshes={meshes.Count}");
                foreach (var mesh in meshes)
                {
                    session.Add(mesh);
                    queued.Add(mesh.GetType().Name + ":" + mesh.Name);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[error] {t} load failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        Console.WriteLine($"[queue] {queued.Count} -> {string.Join(", ", queued)}");
        if (queued.Count == 0)
        {
            Console.WriteLine("[fail] nothing queued for export");
            return 4;
        }

        var options = new ExportOptions(
            meshFormat: EMeshFormat.Gltf2,
            textureFormat: ETextureFormat.Png,
            exportMaterials: true,
            materialDepth: EMaterialDepth.TopLayerOnly,
            textureQuality: 100,
            exportMorphTargets: true);

        var results = await session.RunAsync(outDir, options);
        Console.WriteLine($"[run] results={results.Count}");

        var glbs = Directory.GetFiles(outDir, "*.glb", SearchOption.AllDirectories).ToList();
        var pngs = Directory.GetFiles(outDir, "*.png", SearchOption.AllDirectories).ToList();
        Console.WriteLine($"[out] glb={glbs.Count} png={pngs.Count}");
        foreach (var g in glbs) Console.WriteLine($"  glb: {g} ({new FileInfo(g).Length} bytes)");
        File.WriteAllLines(Path.Combine(outDir, "manifest.txt"),
            glbs.Select(g => $"{g}\t{new FileInfo(g).Length}"));

        return glbs.Count > 0 ? 0 : 5;
    }
}
