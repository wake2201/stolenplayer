// 0.1.9 tests: shop refresh of unstarted cars, keypad and weld locks, mailbox cameras, sleeping gas between players, the caught camera
// after an in-place respawn, parked vans. Shared rules run directly, host paths run through the real books, original facts are read from
// the game's IL (Mono.Cecil), plugin wiring is checked in the source.
// Boundary (stated, not hidden): the original Unity objects only exist inside the game; gameplay is verified on two PCs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W119Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("A.01 IL: only CarUpgrades.Start assigns carController, it reads the three keys and refreshes itself", CarStart);
        Run("A.02 source: an unstarted car is never refreshed; one failing entry is retried and cannot disable the shop", ShopIsolation);
        RegisterLocks(); RegisterMailbox(); RegisterGas(); RegisterCamera(); RegisterVans(); RegisterPerf();
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
    static partial void RegisterLocks();
    static partial void RegisterMailbox();
    static partial void RegisterGas();
    static partial void RegisterCamera();
    static partial void RegisterVans();
    static partial void RegisterPerf();
    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    static TypeDefinition T(string name)
    {
        if (_types == null)
        {
            string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
            if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
            _types = new Dictionary<string, TypeDefinition>();
            foreach (var t in AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes()) _types[t.FullName] = t;
        }
        TypeDefinition d; if (!_types.TryGetValue(name, out d)) throw new Exception("original type " + name + " missing");
        return d;
    }
    static MethodDefinition M(string type, string name)
    {
        var r = T(type).Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        if (r == null) throw new Exception("original method " + type + "." + name + " missing");
        return r;
    }
    static int Count(MethodDefinition m, string member) { return m.Body.Instructions.Count(i => i.Operand is MemberReference && ((MemberReference)i.Operand).Name == member); }
    static bool HasText(MethodDefinition m, string s) { return m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == s); }
    static bool HasFloat(MethodDefinition m, float f) { return m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == f); }
    static IEnumerable<MethodDefinition> AllMethods() { T("PlayerScript"); return _types.Values.SelectMany(t => t.Methods).Where(m => m.HasBody); }
    static List<string> Stores(string type, string field)
    {
        return AllMethods().Where(m => m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Stfld) && ((FieldReference)i.Operand).Name == field && ((FieldReference)i.Operand).DeclaringType.Name == type))
            .Select(m => m.DeclaringType.Name + "." + m.Name).Distinct().OrderBy(x => x).ToList();
    }

    static List<SceneCatalogResult> _scenes;
    static List<SceneCatalogResult> SceneCatalogs(string data)
    {
        if (_scenes != null) return _scenes;
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { var p = Path.Combine(_managed, new System.Reflection.AssemblyName(e.Name).Name + ".dll"); return File.Exists(p) ? System.Reflection.Assembly.LoadFrom(p) : null; };
        var asm = System.Reflection.Assembly.LoadFrom(Path.Combine(_managed, "Assembly-CSharp.dll"));
        return _scenes = SceneCatalogBuilder.BuildAll(data, n => asm.GetType(n, false), null).ToList();
    }

    static string Source(string rel)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "CLAUDE.md"))) dir = Path.GetDirectoryName(dir);
        if (dir == null) throw new Exception("repository root not found");
        return File.ReadAllText(Path.Combine(dir, rel)).Replace("\r\n", "\n");
    }
    // text of one member, from its signature to the closing brace at the member's indentation
    static string Body(string src, string signature)
    {
        int a = src.IndexOf(signature, StringComparison.Ordinal); if (a < 0) throw new Exception("missing: " + signature);
        int line = src.LastIndexOf('\n', a) + 1, eol = src.IndexOf('\n', a); string first = src.Substring(line, eol - line);
        if (first.TrimEnd().EndsWith("}")) return first;
        string indent = first.Substring(0, first.Length - first.TrimStart().Length);
        int z = src.IndexOf("\n" + indent + "}", a, StringComparison.Ordinal);
        return src.Substring(a, z - a);
    }

    // ---- A ----
    static void CarStart()
    {
        var s = Stores("CarUpgrades", "carController");
        Expect(s.Count == 1 && s[0] == "CarUpgrades.Start", "carController stores: " + string.Join(",", s.ToArray()));
        var start = M("CarUpgrades", "Start");
        Expect(Count(start, "GetInt") == 3 && Count(start, "RefreshUpgradesOnCar") == 1, "Start reads the keys and refreshes");
        Expect(M("CarUpgrades", "RefreshUpgradesOnCar").Body.Instructions.First(i => i.OpCode == OpCodes.Ldfld).Operand.ToString().Contains("carController"), "refresh needs the controller");
    }
    static void ShopIsolation()
    {
        var src = Source("src/Plugin/ShopSync.cs");
        var apply = Body(src, "void ApplyCar(object cu, ShopKind k, int v)");
        Expect(apply.IndexOf("_setInt(_cuPrefE(cu), v)") > 0 && apply.IndexOf("_setInt(_cuPrefE(cu), v)") < apply.IndexOf("_cuController(cu)"), "the key is written before the start check");
        Expect(apply.Contains("if (_cuController(cu) as UnityEngine.Object != null) _refreshOnCar.Invoke(cu, null);") && src.Split(new[] { "_refreshOnCar.Invoke" }, StringSplitOptions.None).Length == 2, "the only refresh is guarded");
        var upd = Body(src, "public void Update()") + Body(src, "void ApplyPass(double now)");
        Expect(upd.Contains("try { ApplyClient(x); }") && upd.Contains("_retryAt = now + 2") && upd.Contains("_force || _retryAt >= 0 && now >= _retryAt"), "isolated and retried");
    }
}
