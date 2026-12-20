// W11.4 tests: complete gameplay replication & vehicle stability (0.38.4). Every case reproduces a defect of the 0.38.3 two-PC run
// (host LogOutput(20261213-191452) + client LogOutput(20261213-191508) / plugin.log 20261213-193813_game_472, quoted in
// internal W11.4 plan §1) with the 0.38.3 rule as a negative control where it still exists as code, checks the
// original IL the fix is anchored to (Mono.Cecil, Assembly-CSharp 1.27c) and scans the production path that applies the rule.
// Boundary (stated, not hidden): the original Unity objects only exist inside the game; gameplay is verified on two PCs (TESTING §84).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W114Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;
    static readonly List<KeyValuePair<string, Action>> _cases = new List<KeyValuePair<string, Action>>();

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("P1.01 adapter lifecycle: 0.38.3 order (hooks in the constructor, attach afterwards) throws the NRE of the run (negative control); construct -> attach -> initialize starts; initialize failure is rolled back (dispose ran, stage Failed) and reported", Lifecycle);
        Run("P1.02 readiness: a required part OFF / an install error fails (no degraded pass); all parts on = ready; 0.38.3 had no readiness (SELFTEST passed with replication OFF)", ReadinessRules);
        Run("P1.03 production police install: constructor never touches W and installs no replication; Initialize after Attach on its own Harmony id; every partial install throws; rollback unpatches; Dispose disposes it; SELFTEST asks readiness; NerWorld starts every adapter through AdapterLifecycle", PoliceInstallSource);
        Run("P1.04 original members of the police replication and lifecycle install exist in Assembly-CSharp 1.27c with the accessor types (Setter needs the exact field type)", PoliceMembersIl);
        Run("QA3.04 police leave and rejoin without stale records", PoliceDeparture);
        Run("QA3.01 independent simultaneous pursuit entities and repeated arrests", IndependentPolice);
        Run("QA3.02 host proposal matrix and confirmation races", WantedSeats);
        Run("QA3.03 stop, validated exit and driver claim after release", WantedStop);
        Run("QA4.03 arrest interruption and native controls", WorldRespawn);
        Run("QA4.02 original laptop, garage gate and camera paths plus host arbitration for both players", WorldInteractions);
        Run("QA4.01 ordered NER release, mixed baselines and native navigation", WorldTransfer);
        Run("NPC.01 no lease keeps the original NPC code, bounded takeover, release of a departed holder", NpcRoleWithoutLease);
        Run("NPC.02 teammate perception delivery: drop reasons, unchanged QA3SEAT chain, free navigation bits", NpcActionDelivery);
        Run("NQ2.01 resident hears Player 2 with Player 2's original noise / footsteps / crouch / possession inputs (39 B snapshot noise block, swap + restore in both contexts; alpha.2 36 B refused)", NoiseInputs);
        Run("NQ2.02 own-sensor contact inside the remote context: true inputs, never run in the wrong context, deferred selection re-applies it (alpha.2 recorded the swapped inputs)", OwnSensorInRemoteContext);
        Run("NQ2.03 life end on the simulating PC: alarm memory of the ended life back to the scene values, bound alarms stay stale (no relabel), other player untouched; alpha.2 re-owned residual alarm as negative control", LifeEndReset);
        Run("NQ2.04 observer traffic wheels: steer in Aux bits 8..15, roll from travelled distance, controller stays off", TrafficWheels);
        Run("NQ2.05 observer traffic driver marker from the simulator's driver peace (alpha.2 permanent exclamation as negative control)", TrafficDriverMarker);
        Run("NQ2.06 original NPC voice clips mirrored to the observing PC (7 VoiceSource sites, Voice event 11)", NpcVoice);
        Run("NQ2.07 versions: protocol 70 / mod 0.1.0-alpha.5", NpcQa2Versions);
        Run("NPP.01 original AI is single-player: no registry, one player reference, hearing flag + possession gates for the local player (adapter decision)", SinglePlayerPerception);
        Run("NPP.02 per-player hearing flag + move timer swapped with the remote context, teammate hearing callbacks in their context (alpha.3 shared flag as negative control)", PerPlayerHearing);
        Run("NPP.03 second pass of the original hearing block IL_1954..IL_2041 for the other player, regeneration blocked while that player is noisy (alpha.3 masking as negative control)", SecondHearingPass);
        Run("NPP.04 live possession gates per player (Gate action 10; alpha.3 latched flags as negative control), kinds 10 / 11 on the wire", LiveGates);
        Run("NPP.05 original landing / distance-based alerts of the observing PC's player forwarded and applied with the original gates (Alert action 11; alpha.3 dropped them)", PlayerAlerts);
        Run("NPP.06 contacts re-announced after a respawn in place and after a handover (alpha.3 inaudible respawned player as negative control)", ContactRefresh);
        Run("NPP.07 every contact of a down / ended life forgotten with its hearing state", StaleContacts);
        Run("NPP.08 running and shoes of the heard player (spare noise bit, 39 B kept)", RunShoes);
        Run("NPP.09 versions: protocol 70 / mod 0.1.0-alpha.5", NpcParVersions);
        Run("NVS.01 sight ray aimed by ray_look_at in AI.Update IL_0fe3..IL_1391, skipped on the observed AI; observer runs the original aim for its player (alpha.4 never aimed it: negative control)", SightAimFacts);
        Run("NVS.02 sustained sight contact + recognition gates: Player_Is_Seen above / below per player (Seen Arg, Eng.Vert swapped with the context; alpha.4 shared flag as negative control)", SightRecognition);
        Run("NVS.03 hearing -> sight transition for either player, a heard P1 never masks a seen P2", HearToSight);
        Run("NVS.04 both players visible to one resident: one decision maker, the simulating PC's own ray re-aimed at its player after a remote context", BothVisible);
        Run("NVS.05 target selection / switching symmetric for P1 and P2 (mirrored scenario)", SelectionSymmetry);
        Run("NVS.06 attack / escape / police decisions stay the original AI's (no forced reaction, no invented value)", NoForcedReactions);
        Run("NVS.07 police-call timing: original timers untouched, bounded timestamped lifecycle per NPC / player / life", CallTimeline);
        Run("NVS.08 respawn / life-ID isolation of contacts and timelines", LifeIsolation);
        Run("NVS.09 region authority handover: observer aim independent of the lease, measured fallback, contact refresh", HandoverSight);
        Run("NVS.10 independent police and the wanted seat interlock untouched (log-only additions)", PoliceUntouched);
        Run("NVS.11 NPCPAR hearing parity kept (vertical swap nested in the hearing swap, second pass model)", HearingKept);
        Run("NVS.12 traffic adapter untouched", TrafficUntouched);
        Run("NVS.13 versions: protocol 70 / mod 0.1.0-alpha.5", NpcVisVersions);
        Run("QA3S.01 tri-state occupants: unknown blocks new seating but never evicts, confirmed pursuit releases (host fleet, every source combination)", SeatUnknown);
        Run("QA3S.02 holder standstill gate, stop pick, 10 Hz stop stream, release timeline (production path + EVP / Activate_Chase IL)", SeatRelease);
        Run("QA3S.03 driver lease retried until committed, entry while the record synchronizes, voluntary exit while waiting, event-driven wanted edge", SeatPaths);
        Phase2();
        Phase4();
        Phase5();
        Phase6();
        Phase7();
        Phase7Shop();
        foreach (var c in _cases) Run(c.Key, c.Value);
        Console.WriteLine(_failed == 0 ? "W11.4 TESTS PASSED (" + _passed + ")" : "W11.4 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }
    static void Info(string s) { Console.WriteLine("      " + s); }

    // ---- helpers ----
    static Dictionary<string, TypeDefinition> Types()
    {
        if (_types != null) return _types;
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
        var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(_managed);
        var asm = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = res });
        _types = new Dictionary<string, TypeDefinition>();
        foreach (var t in asm.MainModule.GetTypes()) _types[t.FullName] = t;
        return _types;
    }
    static List<Instruction> Body(TypeDefinition t, string m) { return t.Methods.First(x => x.Name == m && x.HasBody).Body.Instructions.ToList(); }
    static List<Instruction> Body(string t, string m) { return Body(Types()[t], m); }
    static bool IsCall(Instruction i, string name) { var r = i.Operand as MethodReference; return r != null && r.Name == name; }
    static bool IsField(Instruction i, string name) { var r = i.Operand as FieldReference; return r != null && r.Name == name; }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        if (Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "src"))) return Directory.GetCurrentDirectory();
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
    static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal); if (i < 0) throw new Exception("not found: " + signature);
        int b = src.IndexOf('{', i), depth = 0;
        for (int k = b; k < src.Length; k++) { if (src[k] == '{') depth++; else if (src[k] == '}' && --depth == 0) return src.Substring(i, k - i + 1); }
        throw new Exception("unbalanced: " + signature);
    }

    // field / method lookup through the original type hierarchy (AccessTools.Field / Method search declared + base types)
    static FieldDefinition FindField(TypeDefinition t, string name)
    {
        for (var c = t; c != null; c = Base(c)) { var f = c.Fields.FirstOrDefault(x => x.Name == name); if (f != null) return f; }
        return null;
    }
    static MethodDefinition FindMethod(TypeDefinition t, string name, int args)
    {
        for (var c = t; c != null; c = Base(c)) { var m = c.Methods.FirstOrDefault(x => x.Name == name && (args < 0 || x.Parameters.Count == args)); if (m != null) return m; }
        return null;
    }
    static TypeDefinition Base(TypeDefinition t) { try { return t.BaseType != null ? t.BaseType.Resolve() : null; } catch { return null; } }

    static readonly Dictionary<string, string> Prim = new Dictionary<string, string> { { "bool", "System.Boolean" }, { "float", "System.Single" }, { "int", "System.Int32" }, { "GameObject", "UnityEngine.GameObject" }, { "GameObject[]", "UnityEngine.GameObject[]" }, { "Transform", "UnityEngine.Transform" }, { "AudioSource", "UnityEngine.AudioSource" }, { "Animation", "UnityEngine.Animation" } };

    // Verifies every Fast.Getter / Fast.Setter / Fast.Call0 / AccessTools.Field / AccessTools.Method of the given source whose owner
    // variable is mapped. Returns the number of members checked.
    static int VerifyMembers(string src, Dictionary<string, string> owners, List<string> missing)
    {
        int n = 0;
        foreach (Match m in Regex.Matches(src, @"Fast\.(Getter|Setter)<([\w\[\]]+)>\((\w+), ""(\w+)""\)"))
        {
            string owner; if (!owners.TryGetValue(m.Groups[3].Value, out owner)) continue;
            var f = FindField(Types()[owner], m.Groups[4].Value); n++;
            if (f == null) { missing.Add(owner + "." + m.Groups[4].Value + " (field)"); continue; }
            string want; if (m.Groups[1].Value == "Setter" && Prim.TryGetValue(m.Groups[2].Value, out want) && f.FieldType.FullName != want) missing.Add(owner + "." + f.Name + " is " + f.FieldType.FullName + ", Setter<" + m.Groups[2].Value + "> would be null");
        }
        foreach (Match m in Regex.Matches(src, @"Fast\.Call0\((\w+), ""(\w+)""\)"))
        {
            string owner; if (!owners.TryGetValue(m.Groups[1].Value, out owner)) continue; n++;
            if (FindMethod(Types()[owner], m.Groups[2].Value, 0) == null) missing.Add(owner + "." + m.Groups[2].Value + "() (method)");
        }
        foreach (Match m in Regex.Matches(src, @"AccessTools\.Field\((\w+), ""(\w+)""\)"))
        {
            string owner; if (!owners.TryGetValue(m.Groups[1].Value, out owner)) continue; n++;
            if (FindField(Types()[owner], m.Groups[2].Value) == null) missing.Add(owner + "." + m.Groups[2].Value + " (field)");
        }
        foreach (Match m in Regex.Matches(src, @"AccessTools\.Method\((\w+), ""(\w+)"""))
        {
            string owner; if (!owners.TryGetValue(m.Groups[1].Value, out owner)) continue; n++;
            if (FindMethod(Types()[owner], m.Groups[2].Value, -1) == null) missing.Add(owner + "." + m.Groups[2].Value + " (method)");
        }
        return n;
    }

    // ================= Phase 1 =================
    sealed class FakeWorld { public object Enc = new object(); }
    sealed class FakeAdapter
    {
        public FakeWorld W; public bool Disposed, Hooked; public bool FailInit;
        public FakeAdapter(bool installInCtor) { if (installInCtor) Install(); }   // 0.38.3: NerPolice() -> InstallReplication -> W.Enc
        public void Install() { var enc = W.Enc; if (FailInit) throw new Exception("member missing"); Hooked = enc != null; }
        public void Dispose() { Disposed = true; Hooked = false; }
    }

    static void Lifecycle()
    {
        var world = new FakeWorld();
        var old = AdapterLifecycle.Start0383(() => new FakeAdapter(true), a => a.W = world);
        Expect(!old.Ok && old.Error is NullReferenceException, "0.38.3 order must reproduce the run's NRE ('Object reference not set to an instance of an object'), got " + (old.Error != null ? old.Error.GetType().Name : "none"));
        var now = AdapterLifecycle.Start(() => new FakeAdapter(false), a => a.W = world, a => a.Install(), a => a.Dispose());
        Expect(now.Ok && now.Adapter.Hooked && now.Stage == AdapterStage.Initialized, "construct -> attach -> initialize must start the adapter");
        var bad = AdapterLifecycle.Start(() => new FakeAdapter(false) { FailInit = true }, a => a.W = world, a => a.Install(), a => a.Dispose());
        Expect(!bad.Ok && bad.Stage == AdapterStage.Failed && bad.FailedAt == "initialize" && bad.Adapter.Disposed && !bad.Adapter.Hooked && bad.Error != null && bad.Error.StackTrace != null, "initialize failure must be rolled back with its exception (stack)");
        var nul = AdapterLifecycle.Start<FakeAdapter>(() => { throw new Exception("types not found"); }, a => a.W = world, a => a.Install(), a => a.Dispose());
        Expect(!nul.Ok && nul.FailedAt == "construct", "constructor failure reported");
        Info("0.38.3: " + old.Error.Message + " | now: " + now.Stage + " | init failure: " + bad.FailedAt + ", disposed " + bad.Adapter.Disposed);
    }

    static void ReadinessRules()
    {
        var all = new Readiness("police").Require("lifecycle", true).Require("replication", true);
        var p = new List<string>(); all.Problems(p);
        Expect(all.Ready && p.Count == 0, "all parts on = ready");
        var off = new Readiness("police").Require("lifecycle", true).Require("replication", false);
        off.Error = "NullReferenceException: Object reference not set to an instance of an object";
        p.Clear(); off.Problems(p);
        Expect(!off.Ready && p.Count == 1 && p.All(x => x.Contains("NullReferenceException")), "the 0.38.3 state must yield one problem per missing part with the error");
        var err = new Readiness("police").Require("replication", true); err.Error = "late failure"; p.Clear(); err.Problems(p);
        Expect(!err.Ready && p.Count == 1, "an install error with all parts on still fails");
        var none = new Readiness("x"); p.Clear(); none.Problems(p);
        Expect(!none.Ready && p.Count == 1, "a readiness without parts is not ready");
        Info(off.ToString());
    }

    static void PoliceInstallSource()
    {
        string pol = Src("Plugin", "NerPolice.cs"), rep = Src("Plugin", "NerPolice.Replication.cs"), world = Src("Plugin", "NerWorld.cs"), core = Src("Plugin", "NerCore.cs");
        string ctor = Method(pol, "public NerPolice()");
        Expect(!ctor.Contains("InstallReplication") && !Regex.IsMatch(ctor, @"\bW\."), "the constructor must not install replication or touch W (0.38.3 root cause)");
        string init = Method(pol, "public override void Initialize()");
        Expect(init.Contains("W == null") && init.Contains("new Harmony(\"com.ts2mp.multiplayer.w11police.replication\")") && init.Contains("InstallReplication(") && init.Contains("RollbackReplication()") && init.Contains("W.Log.Error("), "Initialize: attach check, own Harmony id, rollback and error with stack");
        string rb = Method(pol, "void RollbackReplication()");
        Expect(rb.Contains("_hr.UnpatchSelf()") && !pol.Contains("RemoteLifeEnded") && rb.Contains("_repOk = false"), "rollback unpatches and resets without remote subscriptions");
        string disp = Method(pol, "public override void Dispose()");
        Expect(disp.Contains("RollbackReplication()"), "Dispose releases the replication hooks");
        string ready = Method(pol, "public override Readiness Ready()");
        foreach (var part in new[] { "\"lifecycle\"", "\"replication\"" }) Expect(ready.Contains(part), "readiness part " + part);
        string inst = Method(rep, "void InstallReplication(");
        Expect(!Regex.IsMatch(inst, @"\b_h\.Patch\(") && Regex.Matches(inst, @"_hr\.Patch\(").Count >= 4, "every replication patch on the replication Harmony id");
        Expect(inst.Contains("throw new Exception") && inst.Contains("_repOk = true") && !rep.Contains("InstallPerception") && !rep.Contains("Adopt("), "no remote decision or adoption hooks");
        Expect(rep.Contains("ObserverOnly(go)") && rep.Contains("b.enabled = false; _raycastOff++") && rep.Contains("return !observed;"), "observer raycast and AI disabled");
        Expect(Regex.Matches(world, @"Add\(""(residents|pedestrians|traffic|police)"", \(\) => new Ner\w+\(\)\)").Count == 4 && world.Contains("AdapterLifecycle.Start(make, a => a.Attach(this), a => a.Initialize(), a => a.Dispose())"), "NerWorld starts every adapter through the lifecycle");
        Expect(Method(world, "internal bool SelfTest(").Contains("ReadinessProblems(problems)"), "SELFTEST asks every adapter's readiness");
        Expect(core.Contains("public virtual void Initialize()") && core.Contains("public virtual Readiness Ready()"), "adapter lifecycle stages");
        // no other adapter subscribes to world events or reads W in its constructor
        foreach (var f in new[] { "NerResidents.cs", "NerPedestrians.cs", "NerTraffic.cs" })
        {
            var s = Src("Plugin", f); var name = f.Replace(".cs", "");
            Expect(!Regex.IsMatch(Method(s, "public " + name + "()"), @"\bW\."), name + " constructor must not touch W");
        }
    }

    static void PoliceMembersIl()
    {
        var owners = new Dictionary<string, string> { { "copT", "PolicemanAI" }, { "carT", "CopCar" }, { "pmT", "Police_Manager" }, { "heliT", "HelicopterAI" }, { "miniT", "bl_MiniMapItem" }, { "invT", "Inventory" }, { "psT", "PlayerScript" }, { "gmT", "GameManager" } };
        var missing = new List<string>(); int n = 0;
        foreach (var f in new[] { "NerPolice.cs", "NerPolice.Replication.cs" }) n += VerifyMembers(Src("Plugin", f), owners, missing);
        // native decision fields retained as IL regression checks
        foreach (var b in new[] { "sirensWorking", "drivingToScene", "drivingAway", "driveAtPlayer", "policeManSpawn", "doorOpened", "sees_player", "enteredPossesion", "siren1" }) { n++; var f = FindField(Types()["CopCar"], b); if (f == null || f.FieldType.FullName != "System.Boolean") missing.Add("CopCar." + b + " bool"); }
        foreach (var b in new[] { "chase", "sees_player", "caught", "backToCar", "idling", "checkOutLocation", "seesPlayerChase" }) { n++; var f = FindField(Types()["PolicemanAI"], b); if (f == null || f.FieldType.FullName != "System.Boolean") missing.Add("PolicemanAI." + b + " bool"); }
        Expect(missing.Count == 0, "missing / mistyped original members: " + string.Join(", ", missing.ToArray()));
        Expect(n >= 60, "expected the complete member set, checked " + n);
        // native PS.transform sites remain local (NerContext.PsTranspiler: ldfld PS; callvirt get_transform)
        Func<string, string, int> sites = (t, m) => { var b = Body(t, m); int c = 0; for (int i = 1; i < b.Count; i++) if (b[i].OpCode == OpCodes.Callvirt && IsCall(b[i], "get_transform") && b[i - 1].OpCode == OpCodes.Ldfld && IsField(b[i - 1], "PS")) c++; return c; };
        int cop = sites("PolicemanAI", "Update"), car = sites("CopCar", "Update") + sites("CopCar", "GetClosestLeavePoint");
        Expect(cop > 0 && car > 0, "PS.transform sites: PolicemanAI.Update " + cop + ", CopCar " + car);
        Info(n + " original members verified; PS.transform sites officer " + cop + " car " + car);
    }
}
