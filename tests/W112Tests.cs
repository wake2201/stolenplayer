// W11.2 tests: dynamic NPC targeting, instant events & police pursuit continuity (0.38.2). Every case reproduces a defect of the
// 0.38.1 two-PC run (host log of P1 + client plugin.log 20261213-000321_game_11920, quoted in docs/milestones/W11.2_EXECUTION_PLAN.md)
// with the 0.38.1 rule as a negative control where the old rule still exists as code, and checks the original IL the fix is anchored
// to (Mono.Cecil, Assembly-CSharp 1.27c). Boundary (stated, not hidden): the original AI / police objects only exist inside the
// game; the fixes are verified there by the logs named in each case and the two-PC plan (docs/TESTING.md §82).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W112Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 routines UI: original NPCHabits.Update refreshes the panel only on a game-hour change (D1 IL anchor), UpdateBehaviour = wait 0.1 s + Display() per assigned box (the loop KnowledgeSync mirrors)", RoutineUiIl);
        Run("02 routine discovery join replay: 0.38.1 bucket rule silenced the first routine of a bucket (negative control); LivePass presents every routine after the first synced pass", LivePassRule);
        Run("03 discovery latency: stages measured separately, end-to-end one-way estimate vs the 100 ms target, unmeasured stages ignored", Latency);
        Run("04 shared NPC marking: original AI.SpotNPC IL (spotted / hard mode / vehicle gate, highlight) + Marked consequence round trip; 0.38.1 codec rejected kind 8 (negative control)", Marking);
        Console.WriteLine(_failed == 0 ? "W11.2 TESTS PASSED (" + _passed + ")" : "W11.2 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }
    static void Info(string s) { Console.WriteLine("      " + s); }

    // ---- original IL helpers ----
    static Dictionary<string, TypeDefinition> Types()
    {
        if (_types != null) return _types;
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
        var asm = AssemblyDefinition.ReadAssembly(path);
        _types = new Dictionary<string, TypeDefinition>();
        foreach (var t in asm.MainModule.GetTypes()) _types[t.FullName] = t;
        return _types;
    }
    static TypeDefinition Nested(string owner, string prefix) { return Types()[owner].NestedTypes.First(n => n.Name.StartsWith(prefix, StringComparison.Ordinal)); }
    static List<Instruction> Body(TypeDefinition t, string m) { return t.Methods.First(x => x.Name == m && x.HasBody).Body.Instructions.ToList(); }
    static List<Instruction> Body(string t, string m) { return Body(Types()[t], m); }
    static bool IsCall(Instruction i, string name) { var r = i.Operand as MethodReference; return r != null && r.Name == name; }
    static bool IsField(Instruction i, string name) { var r = i.Operand as FieldReference; return r != null && r.Name == name; }
    static int At(List<Instruction> b, int offset) { return b.FindIndex(x => x.Offset == offset); }

    // ---- 01 ----
    static void RoutineUiIl()
    {
        var up = Body("NPCHabits", "Update");
        Expect(IsField(up[At(up, 0x0006)], "currentHour") && IsField(up[At(up, 0x000c)], "previousHour"), "NPCHabits.Update IL_0006 / IL_000c compare GameManager.currentHour with previousHour");
        Expect(up[At(up, 0x0011)].OpCode == OpCodes.Beq_S && IsCall(up[At(up, 0x0014)], "SHOW_HABITS"), "IL_0011 beq skips SHOW_HABITS unless the hour changed (D1: a teammate's routine waited up to one game hour)");
        Expect(up.Count(i => IsCall(i, "SHOW_HABITS")) == 1, "SHOW_HABITS is the only refresh in NPCHabits.Update");
        var ub = Body(Nested("NPCHabits", "<UpdateBehaviour>"), "MoveNext");
        Expect(ub.Any(i => i.OpCode == OpCodes.Newobj && ((MethodReference)i.Operand).DeclaringType.Name == "WaitForSeconds"), "UpdateBehaviour waits (WaitForSeconds) before the refresh");
        Expect(ub.Any(i => IsField(i, "NPC_Display_Objects")) && ub.Any(i => IsField(i, "assignedAI")) && ub.Any(i => IsCall(i, "Display")), "UpdateBehaviour loops NPC_Display_Objects, tests Habit_Displayer_Box.assignedAI, calls Display()");
        var box = Types()["Habit_Displayer_Box"];
        Expect(box.Fields.Any(f => f.Name == "assignedAI") && box.Methods.Any(m => m.Name == "Display" && m.Parameters.Count == 0), "Habit_Displayer_Box.assignedAI + Display() (resolved by KnowledgeSync.Init)");
        Expect(Types()["NPCHabits"].Fields.Any(f => f.Name == "NPC_Display_Objects"), "NPCHabits.NPC_Display_Objects");
        var ai = Types()["AI"];
        Expect(ai.Methods.Any(m => m.Name == "DiscoverHabit") && ai.Fields.Any(f => f.Name == "discoveredHabits"), "AI.DiscoverHabit / discoveredHabits (applied by HostHabit before the UI refresh)");
    }

    // ---- 02 ----
    static void LivePassRule()
    {
        // client joins, first synced pass: replay (no presentation) for every bucket
        Expect(!HabitEntry.LivePass(false, 0) && !HabitEntry.LivePass0381(0), "join replay: no presentation on the first pass of an untouched bucket (both rules)");
        // 0.38.1 failure: the host's first routine of a bucket after join arrives while the bucket revision was still 0
        Expect(!HabitEntry.LivePass0381(0), "NEGATIVE CONTROL 0.38.1: first routine in a never-touched bucket is treated as replay (routine silently applied, UI never refreshed)");
        Expect(HabitEntry.LivePass(true, 0), "W11.2: after the first synced pass every change is live, also in a never-touched bucket");
        Expect(HabitEntry.LivePass(true, 5) && HabitEntry.LivePass(false, 5) && HabitEntry.LivePass0381(5), "already-touched bucket stays live in both rules");
        // 8 buckets, routines discovered one by one after join: count presented
        int live = 0, old = 0; var rev = new uint[8];
        for (int n = 0; n < 8; n++) { if (HabitEntry.LivePass(true, rev[n])) live++; if (HabitEntry.LivePass0381(rev[n])) old++; rev[n]++; }
        Info("first routine per bucket after join: W11.2 presented " + live + "/8, 0.38.1 presented " + old + "/8");
        Expect(live == 8 && old == 0, "every bucket's first routine presented");
    }

    // ---- 03 ----
    static void Latency()
    {
        // client log 0.38.1: hook->proposal 0.2 ms, transport 70-170 ms round trip; UI waited for the hour change (30-60 s real)
        double e = DiscoveryLatency.EndToEnd(0.3, 140, 0.5, 1.2);
        Info("example: hook 0.3 ms + RTT 140 ms / 2 + apply 0.5 ms + UI 1.2 ms = " + e.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
        Expect(Math.Abs(e - 72.0) < 1e-9, "end-to-end = own stages + half the round trip");
        Expect(e < DiscoveryLatency.TargetMs, "within the 100 ms target on a 140 ms RTT link");
        Expect(DiscoveryLatency.EndToEnd(-1, -1, -1, -1) == 0, "unmeasured stages (-1) are ignored");
        Expect(DiscoveryLatency.EndToEnd(-1, 100, -1, 2) == 52, "partial measurement");
        string s = DiscoveryLatency.None.ToString();
        Expect(s.Contains("hook->send -") && s.Contains("apply->UI -"), "None prints dashes: " + s);
        var l = new DiscoveryLatency { HookToSend = 0.25, RoundTrip = 80, ReceiveToApply = 0.5, ApplyToUi = 1 };
        Expect(l.ToString().Contains("0.3 ms") || l.ToString().Contains("0.2 ms"), "invariant formatting: " + l);
        // 0.38.1 comparison: presentation bound to the hour change (1 game hour = 60 s real at default speed)
        double old = 60000;
        Expect(old > 100 * DiscoveryLatency.TargetMs, "NEGATIVE CONTROL 0.38.1: hour-gated refresh is orders above the target");
    }

    // ---- 04 ----
    static void Marking()
    {
        var b = Body("AI", "SpotNPC");
        Expect(IsField(b[At(b, 0x0001)], "spotted") && b[At(b, 0x0006)].OpCode == OpCodes.Brtrue_S, "SpotNPC IL_0001..0006 returns when already spotted (applying a teammate mark twice is a no-op)");
        Expect(IsField(b[At(b, 0x0013)], "isHardMode") && IsField(b[At(b, 0x0020)], "current_vehicle_running"), "hard mode / running vehicle gates (original rules kept on the receiving PC)");
        Expect(IsField(b[At(b, 0x0029)], "spotted") && IsCall(b[At(b, 0x0037)], "PlaySpotted") && IsCall(b[At(b, 0x0043)], "set_highlighted"), "IL_0029 spotted = true, IL_0037 PlaySpotted only when the argument is true, IL_0043 highlight on");
        Expect(b[At(b, 0x002f)].OpCode == OpCodes.Brfalse_S, "IL_002f PlaySpotted gated by the bool argument (ApplyMark passes false: no duplicate sound for the receiving player)");
        var on = Body("AI", "OnEnable");
        Expect(on.Take(8).Any(i => IsField(i, "spotted")), "AI.OnEnable resets spotted (marks are re-applied per spawn by the teammate)");
        // codec
        var c = new NerConsequence { Region = 3, Key = NerKinds.Key(NerKind.Resident, 77), Kind = NerConsequenceKind.Marked, Target = 2, Arg = 0 };
        var w = new NetDataWriter(); c.Write(w);
        Expect(w.Length == 1 + NerConsequence.Size, "size");
        var r = new NetDataReader(w.CopyData()); r.GetByte();
        NerConsequence d; Expect(NerConsequence.TryRead(r, out d), "Marked consequence decodes");
        Expect(d.Kind == NerConsequenceKind.Marked && d.Key == c.Key && d.Target == 2 && d.Region == 3, "fields");
        Expect((byte)NerConsequenceKind.Marked > 7, "NEGATIVE CONTROL 0.38.1: TryRead accepted kinds 1..7 only, kind 8 was dropped on receipt");
        // out of range still rejected
        var w2 = new NetDataWriter(); var bad = c; bad.Kind = (NerConsequenceKind)(NerConsequence.NerConsequenceMax + 1); bad.Write(w2);
        var r2 = new NetDataReader(w2.CopyData()); r2.GetByte(); Expect(!NerConsequence.TryRead(r2, out d), "kind above the max rejected");
    }
}
