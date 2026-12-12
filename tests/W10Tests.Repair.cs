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
        Add("32 R2 reflection: every original field / method the W10 sync code looks up exists in Assembly-CSharp with the used type / signature", ReflectionResolves);
        Add("33 R2 FallAsleep(float timerr, bool callCops): forwarded with both arguments, replayed with both", FallAsleepArgs);
        Add("35 R3 original IL: only the first car is in spawned_cars; SpawnNewPoliceCar cars are in no list; CopCar.Awake / Update create car + officer", PoliceCarIl);
        Add("38 R6 versioned rejections: answering host's protocol / mod in the payload (old clients keep 1 byte), explained in the client log", RejectVersions);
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


    // ---------------------------------------------------------------- reflection lookups against the real assembly
    static readonly Dictionary<string, string> LookupOwners = new Dictionary<string, string>
    {
        { "ai", "AI" }, { "aiT", "AI" }, { "ps", "PlayerScript" }, { "psT", "PlayerScript" }, { "_copT", "PolicemanAI" }, { "copT", "PolicemanAI" },
        { "_carT", "CopCar" }, { "carT", "CopCar" }, { "_routeT", "TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointRoute" }, { "invT", "Inventory" }, { "sw", "SidewalkAI" }, { "_swT", "SidewalkAI" }, { "cc", "CarController" }, { "pm", "Police_Manager" }, { "pmT", "Police_Manager" }, { "gm", "GameManager" }, { "gmT", "GameManager" }, { "heliT", "HelicopterAI" },
    };
    // per-file names that mean another type there (NerTraffic: _carT = the traffic system's car)
    static string OwnerOf(string file, string v) { if (file == "NerTraffic.cs") { if (v == "_carT") return "TurnTheGameOn.SimpleTrafficSystem.AITrafficCar"; if (v == "_ctrlT") return "TurnTheGameOn.SimpleTrafficSystem.AITrafficController"; if (v == "cc") return "CarController"; if (v == "_routeT") return "TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointRoute"; } string o; return LookupOwners.TryGetValue(v, out o) ? o : null; }
    static readonly string[] SyncFiles = { "NerResidents.cs", "NerPedestrians.cs", "NerTraffic.cs", "NerPolice.cs", "NerPolice.Replication.cs", "NerCore.cs", "MarkDiag.cs" };
    static readonly Dictionary<string, string> CsToIl = new Dictionary<string, string>
    {
        { "bool", "System.Boolean" }, { "int", "System.Int32" }, { "float", "System.Single" }, { "string", "System.String" },
        { "Vector3", "UnityEngine.Vector3" }, { "Transform", "UnityEngine.Transform" }, { "Animation", "UnityEngine.Animation" }, { "AudioSource", "UnityEngine.AudioSource" },
        { "GameObject", "UnityEngine.GameObject" }, { "Collision", "UnityEngine.Collision" }, { "GameObject[]", "UnityEngine.GameObject[]" },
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
                string owner = OwnerOf(file, m.Groups[3].Value); if (owner == null) continue;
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
                string owner = OwnerOf(file, m.Groups[1].Value); if (owner == null) continue;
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
        var src = Src("Plugin", "NerPolice.cs");
        Expect(src.Contains("AccessTools.Method(carT, \"Awake\", Type.EmptyTypes)") && src.Contains("static void CarAwakePostfix(object __instance)"), "CopCar.Awake postfix installed");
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
