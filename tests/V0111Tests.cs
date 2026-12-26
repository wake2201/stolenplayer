// 0.1.11 tests: skill purchase transaction, cooperative heists, region-entry stars, arrival position, NPC recovery after an arrest, log audit.
// Shared rules run directly, scene facts come from the installed scene files, original facts from the game's IL (Mono.Cecil), plugin wiring
// is checked in the source.
// Boundary (stated, not hidden): Unity objects only exist inside the game; gameplay is verified on two PCs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class V0111Tests
{
    static int _passed, _failed;
    static string _managed, _logDir;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-v0111-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(_logDir);
        RegisterSkills(); RegisterHeists(); RegisterStars(); RegisterArrival(); RegisterNpc(); RegisterAudit(); RegisterCars(); RegisterVersion();
        try { Directory.Delete(_logDir, true); } catch { }
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
    static partial void RegisterSkills();
    static partial void RegisterHeists();
    static partial void RegisterStars();
    static partial void RegisterArrival();
    static partial void RegisterNpc();
    static partial void RegisterAudit(); static partial void RegisterCars(); static partial void RegisterVersion();
    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    static Dictionary<string, TypeDefinition> Types()
    {
        if (_types != null) return _types;
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
        _types = new Dictionary<string, TypeDefinition>();
        foreach (var t in AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes()) _types[t.FullName] = t;
        return _types;
    }
    static IEnumerable<KeyValuePair<MethodDefinition, Instruction>> Uses(string member)
    {
        foreach (var t in Types().Values) foreach (var m in t.Methods) if (m.HasBody) foreach (var i in m.Body.Instructions)
            if (i.Operand is MemberReference && ((MemberReference)i.Operand).Name == member) yield return new KeyValuePair<MethodDefinition, Instruction>(m, i);
    }
    static string RepoSrc()
    {
        var d = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && d != null; i++) { var p = Path.Combine(d, "src"); if (Directory.Exists(Path.Combine(p, "Plugin"))) return p; d = Path.GetDirectoryName(d.TrimEnd('\\', '/')); }
        throw new Exception("repository root not found");
    }
    static string Src(string file) { return File.ReadAllText(Path.Combine(RepoSrc(), file)).Replace("\r\n", "\n"); }
    // Text of one member: from its declaration to the next line that closes it at the same indentation.
    static string Member(string src, string decl)
    {
        int a = src.IndexOf(decl, StringComparison.Ordinal); Expect(a >= 0, "source: " + decl);
        int line = src.LastIndexOf('\n', a) + 1; string pad = src.Substring(line, a - line); pad = pad.Substring(0, pad.Length - pad.TrimStart().Length);
        int eol = src.IndexOf('\n', a); if (src.Substring(a, eol - a).TrimEnd().EndsWith("}")) return src.Substring(a, eol - a);
        int b = src.IndexOf("\n" + pad + "}", a, StringComparison.Ordinal); Expect(b > a, "end of " + decl);
        return src.Substring(a, b - a);
    }
}
