using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CUE4Parse;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;

internal sealed class StdoutSink : Serilog.Core.ILogEventSink
{
    public void Emit(Serilog.Events.LogEvent logEvent)
    {
        Console.WriteLine("[log] " + logEvent.Level + " " + logEvent.RenderMessage());
        if (logEvent.Exception != null) Console.WriteLine("      " + logEvent.Exception.Message);
    }
}

internal static class Program
{
    private static string[] Targets = { "HARUNA", "MOMO", "YUI" };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: Ue5eaExport <pakDir> <usmapPath> <outDir>");
            return 2;
        }

        Serilog.Log.Logger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Sink(new StdoutSink())
            .CreateLogger();
        CUE4ParseLog.UseLogger(Serilog.Log.Logger);

        var pakDir = Path.GetFullPath(args[0]);
        var usmapPath = Path.GetFullPath(args[1]);
        var outDir = Path.GetFullPath(args[2]);
        if (args.Length > 4 && !string.IsNullOrWhiteSpace(args[4]))
            Targets = args[4].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Directory.CreateDirectory(outDir);

        Console.WriteLine("[cfg] pakDir=" + pakDir);

        var game = EGame.GAME_UE5_EA_Legacy;
        if (args.Length > 3 && !string.IsNullOrWhiteSpace(args[3]) && Enum.TryParse<EGame>(args[3], true, out var requestedGame))
            game = requestedGame;
        Console.WriteLine($"[game] {game}");
        var provider = new DefaultFileProvider(pakDir, SearchOption.TopDirectoryOnly, true,
            new VersionContainer(game));

        if (File.Exists(usmapPath))
        {
            provider.MappingsContainer = new FileUsmapTypeMappingsProvider(usmapPath);
            Console.WriteLine("[usmap] attached " + usmapPath);
            try
            {
                var tm = (provider.MappingsContainer as CUE4Parse.MappingsProvider.AbstractTypeMappingsProvider)?.MappingsForGame;
                if (tm != null && tm.Types.TryGetValue("StaticMesh", out var sm))
                {
                    var total = sm.CountProperties(true);
                    Console.WriteLine($"[usmap] StaticMesh own={sm.PropertyCount} dict={sm.Properties.Count} total={total} super={sm.SuperType}");
                    var sb = new System.Text.StringBuilder();
                    for (var i = 0; i < total; i++)
                        sb.Append(sm.TryGetValue(i, out var pi) ? $"{i}={pi.Name}({pi.MappingType.Type}) " : $"{i}=? ");
                    Console.WriteLine("[usmap] " + sb);
                }
                else Console.WriteLine("[usmap] StaticMesh mapping missing, types=" + (tm?.Types.Count ?? -1));
            }
            catch (Exception e) { Console.WriteLine("[usmap-diag] " + e.GetType().Name + ": " + e.Message); }
        }
        else
        {
            Console.WriteLine("[usmap] NOT FOUND, using internal mappings");
        }

        try
        {
            provider.Initialize();
        }
        catch (Exception ex)
        {
            Console.WriteLine("[init-error] " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
        }

        Console.WriteLine("[fs] " + string.Join(", ", Directory.GetFiles(pakDir).Select(f => Path.GetFileName(f) + "=" + new FileInfo(f).Length)));

        var pt = provider.GetType();
        Console.WriteLine("[api] " + string.Join(",", pt.GetMethods().Where(m => !m.IsSpecialName).Select(m => m.Name).Distinct().OrderBy(x => x).Take(120)));

        foreach (var mname in new[] { "Mount", "MountVfs", "ReadScriptData" })
        {
            var mi = pt.GetMethod(mname, Type.EmptyTypes);
            if (mi == null) continue;
            try { mi.Invoke(provider, null); Console.WriteLine("[mount] " + mname + " ok"); }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                Console.WriteLine("[mount-error] " + mname + " -> " + inner.GetType().Name + ": " + inner.Message);
            }
        }

        var keys = provider.Files.Keys.ToList();
        Console.WriteLine("[files] total=" + keys.Count);

        try
        {
            var rawDir = Path.Combine(Path.GetDirectoryName(outDir) ?? outDir, "raw");
            Directory.CreateDirectory(rawDir);
            var dumped = 0;
            foreach (var k in keys.Where(k => k.IndexOf("Geometry/Meshes/tex_", StringComparison.OrdinalIgnoreCase) >= 0
                                              && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var baseName = Path.GetFileNameWithoutExtension(k);
                foreach (var ext in new[] { "uasset", "uexp", "ubulk" })
                {
                    var vk = Path.ChangeExtension(k, ext);
                    try
                    {
                        if (!provider.Files.ContainsKey(vk)) continue;
                        var ar = provider.CreateReader(vk);
                        var len = (int) ar.Length;
                        var data = ar.ReadBytes(len);
                        File.WriteAllBytes(Path.Combine(rawDir, baseName + "." + ext), data);
                        Console.WriteLine("[raw] " + baseName + "." + ext + " " + data.Length);
                        dumped++;
                    }
                    catch (Exception re) { Console.WriteLine("[raw-err] " + baseName + "." + ext + " " + re.GetType().Name + ": " + re.Message); }
                }
            }
            Console.WriteLine("[raw] total=" + dumped);
        }
        catch (Exception ex) { Console.WriteLine("[raw-fail] " + ex.GetType().Name + ": " + ex.Message); }

        foreach (var t in Targets)
        {
            var hits = keys.Where(k => k.IndexOf("/" + t + "/", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Console.WriteLine("=== " + t + " candidates: " + hits.Count);
            foreach (var h in hits.Take(15)) Console.WriteLine("  " + h);
        }

        var anyHits = keys.Where(k => Targets.Any(t => k.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        if (anyHits.Count == 0)
        {
            Console.WriteLine("[warn] no target path matched, dumping samples");
            foreach (var k in keys.Take(40)) Console.WriteLine("  sample: " + k);
            return 3;
        }

        var session = new ExportSession();
        var queued = 0;

        foreach (var t in Targets)
        {
            var pkgKeys = new List<string>();
            if (t.Contains("/"))
            {
                pkgKeys.AddRange(keys.Where(k => k.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0
                                              && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)));
            }
            else
            {
                var preferred = "/" + t + "/" + t + ".uasset";
                var pref = keys.FirstOrDefault(k => k.EndsWith(preferred, StringComparison.OrdinalIgnoreCase));
                if (pref != null) pkgKeys.Add(pref);
                else pkgKeys.AddRange(keys.Where(k => k.IndexOf("/" + t + "/", StringComparison.OrdinalIgnoreCase) >= 0
                                                      && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)));
            }
            if (pkgKeys.Count == 0)
            {
                Console.WriteLine("[skip] " + t + ": no uasset");
                continue;
            }
            Console.WriteLine("[scan] " + t + ": " + pkgKeys.Count + " uasset candidates");
            foreach (var pkgKey in pkgKeys)
            {
                try
                {
                    var exports = provider.LoadPackage(pkgKey).GetExports().ToList();
                    var meshes = exports.OfType<UStaticMesh>().ToList();
                    var textures = exports.OfType<UTexture>().ToList();
                    var mats = exports.OfType<UMaterialInterface>().ToList();
                    if (meshes.Count == 0 && textures.Count == 0 && mats.Count == 0) continue;
                    Console.WriteLine("[load] " + t + " <- " + pkgKey + " exports=" + exports.Count + " meshes=" + meshes.Count + " tex=" + textures.Count + " mats=" + mats.Count);
                    foreach (var mesh in meshes)
                    {
                        Console.WriteLine("[mesh] " + mesh.Name + " mats=" + (mesh.Materials?.Length ?? 0)
                            + " props=" + mesh.Properties.Count);
                        session.Add(mesh);
                        queued++;
                    }
                    foreach (var tex in textures)
                    {
                        try
                        {
                            var pd = tex.PlatformData;
                            Console.WriteLine("[tex] " + tex.Name + " fmt=" + (pd != null ? pd.PixelFormat.ToString() : "?")
                                + " mips=" + (pd?.Mips.Length ?? 0)
                                + " size=" + (pd != null && pd.Mips.Length > 0 ? pd.Mips[0].SizeX + "x" + pd.Mips[0].SizeY : "?")
                                + " cls=" + tex.ExportType);
                        }
                        catch (Exception te) { Console.WriteLine("[tex-diag] " + tex.Name + " " + te.GetType().Name + ": " + te.Message); }
                        session.Add(tex);
                        queued++;
                    }
                    foreach (var mat in mats)
                    {
                        Console.WriteLine("[mat] " + mat.Name + " cls=" + mat.ExportType);
                        session.Add(mat);
                        queued++;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[error] " + pkgKey + " : " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        Console.WriteLine("[queue] " + queued);
        if (queued == 0)
        {
            Console.WriteLine("[fail] nothing queued");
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
        Console.WriteLine("[run] results=" + results.Count);

        var glbs = Directory.GetFiles(outDir, "*.glb", SearchOption.AllDirectories).ToList();
        var pngs = Directory.GetFiles(outDir, "*.png", SearchOption.AllDirectories).ToList();
        Console.WriteLine("[out] glb=" + glbs.Count + " png=" + pngs.Count);
        foreach (var g in glbs) Console.WriteLine("  glb: " + g + " (" + new FileInfo(g).Length + " bytes)");
        File.WriteAllLines(Path.Combine(outDir, "manifest.txt"), glbs.Select(g => g + "\t" + new FileInfo(g).Length));

        return (glbs.Count + pngs.Count) > 0 ? 0 : 5;
    }
}
