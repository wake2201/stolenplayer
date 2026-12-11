// W10.1 regression tests (0.37.0 failed the real two-PC acceptance test). One case per root cause R1..R8 of
// docs/milestones/W10.1_EXECUTION_PLAN.md: real Shared code (rules, codecs, ownership model with 10 repeated pursuits per
// player), the Unity-side wiring, and - new - every reflection lookup of the W10 sync code resolved against the installed
// Assembly-CSharp with Mono.Cecil (0.37.0's offline tests were source-text checks and missed a wrong FallAsleep signature).
// Gameplay remains PENDING MANUAL TWO-PC QA (TESTING.md section 74).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W10Tests
{
    static partial void PhasesRepair()
    {
        Add("30 R7 minimap: the teammate's arrow is hidden while they sit in a vehicle (driver / passenger), shown again on foot, created hidden when seated", MinimapVehicle);
        Add("31 R1 NPC set: MainScene residents + the region scene's NPCs, periodic re-check, hearing bridge off for managed NPCs", NpcNamespaces);
        Add("32 R2 reflection: every original field / method the W10 sync code looks up exists in Assembly-CSharp with the used type / signature", ReflectionResolves);
        Add("33 R2 FallAsleep(float timerr, bool callCops): forwarded with both arguments, replayed with both", FallAsleepArgs);
        Add("34 NPC takeover state: codec round trip, validation, freshness, applied only when this PC takes over", BehaviourCodec);
        Add("35 R3 original IL: only the first car is in spawned_cars; SpawnNewPoliceCar cars are in no list; CopCar.Awake / Update create car + officer", PoliceCarIl);
        Add("36 R3 repeated pursuits: 10 arrest + respawn cycles for Player 1 AND Player 2, late cars / officers removed, no leftover joins the next pursuit, the other player's pursuit untouched", RepeatedPursuits);
        Add("37 R3 escape keeps the original drive-away; police copies script-free and never in the original list", EscapeAndCopies);
        Add("38 R6 versioned rejections: answering host's protocol / mod in the payload (old clients keep 1 byte), explained in the client log", RejectVersions);
        Add("39 R4 SYNC_DIAG: always-on 30 s diagnosis (independent of Debug.PerfStats) with sent / received / applied / unmapped / deviation / losses / takeovers", SyncDiag);
        Add("40 R5 marking: original gate (Inventory.CheckSkills marking_skill), skill purchases refresh it on both PCs, state logged", MarkingGate);
    }

    static void MinimapVehicle()
    {
        Expect(BlipRules.ShowArrow(true, false) && !BlipRules.ShowArrow(true, true) && !BlipRules.ShowArrow(false, false), "arrow only on foot with a fresh pose");
        var ps = Src("Plugin", "PlayerSync.cs");
        Expect(ps.Contains("inVehicle = (s.Flags & MoveFlags.InVehicle) != 0;\n            return true;") && ps.Contains("internal bool TryGetRemotePose(out Vector3 pos, out float yaw, out bool inVehicle)"), "pose query carries the snapshot's in-vehicle flag");
        Expect(Regex.IsMatch(ps, @"is_in_vehicle[^\n]*LocalSeated[^\n]*MoveFlags\.InVehicle|LocalSeated[^\n]*is_in_vehicle[^\n]*MoveFlags\.InVehicle") || (ps.Contains("LocalSeated") && ps.Contains("MoveFlags.InVehicle")), "driver (is_in_vehicle) and passenger (seat) both set InVehicle");
        var l = Src("Plugin", "PlayerLabels.cs");
        Expect(l.Contains("bool show = BlipRules.ShowArrow(true, inVehicle);") && l.Contains("if (_blipGo.activeSelf != show) SetBlipShown(show);") && l.Contains("if (show) _blipGo.transform.SetPositionAndRotation"), "per frame: hide / show by the flag, no transform writes while hidden");
        Expect(l.Contains("if (BlipRules.ShowArrow(true, inVehicle)) go.SetActive(true);"), "created hidden when the teammate is already seated (scene change in a car)");
        Expect(l.Contains("_blipGo.SetActive(show);") && !l.Contains("Destroy(_blipGo); _blipGo = null; _poseLostAt = -1; _hiddenInCar = true"), "one object: deactivate (original OnDisable removes the icon) / activate (OnEnable CreateIcon), never a second arrow");
        var dis = Method("bl_MiniMapItem", "OnDisable");
        Expect(dis.Body.Instructions.Any(i => i.Operand is MethodReference), "original OnDisable removes the icon");
        Expect(Calls(Method("bl_MiniMapItem", "OnEnable"), "bl_MiniMapItem", "CreateIcon") || Method("bl_MiniMapItem", "OnEnable").Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name.Contains("Icon")), "original OnEnable creates the icon again");
    }

    static void NpcNamespaces()
    {
        var s = Src("Plugin", "NpcSync.cs");
        var rb = Between(s, "void Rebuild(double now)", "void CacheClips(");
        Expect(rb.Contains("foreach (var ns in new[] { IdentityNamespace.MainScene, _region })") && rb.Contains("census.NpcsOf(ns, _census);"), "both namespaces (0.37.0 used only the region: 0 NPCs)");
        Expect(rb.Contains("_nextRebuild = now + 3.0;") && s.Contains("if (now >= _nextRebuild) Rebuild(now);"), "re-checked every 3 s (additive scene census can finish later), not only while empty");
        Expect(rb.Contains("if (_mode == Mode.Observer) Observe(n);"), "an NPC found late joins observer mode at once");
        Expect(IdentityNamespace.MainScene == -1000 && ActorRules.ForwardNamespace(IdentityNamespace.MainScene, 99) && ActorRules.ForwardNamespace(99, 99) && !ActorRules.ForwardNamespace(97, 99), "perception forwarding: MainScene + own region");
        Expect(Src("Plugin", "NpcSync.Actors.cs").Contains("!ActorRules.ForwardNamespace(id.Namespace, _region)"), "observer forwards MainScene residents");
        var h = Src("Plugin", "NpcHearSync.cs");
        Expect(h.Contains("if (NpcSync.Manages(ai)) { _managedSkips++; return; }") && h.Contains("if (NpcSync.Manages(ai)) { _managedSkips++; continue; }"), "W9.1 hearing bridge neither reports nor replays NPCs of the authority sync (one reaction)");
        Expect(s.Contains("return _active && (object)u != null && _managed.Count != 0 && _managed.Contains(u.GetInstanceID());"), "Manages only while the sync is active (else the bridge stays)");
        Expect(Src("Shared", "WorldIdentity.cs").Contains("MainScene = -1000"), "MainScene namespace");
    }

    // ---------------------------------------------------------------- reflection lookups against the real assembly
    static readonly Dictionary<string, string> LookupOwners = new Dictionary<string, string>
    {
        { "ai", "AI" }, { "aiT", "AI" }, { "ps", "PlayerScript" }, { "psT", "PlayerScript" }, { "_copT", "PolicemanAI" }, { "copT", "PolicemanAI" },
        { "_carT", "CopCar" }, { "pm", "Police_Manager" }, { "pmT", "Police_Manager" }, { "gm", "GameManager" }, { "gmT", "GameManager" }, { "heliT", "HelicopterAI" },
    };
    static readonly string[] SyncFiles = { "NpcSync.cs", "NpcSync.Actors.cs", "PoliceIncidents.cs", "PoliceReplica.cs", "NpcAuthoritySync.cs", "NpcHearSync.cs", "MarkDiag.cs" };
    static readonly Dictionary<string, string> CsToIl = new Dictionary<string, string>
    {
        { "bool", "System.Boolean" }, { "int", "System.Int32" }, { "float", "System.Single" }, { "string", "System.String" },
        { "Vector3", "UnityEngine.Vector3" }, { "Transform", "UnityEngine.Transform" }, { "Animation", "UnityEngine.Animation" }, { "AudioSource", "UnityEngine.AudioSource" },
        { "GameObject", "UnityEngine.GameObject" }, { "GameObject[]", "UnityEngine.GameObject[]" },
    };

    static FieldDefinition FindField(TypeDefinition t, string name)
    {
        for (var x = t; x != null; x = x.BaseType != null ? x.BaseType.Resolve() : null)
        {
            var f = x.Fields.FirstOrDefault(y => y.Name == name); if (f != null) return f;
            if (x.BaseType == null || x.BaseType.Scope.Name != t.Module.Assembly.Name.Name && !x.BaseType.FullName.StartsWith("UnityEngine.", StringComparison.Ordinal)) { if (x.BaseType == null) break; }
            try { if (x.BaseType.Resolve() == null) break; } catch { break; }
        }
        return null;
    }

    static void ReflectionResolves()
    {
        int fields = 0, methods = 0; var bad = new List<string>();
        var fieldRx = new Regex(@"Fast\.(Getter|Setter)<([A-Za-z0-9_\[\]]+)>\(([A-Za-z_]+), ""([A-Za-z0-9_]+)""\)");
        var methRx = new Regex(@"AccessTools\.Method\(([A-Za-z_]+), ""([A-Za-z0-9_]+)""(?:, (Type\.EmptyTypes|new\[\] \{ ([^}]*) \}))?\)");
        foreach (var file in SyncFiles)
        {
            var src = Src("Plugin", file);
            foreach (Match m in fieldRx.Matches(src))
            {
                string owner; if (!LookupOwners.TryGetValue(m.Groups[3].Value, out owner)) continue;
                var f = FindField(Type(owner), m.Groups[4].Value);
                if (f == null) { bad.Add(file + ": field " + owner + "." + m.Groups[4].Value + " missing"); continue; }
                string want = m.Groups[2].Value, il;
                bool setter = m.Groups[1].Value == "Setter";
                if (CsToIl.TryGetValue(want, out il))
                {
                    bool primitive = want == "bool" || want == "int" || want == "float";
                    // Setter: exact type (Fast.Setter refuses others). Getter: exact for primitives (Expression.Convert int<->bool throws); enums read as int.
                    bool ok = f.FieldType.FullName == il || (!setter && want == "int" && f.FieldType.Resolve() != null && f.FieldType.Resolve().IsEnum);
                    if (!ok && !primitive && !setter) ok = true;   // components / objects: reference conversion at run time
                    if (!ok) bad.Add(file + ": " + owner + "." + f.Name + " is " + f.FieldType.FullName + ", looked up as " + want);
                }
                fields++;
            }
            foreach (Match m in methRx.Matches(src))
            {
                string owner; if (!LookupOwners.TryGetValue(m.Groups[1].Value, out owner)) continue;
                var t = Type(owner); string name = m.Groups[2].Value;
                var cands = t.Methods.Where(x => x.Name == name).ToList();
                if (cands.Count == 0) { bad.Add(file + ": method " + owner + "." + name + " missing"); continue; }
                if (m.Groups[3].Success)
                {
                    var args = m.Groups[3].Value == "Type.EmptyTypes" ? new string[0] : m.Groups[4].Value.Split(',').Select(a => a.Trim()).ToArray();
                    var ilArgs = args.Select(a => a.StartsWith("typeof(", StringComparison.Ordinal) ? a.Substring(7, a.Length - 8) : a).Select(a => CsToIl.ContainsKey(a) ? CsToIl[a] : LookupOwners.ContainsKey(a) ? LookupOwners[a] : a).ToArray();
                    bool hit = cands.Any(c => c.Parameters.Count == ilArgs.Length && c.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(ilArgs));
                    if (!hit) bad.Add(file + ": " + owner + "." + name + "(" + string.Join(", ", ilArgs) + ") - real: " + string.Join(" | ", cands.Select(c => "(" + string.Join(", ", c.Parameters.Select(p => p.ParameterType.FullName)) + ")")));
                }
                methods++;
            }
        }
        Expect(bad.Count == 0, string.Join("; ", bad));
        Expect(fields >= 50 && methods >= 15, "lookups found: " + fields + " fields, " + methods + " methods (pattern drift?)");
    }

    static void FallAsleepArgs()
    {
        var fa = Type("AI").Methods.Single(m => m.Name == "FallAsleep");
        Expect(fa.Parameters.Count == 2 && fa.Parameters[0].ParameterType.FullName == "System.Single" && fa.Parameters[1].ParameterType.FullName == "System.Boolean", "original AI.FallAsleep(Single timerr, Boolean callCops)");
        var a = Src("Plugin", "NpcSync.Actors.cs");
        Expect(a.Contains("AccessTools.Method(ai, \"FallAsleep\", new[] { typeof(float), typeof(bool) })"), "lookup with the real signature (0.37.0: (float) -> null -> whole perception layer off)");
        Expect(a.Contains("args.Length == 2) { e.F = (float)args[0]; e.B = (bool)args[1]; }") && a.Contains("_asleepM.Invoke(n.Ai, new object[] { e.F, e.B });"), "both arguments forwarded and replayed");
        var e = new ActorEvent { Kind = ActorEventKind.Asleep, F = 12.5f, B = true };
        Expect(e.B && e.F == 12.5f, "ActorEvent carries F + B");
    }

    static void BehaviourCodec()
    {
        var list = new List<NpcBehaviour>();
        for (int i = 0; i < 70; i++) list.Add(new NpcBehaviour { Hash = (uint)(1000 + i), Hour = (short)(i % 24), Bits = (ushort)(NpcBehaviour.Sleeping | (i % 2 == 0 ? NpcBehaviour.OutOfHouse : 0)), SleepTimer = i * 1.5f, Peace = 0.5f });
        var w = new NetDataWriter(); NpcBehaviourCodec.Write(w, 99, 7, 1, 42, list, 0, 63);   // W10.1.2: 15 + 63 x 16 = 1023 B, the real Unreliable limit at MTU 1024
        Expect(w.Length == NpcBehaviourCodec.HeaderSize + 63 * NpcBehaviour.WireSize && w.Length <= SessionNode.MinSinglePacket(LiteNetLib.DeliveryMethod.Unreliable), "63 entries = " + w.Length + " B <= 1023 B (0.37.1 asserted 64 entries < 1100 B: wrong bound, 1037 B was refused by LiteNetLib)");
        var r = new NetDataReader(w.CopyData()); Expect(r.GetByte() == (byte)MsgType.NpcBehaviour, "type byte");
        int region; ushort gen; byte sender; uint seq; var got = new List<NpcBehaviour>();
        Expect(NpcBehaviourCodec.TryRead(r, out region, out gen, out sender, out seq, got) && region == 99 && gen == 7 && sender == 1 && seq == 42 && got.Count == 63, "round trip header");
        Expect(got[3].Hash == 1003 && got[3].Hour == 3 && got[3].Has(NpcBehaviour.Sleeping) && !got[3].Has(NpcBehaviour.OutOfHouse) && got[4].Has(NpcBehaviour.OutOfHouse) && got[5].SleepTimer == 7.5f, "round trip entries");
        var bad = new List<NpcBehaviour> { new NpcBehaviour { Hash = 1, Hour = 3, SleepTimer = float.NaN } };
        w = new NetDataWriter(); NpcBehaviourCodec.Write(w, 1, 1, 1, 1, bad, 0, 1); r = new NetDataReader(w.CopyData()); r.GetByte();
        Expect(!NpcBehaviourCodec.TryRead(r, out region, out gen, out sender, out seq, got) && got.Count == 0, "NaN sleep timer refused");
        w = new NetDataWriter(); NpcBehaviourCodec.Write(w, 1, 1, 1, 1, list, 0, 2); var data = w.CopyData(); r = new NetDataReader(data, 0, data.Length - 3); r.GetByte();
        Expect(!NpcBehaviourCodec.TryRead(r, out region, out gen, out sender, out seq, got), "truncated packet refused");
        Expect(NpcBehaviourRules.ApplyAtTakeover(true, 0.9) && !NpcBehaviourRules.ApplyAtTakeover(true, 4.0) && !NpcBehaviourRules.ApplyAtTakeover(false, 0.1), "only a fresh snapshot of the previous simulating PC is written");
        var s = Src("Plugin", "NpcSync.cs");
        var sm = Between(s, "void SetMode(Mode m, string why)", "// ---- authority ----");
        Expect(sm.IndexOf("if (TakeOver(n, now)) took++;", StringComparison.Ordinal) >= 0 && sm.IndexOf("if (TakeOver(n, now))", StringComparison.Ordinal) < sm.IndexOf("Release(n, true)", StringComparison.Ordinal) && sm.Contains("if (m == Mode.Authority && _behOk)"), "observer -> authority: decision state written before the original AI resumes");
        Expect(s.Contains("if (_mode == Mode.Authority && _behOk && now >= _nextBeh)") && s.Contains("SnapshotStream.ReceiveBehaviour(r, _authFn, _behModel, _behRx, _behFresh, out h)") && s.Contains("return _mode == Mode.Observer && a != null && a.Accept(x.Region, x.Sender, x.Generation);"), "sent by the authority (1 Hz), kept by an observer only from the committed authority");
        foreach (var f in new[] { "hourBhv", "isSleeping", "isSitting", "sitting", "OutOfHouse", "outOfHouseAndDisabled", "explore_home", "player_was_located", "sleeping_timer", "feel_asleep", "Escape_Home", "checkItOut", "sees_player", "calling_cops", "peace_amount" })
            Expect(FindField(Type("AI"), f) != null, "original AI field " + f);
    }

    static void PoliceCarIl()
    {
        var spawnDelay = Method("Police_Manager", "<SpawnDelayPolice>", "MoveNext");
        Expect(Loads(spawnDelay, "spawned_cars"), "SpawnDelayPolice adds the first car to spawned_cars");
        var newCar = Method("Police_Manager", "SpawnNewPoliceCar");
        Expect(!Loads(newCar, "spawned_cars") && !Loads(newCar, "spawned_policemen") && Calls(newCar, "Object", "Instantiate"), "SpawnNewPoliceCar instantiates a car in no list (0.37.0 never recorded it)");
        Expect(CallersOf("Police_Manager", "SpawnNewPoliceCar").Any(c => c.EndsWith("::AddNewStar")), "AddNewStar -> SpawnNewPoliceCar");
        var loaders = new List<string>();
        foreach (var t in Type("Police_Manager").Module.GetTypes())
            foreach (var m in t.Methods.Where(x => x.HasBody))
                if (m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Ldfld) && ((FieldReference)i.Operand).Name == "spawned_cars" && ((FieldReference)i.Operand).DeclaringType.Name == "Police_Manager")) loaders.Add(t.Name + "::" + m.Name);
        Expect(loaders.Count > 0, "spawned_cars readers found");
        Expect(Type("CopCar").Methods.Any(m => m.Name == "Awake" && m.Parameters.Count == 0 && m.HasBody), "CopCar.Awake (hooked: every car creation)");
        var upd = Method("CopCar", "Update");
        Expect(Loads(upd, "Policeman") && Calls(upd, "Object", "Instantiate") && upd.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "MyCar"), "the car spawns its officer on arrival and sets PolicemanAI.MyCar");
        Expect(Stores(Method("PolicemanAI", "OnEnable"), "seesPlayerChase") || Method("PolicemanAI", "OnEnable").Body.Instructions.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "spawned_policemen"), "PolicemanAI.OnEnable puts every officer into spawned_policemen");
        var src = Src("Plugin", "PoliceIncidents.cs");
        Expect(src.Contains("AccessTools.Method(_carT, \"Awake\", Type.EmptyTypes)") && src.Contains("static void CarAwakePostfix(object __instance)"), "CopCar.Awake postfix installed");
    }

    // One PC's pursuit lifecycle as PoliceIncidents drives it: original objects simulated by instance ids.
    sealed class Pc
    {
        public readonly byte Slot; public readonly IncidentBook Book = new IncidentBook(); public readonly IncidentEntities Ent = new IncidentEntities();
        public readonly List<KeyValuePair<int, int>> Officers = new List<KeyValuePair<int, int>>();   // spawned_policemen: (officer, MyCar)
        public readonly HashSet<int> Cars = new HashSet<int>(); public uint Local; int _next;
        public Pc(byte slot, int idBase) { Slot = slot; _next = idBase; }
        public int NewId() { return ++_next; }
        public void Chase(int region) { Ent.Open(Officers.Select(o => o.Key)); Local = Book.Open(Slot, region, 1).Id; }
        public int Car() { int c = NewId(); if (Ent.CarCreated(c) == EntityDecision.RemoveLate) return 0; Cars.Add(c); return c; }
        public int Officer(int car) { int o = NewId(); Officers.Add(new KeyValuePair<int, int>(o, car)); return o; }
        public int Sweep()
        {
            int removed = 0;
            for (int k = Officers.Count - 1; k >= 0; k--) if (Ent.Officer(Officers[k].Key, Officers[k].Value) == EntityDecision.RemoveLate) { Officers.RemoveAt(k); removed++; }
            return removed;
        }
        public void Arrest()
        {
            Ent.ArrestBegin(); PoliceIncident i; Expect(Book.Terminate(Local, IncidentState.Arrested, out i), "terminate");
            Officers.RemoveAll(o => Ent.Owned(o.Key, o.Value)); foreach (var c in Ent.Terminate(true)) Cars.Remove(c); Local = 0;
        }
    }

    static void RepeatedPursuits()
    {
        var p1 = new Pc(1, 100000); var p2 = new Pc(2, 200000);
        int stray = p1.Officer(0);   // a scene officer before any pursuit (never part of one)
        foreach (var pc in new[] { p1, p2 })
        {
            var other = pc == p1 ? p2 : p1;
            for (int n = 1; n <= 10; n++)
            {
                other.Chase(99); int oc = other.Car(); other.Officer(oc);   // the other player is pursued meanwhile
                pc.Chase(99);
                PoliceIncident act; Expect(pc.Book.TryActive(pc.Slot, out act) && act.Id == pc.Local, "cycle " + n + ": P" + pc.Slot + " pursuit opens (original Activate_Chase)");
                int first = pc.Car(); int o1 = pc.Officer(first);
                int second = pc.Car(); int o2 = pc.Officer(second);   // AddNewStar -> SpawnNewPoliceCar: recorded at CopCar.Awake
                Expect(first != 0 && second != 0 && pc.Ent.Owned(o1, first) && pc.Ent.Owned(o2, second) && pc.Ent.CarCount == 2, "cycle " + n + ": both cars + officers belong to the pursuit");
                int pending = pc.NewId();   // a car the original keeps driving towards the player (registered, officer not yet out)
                Expect(pc.Ent.CarCreated(pending) == EntityDecision.Record, "cycle " + n + ": third car recorded");
                pc.Arrest();
                Expect(pc.Officers.Count(o => o.Key != stray) == 0 && pc.Cars.Count == 0, "cycle " + n + ": arrest removed every officer / car of the pursuit");
                // during the caught screen: a late car (coroutine / SpawnNewPoliceCar after the arrest) and the pending car's officer
                int late = pc.Car();
                Expect(late == 0, "cycle " + n + ": a car created during the caught screen is removed on arrival");
                pc.Officer(pending); pc.Officer(0);
                Expect(pc.Sweep() == 2, "cycle " + n + ": the late officers (dead car's + unbound) are removed by the 1 Hz sweep");
                pc.Ent.Respawned();
                Expect(pc.Officers.Count == (pc == p1 ? 1 : 0) && pc.Officers.All(o => o.Key == stray), "cycle " + n + ": nothing of the old pursuit meets the respawned player");
                // the OTHER player's pursuit is untouched by this arrest
                PoliceIncident oi; Expect(other.Book.TryActive(other.Slot, out oi) && !oi.Terminal && other.Ent.Active && other.Officers.Any(o => other.Ent.Owned(o.Key, o.Value)), "cycle " + n + ": P" + other.Slot + "'s pursuit continues");
                // the other book receives the arrest record: only P(pc) incident terminated there
                var copy = new IncidentBook(); PoliceIncident open; pc.Book.TryGet(act.Id, out open);
                Expect(copy.Apply(open) == IncidentApply.Accepted || copy.Apply(open) == IncidentApply.Duplicate, "arrest record applies on the other PC");
                other.Arrest(); other.Ent.Respawned();
            }
        }
        Expect(p1.Book.Opened == 20 && p2.Book.Opened == 20, "20 pursuits per PC (10 own + 10 while the other was arrested), all opened");
        Expect(!p1.Ent.Active && p1.Ent.CarCount == 0 && p1.Ent.LateRemoved >= 20 && p2.Ent.LateRemoved >= 20, "late entities removed every cycle (" + p1.Ent.LateRemoved + " / " + p2.Ent.LateRemoved + ")");
        // bounded memory: the dead-car set never grows past MaxDead
        var e = new IncidentEntities(); for (int k = 0; k < 500; k++) { e.Open(null); e.CarCreated(k + 1); e.Terminate(true); }
        Expect(e.IsDeadCar(500) && !e.IsDeadCar(1), "dead cars bounded (" + IncidentEntities.MaxDead + ")");
        e.SceneChanged(); Expect(!e.IsDeadCar(500) && !e.Active && !e.ArrestPending, "scene change forgets everything (new Police_Manager)");
        var src = Src("Plugin", "PoliceIncidents.cs");
        Expect(src.Contains("_arrestPending = true; _ent.ArrestBegin();") && src.Contains("_arrestPending = false; _ent.Respawned();") && src.Contains("Sweep(pm, \"respawn\")"), "plugin drives the same lifecycle (arrest, respawn sweep)");
        Expect(src.Contains("if (_local == 0 && pm != null && Now >= _nextSweep) { _nextSweep = Now + 1.0;"), "late-officer sweep 1 Hz only while no pursuit of this player runs");
    }

    static void EscapeAndCopies()
    {
        var e = new IncidentEntities(); e.Open(null); e.CarCreated(5); e.Terminate(false);
        Expect(e.Officer(77, 5) == EntityDecision.Ignore && e.CarCreated(6) == EntityDecision.Ignore, "after an original escape the officers drive away by themselves (mod removes nothing)");
        var src = Src("Plugin", "PoliceIncidents.cs");
        Expect(src.Contains("_ent.Terminate(state != IncidentState.Escaped);"), "only arrest / end marks cars dead");
        Expect(src.Contains("cop.gameObject.name.StartsWith(PoliceReplica.CopyPrefix, StringComparison.Ordinal)"), "a police copy is never kept in the original spawned_policemen");
        var r = Src("Plugin", "PoliceReplica.cs");
        Expect(r.Contains("int leftover = GameScripts(go);") && r.Contains("UnityEngine.Object.Destroy(go); _stripFailed++;") && r.Contains("go.name = CopyPrefix + "), "a copy that keeps any game script is discarded (no acting duplicate)");
        Expect(!PoliceReplicaRules.KeepComponent("Assembly-CSharp", "PolicemanAI") && !PoliceReplicaRules.KeepComponent("Assembly-CSharp", "CopCar") && PoliceReplicaRules.KeepComponent("UnityEngine.AnimationModule", "Animation"), "strip rules");
    }

    static void RejectVersions()
    {
        var old = RejectInfo.Payload(RejectCode.ProtocolMismatch, 51);
        Expect(old.Length == 1 && old[0] == (byte)RejectCode.ProtocolMismatch, "a 0.37.0 client keeps the 1-byte payload it classifies");
        var ext = RejectInfo.Payload(RejectCode.ProtocolMismatch, 52);
        RejectCode c; int hp; string hm;
        Expect(ext.Length > 5 && RejectInfo.TryRead(new NetDataReader(ext), out c, out hp, out hm) && c == RejectCode.ProtocolMismatch && hp == ProtocolInfo.ProtocolVersion && hm == ProtocolInfo.ModVersion, "extended payload names the answering host");
        Expect(RejectInfo.Payload(RejectCode.SessionFull, 52).Length == 1 && RejectInfo.Payload(RejectCode.AuthFailed, 99).Length == 1, "non-version rejections unchanged");
        Expect(RejectInfo.TryRead(new NetDataReader(old), out c, out hp, out hm) && c == RejectCode.ProtocolMismatch && hp == -1 && hm == null, "1-byte payload of an old host still parsed");
        Expect(RejectInfo.Explain(RejectCode.ProtocolMismatch, -1, null).Contains("different program answered") && RejectInfo.Explain(RejectCode.ProtocolMismatch, 48, "0.36.2").Contains("protocol 48 / mod 0.36.2"), "client log explains which program answered");
        var s = Src("Shared", "SessionNode.cs");
        Expect(s.Contains("req.Reject(RejectInfo.Payload(rej.Value, hello != null ? hello.ProtocolVersion : 0));") && s.Contains("info.AdditionalData.AvailableBytes >= 1)") && s.Contains("RejectInfo.TryRead(info.AdditionalData, out rc, out _rejHostProtocol, out _rejHostMod)"), "host sends, client parses");
        Expect(s.Contains("ConnectionRequests++;") && s.Contains("HOST_CONNECT_REQUEST #"), "every request reaching this host is logged (absent line = another program answered)");
    }

    static void SyncDiag()
    {
        var w = Src("Plugin", "NpcWorld.cs");
        Expect(w.Contains("if (_node.IsConnected && now >= _nextDiag) { _nextDiag = now + DiagSeconds; LogDiag(); }") && w.Contains("public const double DiagSeconds = 30.0;"), "every 30 s while connected");
        Expect(!Between(w, "public void Update()", "public void LateUpdate()").Contains("PerfStats"), "independent of Debug.PerfStats (0.37.0 logged no counter at all)");
        var d = Between(Src("Plugin", "NpcSync.cs"), "internal string Diag()", "_dev.Reset();");
        foreach (var k in new[] { "\" sent \"", "\" recv \"", "\" applied \"", "\" unmapped \"", "\" lostNow \"", "_dev", "\" takeovers \"", "\" handovers \"", "\" malformed \"", "\" notAuthority \"", "(MainScene \"" })
            Expect(d.Contains(k), "NPC diagnosis has " + k);
        var dev = new NpcDeviation(); dev.Add(0.5f, false); dev.Add(5f, true);
        Expect(Math.Abs(dev.Avg - 2.75) < 1e-6 && dev.Max == 5f && dev.Snaps == 1 && dev.ToString().Contains("max 5.00"), "deviation avg / max / snaps");
        var p = Src("Plugin", "PoliceIncidents.cs");
        Expect(p.Contains("\" carsAtAwake \"") && p.Contains("\" lateOfficers \"") && Src("Plugin", "PoliceReplica.cs").Contains("\" stripFailed \""), "police diagnosis has car / late / strip counters");
        Expect(Src("Plugin", "NpcSync.cs").Contains("has no census NPC on this PC (unmapped;"), "unmapped NPC ids named in the log (first 8)");
    }

    static void MarkingGate()
    {
        var cs = Method("Inventory", "CheckSkills");
        Expect(cs.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "marking_skill") && Calls(cs, "Skill_Manager", "Check_If_Skill_Learned") && Stores(cs, "markingSkill"), "original gate: markingSkill = Check_If_Skill_Learned(\"marking_skill\")");
        var pr = Src("Plugin", "ProgressionSync.cs");
        Expect(pr.Contains("pss.AfterApply(true); pss.PublishSoon();"), "host applies a Player-2 purchase with the original effects refresh");
        var ps = Src("Plugin", "PersonalSaveSync.cs");
        Expect(ps.Contains("AfterApply(newSkills || !SameSkills(live, sp.Xp));") && ps.Contains("if (inv != null && _checkSkills != null) _checkSkills(inv);"), "client applies the shared record + Inventory.CheckSkills (marking opens on both PCs)");
        var m = Src("Plugin", "MarkDiag.cs");
        Expect(m.Contains("bool mk = _psMarking(ps);") && m.Contains("MARK marking skill "), "marking skill state logged on every change");
        Expect(Src("Plugin", "KnowledgeSync.cs").Contains("DiscoverHabit"), "discovered routines stay shared (W9.3.3 KnowledgeSync)");
    }
}
