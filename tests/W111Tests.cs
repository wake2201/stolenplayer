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
}
