// W11.1 tests: NER stabilization & unified police pursuits (0.38.1). Every case reproduces a defect of the 0.38.0 two-PC run
// (client log 20261212-204726_game_18340, host facts quoted in docs/milestones/W11.1_EXECUTION_PLAN.md §1) with the 0.38.0 rule as
// a negative control where the old rule still exists as code, and checks the original IL the fix is anchored to (Mono.Cecil,
// Assembly-CSharp 1.27c). Boundary (stated, not hidden): the original AI / traffic / police objects only exist inside the game;
// the fixes are verified there by the NER SELFTEST and the two-PC plan (docs/TESTING.md §81).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W111Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 observed resident navigation: Startt / ChangeBehaviour enable the A* agent after NER gated it (B1 IL anchors); the coroutine postfix targets exist", AgentWriters);
        Run("02 observed resident visibility: original LOD IL_0e81..IL_0fda + at-work IL_3641 / IL_23db rules; 0.38.0 kept the renderer state of the moment it was observed (negative control)", Visibility);
        Run("03 simulator LOD covers the teammate (IL_0e9c is the only disableDist read; an NPC next to the teammate no longer freezes on the simulator)", SimulatorLod);
        Run("04 traffic fleet identity: ids unique per controller even when two routes share the masked route key; order-independent (B4)", FleetIds);
        Run("05 vehicle precision: 25 m/s car on a 40 m curve 80 m from the observer (4 Hz tier), 20 ms +- 15 ms transit - presented vs real pose at the SAME owner time (0.38.0 fixed delay + distance tier = negative control)", VehiclePrecision);
        Run("06 unified pursuits: 0.38.0 PursuitTracker re-raises every original decrement (B7) and suppresses = destroys the passenger units (B8); UnifiedPursuit keeps units, +1 car only, no waves on decrements / seat flaps, split / arrest / escape / helicopter budget", Pursuits);
        Console.WriteLine(_failed == 0 ? "W11.1 TESTS PASSED (" + _passed + ")" : "W11.1 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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
    static bool LdcTrue(Instruction i) { return i.OpCode == OpCodes.Ldc_I4_1; }
    static bool LdcFalse(Instruction i) { return i.OpCode == OpCodes.Ldc_I4_0; }

    // agent.enabled = value at an offset: ldfld agent ; ldc.i4.x ; callvirt set_enabled
    static bool AgentSet(List<Instruction> b, int setOffset, bool value)
    {
        int k = At(b, setOffset); if (k < 2) return false;
        return IsCall(b[k], "set_enabled") && (value ? LdcTrue(b[k - 1]) : LdcFalse(b[k - 1])) && IsField(b[k - 2], "agent");
    }

    // ---- 01 ----
    static void AgentWriters()
    {
        var onEnable = Body("AI", "OnEnable");
        int k = At(onEnable, 0x005b);
        Expect(k > 0 && IsCall(onEnable[k], "Startt") && IsCall(onEnable[k + 1], "StartCoroutine"), "AI.OnEnable IL_005b starts Startt (every activation of an observed resident)");
        var startt = Nested("AI", "<Startt>");
        var sb = Body(startt, "MoveNext");
        Expect(sb.Any(i => IsField(i, "loadedMap")), "Startt waits for GameManager.loadedMap (runs after NER registered and gated the native)");
        Expect(AgentSet(sb, 0x0145, false) && AgentSet(sb, 0x018d, true), "Startt IL_0145 agent off, IL_018d agent ON");
        Expect(IsCall(sb[At(sb, 0x0194)], "ChangeBehaviour"), "Startt IL_0194 starts ChangeBehaviour");
        Expect(startt.Fields.Any(f => f.Name == "<>4__this"), "Startt iterator keeps <>4__this (CoroutineGate reads it)");
        var change = Nested("AI", "<ChangeBehaviour>");
        var cb = Body(change, "MoveNext");
        Expect(AgentSet(cb, 0x0104, true) && AgentSet(cb, 0x020a, true), "ChangeBehaviour IL_0104 / IL_020a agent ON");
        Expect(change.Fields.Any(f => f.Name == "<>4__this"), "ChangeBehaviour iterator keeps <>4__this");
        var apply = Body("AI", "ApplyEvent");
        Expect(IsCall(apply[At(apply, 0x0413)], "ChangeBehaviour"), "AI.ApplyEvent IL_0413 starts ChangeBehaviour (DailyEventManager.ApplyEventToAI)");
        var dem = Body("DailyEventManager", "ApplyEventToAI");
        Expect(dem.Any(i => IsCall(i, "ApplyEvent")), "DailyEventManager.ApplyEventToAI calls AI.ApplyEvent");
        Info("agent writers: OnEnable IL_005b -> Startt IL_018d -> ChangeBehaviour IL_0104 / IL_020a; ApplyEvent IL_0413");
    }

    // ---- 02 ----
    static void Visibility()
    {
        var u = Body("AI", "Update");
        // LOD block: 1 s cadence, the six conditions, renderers off at IL_0f0b / on at IL_0f98, agent off IL_0e7c / on IL_0f6b
        Expect(IsField(u[At(u, 0x0e82)], "disableOnDistanceUpdate") && u[At(u, 0x0e87)].OpCode == OpCodes.Ldc_R4 && (float)u[At(u, 0x0e87)].Operand == 1f, "IL_0e82: LOD evaluated when disableOnDistanceUpdate > 1");
        string[] cond = { "closeUp", "surprise_moment", "Escape_Home", "feel_asleep", "waking_after_knockdown", "checkItOut" };
        int from = At(u, 0x0ea8), to = At(u, 0x0ee6);
        int pos = from;
        foreach (var c in cond) { int f = u.FindIndex(pos, to - pos, i => IsField(i, c)); Expect(f >= 0, "LOD condition " + c + " in IL_0ea8..IL_0ee4"); pos = f + 1; }
        Expect(IsField(u[At(u, 0x0ef9)], "allRenderers") && IsCall(u[At(u, 0x0f0b)], "set_enabled") && LdcFalse(u[At(u, 0x0f0a)]), "IL_0f0b allRenderers off on LOD");
        Expect(IsField(u[At(u, 0x0f7e)], "outOfHouseAndDisabled") && IsCall(u[At(u, 0x0f98)], "set_enabled") && LdcTrue(u[At(u, 0x0f97)]), "IL_0f7e..IL_0f98: renderers back on unless outOfHouseAndDisabled");
        Expect(AgentSet(u, 0x0e7c, false) && AgentSet(u, 0x0f6b, true), "IL_0e7c agent off while LOD-disabled, IL_0f6b on when it ends");
        // at work: flag true IL_3712, CapsuleCollider off, Untagged, renderers off IL_3785; back: IL_24ba false, collider on IL_2490
        Expect(u[At(u, 0x3711)].OpCode == OpCodes.Ldc_I4_1 && IsField(u[At(u, 0x3712)], "outOfHouseAndDisabled"), "IL_3712 outOfHouseAndDisabled = true (going to work)");
        Expect(u[At(u, 0x371d)].Operand as string == "Untagged" && IsCall(u[At(u, 0x3745)], "set_enabled") && LdcFalse(u[At(u, 0x3744)]), "IL_371d tag Untagged, IL_3745 collider off");
        var gc = u[At(u, 0x373f)].Operand as GenericInstanceMethod;
        Expect(gc != null && gc.GenericArguments[0].Name == "CapsuleCollider", "IL_373f GetComponent<CapsuleCollider>");
        Expect(IsCall(u[At(u, 0x3785)], "set_enabled") && LdcFalse(u[At(u, 0x3784)]), "IL_3785 renderers off at work");
        Expect(u[At(u, 0x24b9)].OpCode == OpCodes.Ldc_I4_0 && IsField(u[At(u, 0x24ba)], "outOfHouseAndDisabled") && u[At(u, 0x2402)].Operand as string == "NPC" && IsCall(u[At(u, 0x2490)], "set_enabled"), "IL_23db..IL_24ba back from work: tag NPC, collider on, flag false");
        // Startt hides an NPC that is at work at load (IL_01c4..IL_020c)
        var sb = Body(Nested("AI", "<Startt>"), "MoveNext");
        Expect(IsCall(sb[At(sb, 0x01d3)], "set_enabled") && LdcFalse(sb[At(sb, 0x01d2)]), "Startt IL_01d3 renderers off for an NPC at work at load");
        // rules
        Expect(NerVisibility.LodDisabled(60f, 50f, false, false, false, false, false, false), "far, calm -> LOD hidden");
        Expect(!NerVisibility.LodDisabled(40f, 50f, false, false, false, false, false, false), "near -> visible");
        Expect(!NerVisibility.LodDisabled(60f, 50f, true, false, false, false, false, false) && !NerVisibility.LodDisabled(60f, 50f, false, false, true, false, false, false)
            && !NerVisibility.LodDisabled(60f, 50f, false, false, false, true, false, false) && !NerVisibility.LodDisabled(60f, 50f, false, false, false, false, false, true), "closeUp / escape / knocked / checkItOut keep it visible");
        Expect(NerVisibility.RenderersOn(false, false) && !NerVisibility.RenderersOn(true, false) && !NerVisibility.RenderersOn(false, true), "renderers on only when neither LOD nor at work");
        Expect(NerVisibility.ColliderOn(false) && !NerVisibility.ColliderOn(true), "collider off at work only");
        Expect(NerResidentBits.OutDisabled == 0x4000 && (NerResidentBits.OutDisabled & (NerResidentBits.EscapeHome | NerResidentBits.SeesPlayer | NerResidentBits.CallingCops | NerResidentBits.Sitting | NerResidentBits.CheckItOut | NerResidentBits.Dog | 0xFF)) == 0, "OutDisabled bit free");
        // negative control (0.38.0): an NPC observed while LOD-hidden / at work keeps renderers off when P2 walks up to it (indoor
        // residents invisible, icon visible). W11.1: the rule evaluated on THIS PC's distance shows it.
        bool oldOn = false;   // hidden by the local LOD / Startt before it became observed; 0.38.0 never wrote it again
        bool newOn = NerVisibility.RenderersOn(NerVisibility.LodDisabled(3f, 50f, false, false, false, false, false, false), false);
        Expect(!oldOn && newOn, "0.38.0 stayed invisible next to P2; W11.1 visible");
        Expect(!NerVisibility.RenderersOn(NerVisibility.LodDisabled(3f, 50f, false, false, false, false, false, false), true), "at work (simulator) stays hidden even next to P2 (legitimate)");
    }

    // ---- 03 ----
    static void SimulatorLod()
    {
        var u = Body("AI", "Update");
        var reads = u.Where(i => i.OpCode == OpCodes.Ldfld && IsField(i, "disableDist")).ToList();
        Expect(reads.Count == 1 && reads[0].Offset == 0x0e9e, "AI.Update reads disableDist once (IL_0e9e)");
        int k = u.IndexOf(reads[0]);
        Expect(u[k - 1].OpCode == OpCodes.Ldarg_0 && u[k - 2].OpCode == OpCodes.Ldloc_0, "IL_0e9c ldloc.0 ; ldarg.0 ; ldfld disableDist (LodTranspiler anchor)");
        int st = At(u, 0x01c2);
        Expect(u[st].OpCode == OpCodes.Stloc_0 && IsCall(u[st - 1], "Distance") && IsField(u[st - 4], "player"), "IL_01c2 loc.0 = Vector3.Distance(this, AI.player) - the simulating PC's player only");
        // rule
        Expect(NerVisibility.LodDistance(120f, 4f, true) == 4f, "teammate next to the NPC: LOD distance 4 m (keeps it simulated)");
        Expect(NerVisibility.LodDistance(120f, 4f, false) == 120f, "not simulating for the teammate: original distance");
        Expect(NerVisibility.LodDistance(10f, 40f, true) == 10f, "own player closer: original distance");
        // 0.38.0 negative control: owner P1 120 m away, NPC 4 m from P2 -> LOD-disabled on P1 (agent off every frame: frozen while its walk clip plays)
        Expect(NerVisibility.LodDisabled(120f, 50f, false, false, false, false, false, false), "0.38.0: frozen on the simulator next to P2");
        Expect(!NerVisibility.LodDisabled(NerVisibility.LodDistance(120f, 4f, true), 50f, false, false, false, false, false, false), "W11.1: simulated (agent on) next to P2");
    }

    // ---- 04 ----
    static void FleetIds()
    {
        // source: RegisterCar IL_0041 assignedIndex = AITrafficController.RegisterCarAI(route) (controller-wide order), IL_0048 startRoute = route
        var rc = Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficCar", "RegisterCar");
        int a = At(rc, 0x0041), s = At(rc, 0x0048);
        Expect(a > 0 && IsCall(rc[a], "set_assignedIndex") && IsCall(rc[a - 1], "RegisterCarAI"), "RegisterCar IL_0041 assignedIndex = RegisterCarAI(route)");
        Expect(s > 0 && rc[s].OpCode == OpCodes.Stfld && IsField(rc[s], "startRoute"), "RegisterCar IL_0048 startRoute = route");
        // two routes whose hashes differ only in the low byte (masked away by FleetId), one car each
        uint h1 = 0x12345601u, h2 = 0x12345677u, h3 = 0x0ABCDE00u;
        Expect(NerTrafficRules.FleetId(h1, 0) == NerTrafficRules.FleetId(h2, 0), "negative control: 0.38.0 per-route-object rank gives both cars one id");
        var hs = new List<uint> { h1, h2, h3, h3 }; var asg = new List<int> { 0, 1, 2, 3 }; var ids = new uint[4];
        NerTrafficRules.Assign(hs, asg, ids);
        Expect(ids.Distinct().Count() == 4 && ids.All(NerTrafficRules.IsFleetId), "W11.1: four distinct fleet ids");
        Info("ids " + string.Join(" ", ids.Select(x => x.ToString("X8"))));
        // the other PC: same cars, list in another order (instantiation order may differ) -> same id per car
        var hs2 = new List<uint> { h3, h2, h3, h1 }; var asg2 = new List<int> { 3, 1, 2, 0 }; var ids2 = new uint[4];
        NerTrafficRules.Assign(hs2, asg2, ids2);
        Expect(ids2[0] == ids[3] && ids2[1] == ids[1] && ids2[2] == ids[2] && ids2[3] == ids[0], "same id per car on both PCs");
        // more than 256 cars on one key: no id instead of a duplicate
        var big = Enumerable.Repeat(h3, 300).ToList(); var bigA = Enumerable.Range(0, 300).ToList(); var bigIds = new uint[300];
        NerTrafficRules.Assign(big, bigA, bigIds);
        Expect(bigIds.Where(x => x != 0).Distinct().Count() == 256 && bigIds.Count(x => x == 0) == 44, "overflow: 256 ids, the rest unregistered (no duplicate)");
    }

    // ---- 05 ----
    struct SimResult { public double Mean, Max, Late, Rate, SelfTestGap; }
    // Owner ticks every 0.1 s (NerWorld.TickSeconds) and sends when the interval is due; the observer presents at 60 fps.
    static SimResult Simulate(bool w111, double seconds)
    {
        const double R = 40.0, V = 25.0, Tick = 0.1, Frame = 1.0 / 60.0; const float Dist = 80f;
        Func<double, double[]> pose = t => new[] { R * Math.Cos(V / R * t), 0.0, R * Math.Sin(V / R * t) };
        var rnd = new Random(7); var ip = new NerInterp(); var clock = new NerClock();
        var inflight = new List<KeyValuePair<double, double>>();   // arrival local time, owner time
        double sentAt = -10, lastTick = -10; int sent = 0; double sum = 0, max = 0, gapMax = 0; int n = 0;
        double[] prev = null; double prevT = 0;
        for (double now = 0; now < seconds; now += Frame)
        {
            if (now - lastTick >= Tick)
            {
                lastTick = now; var p = pose(now);
                float speed = prev == null ? 0f : (float)(Math.Sqrt(Math.Pow(p[0] - prev[0], 2) + Math.Pow(p[2] - prev[2], 2)) / (now - prevT));
                prev = p; prevT = now;
                double interval = w111 ? NerRate.Interval(Dist, false, speed, 0f) : NerRate.Interval(Dist, false);
                if (now - sentAt >= interval) { sentAt = now; sent++; inflight.Add(new KeyValuePair<double, double>(now + 0.020 + (rnd.NextDouble() * 2 - 1) * 0.015, now)); }
            }
            for (int i = inflight.Count - 1; i >= 0; i--)
                if (inflight[i].Key <= now) { double ot = inflight[i].Value; var q = pose(ot); clock.Observe(ot, now); ip.Add(ot, (float)q[0], (float)q[1], (float)q[2], 0f); inflight.RemoveAt(i); }
            if (!clock.Valid || ip.Count == 0) continue;
            double rt;
            if (w111) { ip.Adapt(Frame); rt = clock.RenderTime(now, ip.Delay); } else rt = clock.RenderTime(now);
            float x, y, z, yaw; if (!ip.Sample(rt, out x, out y, out z, out yaw)) continue;
            if (now < 2.0) continue;   // warm-up
            var truth = pose(rt); double e = Math.Sqrt(Math.Pow(x - truth[0], 2) + Math.Pow(z - truth[2], 2));
            sum += e; n++; if (e > max) max = e;
            if (!w111) { var newest = pose(ip.Newest); double g = Math.Sqrt(Math.Pow(x - newest[0], 2) + Math.Pow(z - newest[2], 2)); if (g > gapMax) gapMax = g; }
        }
        return new SimResult { Mean = sum / Math.Max(1, n), Max = max, Late = ip.Late / (double)Math.Max(1, ip.Late + ip.OnTime), Rate = sent / seconds, SelfTestGap = gapMax };
    }

    static void VehiclePrecision()
    {
        var old = Simulate(false, 60); var neu = Simulate(true, 60);
        Info("0.38.0: mean " + old.Mean.ToString("0.00") + " m max " + old.Max.ToString("0.00") + " m, " + old.Rate.ToString("0.0") + " states/s, newest-state gap up to " + old.SelfTestGap.ToString("0.0") + " m");
        Info("W11.1 : mean " + neu.Mean.ToString("0.00") + " m max " + neu.Max.ToString("0.00") + " m, late " + (neu.Late * 100).ToString("0") + " %, " + neu.Rate.ToString("0.0") + " states/s = " + (neu.Rate * NerState.Size).ToString("0") + " B/s payload");
        Expect(old.SelfTestGap > 3.0, "negative control: 0.38.0 self-test metric (newest state) reports > 3 m for a correctly presented car");
        Expect(old.Mean > 0.3, "negative control: 0.38.0 mean error > 0.3 m (extrapolated 4 Hz samples on a curve)");
        Expect(neu.Mean < 0.3 && neu.Max < 1.0, "W11.1: mean error < 0.3 m, max < 1 m");
        Expect(neu.Rate <= 10.5, "W11.1: at most the near rate (10 states/s)");
        // adaptive delay alone (rate unchanged at 4 Hz): delay converges to the measured interval, no late samples
        var ip = new NerInterp(); double t = 0; for (int i = 0; i < 40; i++) { ip.Add(t, 0, 0, 0, 0); t += 0.3; ip.Adapt(0.3); }
        Expect(Math.Abs(ip.Delay - NerInterp.MaxDelay) < 1e-6 && ip.TargetDelay >= 0.3 + 0.03, "3.3 Hz stream: delay 0.35 s (covers the 0.30 s interval)");
        var ip2 = new NerInterp(); t = 0; for (int i = 0; i < 40; i++) { ip2.Add(t, 0, 0, 0, 0); t += 0.1; ip2.Adapt(0.1); }
        Expect(Math.Abs(ip2.Delay - 0.155) < 0.01, "10 Hz stream: delay 0.155 s");
        var ip3 = new NerInterp(); t = 0; for (int i = 0; i < 10; i++) { ip3.Add(t, 0, 0, 0, 0); t += 2.0; ip3.Adapt(2.0); }
        Expect(double.IsNaN(ip3.IntervalEma) && Math.Abs(ip3.Delay - NerClock.Delay) < 1e-9, "resting entity (2 s heartbeats): interval not counted, default delay");
        // approach promotion: 200 m away closing at 40 m/s reaches the near zone in < 3 s -> near rate
        Expect(NerRate.Interval(130f, false, 40f, 40f) == NerRate.Near && NerRate.Interval(130f, false, 0f, 0f) == NerRate.Far, "closing car promoted to the near rate");
    }

    // ---- 06 ----
    static void Pursuits()
    {
        // original facts: One_Police_Less = current_stars - 1 (IL_0002..IL_0009), End_Chase at 0 (IL_0055); CopCar.DriveAway removes the
        // car from spawned_cars (IL_00f5) and calls One_Police_Less (IL_0106); AddNewStar spawns exactly one car (SpawnNewPoliceCar)
        var opl = Body("Police_Manager", "One_Police_Less");
        int s9 = At(opl, 0x0009), e55 = At(opl, 0x0055);
        Expect(s9 > 0 && IsField(opl[s9], "current_stars") && opl[s9 - 1].OpCode == OpCodes.Sub && e55 > 0 && IsCall(opl[e55], "End_Chase"), "One_Police_Less IL_0009 current_stars - 1, IL_0055 End_Chase at 0");
        var da = Body("CopCar", "DriveAway");
        int r = At(da, 0x00f5), o = At(da, 0x0106);
        Expect(r > 0 && IsCall(da[r], "Remove") && IsField(da[r - 2], "spawned_cars") && o > 0 && IsCall(da[o], "One_Police_Less"), "DriveAway IL_00f5 spawned_cars.Remove(this), IL_0106 One_Police_Less");
        Expect(Body("Police_Manager", "AddNewStar").Any(i => IsCall(i, "SpawnNewPoliceCar")), "AddNewStar -> SpawnNewPoliceCar");
        Expect(Types()["Police_Manager"].Fields.Any(x => x.Name == "spawnedHeli") && Types()["CopCar"].Fields.Any(x => x.Name == "drivingAway"), "gate fields spawnedHeli / drivingAway");

        int lv;
        // B7 negative control: holder of a merged pursuit (personal 0, teammate 2). Every DriveAway (cur 2 -> 1) is raised again.
        var old = new PursuitTracker(); int oldRaises = 0, cur = 0;
        for (int i = 0; i < 40; i++)
        {
            bool chasing = cur > 0;
            var a = old.Step(true, true, chasing, cur, 2, true, false, 5, out lv);
            if (a == PursuitAction.Raise) { oldRaises++; cur = lv; }
            else if (i % 8 == 7 && cur > 0) cur--;   // a police car drives away (original decrement)
        }
        Info("0.38.0 holder: " + oldRaises + " raises in 40 steps (each one an AddNewStar / Activate_Chase wave)");
        Expect(oldRaises >= 4, "negative control B7: the 0.38.0 tracker re-raises the original decrements (waves, HUD 1 <-> 2)");
        // B8 negative control: the other occupant with its own running pursuit is told to Suppress (-> EndWithoutCredit -> RemoveEntities)
        var pas = new PursuitTracker(); pas.Step(false, false, true, 1, 0, true, false, 5, out lv);
        Expect(pas.Step(true, false, true, 1, 0, true, false, 5, out lv) == PursuitAction.Suppress, "negative control B8: 0.38.0 suppresses (destroys) the passenger's own units on merge");

        // W11.1: P1 has 1 star (1 car), P2 has none; they share a car
        var p1 = new UnifiedPursuit(); var p2 = new UnifiedPursuit();
        p1.Step(false, true, 1, 0, true, false, 5, out lv); p2.Step(false, false, 0, 1, true, false, 5, out lv);
        var a1 = p1.Step(true, true, 1, p2.Personal, true, false, 5, out lv);
        var a2 = p2.Step(true, false, 0, p1.Personal, true, false, 5, out lv);
        Expect(a1 == UnifiedAction.None && a2 == UnifiedAction.Activate && lv == 1, "merge: P1 keeps its officer (no action), P2 opens 1 star = one more car");
        Expect(p1.Personal == 1 && p2.Personal == 0, "personal levels stay independent");
        int c1 = 1, c2 = 1, actions = 0;
        for (int i = 0; i < 60; i++)
        {
            if (i == 10) c2 = 0;   // P2's car drives away: One_Police_Less 1 -> 0 -> End_Chase (P2 escaped its own pursuit)
            if (i == 20) c1 = 0;   // P1 escaped
            bool sh = !(i >= 30 && i < 32);   // a seat update: shared false for 2 steps
            if (p1.Step(sh, c1 > 0, c1, p2.Personal, true, false, 5, out lv) != UnifiedAction.None) actions++;
            if (p2.Step(sh, c2 > 0, c2, p1.Personal, true, false, 5, out lv) != UnifiedAction.None) actions++;
        }
        Expect(actions == 0, "no wave: decrements, escapes and a 0.5 s seat gap cause no action");
        // new crime of P1 inside the car (original raise 1 -> 2 on P1): P2 below the effective level -> exactly one AddNewStar
        var q1 = new UnifiedPursuit(); var q2 = new UnifiedPursuit();
        q1.Step(true, true, 1, 0, true, false, 5, out lv); q2.Step(true, true, 1, 1, true, false, 5, out lv);
        q1.Step(true, true, 2, q2.Personal, true, false, 5, out lv);
        Expect(q1.Personal == 2, "own original raise while merged is personal");
        Expect(q2.Step(true, true, 1, q1.Personal, true, false, 5, out lv) == UnifiedAction.AddStar && lv == 2, "teammate: one AddNewStar (the missing car)");
        Expect(q2.Step(true, true, 2, q1.Personal, true, false, 5, out lv) == UnifiedAction.None && q2.Personal == 1, "no repeat; P2's personal stays 1");
        // P2's added car drives away (2 -> 1): not re-raised
        Expect(q2.Step(true, true, 1, q1.Personal, true, false, 5, out lv) == UnifiedAction.None, "original decrement not re-raised");
        // driver change / holder change: no input exists for it (the tracker never sees the holder)
        // separation: q2 personal 1 at 2 stars -> one car sent away; an innocent PC (personal 0) -> leave without credit
        var i2 = new UnifiedPursuit(); i2.Step(true, false, 0, 2, true, false, 5, out lv);   // innocent: opened at 2 (Activate)
        var q = UnifiedAction.None; for (int k = 0; k < UnifiedPursuit.SplitSteps; k++) q = i2.Step(false, true, 2, 2, true, false, 5, out lv);
        Expect(q == UnifiedAction.Leave, "innocent PC after the split: the borrowed pursuit leaves (no destroy, no credit)");
        var g = new UnifiedPursuit(); g.Step(false, true, 1, 0, true, false, 5, out lv); g.Step(true, true, 1, 2, true, false, 5, out lv);
        g.Step(true, true, 2, 2, true, false, 5, out lv);   // raised to 2 (borrowed: AddStar done), now at 2
        UnifiedAction sa = UnifiedAction.None; for (int k = 0; k < UnifiedPursuit.SplitSteps; k++) { sa = g.Step(false, true, 2, 2, true, false, 5, out lv); if (sa != UnifiedAction.None) break; }
        Expect(sa == UnifiedAction.Shed && lv == 1 && g.Personal == 1, "split above the personal level: 1 extra car sent away (original DriveAway)");
        // arrest of this player while merged: personal 0, no re-raise although the teammate still has 2
        var ar = new UnifiedPursuit(); ar.Step(true, true, 2, 2, true, false, 5, out lv);
        Expect(ar.Step(true, false, 0, 2, true, false, 5, out lv) == UnifiedAction.None && ar.Personal == 0, "arrest / escape ends only this pursuit");
        // helicopter budget
        Expect(UnifiedPursuit.HeliGate(true, false, true, false) == true, "merged, teammate's helicopter present: gate held");
        Expect(UnifiedPursuit.HeliGate(true, true, true, false) == null, "own helicopter: original field untouched");
        Expect(UnifiedPursuit.HeliGate(false, false, true, true) == false, "after the split: gate released");
        Expect(UnifiedPursuit.HeliGate(false, false, false, false) == null, "not merged: untouched");
    }
}
