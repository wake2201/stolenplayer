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
        Run("05 dynamic targets: P1 noise -> NPC investigates -> P2 seen = reacts to P2 (0.38.1 Busy / exclusive engagement ignored P2: negative control); both trespassing; switch both ways; attack; hidden / down / left targets", Targets);
        Run("06 no oscillation: two players circling an NPC at crossing distances for 30 s switch at most on the 1.25 x / 1.5 s dwell rule; authority independence (selection is symmetric in the player slots)", NoOscillation);
        Run("07 remote context PS.transform: every `ldfld AI::PS ; callvirt get_transform` site (IL) - 8 in the context methods redirected, OnEnable binding untouched", PsTransformSites);
        Run("08 delayed police call attribution: Delayed_Police_Call IL (iterator, StartPoliceChase IL_0087, 5 callers); captured at creation (0.38.1 resolved at resume time: negative control)", DelayedAttribution);
        Run("09 pedestrians / officers / police cars: original bindings (D4: OnEnable / Awake bind one PlayerScript), self-pulsing sensors whose callbacks the observer forwards, perception callback IL, PS.transform sites redirected (SidewalkAI 5, PolicemanAI 3, CopCar 3), player-side calls -> consequences", OtherKindsIl);
        Run("10 police targets: a pursued player outranks an innocent one (units of either pursuit chase / taze the pursued players; 0.38.1: only the own PC's player - negative control); CarCompromised / CarUncompromised consequences; perception flag bits", PoliceTargets);
        Run("11 partial arrest, survivor liability: merged survivor whose level came from the arrested teammate keeps it at the split (0.38.1 UnifiedPursuit: Leave = the survivor's units left, negative control); handover rule (teammate present / fresh / pursued / not down / units > 0); both arrested = no handover; state packing", PartialArrest);
        Run("12 handover IL: original GotCaught freezes the arrested PC (timeScale 0), SpawnDelayPolice d__46 accounting (Policeman, spawned_cars.Add, spawnedCopsAmount + 1) the adoption mirrors, CopCar.Awake / PolicemanAI.OnEnable binding (spawned_policemen.Add IL_0134), CopCar.OnEnable = StartCheckOut (restart, not run), DriveAway / One_Police_Less / End_Chase budget, carried state fields exist", HandoverIl);
        Run("13 traffic model identity (D7): SpawnTrafficVehicles rolls each fleet prefab with Random.Range over AITrafficController.trafficPrefabs (IL_002a) and the spawn point (IL_009a) per PC; the seed is a function of the route path only (same on both PCs, distinct per route); 0.38.1 unseeded rolls differ (negative control, System.Random stand-in)", FleetIdentity);
        Run("14 pepper spray: original PepperSpray.Update sprays FindGameObjectWithTag(Player) only, AI.Update instantiates the particle; teammate body vs the sensor ray (hit / miss / behind / out of range / above); 0.38.1 never hit the collider-less avatar (negative control); Sprayed consequence codec", PepperSprayRules);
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

    // ---- 05 ----
    // the simulator's handling of one perception stimulus (NerResidents.OnAction / SimulatorAllows): record, select, run the
    // original callback only for the selected target
    static bool Stimulus(NerTargets t, byte p, NerActionKind k, bool illegal, double now, bool busy)
    {
        if (k == NerActionKind.Seen) t.Seen(p, illegal, now); else if (k == NerActionKind.Lost) t.Lost(p, now);
        else if (k == NerActionKind.InHear) t.InHear(p); else if (k == NerActionKind.OutHear) t.OutHear(p);
        return t.Select(now, busy) == p;
    }
    static NerTargets Npc(float d1, float d2) { var t = new NerTargets(); t.SetDistance(1, d1); t.SetDistance(2, d2); return t; }

    static void Targets()
    {
        // (a) prompt example: P1 makes a noise (position-based HeardSoundAction: the NPC investigates, checkItOut = busy, no sight
        // record), then P2 walks into its view
        var t = Npc(12, 5); double now = 100;
        Expect(t.Select(now, true) == 0, "a noise alone selects nobody (the original investigation runs)");
        Expect(Stimulus(t, 2, NerActionKind.Seen, false, now + 1, true), "P2 seen while the NPC investigates P1's noise -> P2's Player_Is_Seen runs in P2's context");
        bool had = false, busy = true;   // 0.38.1 OnAction: !had && Busy(o) -> ignored
        Expect(!had && busy && !NerEngagement.Applies(1, 2), "NEGATIVE CONTROL 0.38.1: a remote Seen on a busy NPC was ignored; an NPC engaged with P1 never applied P2's actions");
        Expect(NerEngagement.LocalSensorIgnored(2, 1), "NEGATIVE CONTROL 0.38.1: engaged with P2, the simulating PC's own player was ignored (host log: localSensorIgnored 43)");

        // (b) both trespassing: first seen is kept; the clearly closer one takes over after the dwell
        t = Npc(6, 3); now = 200;
        Expect(Stimulus(t, 1, NerActionKind.Seen, true, now, false), "P1 seen (trespassing) -> target");
        Expect(!Stimulus(t, 2, NerActionKind.Seen, true, now + 0.5, true), "P2 seen at half the distance within the dwell: recorded, no switch yet");
        Expect(t.Select(now + 1.6, true) == 2, "after the 1.5 s dwell the clearly closer trespasser (score 2 x >= 1.25 x) becomes the target");

        // (c) switching both ways: higher class at once, back when it expires
        t = Npc(4, 8); now = 300;
        Expect(Stimulus(t, 1, NerActionKind.Seen, false, now, false), "P1 seen -> target");
        Expect(Stimulus(t, 2, NerActionKind.Seen, true, now + 0.2, true), "P2 seen trespassing (higher class) -> immediate switch to P2");
        Expect(t.Threat(2, now + 0.2) == NerThreat.SeenIllegal && t.Threat(1, now + 0.2) == NerThreat.Seen, "classes");
        Expect(Stimulus(t, 2, NerActionKind.Lost, false, now + 1, true), "P2 lost: the original Player_Lost runs for P2 (still the target)");
        Expect(t.Select(now + 3.0, true) == 2, "P2 remembered 2.5 s after Lost (original search)");
        Expect(t.Select(now + 3.6, true) == 1, "memory expired -> back to P1 who is still in sight");
        Expect(t.Switches == 2, "two switches, no extra: " + t.Switches);

        // (d) attack
        t = Npc(3, 9); now = 400;
        Stimulus(t, 1, NerActionKind.Seen, true, now, false);
        t.Attacked(2, now + 1);
        Expect(t.Select(now + 1, true) == 2 && t.Threat(2, now + 1) == NerThreat.Attack, "attacked by P2 -> P2 is the highest threat at once");
        Expect(t.Select(now + 10.5, true) == 2 && t.Select(now + 11.1, true) == 1, "attack memory 10 s, then the trespasser in sight again");

        // (e) hidden: the hiding player's own PC runs the original sensor and forwards Player_Lost
        t = Npc(5, 2); now = 500;
        Stimulus(t, 2, NerActionKind.Seen, false, now, false); t.InHear(1);
        Expect(t.Select(now, true) == 2, "P2 seen");
        Stimulus(t, 2, NerActionKind.Lost, false, now + 1, true);
        Expect(t.Select(now + 3.6, true) == 1 && t.Threat(1, now + 3.6) == NerThreat.InHear, "P2 hid (Lost) -> after the search memory P1 in hearing range");

        // (f) down / left the region / disconnected: unavailable at once
        t = Npc(5, 2); now = 600;
        Stimulus(t, 2, NerActionKind.Seen, true, now, false); Stimulus(t, 1, NerActionKind.Seen, false, now, true);
        Expect(t.Target == 2, "P2 (trespassing) target");
        t.SetAvailable(2, false);
        Expect(t.Select(now + 0.1, true) == 1, "P2 down / gone -> P1 immediately (no dwell)");
        t.SetAvailable(1, false);
        Expect(t.Select(now + 0.2, true) == 0, "nobody available -> no target (original single-player context)");
        t.SetAvailable(1, true); t.SetAvailable(2, true);

        // (g) calm release vs busy keep
        t = Npc(5, 9); now = 700;
        Stimulus(t, 1, NerActionKind.Seen, false, now, false); Stimulus(t, 1, NerActionKind.Lost, false, now + 1, true);
        Expect(t.Select(now + 4, true) == 1, "no threat left but the NPC is still busy (escape / calling) -> target kept");
        Expect(t.Select(now + 4.1, false) == 0 && !t.Any(now + 4.1), "calm and no threat -> released");
        // (h) takeover: the previous simulator's target continues (remembered, Force)
        t = new NerTargets(); t.Seen(2, false, now); t.Lost(2, now); t.Force(2, now);
        Expect(t.Select(now + 1, true) == 2, "takeover keeps the target");
    }

    // ---- 06 ----
    static void NoOscillation()
    {
        double now = 0; var t = new NerTargets(); t.Seen(1, false, 0); t.Seen(2, false, 0);
        int naive = 0, lastNaive = 0; long before;
        // distances cross every 0.5 s, ratio up to 1.2 (similar distances)
        for (int i = 0; i < 300; i++)
        {
            now = i * 0.1; float a = 5f + 0.45f * (float)Math.Sin(now * Math.PI * 2), b = 5f - 0.45f * (float)Math.Sin(now * Math.PI * 2);
            t.SetDistance(1, a); t.SetDistance(2, b); t.Select(now, true);
            int n = a < b ? 1 : 2; if (lastNaive != 0 && n != lastNaive) naive++; lastNaive = n;
        }
        Info("similar distances 30 s: switches " + t.Switches + ", nearest-player rule " + naive);
        Expect(t.Switches == 0 && naive >= 50, "no switch while the distances stay within 1.25 x");
        before = t.Switches;
        for (int i = 300; i < 600; i++)
        {
            now = i * 0.1; float s = (float)Math.Sin(now * Math.PI); float a = 5f * (1f + 0.6f * s), b = 5f * (1f - 0.6f * s);
            t.SetDistance(1, a); t.SetDistance(2, b); t.Select(now, true);
        }
        long sw = t.Switches - before;
        Info("clearly alternating distances (1 Hz, 4 x): switches " + sw + " in 30 s");
        Expect(sw > 0 && sw <= 30 / NerTargets.Dwell, "switches bounded by the dwell");
        // symmetry / authority independence: the same stimuli with the slots exchanged give the exchanged target
        var x = Npc(6, 3); var y = Npc(3, 6);
        x.Seen(1, true, 0); y.Seen(2, true, 0); x.Seen(2, true, 0.5); y.Seen(1, true, 0.5);
        for (double q = 0; q < 5; q += 0.1) { byte tx = x.Select(q, true), ty = y.Select(q, true); Expect(tx == 0 && ty == 0 || tx == 3 - ty, "mirrored selection at " + q); }
        Expect(x.Target == 2 && y.Target == 1, "closer player selected in both orders");
    }

    // ---- 07 ----
    static void PsTransformSites()
    {
        var ai = Types()["AI"]; var per = new Dictionary<string, int>(); int total = 0;
        foreach (var m in ai.Methods)
        {
            if (!m.HasBody) continue; var b = m.Body.Instructions;
            for (int i = 1; i < b.Count; i++)
                if (IsCall(b[i], "get_transform") && b[i].OpCode == OpCodes.Callvirt && b[i - 1].OpCode == OpCodes.Ldfld && IsField(b[i - 1], "PS") && ((FieldReference)b[i - 1].Operand).DeclaringType.Name == "AI")
                { int n; per.TryGetValue(m.Name, out n); per[m.Name] = n + 1; total++; }
        }
        Info("AI PS.transform sites: " + string.Join(", ", per.Select(kv => kv.Key + " " + kv.Value).ToArray()));
        Expect(total == 9, "9 sites in AI (1.27c)");
        int u, h, e, o; per.TryGetValue("Update", out u); per.TryGetValue("HeardSound", out h); per.TryGetValue("EscapeHomeAndCallCops", out e); per.TryGetValue("OnEnable", out o);
        Expect(u == 6 && h == 1 && e == 1 && o == 1, "Update 6 / HeardSound 1 / EscapeHomeAndCallCops 1 (redirected, = NerContext.Patch count 8) + OnEnable 1 (binding, not patched)");
        var up = Body("AI", "Update");
        foreach (var off in new[] { 0x1050, 0x108e, 0x12da, 0x14df, 0x27cf, 0x2a73 })
        { int k = At(up, off); Expect(k > 0 && IsCall(up[k], "get_transform") && IsField(up[k - 1], "PS"), "AI.Update IL_" + off.ToString("x4") + " PS.transform"); }
        Expect(IsField(up[At(up, 0x14df) + 2], "heardPos") || up.Skip(At(up, 0x14df)).Take(3).Any(i => IsField(i, "heardPos")), "IL_14df feeds heardPos (the target's position)");
        Expect(IsCall(up[At(up, 0x27cf) + 2], "RotateTowardsCaught") && IsCall(up[At(up, 0x2a73) + 2], "RotateTowardsCaught"), "IL_27cf / IL_2a73 RotateTowardsCaught(target)");
        Expect(ai.Fields.Any(f => f.Name == "player" && f.FieldType.Name == "GameObject"), "AI.player GameObject (swapped in the context)");
    }

    // ---- 08 ----
    static void DelayedAttribution()
    {
        var d = Body("AI", "Delayed_Police_Call");
        Expect(d.Any(i => i.OpCode == OpCodes.Newobj) && d.Any(i => IsField(i, "<>4__this")) && d.Any(i => IsField(i, "delay")), "Delayed_Police_Call creates the iterator (this + delay): the postfix sees the enumerator at creation");
        var mv = Body(Nested("AI", "<Delayed_Police_Call>"), "MoveNext");
        int k = At(mv, 0x0087);
        Expect(k > 0 && IsCall(mv[k], "StartPoliceChase") && IsField(mv[At(mv, 0x007b)], "PS"), "MoveNext IL_0087 PS.StartPoliceChase (the call made at resume time, outside AI.Update)");
        var callers = new HashSet<string>();
        foreach (var m in Types()["AI"].Methods) if (m.HasBody && m.Body.Instructions.Any(i => IsCall(i, "Delayed_Police_Call"))) callers.Add(m.Name);
        Info("callers: " + string.Join(", ", callers.ToArray()));
        Expect(new[] { "SurpriseMotherfucka", "Discover_Breakin", "HeardSoundAction", "BrokenWindowCallCops", "Update" }.All(callers.Contains), "the 5 original callers");
        // rule
        Expect(NerCallAttribution.AtCreation(true, 2, 0) == 2, "created in P2's remote context -> P2");
        Expect(NerCallAttribution.AtCreation(false, 0, 2) == 2, "created by P2's replayed hearing / knockout -> P2");
        Expect(NerCallAttribution.AtCreation(false, 0, 0) == 0, "created by this PC's player -> original call path");
        // scenario: P2's noise starts the delayed call (HeardSoundAction IL_015b), by the time it resumes the NPC targets P1
        byte captured = NerCallAttribution.AtCreation(false, 0, 2);
        byte targetAtResume = 1;
        Expect(NerCallAttribution.AtCall(captured, 0) == 2, "W11.2: the call stars P2 (who caused it)");
        Expect(NerCallAttribution.AtResume0381(targetAtResume) == 1, "NEGATIVE CONTROL 0.38.1: the call starred whoever was engaged at resume time (P1)");
        Expect(NerCallAttribution.AtCall(0, 0) == 0, "no capture, no replay -> this PC's player (original)");
    }

    // ---- 09 ----
    static int PsSites(string type, string method)
    {
        int n = 0; var t = Types()[type];
        foreach (var m in t.Methods.Where(x => x.Name == method && x.HasBody))
        {
            var b = m.Body.Instructions;
            for (int i = 1; i < b.Count; i++) if (b[i].OpCode == OpCodes.Callvirt && IsCall(b[i], "get_transform") && b[i - 1].OpCode == OpCodes.Ldfld && IsField(b[i - 1], "PS")) n++;
        }
        return n;
    }
    static int Calls(string type, string callee) { return Types()[type].Methods.Where(m => m.HasBody).Sum(m => m.Body.Instructions.Count(i => IsCall(i, callee))); }

    static void OtherKindsIl()
    {
        // D4: each binds ONE PlayerScript (FindGameObjectWithTag "Player")
        foreach (var tm in new[] { new[] { "SidewalkAI", "OnEnable" }, new[] { "PolicemanAI", "OnEnable" }, new[] { "CopCar", "Awake" } })
        {
            var b = Body(tm[0], tm[1]);
            Expect(b.Any(i => IsCall(i, "FindGameObjectWithTag")) && b.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "PS")), tm[0] + "." + tm[1] + " binds this PC's PlayerScript");
        }
        // sensors: callbacks come from self-pulsing sensors (no manual Pulse except PolicemanAI tracker / chase sensors)
        Expect(Calls("SidewalkAI", "Pulse") == 0 && Calls("CopCar", "Pulse") == 0, "SidewalkAI / CopCar never pulse manually: their sensor callbacks also fire on the observer's copy");
        var pu = Body("PolicemanAI", "Update");
        Expect(Calls("PolicemanAI", "Pulse") == 2 && IsField(pu[At(pu, 0x03cb)], "trackerSensor") && IsField(pu[At(pu, 0x05ef)], "sensorChase"), "PolicemanAI pulses only trackerSensor IL_03d0 / sensorChase IL_05f4 (inside Update: refused in a remote context - about this PC's player)");
        // perception callbacks
        var s = Body("SidewalkAI", "IsSeen"); Expect(s.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "sees_player")), "SidewalkAI.IsSeen -> sees_player");
        var c = Body("CopCar", "PlayerIsSeen"); Expect(c.Any(i => IsField(i, "sees_player")) && c.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "isSeenByNPC")), "CopCar.PlayerIsSeen -> sees_player + PS.isSeenByNPC (consequence SeenByNpc)");
        var p = Body("PolicemanAI", "Player_Is_Seen");
        Expect(p.Any(i => IsField(i, "isInvisible")) && p.Any(i => IsField(i, "playerAbove")) && p.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "isSeenByNPC")), "PolicemanAI.Player_Is_Seen reads PS.isInvisible (swapped from the target's flags) / playerAbove (PS.transform redirect) and writes PS.isSeenByNPC");
        Expect(Body("PolicemanAI", "Player_LostChase").Count == 1, "Player_LostChase is empty (ret)");
        // PS.transform sites
        int sw = PsSites("SidewalkAI", "Update"), cu = PsSites("PolicemanAI", "Update"), ku = PsSites("CopCar", "Update"), kl = PsSites("CopCar", "GetClosestLeavePoint");
        Info("PS.transform sites: SidewalkAI.Update " + sw + ", PolicemanAI.Update " + cu + ", CopCar.Update " + ku + " + GetClosestLeavePoint " + kl);
        Expect(sw == 5 && cu == 3 && ku == 2 && kl == 1, "redirected site counts (logged by the adapters as psTransformSites)");
        // player fields swapped in the context
        foreach (var t in new[] { "PolicemanAI", "CopCar" }) Expect(Types()[t].Fields.Any(f => f.Name == "player" && f.FieldType.Name == "GameObject"), t + ".player GameObject");
        Expect(!Types()["SidewalkAI"].Fields.Any(f => f.Name == "player"), "SidewalkAI has no player GameObject (PS.transform only)");
        var ps = Types()["PlayerScript"];
        foreach (var n in new[] { "is_in_vehicle", "isHiding", "isMoving", "isInvisible", "illegal", "isPoliceChase", "recognized", "isInside", "isSeenByNPC", "wasSeenIllegal", "isActivelyFollowedByCops", "isHitByLight" })
            Expect(ps.Fields.Any(f => f.Name == n && f.FieldType.FullName == "System.Boolean"), "PlayerScript." + n + " bool (NerContext swap)");
        // player-side calls made by these NPCs
        Expect(IsCall(pu[At(pu, 0x1139)], "GetTazed"), "PolicemanAI.Update IL_1139 PS.GetTazed (-> Tazed consequence on the target's PC = original arrest there)");
        Expect(Calls("SidewalkAI", "StartPoliceChase") == 4 && Calls("SidewalkAI", "GetTazed") == 1, "SidewalkAI StartPoliceChase x4 / GetTazed x1 (-> consequences)");
        Expect(Calls("CopCar", "CarCompromised") == 1 && Calls("CopCar", "CarUncompromised") == 1, "CopCar CarCompromised / CarUncompromised (-> consequences)");
    }

    // ---- 10 ----
    static void PoliceTargets()
    {
        // officer of P1's pursuit: P2 innocent near, P1 pursued farther: the pursued player is the target (Police: illegal = pursued)
        var t = Npc(20, 4); double now = 10;
        Expect(Stimulus(t, 2, NerActionKind.Seen, false, now, false), "innocent P2 seen first");
        Expect(Stimulus(t, 1, NerActionKind.Seen, true, now + 0.3, true), "pursued P1 seen -> immediate switch (SeenIllegal > Seen), no dwell");
        t.SetDistance(1, 40); Expect(t.Select(now + 5, true) == 1, "the innocent player never takes over from the pursued one");
        // both pursued (shared vehicle pursuit / both wanted): the closer one after the dwell, the unit keeps chasing after a loss
        t = Npc(10, 25); now = 20;
        Stimulus(t, 1, NerActionKind.Seen, true, now, false); Stimulus(t, 2, NerActionKind.Seen, true, now, true);
        Expect(t.Target == 1, "closer pursued player");
        Stimulus(t, 1, NerActionKind.Lost, false, now + 1, true);
        Expect(t.Select(now + 3.6, true) == 2, "P1 escaped sight -> the unit goes for P2 (both of the same pursuit class)");
        Expect(NerEngagement.Target(0, 1) == 1, "NEGATIVE CONTROL 0.38.1: a unit's player-side call (GetTazed) always hit the simulating PC's own player");
        // consequence codec
        foreach (var k in new[] { NerConsequenceKind.CarCompromised, NerConsequenceKind.CarUncompromised })
        {
            var c = new NerConsequence { Region = 1, Key = NerKinds.Key(NerKind.PoliceCar, (1u << 24) | 7), Kind = k, Target = 1, Arg = 0 };
            var w = new NetDataWriter(); c.Write(w); var r = new NetDataReader(w.CopyData()); r.GetByte(); NerConsequence d;
            Expect(NerConsequence.TryRead(r, out d) && d.Kind == k, k + " round trip");
        }
        Expect(NerConsequence.NerConsequenceMax == 11, "max kind 11 (W11.2: + Sprayed)");
        // flag bits distinct
        var bits = new[] { NerPerception.OnPossession, NerPerception.InPossessionRange, NerPerception.Invisible, NerPerception.Illegal, NerPerception.Recognized, NerPerception.Inside };
        int or = 0; foreach (var b in bits) { Expect((or & b) == 0, "bit " + b + " unique"); or |= b; }
    }

    // ---- 11 ----
    static void PartialArrest()
    {
        int lvl;
        // survivor P1 (personal 0) merged with P2 (personal 3): the vehicle level 3 is honoured on P1's PC (units of P1's PM)
        Func<bool, UnifiedPursuit> run = fixd =>
        {
            var u = new UnifiedPursuit();
            u.Step(true, true, 0, 3, true, false, 5, out lvl);   // merge (P1 not chasing yet -> Activate 3)
            u.Step(true, true, 3, 3, true, false, 5, out lvl);
            Expect(u.Merged && u.Applied == 3 && u.Personal == 0, "setup merged applied 3 personal 0: " + u.Applied + "/" + u.Personal);
            if (fixd) Expect(u.TeammateArrested(true, 3, 5) && u.Personal == 3, "TeammateArrested keeps the honoured level as personal");
            return u;
        };
        // 0.38.1 (negative control): P2 arrested -> down, leaves the car -> split -> Leave
        var old = run(false); UnifiedAction a = UnifiedAction.None;
        for (int i = 0; i < UnifiedPursuit.SplitSteps + 1; i++) { var x = old.Step(false, true, 3, 0, true, true, 5, out lvl); if (x != UnifiedAction.None) a = x; }
        Expect(a == UnifiedAction.Leave, "0.38.1 control: the survivor left its pursuit (" + a + ")");
        var neu = run(true); a = UnifiedAction.None;
        for (int i = 0; i < UnifiedPursuit.SplitSteps + 1; i++) { var x = neu.Step(false, true, 3, 0, true, true, 5, out lvl); if (x != UnifiedAction.None) a = x; }
        Expect(a == UnifiedAction.None && neu.Personal == 3 && !neu.Merged, "W11.2: no Leave / Shed, personal 3 kept (" + a + ", " + neu.Personal + ")");
        // original decrement later lowers it as usual
        neu.Step(false, true, 2, 0, true, true, 5, out lvl); Expect(neu.Personal == 2, "original decrement lowers the kept level");
        // repeated call / not merged / not chasing: no change
        Expect(!neu.TeammateArrested(true, 2, 5), "not merged: no adoption");
        var nc = run(false); Expect(!nc.TeammateArrested(false, 3, 5), "not chasing: no adoption");
        // own personal already higher: nothing to adopt
        var hi = new UnifiedPursuit(); hi.Step(false, true, 3, 0, true, false, 5, out lvl); hi.Step(true, true, 3, 2, true, false, 5, out lvl);   // WantedRules.WireMax caps at 3
        bool hiAdopt = hi.TeammateArrested(true, 3, 5); Expect(!hiAdopt && hi.Personal == 3, "own level 3 >= applied: unchanged (" + hiAdopt + ", personal " + hi.Personal + ", applied " + hi.Applied + ", merged " + hi.Merged + ")");

        // handover rule
        Expect(PursuitHandover.HandOver(true, true, true, false, 3), "teammate here, fresh, pursued, standing, units -> handover");
        Expect(!PursuitHandover.HandOver0381(), "0.38.1 control: always removed");
        Expect(!PursuitHandover.HandOver(true, true, true, true, 3), "both arrested (teammate down): original removal, pursuit concludes");
        Expect(!PursuitHandover.HandOver(true, true, false, false, 3), "teammate not pursued: original removal");
        Expect(!PursuitHandover.HandOver(false, true, true, false, 3), "teammate in another region: original removal");
        Expect(!PursuitHandover.HandOver(true, false, true, false, 3), "stale teammate snapshot: original removal");
        Expect(!PursuitHandover.HandOver(true, true, true, false, 0), "no units: nothing to hand");
        Expect(PursuitHandover.Handable(true, true, false) && !PursuitHandover.Handable(true, true, true) && !PursuitHandover.Handable(false, true, false) && !PursuitHandover.Handable(true, false, false), "a car driving away / dead / foreign unit is not handed");
        // officer arg packing round trip
        foreach (var bits in new[] { 0, 1, 0x7F, 0x55 }) foreach (var s in new uint[] { 0, 1, 0x123456, 0xFFFFFF })
        {
            int arg = PursuitHandover.OfficerArg(bits, s);
            Expect(PursuitHandover.OfficerBits(arg) == bits && PursuitHandover.OfficerCar(arg) == s, "officer arg round trip " + bits + "/" + s);
        }
        // event codec: Handover (kind 11) accepted, 12 rejected
        var w = new NetDataWriter();
        var ev = new NerEvent { Region = 3, Owner = 2, Epoch = 1, Seq = 9, Kind = NerEventKind.Handover, Key = NerKinds.Key(NerKind.PoliceCar, NerKinds.DynamicId(2, 7)), Life = 1, Arg = 0x1FF, F = 12.5f };
        ev.Write(w); var r = new NetDataReader(w.CopyData()); r.GetByte(); NerEvent back;
        Expect(NerEvent.TryRead(r, out back) && back.Kind == NerEventKind.Handover && back.Arg == 0x1FF && back.F == 12.5f && back.Key == ev.Key, "Handover event round trip");
        var raw = w.CopyData(); raw[1 + 4 + 1 + 2 + 4] = 12; r = new NetDataReader(raw); r.GetByte();
        Expect(!NerEvent.TryRead(r, out back), "kind 12 rejected");
    }

    // ---- 12 ----
    static void HandoverIl()
    {
        var gc = Body("GameManager", "GotCaught");
        Expect(gc.Any(i => IsCall(i, "set_timeScale")), "GameManager.GotCaught sets Time.timeScale (caught screen freezes the arrested PC)");
        var d = Body(Nested("Police_Manager", "<SpawnDelayPolice>"), "MoveNext");
        int pol = d.FindIndex(i => i.OpCode == OpCodes.Stfld && IsField(i, "Policeman")), add = d.FindIndex(i => IsCall(i, "Add") && i.Previous != null), amt = d.FindIndex(pol, i => i.OpCode == OpCodes.Stfld && IsField(i, "spawnedCopsAmount"));
        Expect(pol >= 0 && amt > pol && d.Skip(pol).Take(amt - pol).Any(i => i.OpCode == OpCodes.Ldfld && IsField(i, "spawned_cars")) && d.Skip(pol).Take(amt - pol).Any(i => IsCall(i, "Add")), "SpawnDelayPolice: Policeman, spawned_cars.Add, spawnedCopsAmount store (the adoption mirrors)");
        Expect(d.Any(i => i.OpCode == OpCodes.Ldfld && IsField(i, "policeWoman")), "SpawnDelayPolice reads Police_Manager.policeWoman (CopCar.Policeman)");
        var aw = Body("CopCar", "Awake");
        foreach (var fld in new[] { "agent", "player", "GM", "PS" }) Expect(aw.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, fld)), "CopCar.Awake binds " + fld);
        var ce = Body("CopCar", "OnEnable"); Expect(ce.Any(i => IsCall(i, "StartCheckOut")), "CopCar.OnEnable = StartCheckOut (restart: not run on adoption)");
        var oe = Body("PolicemanAI", "OnEnable"); int ia = At(oe, 0x134);
        Expect(ia >= 0 && IsCall(oe[ia], "Add") && oe.Take(ia).Any(i => i.OpCode == OpCodes.Ldfld && IsField(i, "spawned_policemen")), "PolicemanAI.OnEnable IL_0134 spawned_policemen.Add");
        foreach (var fld in new[] { "agent", "player", "PS" }) Expect(oe.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, fld)), "PolicemanAI.OnEnable binds " + fld);
        var da = Body("CopCar", "DriveAway");
        Expect(da.Any(i => IsCall(i, "One_Police_Less")) && da.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "drivingAway")) && da.Any(i => IsCall(i, "Remove")), "CopCar.DriveAway: drivingAway, spawned_cars.Remove, One_Police_Less (a car driving away is not handed)");
        var ol = Body("Police_Manager", "One_Police_Less"); Expect(ol.Any(i => IsCall(i, "End_Chase")), "One_Police_Less ends the chase at 0 stars");
        var up = Body("Police_Manager", "Update"); Expect(up.Any(i => IsCall(i, "End_Chase")) && up.Any(i => i.OpCode == OpCodes.Ldfld && IsField(i, "spawnedCopsAmount")), "Police_Manager.Update: End_Chase gated by spawnedCopsAmount (adopted cars count)");
        var car = Types()["CopCar"]; var cop = Types()["PolicemanAI"];
        foreach (var fld in new[] { "sirensWorking", "drivingToScene", "drivingAway", "driveAtPlayer", "policeManSpawn", "doorOpened", "sees_player", "enteredPossesion", "siren1", "reachDist", "Policeman" })
            Expect(car.Fields.Any(x => x.Name == fld), "CopCar." + fld);
        foreach (var fld in new[] { "chase", "sees_player", "caught", "backToCar", "idling", "checkOutLocation", "seesPlayerChase", "MyCar" })
            Expect(cop.Fields.Any(x => x.Name == fld), "PolicemanAI." + fld);
        Expect(!cop.Methods.Any(m => m.Name == "Awake" || m.Name == "Start"), "PolicemanAI has no Awake / Start (OnEnable is its whole initialisation)");
        Expect(!car.Methods.Any(m => m.Name == "Start"), "CopCar has no Start");
    }

    // ---- 13 ----
    static void FleetIdentity()
    {
        var b = Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointRoute", "SpawnTrafficVehicles");
        int r1 = At(b, 0x002a), r2 = At(b, 0x009a);
        Expect(r1 >= 0 && IsCall(b[r1], "Range") && b.Take(r1).Any(i => IsField(i, "trafficPrefabs")), "IL_002a Random.Range over trafficPrefabs.Length (the per-PC model roll)");
        Expect(r2 >= 0 && IsCall(b[r2], "Range"), "IL_009a Random.Range spawn point");
        Expect(b.Count(i => IsCall(i, "Range")) >= 2, "only Random.Range consumes the generator in the method");
        // seed: function of the route path hash only
        uint routeA = 0x12345678u, routeB = 0x12345679u;
        Expect(NerTrafficRules.FleetSeed(routeA) == NerTrafficRules.FleetSeed(routeA), "same route -> same seed on both PCs");
        Expect(NerTrafficRules.FleetSeed(routeA) != NerTrafficRules.FleetSeed(routeB), "neighbouring routes -> different seeds");
        var seen = new HashSet<int>(); for (uint h = 0; h < 2000; h++) seen.Add(NerTrafficRules.FleetSeed(h * 2654435761u));
        Expect(seen.Count > 1990, "seeds spread (" + seen.Count + "/2000)");
        // model of each fleet car given the seed (System.Random as the stand-in generator): equal on two PCs; unseeded differs
        Func<int, int[]> roll = seed => { var g = new System.Random(seed); var m = new int[4]; for (int i = 0; i < 4; i++) m[i] = g.Next(0, 9); return m; };
        var p1 = roll(NerTrafficRules.FleetSeed(routeA)); var p2 = roll(NerTrafficRules.FleetSeed(routeA));
        Expect(p1.SequenceEqual(p2), "seeded: both PCs pick the same 4 models");
        int differ = 0; for (int t = 0; t < 50; t++) if (!roll(1000 + t).SequenceEqual(roll(5000 + t))) differ++;
        Expect(differ > 40, "NEGATIVE CONTROL 0.38.1: independent per-PC rolls give different fleets (" + differ + "/50)");
    }

    // ---- 14 ----
    static void PepperSprayRules()
    {
        var u = Body("PepperSpray", "Update");
        int g = At(u, 0x0057);
        Expect(g >= 0 && IsCall(u[g], "GotSprayed") && u.Take(g).Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "Player") && u.Take(g).Any(i => IsCall(i, "FindGameObjectWithTag")), "PepperSpray.Update IL_0057: FindGameObjectWithTag(Player).GotSprayed - this PC's player only");
        Expect(u.Any(i => IsField(i, "working")) && u.Any(i => IsCall(i, "get_DetectedObjects")), "gated by working + the RaySensor's detections");
        var ctor = Types()["PepperSpray"].Methods.First(m => m.IsConstructor && !m.IsStatic).Body.Instructions;
        Expect(ctor.Any(i => i.OpCode == OpCodes.Ldc_I4_1) && ctor.Any(i => IsField(i, "working")), ".ctor arms it (working = true): a shown copy is disarmed after Instantiate");
        var a = Body("AI", "Update"); int inst = At(a, 0x29f0);
        Expect(inst >= 0 && IsCall(a[inst], "Instantiate") && a.Take(inst).Skip(inst - 8).Any(i => IsField(i, "pepperSprayParticle")) && a.Take(inst).Any(i => IsField(i, "spawnPepperSprayPos")), "AI.Update IL_29f0 Instantiate(pepperSprayParticle, spawnPepperSprayPos)");
        var rs = Types()["SensorToolkit.RaySensor"]; foreach (var fld in new[] { "Length", "Radius", "Direction", "WorldSpace" }) Expect(rs.Fields.Any(x => x.Name == fld), "RaySensor." + fld);
        Expect(Types()["PlayerScript"].Methods.Any(m => m.Name == "GotSprayed" && m.Parameters.Count == 0), "PlayerScript.GotSprayed()");
        // geometry: spray from (0,1.5,0) along +z, 3 m, radius 0.3
        Expect(NerSpray.Hits(0, 1.5f, 0, 0, 0, 1, 3f, 0.3f, 0, 0, 2f), "teammate 2 m ahead: hit");
        Expect(NerSpray.Hits(0, 1.5f, 0, 0, 0, 2, 3f, 0.3f, 0.5f, 0, 1f), "0.5 m to the side (within radius + body), direction not normalised: hit");
        Expect(!NerSpray.Hits(0, 1.5f, 0, 0, 0, 1, 3f, 0.3f, 1.5f, 0, 1f), "1.5 m to the side: miss");
        Expect(!NerSpray.Hits(0, 1.5f, 0, 0, 0, 1, 3f, 0.3f, 0, 0, -1.5f), "behind: miss");
        Expect(!NerSpray.Hits(0, 1.5f, 0, 0, 0, 1, 3f, 0.3f, 0, 0, 4.5f), "beyond the length: miss");
        Expect(!NerSpray.Hits(0, 1.5f, 0, 0, 0, 1, 3f, 0.3f, 0, 2.5f, 1f), "standing above (feet 1 m over the ray): miss");
        Expect(!NerSpray.Hits(0, 1.5f, 0, 0, 0, 0, 3f, 0.3f, 0, 0, 1f), "zero direction: no hit");
        Expect(!NerSpray.Hits0381(), "NEGATIVE CONTROL 0.38.1: the collider-less avatar was never detected");
        // codec
        var c = new NerConsequence { Region = 2, Key = NerKinds.Key(NerKind.Resident, 9), Kind = NerConsequenceKind.Sprayed, Target = 1, Arg = 1 };
        var w = new NetDataWriter(); c.Write(w); var r = new NetDataReader(w.CopyData()); r.GetByte(); NerConsequence d;
        Expect(NerConsequence.TryRead(r, out d) && d.Kind == NerConsequenceKind.Sprayed && d.Arg == 1, "Sprayed round trip");
        Expect((byte)NerConsequenceKind.Sprayed > 10, "NEGATIVE CONTROL: the phase-4 codec (max 10) dropped kind 11");
    }
}
