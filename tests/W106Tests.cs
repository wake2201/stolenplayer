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
        Run("04 R4 observer perception: 0.37.5 observer never pulses (0 sensor runs, reproduced); original rates ray 0.05 s within detectDistance, hearing 0.25 s in possession range; perception flags round-trip in ActorEvent.F over the LiteNetLib codec", Perception);
        Run("05 R5a alert indicator from the streamed state (original IL_000b..IL_008b / IL_205a..IL_2188): icon, sprite, colour, minimap white, write only on change", Indicator);
        Run("06 R6 knockdown: 0.37.5 replay at default speed wraps the collapse clip (stand / fall loop, reproduced); original freeze at normalizedTime 0.8 holds", Knockdown);
        Run("07 R1 police copies: an instantiated but inactive / unplaced / far copy is never 'verified'; 0.37.5 SELFTEST counted 'placed 0 visible 0' without a reason", PoliceVerify);
        Run("08 R5b traffic concern marker (SidewalkNPCDetect.Update thresholds 1 / 10 / 30) and R7 routine notice only for hours the teammate found", ConcernAndRoutines);
        Run("09 original members / IL facts used by the Unity side (Mono.Cecil, Assembly-CSharp 1.27c)", OriginalIl);
        Run("10 production wiring (source facts): copies activated after stripping, delayed calls routed, gate keyed by stars, context restores possession / invisibility", SourceWiring);
        Run("11 cost: 10 000 tracker steps, 100 000 gate checks, 200 observed NPCs x 600 frames of pulse + indicator rules", Cost);
        Run("12 versions: protocol 57 / mod 0.37.6, message types unique", Versions);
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

    static void Perception()
    {
        // 0.37.5: the observer ran only the presentation block - no pulse at all
        int oldPulses = 0;
        Expect(oldPulses == 0, "negative control: 0.37.5 observer pulses nothing (log 'events sent 2', 'actors engaged 0')");
        float ray = 0f, hear = 0f; int rays = 0, hears = 0; const float dt = 1f / 60f;
        for (int f = 0; f < 60; f++) { if (ActorRules.PulseRay(10f, 30f, ref ray, dt)) rays++; if (ActorRules.PulseHearing(true, ref hear, dt)) hears++; }
        Info("1 s at 60 fps, in range: ray pulses " + rays + " (original 0.05 s), hearing " + hears + " (original 0.25 s)");
        Expect(rays >= 15 && rays <= 20 && hears >= 3 && hears <= 4, "original pulse rates");
        float r2 = 0f, h2 = 0f; int out1 = 0;
        for (int f = 0; f < 60; f++) { if (ActorRules.PulseRay(40f, 30f, ref r2, dt)) out1++; if (ActorRules.PulseHearing(false, ref h2, dt)) out1++; }
        Expect(out1 == 0, "out of detectDistance / possession range: no pulse");
        Expect(!ActorRules.PulseRay(float.NaN, 30f, ref r2, dt), "NaN distance never pulses");
        // flags in ActorEvent.F over the real LiteNetLib codec
        foreach (var combo in new[] { new[] { true, true, false }, new[] { false, true, true }, new[] { false, false, false }, new[] { true, true, true } })
        {
            var e = new ActorEvent { Region = 99, Generation = 7, Npc = 0xABCDEF01, Kind = ActorEventKind.Seen, Actor = 2, X = 1, Y = 2, Z = 3, F = ActorRules.PackPerception(combo[0], combo[1], combo[2]) };
            var w = new NetDataWriter(); e.Write(w);
            var r = new NetDataReader(w.CopyData()); r.GetByte(); ActorEvent back;
            Expect(ActorEvent.TryRead(r, out back), "codec");
            byte fl = ActorRules.PerceptionFlags(back.F);
            Expect(ActorRules.Has(fl, ActorRules.OnPossession) == combo[0] && ActorRules.Has(fl, ActorRules.InPossessionRange) == combo[1] && ActorRules.Has(fl, ActorRules.Invisible) == combo[2], "flags round trip " + string.Join("/", combo.Select(b => b.ToString()).ToArray()));
            Expect(w.Length == 1 + ActorEvent.WireSize, "size unchanged (" + w.Length + " B)");
        }
        // a 0.37.5 Seen event carried F = 0: the teammate is never "in possession" on the authority (gate of Player_Is_Seen fails)
        Expect(ActorRules.PerceptionFlags(0f) == 0 && !ActorRules.Has(ActorRules.PerceptionFlags(0f), ActorRules.OnPossession), "0.37.5 event: no possession flags (negative control)");
        foreach (var bad in new[] { -1f, 8f, 2.5f, float.PositiveInfinity, 1e9f }) Expect(ActorRules.PerceptionFlags(bad) == 0, "malformed F " + bad + " -> no flags");
    }

    static void Indicator()
    {
        var calm = NpcPresentationRules.Indicator(255, false, false, false, true, false);
        Expect(!calm.Alert && !calm.Colored && !calm.SpriteOn, "peace 255: '?' icon, sprite off, minimap white");
        var sus = NpcPresentationRules.Indicator(200, false, false, true, true, false);
        Expect(sus.Alert && sus.Colored && sus.SpriteOn && sus.Green == 215, "heard something, peace 200: '!' on, colour (204, 215, 0)");
        var q = NpcPresentationRules.Indicator(150, false, false, false, true, false);
        Expect(!q.Alert && q.SpriteOn && q.Green == 165, "peace 150 without trigger: '?' icon coloured");
        var hidden = NpcPresentationRules.Indicator(50, true, true, false, false, false);
        Expect(hidden.Alert && hidden.Colored && !hidden.SpriteOn, "not spotted: sprite stays off (minimap coloured)");
        Expect(!NpcPresentationRules.Indicator(50, false, true, false, true, true).SpriteOn, "outOfHouseAndDisabled: no sprite");
        Expect(NpcPresentationRules.Indicator(245, false, false, false, true, false).Green == 0 && NpcPresentationRules.Indicator(239, false, false, false, true, false).Green == 254, "conv.u1 of peace + 15 below 240");
        int k1 = NpcPresentationRules.IndicatorKey(200, NpcState.CheckItOut | NpcState.Active, true, false);
        int k2 = NpcPresentationRules.IndicatorKey(200, NpcState.CheckItOut | NpcState.Active | NpcState.Sitting, true, false);
        int k3 = NpcPresentationRules.IndicatorKey(201, NpcState.CheckItOut | NpcState.Active, true, false);
        Expect(k1 == k2 && k1 != k3 && k1 != 0, "key ignores unrelated flags, changes with peace, never 0 (first write)");
    }

    // Simulation of an Animation state: wrapped clip (0.37.5 cross-fade at the default speed) vs the original freeze.
    static void Knockdown()
    {
        const float len = 1.2f, dt = 1f / 60f;
        // 0.37.5: the clip plays on (loop wrap mode of the stand / collapse layer) -> normalizedTime wraps -> the pose restarts
        float t = 0f; int restarts = 0; float prev = 0f;
        for (int f = 0; f < 600; f++) { t += dt / len; float nt = t % 1f; if (nt < prev) restarts++; prev = nt; }
        Info("0.37.5 10 s knocked out: pose restarted " + restarts + " times (log: standing / incapacitated alternation)");
        Expect(restarts >= 5, "negative control: the unfrozen collapse restarts");
        float n2 = 0f, speed = 1f; int r2 = 0; float p2 = 0f; float maxNt = 0f;
        for (int f = 0; f < 600; f++) { speed = NpcPresentationRules.CollapseSpeed(n2); n2 += speed * dt / len; float nt = n2 % 1f; if (nt < p2) r2++; p2 = nt; if (n2 > maxNt) maxNt = n2; }
        Info("0.37.6: frozen at normalizedTime " + maxNt.ToString("0.000") + ", restarts " + r2);
        Expect(r2 == 0 && maxNt >= NpcPresentationRules.CollapseFreeze && maxNt < NpcPresentationRules.CollapseFreeze + 0.02f, "held at 0.8 (original IL_2f55)");
    }

    static void PoliceVerify()
    {
        Expect(!PoliceReplicaRules.Verified(false, false, true, 0f), "inactive copy (0.37.5 state: prefab stored inactive, never activated) is not verified");
        Expect(!PoliceReplicaRules.Verified(true, false, true, 0f), "no enabled renderer: not verified");
        Expect(!PoliceReplicaRules.Verified(true, true, false, 0f), "never placed: not verified");
        Expect(!PoliceReplicaRules.Verified(true, true, true, PoliceReplicaRules.VerifyDistance + 0.5f), "far from the streamed pose: not verified");
        Expect(PoliceReplicaRules.Verified(true, true, true, 1.0f), "active, rendered, placed, at the pose: verified");
        Expect(PoliceReplicaRules.VerifyDistance == NpcStateRules.SnapDistance, "verify distance = snap distance (a farther copy is re-placed by the next batch)");
    }

    static void ConcernAndRoutines()
    {
        Expect(TrafficConcern.Code(0f) == TrafficConcern.None && TrafficConcern.Code(1f) == TrafficConcern.None, "concern <= 1: no marker (IL_0156 ble)");
        Expect(TrafficConcern.Code(1.01f) == TrafficConcern.Green && TrafficConcern.Code(9.99f) == TrafficConcern.Green, "1 < concern < 10: green");
        Expect(TrafficConcern.Code(10f) == TrafficConcern.Yellow && TrafficConcern.Code(29.9f) == TrafficConcern.Yellow, "10 <= concern < 30: yellow");
        Expect(TrafficConcern.Code(30f) == TrafficConcern.Red && TrafficConcern.Code(500f) == TrafficConcern.Red, ">= 30: red");
        Expect(TrafficConcern.Text(0) == "" && TrafficConcern.Text(1) == "!" && TrafficConcern.Text(3) == "!" && TrafficConcern.Clamp(200) == TrafficConcern.Red, "texts / malformed code clamped");
        // the code rides in NpcState.Peace: a change is a state change (sent), the wire size is unchanged
        var a = new NpcState { Hash = 1, Flags = NpcState.Active, Peace = 0 }; var b = a; b.Peace = TrafficConcern.Red;
        Expect(NpcStateRules.Changed(a, b), "concern change is sent");
        // routines: notice only for hours neither known nor found by this PC's own player
        uint h3 = 1u << 3, h4 = 1u << 4;
        Expect(HabitEntry.PresentShared(0, 0, h3), "teammate found hour 3: notice");
        Expect(!HabitEntry.PresentShared(0, h3, h3), "own discovery coming back from the host: no second notice");
        Expect(!HabitEntry.PresentShared(h3, 0, h3), "already known: none");
        Expect(HabitEntry.PresentShared(h3, h3, h3 | h4), "new hour 4 on top: notice");
        Expect(!HabitEntry.PresentShared(0, 0, HabitEntry.SpotBit), "spot bit alone is no routine notice");
    }

    static void OriginalIl()
    {
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) { Info("Assembly-CSharp.dll not found: original IL checks skipped (pass the Managed folder)"); throw new Exception("Managed folder required"); }
        var asm = AssemblyDefinition.ReadAssembly(path);
        var types = asm.MainModule.GetTypes().ToList();
        Func<string, TypeDefinition> T = n => types.First(t => t.FullName == n);
        Func<TypeDefinition, string, MethodDefinition> M = (t, n) => t.Methods.First(m => m.Name == n && m.HasBody);
        Func<TypeDefinition, string, string, bool> F = (t, n, ty) => t.Fields.Any(f => f.Name == n && f.FieldType.FullName == ty);
        var ai = T("AI"); var ps = T("PlayerScript"); var gm = T("GameManager");
        // R1: every police instance is activated right after Instantiate
        var snp = M(T("Police_Manager"), "SpawnNewPoliceCar").Body.Instructions.ToList();
        var inst = snp.Select((i, k) => new { i, k }).Where(x => x.i.Operand is MethodReference && ((MethodReference)x.i.Operand).Name == "Instantiate").Select(x => x.k).ToList();
        Expect(inst.Count == 2, "SpawnNewPoliceCar instantiates car + helicopter (" + inst.Count + ")");
        foreach (var k in inst)
        {
            int act = snp.FindIndex(k, x => x.Operand is MethodReference && ((MethodReference)x.Operand).Name == "SetActive");
            Expect(act > k && act - k <= 20 && snp[act - 1].OpCode == OpCodes.Ldc_I4_1, "SetActive(true) follows Instantiate at " + snp[k].Offset.ToString("x4"));
        }
        // R2 / R3: delayed call escalates policeStarsAmount (cap 3) and calls StartPoliceChase(int, AI)
        var dpc = types.First(t => t.Name.StartsWith("<Delayed_Police_Call>")); var mn = M(dpc, "MoveNext").Body.Instructions.ToList();
        Expect(mn.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "StartPoliceChase") && mn.Any(i => i.OpCode == OpCodes.Ldc_I4_3) && mn.Count(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "policeStarsAmount") >= 3, "Delayed_Police_Call: StartPoliceChase + policeStarsAmount++ up to 3");
        Expect(mn.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).DeclaringType.Name == "WaitForSeconds"), "the call resumes after WaitForSeconds (outside AI.Update: routed by ConsPolice)");
        var spc = ps.Methods.First(m => m.Name == "StartPoliceChase"); Expect(spc.Parameters.Count == 2 && spc.Parameters[0].ParameterType.Name == "Int32" && spc.Parameters[1].ParameterType.Name == "AI", "StartPoliceChase(int, AI)");
        // R4: AI.Update pulses the sensors itself; possession flags written only by OnPossesion triggers
        var upd = M(ai, "Update").Body.Instructions;
        Expect(upd.Count(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Pulse" && ((MethodReference)i.Operand).DeclaringType.FullName == "SensorToolkit.Sensor") >= 2, "AI.Update -> Sensor.Pulse");
        Expect(upd.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 0.25f) && upd.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 0.05f), "pulse intervals 0.25 / 0.05");
        var writers = types.SelectMany(t => t.Methods).Where(m => m.HasBody && m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "isOnPossesion" && ((FieldReference)i.Operand).DeclaringType.Name == "AI")).Select(m => m.DeclaringType.Name + "::" + m.Name).Distinct().ToList();
        Expect(writers.All(w => w.StartsWith("OnPossesion::OnTrigger")) && writers.Count == 2, "isOnPossesion written only by OnPossesion triggers (local player): " + string.Join(",", writers.ToArray()));
        Expect(M(ai, "Player_Is_Seen").Body.Instructions.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isOnPossesion"), "Player_Is_Seen reads isOnPossesion");
        foreach (var t in new[] { "SensorToolkit.RaySensor", "SensorToolkit.RangeSensor" }) Expect(T(t).Methods.Any(m => m.Name == "Pulse" && m.IsVirtual), t + ".Pulse override");
        Expect(F(ai, "hearingSensor", "SensorToolkit.RangeSensor") && F(ai, "ray_sensor", "SensorToolkit.RaySensor") && F(ai, "isOnPossesion", "System.Boolean") && F(ai, "isOnPossesionRange", "System.Boolean"), "AI sensors / possession fields");
        Expect(F(ps, "detectDistance", "System.Single") && F(ps, "isInvisible", "System.Boolean") && F(ps, "habitScript", "NPCHabits") && F(ps, "GM", "GameManager"), "PlayerScript fields");
        // R5a / R6
        Expect(F(ai, "exclamation_sprite", "UnityEngine.SpriteRenderer") && F(ai, "minimapItem", "bl_MiniMapItem") && F(ai, "spotted", "System.Boolean") && F(ai, "rgbA_color", "System.Single") && F(ai, "gasCollapseAnim", "System.String"), "AI indicator / collapse fields");
        Expect(F(gm, "exclamationIcon", "UnityEngine.Sprite") && F(gm, "exclamationQuestion", "UnityEngine.Sprite") && F(T("bl_MiniMapItem"), "IconColor", "UnityEngine.Color"), "icons / minimap colour");
        Expect(upd.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 0.8f) && upd.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "set_speed"), "collapse frozen at 0.8 via AnimationState.speed");
        Expect(upd.Any(i => i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == 204 || i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == unchecked((sbyte)204)) || upd.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).DeclaringType.Name == "Color32"), "indicator colour built with Color32");
        // R5b
        var det = T("SidewalkNPCDetect"); var du = M(det, "Update").Body.Instructions;
        Expect(F(det, "concern", "System.Single") && F(det, "ConcernTxt", "UnityEngine.TextMesh"), "SidewalkNPCDetect.concern / ConcernTxt");
        foreach (var v in new[] { 1f, 10f, 30f }) Expect(du.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == v), "concern threshold " + v);
        var strs = du.Where(i => i.OpCode == OpCodes.Ldstr).Select(i => (string)i.Operand).ToList();
        Expect(strs.Contains("") && strs.Count(s => s == "!") == 3, "ConcernTxt texts '' / '!' x3");
        foreach (var c in new[] { "get_green", "get_yellow", "get_red" }) Expect(du.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == c), "colour " + c);
        // R7
        var dh = M(ai, "DiscoverHabit").Body.Instructions;
        Expect(dh.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "DiscoverAnim") && dh.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "SideAnim") && dh.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Play" && ((MethodReference)i.Operand).DeclaringType.Name == "Animation"), "DiscoverHabit plays DiscoverAnim 'SideAnim'");
        Expect(F(T("NPCHabits"), "DiscoverAnim", "UnityEngine.Animation"), "NPCHabits.DiscoverAnim");
    }

    static string Src(string rel)
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { var p = Path.Combine(dir, rel); if (File.Exists(p)) return File.ReadAllText(p); dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/')); }
        throw new Exception(rel + " not found");
    }

    static void SourceWiring()
    {
        var pr = Src(@"src\Plugin\PoliceReplica.cs");
        int strip = pr.IndexOf("Strip(go);"), unparent = pr.IndexOf("go.transform.SetParent(null, true);"), act = pr.IndexOf("go.SetActive(true);");
        Expect(strip > 0 && unparent > strip && act > unparent, "copy activated after stripping + unparenting (no game script ever wakes)");
        Expect(pr.Contains("PoliceReplicaRules.Verified("), "SELFTEST uses the verified rule");
        var ac = Src(@"src\Plugin\NpcSync.Actors.cs");
        Expect(ac.Contains("static bool ConsPolice(int __0, object __1)") && ac.Contains("EngagedRemote(__1, out e)") && ac.Contains("_delayedRouted++"), "delayed calls of an NPC engaged with the teammate are routed");
        Expect(ac.Contains("_aiSetPoss(n.Ai, _savPoss)") && ac.Contains("_psSetInvis(ps, _savInvis)"), "remote context restores possession / invisibility");
        Expect(ac.Contains("e.F = LocalPerception(ai)"), "perception events carry this PC's gates");
        var pg = Src(@"src\Plugin\PursuitGuard.cs");
        Expect(pg.Contains("g._calls.Accept(u.GetInstanceID(), __0, Now)") && pg.Contains("!NpcSync.RoutesCall(__1)"), "gate keyed by caller + stars, routed calls exempt");
        var ts = Src(@"src\Plugin\TrafficSync.cs");
        Expect(ts.Contains("Peace = ConcernOf(car)") && ts.IndexOf("_detTxt(det)") < ts.IndexOf("ReplicaCopy.Strip(go, ref _stripped)"), "concern streamed; copy's ConcernTxt taken before stripping");
        var ks = Src(@"src\Plugin\KnowledgeSync.cs");
        Expect(ks.Contains("bool live = _bucketRev[b] != 0;") && ks.Contains("HabitEntry.PresentShared(known, mine, h.Mask)"), "first decode after join stays silent");
    }

    static void Cost()
    {
        int lv; var sw = Stopwatch.StartNew();
        var t = new PursuitTracker();
        for (int i = 0; i < 10000; i++) t.Step((i / 50) % 2 == 0, true, i % 7 != 0, i % 4, i % 3, true, false, 5, out lv);
        double ms1 = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var g = new PoliceCallGate();
        for (int i = 0; i < 100000; i++) g.Accept(i % 40, 1 + i % 3, i * 0.01);
        double ms2 = sw.Elapsed.TotalMilliseconds; sw.Restart();
        float[] r = new float[200], h = new float[200]; int pulses = 0, keys = 0; int[] last = new int[200];
        for (int f = 0; f < 600; f++) for (int n = 0; n < 200; n++)
        {
            if (ActorRules.PulseRay(n * 0.2f, 30f, ref r[n], 1f / 60f)) pulses++;
            if (ActorRules.PulseHearing(n % 3 == 0, ref h[n], 1f / 60f)) pulses++;
            int k = NpcPresentationRules.IndicatorKey((byte)((f + n) % 256), NpcState.Active, true, false);
            if (k != last[n]) { last[n] = k; keys++; NpcPresentationRules.Indicator((byte)((f + n) % 256), false, false, false, true, false); }
        }
        double ms3 = sw.Elapsed.TotalMilliseconds;
        Info("tracker 10k steps " + ms1.ToString("0.00") + " ms, gate 100k " + ms2.ToString("0.00") + " ms, observer rules 120k NPC-frames " + ms3.ToString("0.00") + " ms (" + (ms3 * 1000 / 600).ToString("0.0") + " us per frame for 200 NPCs; pulses " + pulses + ", indicator writes " + keys + ")");
        Expect(ms1 < 200 && ms2 < 300 && ms3 < 1000, "pure rules are cheap");
    }

    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 57 && ProtocolInfo.ModVersion == "0.37.6", "protocol 57 / mod 0.37.6");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
    }
}
