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
        var bindOnly = args.Length > 5 && args[5].IndexOf("bind", StringComparison.OrdinalIgnoreCase) >= 0;
        var texFilter = args.Length > 6 && !string.IsNullOrWhiteSpace(args[6]) && args[6] != "-" ? args[6] : null;
        var texOnly = args.Length > 7 && args[7].IndexOf("tex", StringComparison.OrdinalIgnoreCase) >= 0;
        Directory.CreateDirectory(outDir);

        Console.WriteLine("[cfg] pakDir=" + pakDir + " bindOnly=" + bindOnly + " texFilter=" + (texFilter ?? "-") + " texOnly=" + texOnly);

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

        var bindSink = new List<string>();
        if (!bindOnly)
        try
        {
            Console.WriteLine("[matdump] begin");
            var assetKeys = keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                         && k.IndexOf("/Engine/", StringComparison.OrdinalIgnoreCase) < 0
                                         && k.IndexOf("StarterContent", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            Console.WriteLine("[matdump] candidate uasset=" + assetKeys.Count);
            var matCount = 0;
            foreach (var ak in assetKeys)
            {
                try
                {
                    var exps = provider.LoadPackage(ak).GetExports().ToList();
                    foreach (var ex in exps)
                    {
                        var et = ex.ExportType ?? "";
                        if (et.IndexOf("Material", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matCount++;
                            BindDump.Material(ex, ak);
                        }
                        else if (et.IndexOf("Texture2D", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            BindDump.Texture(ex, ak);
                        }
                    }
                }
                catch (Exception me) { Console.WriteLine("[matdump-err] " + ak + " " + me.GetType().Name + ": " + me.Message); }
            }
            Console.WriteLine("[matdump] materials=" + matCount);
        }
        catch (Exception ex) { Console.WriteLine("[matdump-fail] " + ex.GetType().Name + ": " + ex.Message); }

        if (!bindOnly)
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
                    var textures = exports.OfType<UTexture>()
                        .Where(x => texFilter == null
                                    || ((x.Name ?? "").IndexOf(texFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                                    || (pkgKey.IndexOf(texFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                        .ToList();
                    var mats = exports.OfType<UMaterialInterface>().ToList();
                    if (meshes.Count == 0 && textures.Count == 0 && mats.Count == 0) continue;
                    Console.WriteLine("[load] " + t + " <- " + pkgKey + " exports=" + exports.Count + " meshes=" + meshes.Count + " tex=" + textures.Count + " mats=" + mats.Count);
                    for (var ei = 0; ei < exports.Count && ei < 40; ei++)
                        Console.WriteLine("[exp] " + (exports[ei].ExportType ?? "?") + " " + exports[ei].Name);
                    foreach (var mesh in meshes)
                    {
                        Console.WriteLine("[mesh] " + mesh.Name + " mats=" + (mesh.Materials?.Length ?? 0)
                            + " props=" + mesh.Properties.Count);
                        BindDump.StaticMats(mesh, t);
                        BindDump.Slots(mesh, t);
                        BindDump.Mesh(mesh, t, null);
                        if (!bindOnly && !texOnly) { session.Add(mesh); queued++; }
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
                        if (!bindOnly) { session.Add(tex); queued++; }
                    }
                    foreach (var mat in mats)
                    {
                        Console.WriteLine("[mat] " + mat.Name + " cls=" + mat.ExportType);
                        if (!bindOnly) { session.Add(mat); queued++; }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[error] " + pkgKey + " : " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        Console.WriteLine("[queue] " + queued);
        if (bindOnly)
        {
            BindDump.Flush(Path.Combine(outDir, "bindings_dump.txt"));
            Console.WriteLine("[bindonly] done");
            return 0;
        }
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
        foreach (var pi in pngs) Console.WriteLine("  png: " + pi + " (" + new FileInfo(pi).Length + " bytes)");
        File.WriteAllLines(Path.Combine(outDir, "textures.txt"), pngs.Select(x => x + "\t" + new FileInfo(x).Length));
        foreach (var g in glbs) Console.WriteLine("  glb: " + g + " (" + new FileInfo(g).Length + " bytes)");
        File.WriteAllLines(Path.Combine(outDir, "manifest.txt"), glbs.Select(g => g + "\t" + new FileInfo(g).Length));
        BindDump.Flush(Path.Combine(outDir, "bindings_dump.txt"));

        return (glbs.Count + pngs.Count) > 0 ? 0 : 5;
    }
}

internal static class BindDump
{
    private static readonly List<string> Lines = new List<string>();

    public static void Mesh(UStaticMesh mesh, string target, List<string> sink)
    {
        var lines = new List<string>();
        int slots = -1;
        try { slots = mesh.Materials?.Length ?? -1; } catch { }
        lines.Add("[bind] target=" + target + " mesh=" + mesh.Name + " slotcount=" + slots);
        try
        {
            System.Collections.IEnumerable props = mesh.Properties;
            if (props != null)
            {
                int n = 0;
                foreach (object p in props)
                {
                    n++;
                    if (n > 400) { lines.Add("[bind]   ...more"); break; }
                    lines.Add("[bind]   " + Prop(p));
                }
            }
        }
        catch (Exception e) { lines.Add("[bind-err] mesh " + e.GetType().Name + ": " + e.Message); }
        Emit(lines, sink);
    }

    public static void StaticMats(UStaticMesh mesh, string target)
    {
        var lines = new List<string>();
        try
        {
            object props = GetMember(mesh, "Properties");
            if (props is System.Collections.IEnumerable en)
            {
                foreach (object p in en)
                {
                    if (!string.Equals(NameOf(p), "StaticMaterials", StringComparison.Ordinal)) continue;
                    object tag = Unwrap(p);
                    object gv = GetMember(tag, "GenericValue");
                    lines.Add("[staticmats] " + target + " " + mesh.Name + " = " + Short(DescDeep(gv, 0), 12000));
                }
            }
        }
        catch (Exception e) { lines.Add("[staticmats-err] " + e.GetType().Name + ": " + e.Message); }
        Emit(lines, null);
    }

    public static void Slots(UStaticMesh mesh, string target)
    {
        var lines = new List<string>();
        int n = 0;
        try
        {
            var mats = mesh.Materials;
            if (mats == null)
            {
                lines.Add("[slots] " + target + " mesh=" + mesh.Name + " Materials=null");
                Emit(lines, null);
                return;
            }
            for (var i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                string cls = "?", nm = "?", obj = "null";
                try { cls = m == null ? "null" : m.GetType().Name; } catch { }
                try { obj = DescribeObj(m, 0); } catch { }
                try { nm = obj; } catch { }
                lines.Add("[slot] " + target + " idx=" + i + " class=" + cls + " name=" + nm + " obj=" + Short(obj, 400));
                try
                {
                    object raw = GetMember(m, "Properties");
                    if (raw is System.Collections.IEnumerable props)
                    {
                        int k = 0;
                        foreach (object p in props)
                        {
                            if (++k > 600) break;
                            string pn = NameOf(p);
                            if (pn.IndexOf("Texture", StringComparison.OrdinalIgnoreCase) < 0
                                && pn.IndexOf("Parent", StringComparison.OrdinalIgnoreCase) < 0
                                && pn.IndexOf("Scalar", StringComparison.OrdinalIgnoreCase) < 0
                                && pn.IndexOf("Vector", StringComparison.OrdinalIgnoreCase) < 0
                                && pn.IndexOf("Referenced", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            lines.Add("[slot]    " + Prop(p));
                        }
                    }
                }
                catch (Exception me) { lines.Add("[slot-err] " + me.GetType().Name + ": " + me.Message); }
                n++;
            }
            lines.Insert(0, "[slots] target=" + target + " mesh=" + mesh.Name + " count=" + n);
        }
        catch (Exception e) { lines.Add("[slot-fail] " + e.GetType().Name + ": " + e.Message); }
        Emit(lines, null);
    }

    private static string DescDeep(object v, int depth)
    {
        if (v == null) return "null";
        if (depth > 5) return "<" + v.GetType().Name + ">";
        Type t = v.GetType();
        if (v is string s) return s;
        if (t.IsPrimitive || v is decimal || v is bool) return v.ToString();
        if (t.IsEnum) return v.ToString();
        object ro = GetMember(v, "ResolvedObject");
        if (ro != null) return ResName(ro);
        if (v is System.Collections.IEnumerable en)
        {
            var parts = new List<string>();
            foreach (object e in en)
            {
                if (parts.Count >= 40) { parts.Add("..."); break; }
                parts.Add(DescDeep(e, depth + 1));
            }
            return "[" + string.Join(", ", parts) + "]";
        }
        var sb = new List<string>();
        foreach (var pi in t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (sb.Count >= 20) { sb.Add("..."); break; }
            if (pi.GetIndexParameters().Length > 0) continue;
            object pv = null;
            try { pv = pi.GetValue(v); } catch { continue; }
            if (pv == null) continue;
            if (pv is string ps && ps.Length > 200) pv = ps.Substring(0, 200);
            sb.Add(pi.Name + "=" + DescDeep(pv, depth + 1));
        }
        if (sb.Count == 0)
        {
            foreach (var fi in t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (sb.Count >= 20) { sb.Add("..."); break; }
                object fv = null;
                try { fv = fi.GetValue(v); } catch { continue; }
                if (fv == null) continue;
                sb.Add(fi.Name + "=" + DescDeep(fv, depth + 1));
            }
        }
        return t.Name + "{" + string.Join(",", sb) + "}";
    }

    public static void Material(object ex, string assetKey)
    {
        var lines = new List<string>();
        lines.Add("[mat] asset=" + assetKey + " " + Short(DescribeObj(ex, 0), 400));
        try
        {
            object raw = GetMember(ex, "Properties");
            if (raw is System.Collections.IEnumerable props)
            {
                int n = 0;
                foreach (object p in props)
                {
                    n++;
                    if (n > 400) { lines.Add("[mat]   ...more"); break; }
                    lines.Add("[mat]   " + Prop(p));
                }
            }
        }
        catch (Exception e) { lines.Add("[mat-err] " + e.GetType().Name + ": " + e.Message); }
        Emit(lines, null);
    }

    public static void Texture(object ex, string assetKey)
    {
        var lines = new List<string>();
        lines.Add("[texdump] asset=" + assetKey + " " + Short(DescribeObj(ex, 0), 400));
        try
        {
            object pd = GetMember(ex, "PlatformData");
            if (pd != null) lines.Add("[texdump]   PlatformData = " + Short(DescribeObj(pd, 0), 1500));
            object raw = GetMember(ex, "Properties");
            if (raw is System.Collections.IEnumerable props)
            {
                int n = 0;
                foreach (object p in props)
                {
                    n++;
                    if (n > 200) break;
                    lines.Add("[texdump]   " + Prop(p));
                }
            }
        }
        catch (Exception e) { lines.Add("[texdump-err] " + e.GetType().Name + ": " + e.Message); }
        Emit(lines, null);
    }

    private static string Prop(object p)
    {
        string name = NameOf(p);
        object tag = Unwrap(p);
        object gv = GetMember(tag, "GenericValue");
        string desc = Short(DescribeObj(gv, 0), 3000);
        string raw = Short(DescribeObj(tag, 0), 500);
        return "prop " + name + " = " + desc + "   <raw " + raw + ">";
    }

    private static string NameOf(object p)
    {
        if (p == null) return "?";
        Type t = p.GetType();
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            return Convert.ToString(GetMember(p, "Key")) ?? "?";
        string n = Convert.ToString(GetMember(p, "Name"));
        if (!string.IsNullOrEmpty(n)) return n;
        n = Convert.ToString(GetMember(p, "PropertyName"));
        if (!string.IsNullOrEmpty(n)) return n;
        return "?";
    }

    private static object Unwrap(object p)
    {
        if (p == null) return null;
        Type t = p.GetType();
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            return Unwrap(GetMember(p, "Value"));
        object tag = GetMember(p, "Tag");
        return tag ?? p;
    }

    private static object GetMember(object o, string name)
    {
        if (o == null) return null;
        try
        {
            Type t = o.GetType();
            object v = GetMemberOn(t, o, name);
            if (v != null) return v;
            Type bt = t.BaseType;
            int guard = 0;
            while (bt != null && guard++ < 6)
            {
                v = GetMemberOn(bt, o, name);
                if (v != null) return v;
                bt = bt.BaseType;
            }
        }
        catch { }
        return null;
    }

    private static object GetMemberOn(Type t, object o, string name)
    {
        try
        {
            var pi = t.GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (pi != null && pi.GetIndexParameters().Length == 0) return pi.GetValue(o);
            var fi = t.GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (fi != null) return fi.GetValue(o);
        }
        catch { }
        return null;
    }

    private static string DescribeObj(object v, int depth)
    {
        if (v == null) return "null";
        if (depth > 3) return "<" + v.GetType().Name + ">";
        Type t = v.GetType();
        if (v is string s) return s;
        if (t.IsPrimitive || v is decimal || v is bool) return v.ToString();
        if (t.IsEnum) return v.ToString();
        object ro = GetMember(v, "ResolvedObject");
        if (ro != null) return ResName(ro);
        if (v is System.Collections.IEnumerable en)
        {
            var parts = new List<string>();
            foreach (object e in en)
            {
                if (parts.Count >= 24) { parts.Add("..."); break; }
                parts.Add(DescribeObj(e, depth + 1));
            }
            return "[" + string.Join(", ", parts) + "]";
        }
        string[] prio = new string[] { "AssetPathName", "SubPathString", "ObjectName", "OwnerName", "Name" };
        foreach (string nm in prio)
        {
            object mv = GetMember(v, nm);
            if (mv is string ms && ms.Length > 0 && ms.Length < 200) return t.Name + "{" + nm + "=" + ms + "}";
            if (mv != null && !(mv is string) && nm == "Name") { }
        }
        var sb = new List<string>();
        foreach (var pi in t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (sb.Count >= 12) { sb.Add("..."); break; }
            if (pi.GetIndexParameters().Length > 0) continue;
            object pv = null;
            try { pv = pi.GetValue(v); } catch { continue; }
            if (pv == null) continue;
            if (pv is string ps && ps.Length > 200) ps = ps.Substring(0, 200);
            sb.Add(pi.Name + "=" + DescribeObj(pv, depth + 1));
        }
        if (sb.Count == 0)
        {
            foreach (var fi in t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (sb.Count >= 12) { sb.Add("..."); break; }
                object fv = null;
                try { fv = fi.GetValue(v); } catch { continue; }
                if (fv == null) continue;
                sb.Add(fi.Name + "=" + DescribeObj(fv, depth + 1));
            }
        }
        return t.Name + "{" + string.Join(",", sb) + "}";
    }

    private static string ResName(object ro)
    {
        try
        {
            string objName = Convert.ToString(GetMember(ro, "ObjectName"));
            if (string.IsNullOrEmpty(objName)) objName = Convert.ToString(GetMember(ro, "Name"));
            object pkgObj = GetMember(ro, "Package");
            if (pkgObj == null) pkgObj = GetMember(ro, "Owner");
            string pkg = null;
            if (pkgObj != null)
            {
                pkg = Convert.ToString(GetMember(pkgObj, "Name"));
                if (string.IsNullOrEmpty(pkg)) pkg = Convert.ToString(GetMember(pkgObj, "ObjectName"));
                if (pkg == null) pkg = pkgObj.ToString();
            }
            return (objName ?? "?") + " | " + (pkg ?? "?");
        }
        catch (Exception e) { return "<res-" + e.GetType().Name + ">"; }
    }

    private static string Short(string s, int max)
    {
        if (s == null) return "null";
        return s.Length <= max ? s : s.Substring(0, max) + "...trunc";
    }

    private static void Emit(List<string> lines, List<string> sink)
    {
        lock (Lines)
        {
            Lines.AddRange(lines);
            foreach (var l in lines) Console.WriteLine(l);
            if (sink != null) sink.AddRange(lines);
        }
    }

    public static void Flush(string path)
    {
        List<string> copy;
        lock (Lines) { copy = new List<string>(Lines); }
        File.WriteAllLines(path, copy);
        Console.WriteLine("[bind-dump] wrote " + path + " lines=" + copy.Count);
    }
}
