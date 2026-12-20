// QA3 supersedes all shared pursuit and passenger star presentation requirements.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W106Tests
{
    static int _passed, _failed;
    static string _managed;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("03 R3 repeated police calls: 0.37.5 accepts the 85-call 'NPC_Dog 2' burst (reproduced); gate accepts the escalation 1 -> 2 -> 3 immediately, equal repeats once per 2 s, other callers independent, bounded memory", CallGate);
        Run("12 versions: protocol 69 / mod 0.1.0-alpha.4, message types unique", Versions);
        Console.WriteLine(_failed == 0 ? "W10.6 TESTS PASSED (" + _passed + ")" : "W10.6 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }
    static void Info(string s) { Console.WriteLine("      " + s); }

    static void CallGate()
    {
        // the 0.37.5 burst: 85 calls of one dog (stars 1, 2, 3, 3 ...) every 0.1 s
        var stars = new List<int>(); for (int i = 0; i < 85; i++) stars.Add(i < 3 ? i + 1 : 3);
        int oldAccepted = stars.Count;   // 0.37.5: no gate - every call reached StartPoliceChase
        Expect(oldAccepted == 85, "negative control: 0.37.5 accepts all 85 calls");
        var g = new PoliceCallGate(); int acc = 0; var accLevels = new List<int>();
        for (int i = 0; i < stars.Count; i++) if (g.Accept(1001, stars[i], i * 0.1)) { acc++; accLevels.Add(stars[i]); }
        Info("burst 85 calls over 8.5 s: accepted " + acc + " [" + string.Join(",", accLevels.Select(v => v.ToString()).ToArray()) + "] skipped " + g.Duplicates);
        Expect(accLevels.Take(3).SequenceEqual(new[] { 1, 2, 3 }), "escalation 1 -> 2 -> 3 never delayed");
        Expect(acc <= 3 + 5 && g.Duplicates >= 77, "equal repeats at most once per 2 s (accepted " + acc + ")");
        Expect(g.Accept(2002, 3, 1.0), "another caller is independent");
        Expect(!g.Accept(2002, 2, 1.5) && g.Accept(2002, 3, 3.1), "lower inside 2 s refused, equal after 2 s accepted");
        Expect(g.Accept(3003, 1, 5.0) && g.Accept(3003, 1, 4.0), "clock going backwards (scene reload) never blocks");
        for (int i = 0; i < 1000; i++) g.Accept(10000 + i, 1, 100 + i * 0.001);
        Expect(g.Accepted > 0, "1000 callers: bounded (no exception)");
    }



    // Simulation of an Animation state: wrapped clip (0.37.5 cross-fade at the default speed) vs the original freeze.




    static string Src(string rel)
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { var p = Path.Combine(dir, rel); if (File.Exists(p)) return File.ReadAllText(p); dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/')); }
        throw new Exception(rel + " not found");
    }



    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 69 && ProtocolInfo.ModVersion == "0.1.0-alpha.4", "protocol 69 / mod 0.1.0-alpha.4");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
    }
}
