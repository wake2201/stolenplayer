// W11.4 phase 5 tests: the teammate's sleeping gas (original Gas_Prefab + SleepGasCloud on the other PC, per-player respirator) and
// the NPC equipment on the observing copy (bat = AI.armed_weapon; taser / pepper spray bridges of W11.2 / W11.3 / phase 6).
// 0.38.3: SleepingGas / SleepGasCloud existed only on the gassing PC - the teammate saw no gas, its PC's NPCs never inhaled, and a
// player standing in the teammate's cloud was never affected; an armed resident showed the bat only on its simulator.
using System;
using System.Collections.Generic;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W114Tests
{
    static void Phase5()
    {
        Run("P5.01 gas wire (MsgType 47): state + cloud round trip, bounded range, malformed / non-finite / bad slot refused", GasWire);
        Run("P5.02 gas rules: only the teammate's message in THIS PC's region, newest state wins (wrap-safe), tool sensor never touches an observed NPC copy or out-of-range NPCs; 0.38.3 had no receiver (negative control)", GasRulesTest);
        Run("P5.03 original IL (Cecil 1.27c): the cloud gasses the 'Player' object of its PC, police WearMask, detectors; the respirator zeroes ONLY its own player's inhaled_gas; the tool sets AI.is_inhaling_gas + TriggerAlarm; Release instantiates Gas_Prefab; Update instantiates gas_fog_prefab", GasIl);
        Run("P5.04 production: GasSync binds the original members (verified), patches SleepGasCloud.Start on its own Harmony id with rollback, sends only own-tool clouds, makes replica clouds from the original prefab, skips observed NPCs; plugin wiring", GasProductionScan);
        Run("P5.05 NPC equipment: AI.armed_weapon (bat) is visual + threat only in 1.27c (AI.Update calls no damage on the player) - mirrored by NerResidentBits.Armed on the copy; taser / spray stay on their consequence bridges", ArmedResident);
    }

    static byte[] GasBytes(GasMessage m) { var w = new NetDataWriter(); m.Write(w); return w.CopyData(); }
    static bool GasRead(byte[] b, out GasMessage m) { var r = new NetDataReader(b); r.GetByte(); return GasMessage.TryRead(r, out m); }

    static void GasWire()
    {
        var s = new GasMessage { Kind = GasMessage.KindState, Slot = 2, Flags = GasMessage.Released, Region = 99, Seq = 65535, X = 10.5f, Y = -2f, Z = 300f, Fx = 0f, Fy = -0.6f, Fz = 0.8f, Range = 4.25f };
        var b = GasBytes(s); Expect(b[0] == 47 && b.Length == GasMessage.StateBytes, "state " + b.Length + " B");
        GasMessage x; Expect(GasRead(b, out x) && x.Kind == 1 && x.Slot == 2 && x.IsReleased && x.Region == 99 && x.Seq == 65535 && Math.Abs(x.Z - 300f) < 1e-3 && Math.Abs(x.Fz - 0.8f) < 1e-3 && Math.Abs(x.Range - 4.25f) < 0.01f, "state round trip");
        var c = new GasMessage { Kind = GasMessage.KindFog, Slot = 1, Region = 97, Seq = 3, X = 1, Y = 2, Z = 3 };
        b = GasBytes(c); Expect(b.Length == GasMessage.FogBytes && GasRead(b, out x) && x.Kind == 2 && x.Region == 97 && x.X == 1, "cloud round trip " + b.Length + " B");
        var big = s; big.Range = 1000f; Expect(GasRead(GasBytes(big), out x) && x.Range == GasRules.MaxRange, "range clamped on send");
        var bad = s; bad.Slot = 0; Expect(!GasRead(GasBytes(bad), out x), "slot 0 refused");
        bad = s; bad.X = float.NaN; Expect(!GasRead(GasBytes(bad), out x), "NaN refused");
        b = GasBytes(s); Expect(!GasRead(b.Take(b.Length - 3).ToArray(), out x), "truncated state refused");
        b = GasBytes(c); b[1] = 9; Expect(!GasRead(b, out x), "unknown kind refused");
        var off = s; off.Flags = GasMessage.Released | GasMessage.RanOut; Expect(GasRead(GasBytes(off), out x) && !x.IsReleased, "ran out = not released (SleepingGas.Update stops the particle)");
    }

    static void GasRulesTest()
    {
        var m = new GasMessage { Kind = GasMessage.KindState, Slot = 2, Region = 99, Seq = 10 };
        Expect(GasRules.Accept(m, 1, 99, 0, false), "teammate in my region");
        Expect(!GasRules.Accept(m, 2, 99, 0, false), "own echo refused");
        Expect(!GasRules.Accept(m, 1, 97, 0, false) && !GasRules.Accept(m, 1, int.MinValue, 0, false), "other region / no region refused");
        Expect(!GasRules.Accept(m, 1, 99, 10, true) && !GasRules.Accept(m, 1, 99, 11, true) && GasRules.Accept(m, 1, 99, 9, true), "newest state only");
        var w = m; w.Seq = 2; Expect(GasRules.Accept(w, 1, 99, 65530, true), "sequence wrap");
        var cloud = m; cloud.Kind = GasMessage.KindFog; cloud.Seq = 1; Expect(GasRules.Accept(cloud, 1, 99, 10, true), "clouds are events (reliable), never dropped as old");
        Expect(GasRules.ToolAffectsNpc(false, 3f, 4f, true), "simulated NPC in range inhales");
        Expect(!GasRules.ToolAffectsNpc(true, 3f, 4f, true), "observed copy follows its simulator");
        Expect(!GasRules.ToolAffectsNpc(false, 5f, 4f, true) && !GasRules.ToolAffectsNpc(false, 1f, 4f, false), "out of range / closed valve");
        // NEGATIVE CONTROL: 0.38.3 had no gas receiver at all (the message type did not exist)
        Expect(!Enum.GetNames(typeof(MsgType)).Any(n => n.Contains("Gas") && n != "PlayerGas"), "only PlayerGas");
        Expect((byte)MsgType.PlayerGas == 47, "MsgType 47 (0.38.3 ended at 46 NpcAlarm)");
    }

    static void GasIl()
    {
        var cloud = Body("SleepGasCloud", "Update");
        int player = cloud.FindIndex(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "Player");
        Expect(player > 0 && cloud.Skip(player).Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "inhaled_gas")), "cloud: 'Player' object inhales (this PC's own player)");
        Expect(cloud.Any(i => IsCall(i, "WearMask")) && cloud.Any(i => IsCall(i, "TriggerAlarm")) && cloud.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "is_inhaling_gas")), "cloud: police mask, detectors, NPCs");
        Expect(!cloud.Any(i => IsField(i, "respirator_on")), "the cloud itself does not read the respirator: protection happens in PlayerScript.Update of THAT player");
        var ps = Body("PlayerScript", "Update");
        int resp = ps.FindIndex(i => i.OpCode == OpCodes.Ldfld && IsField(i, "respirator_on") && i.Previous != null && i.Previous.OpCode == OpCodes.Ldarg_0 && i.Next.OpCode == OpCodes.Brfalse_S && i.Next.Next.Next.OpCode == OpCodes.Ldc_R4);
        Expect(resp > 0 && ps[resp + 4].OpCode == OpCodes.Stfld && IsField(ps[resp + 4], "inhaled_gas"), "respirator_on -> this player's inhaled_gas = 0 (independent protection)");
        Expect(ps.Any(i => IsCall(i, "CollapseFromGas")), "> 5 -> CollapseFromGas");
        var tool = Body("SleepingGas", "Update");
        Expect(tool.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "is_inhaling_gas")) && tool.Any(i => IsCall(i, "TriggerAlarm")) && tool.Any(i => IsField(i, "gas_fog_prefab")) && tool.Any(i => IsField(i, "SensorRange")), "tool sensor + fog spawn");
        Expect(Body("SleepingGas", "Release").Any(i => IsField(i, "Gas_Prefab")), "Release instantiates Gas_Prefab");
        Expect(Body("GasDetector", "TriggerAlarm").Any(i => IsField(i, "alarmOn")), "detector alarm latched (alarmOn)");
    }

    static void GasProductionScan()
    {
        var src = Src("Plugin", "GasSync.cs"); var missing = new List<string>();
        int n = VerifyMembers(src, new Dictionary<string, string> { { "_gasT", "SleepingGas" }, { "_cloudT", "SleepGasCloud" }, { "_aiT", "AI" }, { "_detT", "GasDetector" }, { "rsT", "SensorToolkit.RangeSensor" } }, missing);
        Expect(missing.Count == 0 && n >= 10, "members " + n + " missing " + string.Join(", ", missing));
        Expect(src.Contains("new Harmony(\"com.ts2mp.multiplayer.w114gas\")") && src.Contains("_h.UnpatchSelf()") && src.Contains("rolled back"), "own Harmony id + rollback");
        var post = Method(src, "static void CloudStartPost(object __instance)");
        Expect(post.Contains("_replicaClouds.Remove") && post.Contains("_wasReleased"), "replica clouds never echo; only own-tool clouds sent");
        var oc = Method(src, "void OnCloud(GasMessage m)");
        Expect(oc.Contains("_fogPrefab(tool)") && oc.Contains("_replicaClouds.Add"), "replica = original gas_fog_prefab");
        Expect(Method(src, "void ToolSensor()").Contains("NerWorld.IsObserved(ai)"), "observed copies skipped");
        var pl = Src("Plugin", "Plugin.cs");
        Expect(pl.Contains("_gas = new GasSync(node, log, _world)") && pl.Contains("_gas.Update()") && pl.Contains("Release(ref _gas, \"GAS\")"), "plugin wiring");
    }

    static void ArmedResident()
    {
        var ai = Body("AI", "Update");
        var calls = new HashSet<string>(ai.Select(i => i.Operand as MethodReference).Where(r => r != null && r.DeclaringType.Name == "PlayerScript").Select(r => r.Name));
        Expect(calls.SetEquals(new[] { "AlertNPCsOnPossesion", "Detection", "GetTazed", "PlaySpotted", "StartPoliceChase" }), "AI.Update -> PlayerScript: " + string.Join(", ", calls.ToArray()) + " (no melee damage path)");
        int aw = ai.FindIndex(i => i.OpCode == OpCodes.Ldfld && IsField(i, "armed_weapon"));
        Expect(aw > 0 && ai.Skip(aw).Take(8).Any(i => IsCall(i, "SetActive")), "armed_weapon.SetActive(true) at the surprise moment");
        Expect(NerResidentBits.Armed == 0x8000 && (NerResidentBits.Armed & (NerResidentBits.EscapeHome | NerResidentBits.SeesPlayer | NerResidentBits.CallingCops | NerResidentBits.Sitting | NerResidentBits.CheckItOut | NerResidentBits.Dog | NerResidentBits.OutDisabled | 0x00FF)) == 0, "free bit");
        var rs = Src("Plugin", "NerResidents.cs");
        Expect(rs.Contains("_armedWeapon = Fast.Getter<GameObject>(ai, \"armed_weapon\")") && rs.Contains("f |= NerResidentBits.Armed") && rs.Contains("aw.SetActive(armed)"), "simulator captures, observer applies");
        Expect(FindField(Types()["AI"], "armed_weapon").FieldType.FullName == "UnityEngine.GameObject", "AI.armed_weapon GameObject");
    }
}
