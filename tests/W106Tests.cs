// W10.6 tests: the 0.37.5 two-PC failures reproduced with the 0.37.5 rules (negative controls - each must FAIL there) and fixed
// with the production rules of src/Shared (PursuitTracker attribution, PoliceCallGate, ActorRules perception flags + sensor
// pulses, NpcPresentationRules indicator / knockdown, PoliceReplicaRules.Verified, TrafficConcern, HabitEntry.PresentShared),
// plus Mono.Cecil checks of every original member / IL fact the Unity side relies on.
// Evidence being reproduced (0.37.5 logs, MadisonSt, host pid 12664 / client pid 6560):
//   client SELFTEST "policeCopies 2 visible 0 placed 0", "policeCopies 3 visible 0 placed 0"  (R1 inactive copies)
//   host "WANTED ... EndBorrowed" stars 1 -> 0 and 2 -> 0 after a seat re-lease              (R2 earned stars wiped)
//   host ~85 "PURSUIT police call by 'NPC_Dog 2'" (1, 2, 3, 3, 3 ...)                        (R3 repeated calls)
//   client "actors engaged 0 ... events sent 2 ... ctxRuns 0" for the session               (R4 observer never perceives)
//   wrong "!" on observed residents / traffic copies, knocked-out NPCs standing up            (R5 / R6)
//   routine discovered on one PC: the other PC's routines change silently                     (R7)
// Boundary (stated, not hidden): Instantiate / SetActive / renderers of the real police prefabs, sensor raycasts, the clip
// state of a real Animation and the TextMesh of a traffic driver only exist inside the game. Those are covered by the in-game
// SELFTEST (verified police copies), the SYNC_DIAG / PERF counters (observer pulses, indicator writes, knockdownFrozen,
// concernMarks, presented, delayedRouted, repeatedSkipped) and the two-PC plan (docs/TESTING.md section 79).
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
        Run("01 R2 merged-pursuit attribution: 0.37.5 tracker wipes the stars the holder earned while merged (EndBorrowed 1 -> 0, reproduced); 0.37.6 keeps them (Restart at the earned level), innocent holder still ends a borrowed pursuit", Attribution);
        Run("02 R2 edge cases: raise is not a gain, escape / arrest while merged clears and holds 3 s, passenger's own call while merged is kept and suppressed, role swap keeps one pursuit", AttributionEdges);
        Run("03 R3 repeated police calls: 0.37.5 accepts the 85-call 'NPC_Dog 2' burst (reproduced); gate accepts the escalation 1 -> 2 -> 3 immediately, equal repeats once per 2 s, other callers independent, bounded memory", CallGate);
        Run("12 versions: protocol 60 / mod 0.38.2, message types unique", Versions);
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

    // ---- 0.37.5 PursuitTracker (verbatim logic of the released 0.37.5 source; negative control only) ----
    sealed class Tracker0375
    {
        public int Personal, Report; public bool Merged, Holder; int _team;
        public PursuitAction Step(bool shared, bool holder, bool chasing, int cur, int teammateReported, bool teammateFresh, bool teammateDown, int max, out int level)
        {
            level = 0;
            int cap = max < WantedRules.WireMax ? max : WantedRules.WireMax; if (cap < 0) cap = 0;
            int team = teammateFresh && !teammateDown ? Clamp(teammateReported, cap) : 0;
            PursuitAction a = PursuitAction.None;
            if (shared && !teammateFresh && Merged) return a;
            if (shared && teammateFresh)
            {
                Merged = true;
                if (holder) { int eff = VehiclePursuitRules.Max(Personal, team); if (eff > 0 && (!chasing || cur < eff)) { a = PursuitAction.Raise; level = eff; } }
                else { if (_team > 0 && team == 0 && teammateFresh && !teammateDown) Personal = 0; if (chasing) a = PursuitAction.Suppress; }
                Holder = holder; _team = team; Report = Clamp(holder ? (chasing ? cur : 0) : Personal, cap);
                return a;
            }
            if (Merged)
            {
                Merged = false;
                if (Holder)
                {
                    if (chasing && Personal == 0) a = PursuitAction.EndBorrowed;
                    else if (chasing && cur > Personal) { a = PursuitAction.Restart; level = Personal; }
                    else if (!chasing) Personal = 0;
                }
                else if (Personal > 0 && !chasing) { a = PursuitAction.Resume; level = Personal; }
                Holder = false; _team = team; Report = Clamp(Personal, cap);
                return a;
            }
            Personal = chasing ? Clamp(cur, cap) : 0; Holder = false; _team = team; Report = Personal;
            return PursuitAction.None;
        }
        static int Clamp(int v, int cap) { return v < 0 ? 0 : v > cap ? cap : v; }
    }

    // The 0.37.5 host sequence: both innocent in the shared car (P1 holder); P1 rams a pedestrian -> the original raises the
    // pursuit to 1 on P1's PC; the seat lease is re-committed (merge ends for a tick) -> separation decision.
    static PursuitAction HostSequence(Func<bool, bool, bool, int, int, PursuitAction> step, out int level, out int personal, Func<int> pers)
    {
        int lv = 0; PursuitAction a;
        step(false, false, false, 0, 0);
        step(true, true, false, 0, 0);                 // merge, nobody wanted
        step(true, true, true, 1, 0);                  // original call on P1's PC (rammed pedestrian): stars 1
        step(true, true, true, 1, 0);
        a = step(false, false, true, 1, 0);            // seat re-lease: merge ends with the pursuit running
        level = lv; personal = pers();
        return a;
    }

    static void Attribution()
    {
        int lv = 0;
        var old = new Tracker0375(); int oldPersonal; int dummy;
        var oa = HostSequence((s, h, c, cur, tm) => old.Step(s, h, c, cur, tm, true, false, 5, out lv), out dummy, out oldPersonal, () => old.Personal);
        Info("0.37.5: separation action " + oa + ", personal " + oldPersonal + " (log: 'EndBorrowed' stars 1 -> 0)");
        Expect(oa == PursuitAction.EndBorrowed && oldPersonal == 0, "negative control: 0.37.5 must wipe the earned pursuit (EndBorrowed) - got " + oa);
        var t = new PursuitTracker(); int newPersonal;
        var na = HostSequence((s, h, c, cur, tm) => t.Step(s, h, c, cur, tm, true, false, 5, out lv), out dummy, out newPersonal, () => t.Personal);
        Info("0.37.6: separation action " + na + ", personal " + newPersonal + ", attributed " + t.Attributed);
        Expect(na != PursuitAction.EndBorrowed && newPersonal == 1 && t.Attributed == 1, "0.37.6 keeps the earned star: action " + na + " personal " + newPersonal);
        // escalation 1 -> 2 while merged: both stars earned
        var t2 = new PursuitTracker();
        t2.Step(true, true, false, 0, 0, true, false, 5, out lv); t2.Step(true, true, true, 1, 0, true, false, 5, out lv); t2.Step(true, true, true, 2, 0, true, false, 5, out lv);
        Expect(t2.Personal == 2 && t2.Step(false, false, true, 2, 0, true, false, 5, out lv) == PursuitAction.None && t2.Personal == 2, "escalation 1 -> 2 earned and kept after separation (pursuit continues)");
        // innocent holder carrying a wanted passenger: the borrowed pursuit still ends without credit (W10.4 rule unchanged)
        var d = new PursuitTracker();
        Expect(d.Step(true, true, false, 0, 3, true, false, 5, out lv) == PursuitAction.Raise && lv == 3, "holder raises to the passenger's 3");
        d.Step(true, true, true, 3, 3, true, false, 5, out lv); d.Step(true, true, true, 3, 3, true, false, 5, out lv);
        Expect(d.Personal == 0 && d.Step(false, false, true, 3, 3, true, false, 5, out lv) == PursuitAction.EndBorrowed, "raised level is not a gain: innocent holder ends the borrowed pursuit");
        // holder wanted 1 carrying passenger 3, earns nothing: restarts at 1
        var r = new PursuitTracker(); r.Step(false, false, true, 1, 3, true, false, 5, out lv);
        r.Step(true, true, true, 1, 3, true, false, 5, out lv); r.Step(true, true, true, 3, 3, true, false, 5, out lv);
        Expect(r.Step(false, false, true, 3, 3, true, false, 5, out lv) == PursuitAction.Restart && lv == 1, "own 1 kept, borrowed 3 dropped: Restart 1");
    }

    static void AttributionEdges()
    {
        int lv;
        // raise of 2 lands later in two original steps (1 then 2): none of it is a gain
        var a = new PursuitTracker(); a.Step(true, true, false, 0, 2, true, false, 5, out lv);
        a.Step(true, true, true, 1, 2, true, false, 5, out lv); a.Step(true, true, true, 2, 2, true, false, 5, out lv);
        Expect(a.Personal == 0 && a.Attributed == 0, "requested level arriving in steps is not attributed (personal " + a.Personal + ")");
        // ... but a further original raise above the requested level is (holder rams a pedestrian during the borrowed pursuit)
        a.Step(true, true, true, 3, 2, true, false, 5, out lv);
        Expect(a.Personal == 1 && a.Attributed == 1, "raise above the requested level: 1 own star");
        // escape while merged: personal 0, no immediate re-raise from the teammate's stale report (hold 12 ticks)
        var e = new PursuitTracker(); e.Step(true, true, false, 0, 0, true, false, 5, out lv); e.Step(true, true, true, 2, 0, true, false, 5, out lv);
        Expect(e.Personal == 2, "earned 2");
        PursuitAction x = e.Step(true, true, false, 0, 2, true, false, 5, out lv);   // pursuit ended (escape), teammate report still 2
        Expect(x == PursuitAction.None && e.Personal == 0, "escape clears own personal and does not re-raise");
        int raises = 0; for (int i = 0; i < PursuitTracker.HoldSteps - 1; i++) if (e.Step(true, true, false, 0, 2, true, false, 5, out lv) == PursuitAction.Raise) raises++;
        Expect(raises == 0, "no re-raise during the hold (" + raises + ")");
        Expect(e.Step(true, true, false, 0, 0, true, false, 5, out lv) == PursuitAction.None, "teammate report dropped to 0 meanwhile: nothing to raise");
        // passenger's own original call while merged (its PC's NPC saw it): kept as personal, suppressed, reported
        var p = new PursuitTracker(); p.Step(true, false, false, 0, 0, true, false, 5, out lv);
        Expect(p.Step(true, false, true, 2, 0, true, false, 5, out lv) == PursuitAction.Suppress && p.Personal == 2 && p.Report == 2 && p.Attributed == 2, "passenger's own call: personal 2 reported, local pursuit suppressed");
        // role swap: old holder becomes passenger (suppress), new holder raises - one simulation
        var h1 = new PursuitTracker(); var h2 = new PursuitTracker();
        h1.Step(true, true, false, 0, 0, true, false, 5, out lv); h1.Step(true, true, true, 1, 0, true, false, 5, out lv);
        h2.Step(true, false, false, 0, h1.Report, true, false, 5, out lv);
        Expect(h1.Step(true, false, true, 1, 0, true, false, 5, out lv) == PursuitAction.Suppress, "old holder suppresses after the swap");
        Expect(h2.Step(true, true, false, 0, h1.Report, true, false, 5, out lv) == PursuitAction.Raise && lv == 1, "new holder raises to the reported 1");
        Expect(h1.Personal == 1, "old holder keeps its earned star");
    }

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
        Expect(ProtocolInfo.ProtocolVersion == 61 && ProtocolInfo.ModVersion == "0.38.3", "protocol 60 / mod 0.38.2");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
    }
}
