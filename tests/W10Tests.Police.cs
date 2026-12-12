// W10 tests, phases 3+ (partial of W10Tests.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W10Tests
{
    static partial void Phases3()
    {
        Add("06 police IL: per-PC Police_Manager pursuit, spawn coroutine, officer / car / helicopter registration, End_Chase escape path", PoliceIl);
        Add("07 incident book: one active incident per player, generations, idempotent termination, bounded memory", IncidentBookRules);
        Add("08 incident apply: reordered / delayed / duplicated packets never revive a terminated pursuit", IncidentApplyRules);
        Add("09 incident codec: round trip, exact size, malformed rejected", IncidentCodec);
        Add("10 arrest scenarios A-D + shared vehicle wanted rule (pure)", ArrestScenarios);
        Add("11 arrest glue: termination at the first GotCaught, same frame, removal only of the incident's entities, no delay", ArrestGlue);
        PhasesNpc();
    }

    static partial void PhasesNpc();

    static void PoliceIl()
    {
        var act = Method("Police_Manager", "Activate_Chase");
        Expect(Loads(act, "isPoliceChase") && Calls(act, "Police_Manager", "SpawnPoliceSimple"), "Activate_Chase guarded by isPoliceChase, spawns via SpawnPoliceSimple");
        Expect(Calls(Method("Police_Manager", "SpawnPoliceSimple"), "Police_Manager", "SpawnDelayPolice"), "SpawnPoliceSimple starts the SpawnDelayPolice coroutine");
        var step = Method("Police_Manager", "<SpawnDelayPolice>", "MoveNext");
        Expect(step != null && Calls(step, "Object", "Instantiate") && Loads(step, "spawned_cars") && Loads(step, "helicopter"), "delayed spawn instantiates the police car (spawned_cars) and the helicopter");
        Expect(Method("Police_Manager", "<PolicemanKilledResponse>", "MoveNext") != null, "PolicemanKilledResponse coroutine exists (gated too)");
        var en = Method("PolicemanAI", "OnEnable");
        Expect(Loads(en, "spawned_policemen") && Calls(en, "List`1", "Add"), "every PolicemanAI registers itself in spawned_policemen (scene officers too -> ownership by car / join time)");
        Expect(Loads(Method("PolicemanAI", "Update"), "MyCar") || Type("PolicemanAI").Fields.Any(f => f.Name == "MyCar"), "PolicemanAI.MyCar links officer and car");
        Expect(Calls(Method("Police_Manager", "SpawnNewPoliceCar"), "Object", "Instantiate") && Stores(Method("Police_Manager", "SpawnNewPoliceCar"), "spawnedHeli"), "star increase spawns a car / helicopter (spawnedHeli)");
        Expect(Type("HelicopterAI") != null && Type("HelicopterAI").Methods.Any(m => m.Name == "Start"), "HelicopterAI.Start (helicopter tracked on start; no list in the original)");
        var end = Method("Police_Manager", "End_Chase");
        Expect(Loads(end, "isPoliceChase") && Calls(end, "StoryManager", "CheckPoliceEscaped") && Calls(end, "DailyEventManager", "SetTodayAsBurglarDay"), "End_Chase = escape credit, guarded by isPoliceChase");
        var upd = Method("Police_Manager", "Update");
        Expect(Calls(upd, "Police_Manager", "End_Chase") && Loads(upd, "spawnedCopsAmount") && Loads(upd, "spawnedCarsCheckTimer"), "Update ends the chase 7 s after the last car (must not fire for an arrest)");
        var away = Method("CopCar", "DriveAway");
        Expect(Loads(away, "spawned_cars") && Calls(away, "Police_Manager", "One_Police_Less"), "original DriveAway unregisters the car and removes a star");
    }

    static void IncidentBookRules()
    {
        var b = new IncidentBook();
        var a = b.Open(1, 5, 1);
        Expect(a.Id == IncidentIds.Make(1, 1) && a.Generation == 1 && a.State == IncidentState.Active && IncidentIds.Slot(a.Id) == 1, "opened for slot 1");
        Expect(b.Open(1, 5, 2).Id == a.Id && b.Opened == 1, "never two active incidents for the same player");
        PoliceIncident c;
        Expect(b.Change(a.Id, 2, 1, 1, false, out c) && c.Generation == 2 && c.Stars == 2, "change increments the generation");
        Expect(!b.Change(a.Id, 2, 1, 1, false, out c), "unchanged summary: nothing to send");
        PoliceIncident t;
        Expect(b.Terminate(a.Id, IncidentState.Arrested, out t) && t.Generation == 3 && t.Officers == 0 && t.Cars == 0 && !t.Heli, "terminated: generation invalidated, entities zero");
        Expect(!b.Terminate(a.Id, IncidentState.Arrested, out t) && b.Terminated == 1, "termination idempotent");
        Expect(!b.Change(a.Id, 3, 1, 1, true, out c), "a terminated incident never changes again");
        PoliceIncident act; Expect(!b.TryActive(1, out act) && b.IsTerminated(a.Id), "no active incident after termination");
        var n = b.Open(1, 5, 1);
        Expect(n.Id != a.Id && IncidentIds.Seq(n.Id) == 2, "fresh pursuit after respawn = new incident id");
        var big = new IncidentBook();
        for (int i = 0; i < 200; i++) { var x = big.Open(1, 1, 1); PoliceIncident y; big.Terminate(x.Id, IncidentState.Escaped, out y); }
        var live = big.Open(2, 1, 1);
        for (int i = 0; i < 200; i++) { var x = big.Open(1, 1, 1); PoliceIncident y; big.Terminate(x.Id, IncidentState.Escaped, out y); }
        Expect(big.Count <= IncidentBook.MaxRemembered && big.TryActive(2, out act) && act.Id == live.Id, "bounded memory, the active incident is never forgotten");
    }

    static PoliceIncident Remote(byte slot, uint seq, ushort gen, IncidentState s, byte stars = 1)
    {
        return new PoliceIncident { Id = IncidentIds.Make(slot, seq), Target = slot, Region = 3, Generation = gen, Stars = stars, State = s };
    }

    static void IncidentApplyRules()
    {
        var b = new IncidentBook();
        Expect(b.Apply(Remote(2, 1, 1, IncidentState.Active)) == IncidentApply.Accepted, "remote open");
        Expect(b.Apply(Remote(2, 1, 1, IncidentState.Active)) == IncidentApply.Duplicate, "duplicate");
        Expect(b.Apply(Remote(2, 1, 3, IncidentState.Active, 2)) == IncidentApply.Accepted, "newer generation (a lost one skipped)");
        Expect(b.Apply(Remote(2, 1, 2, IncidentState.Active)) == IncidentApply.Stale, "delayed older generation rejected");
        Expect(b.Apply(Remote(2, 1, 4, IncidentState.Arrested)) == IncidentApply.Accepted && b.IsTerminated(IncidentIds.Make(2, 1)), "termination");
        Expect(b.Apply(Remote(2, 1, 5, IncidentState.Active)) == IncidentApply.AfterTermination, "late non-terminal packet never revives it");
        Expect(b.Apply(Remote(2, 1, 4, IncidentState.Arrested)) == IncidentApply.Duplicate, "duplicated termination");
        PoliceIncident a;
        Expect(!b.TryActive(2, out a), "nothing active for P2");
        // reordered: the termination of #1 lost / late, #2 (fresh pursuit) arrives first
        var r = new IncidentBook();
        r.Apply(Remote(2, 1, 1, IncidentState.Active));
        Expect(r.Apply(Remote(2, 2, 1, IncidentState.Active)) == IncidentApply.Accepted && r.TryActive(2, out a) && IncidentIds.Seq(a.Id) == 2, "newer incident supersedes the older");
        Expect(r.IsTerminated(IncidentIds.Make(2, 1)), "older ended locally");
        Expect(r.Apply(Remote(2, 1, 2, IncidentState.Active)) == IncidentApply.AfterTermination, "late packet of the older one refused");
        // a packet of the older incident arriving after the newer one opened (no record of the older yet)
        var o = new IncidentBook();
        o.Apply(Remote(2, 5, 1, IncidentState.Active));
        Expect(o.Apply(Remote(2, 4, 1, IncidentState.Active)) == IncidentApply.Stale && o.TryActive(2, out a) && IncidentIds.Seq(a.Id) == 5, "older sequence never replaces the active one");
        Expect(o.Apply(new PoliceIncident { Id = IncidentIds.Make(1, 1), Target = 2, Generation = 1, State = IncidentState.Active }) == IncidentApply.Invalid, "id / target mismatch invalid");
        Expect(o.DropSlot(2) == 1 && !o.TryActive(2, out a), "disconnect ends the remote incidents");
    }

    static void IncidentCodec()
    {
        var w = new NetDataWriter();
        var i = new PoliceIncident { Id = IncidentIds.Make(2, 77), Target = 2, Region = 9, Generation = 513, Stars = 3, Officers = 4, Cars = 2, Heli = true, State = IncidentState.Arrested };
        PoliceIncidentCodec.Write(w, i);
        Expect(w.Length == 1 + PoliceIncident.WireSize && PoliceIncident.WireSize == 16, "17 B per incident message");
        var r = new NetDataReader(w.CopyData());
        Expect(r.GetByte() == (byte)MsgType.PoliceIncident && (byte)MsgType.PoliceIncident == 24, "type 24");
        PoliceIncident o;
        Expect(PoliceIncidentCodec.TryRead(r, out o) && o.Id == i.Id && o.Target == 2 && o.Region == 9 && o.Generation == 513 && o.Stars == 3 && o.Officers == 4 && o.Cars == 2 && o.Heli && o.State == IncidentState.Arrested, "round trip");
        var bad = w.CopyData(); bad[bad.Length - 1] = 9;
        var rb = new NetDataReader(bad); rb.GetByte();
        Expect(!PoliceIncidentCodec.TryRead(rb, out o), "bad state rejected");
        var shortR = new NetDataReader(w.CopyData(), 0, w.Length - 1); shortR.GetByte();
        Expect(!PoliceIncidentCodec.TryRead(shortR, out o), "truncated rejected");
    }

    static void ArrestScenarios()
    {
        // each PC books its own incident (target) and the other's (remote)
        var p1 = new IncidentBook(); var p2 = new IncidentBook();
        Func<IncidentBook, IncidentBook, PoliceIncident, bool> relay = (from, to, x) => to.Apply(x) == IncidentApply.Accepted;
        // A: P1 arrested while P2 escapes later
        var i1 = p1.Open(1, 3, 2); relay(p1, p2, i1);
        var i2 = p2.Open(2, 3, 1); relay(p2, p1, i2);
        PoliceIncident t, a;
        p1.Terminate(i1.Id, PoliceRules.CaughtState(true), out t); relay(p1, p2, t);
        Expect(t.State == IncidentState.Arrested && p2.IsTerminated(i1.Id) && p2.TryActive(2, out a) && a.Id == i2.Id && p1.TryActive(2, out a), "A: only the arrested player's incident ends; the teammate's pursuit continues on both PCs");
        // B: both arrested
        p2.Terminate(i2.Id, IncidentState.Arrested, out t); relay(p2, p1, t);
        Expect(!p1.TryActive(1, out a) && !p1.TryActive(2, out a) && !p2.TryActive(1, out a) && !p2.TryActive(2, out a), "B: both incidents ended everywhere");
        // C: fresh pursuit after the respawn is new, the old one's late packets stay dead
        var n1 = p1.Open(1, 3, 1); relay(p1, p2, n1);
        Expect(n1.Id != i1.Id && p2.TryActive(1, out a) && a.Id == n1.Id && p2.Apply(Remote(1, 1, 2, IncidentState.Active)) == IncidentApply.AfterTermination, "C: new incident; old generation refused");
        // D: one escapes (original End_Chase) - nothing is removed by the mod, the incident ends as Escaped
        p1.Terminate(n1.Id, IncidentState.Escaped, out t); relay(p1, p2, t);
        Expect(t.State == IncidentState.Escaped && p2.IsTerminated(n1.Id), "D: escape ends the incident on both PCs");
        Expect(PoliceRules.CaughtState(false) == IncidentState.Ended, "death (not police) ends the incident too");
        Expect(PoliceRules.VehicleWanted(2, 1) == 2 && PoliceRules.VehicleWanted(0, 3) == 3 && PoliceRules.VehicleWanted(2, 2) == 2, "shared vehicle: highest of the occupants, never added");
        Expect(!PoliceRules.EndChaseAllowed(true) && PoliceRules.EndChaseAllowed(false), "no escape credit while the arrest is pending");
        Expect(PoliceRules.StepAllowed(4, 4) && !PoliceRules.StepAllowed(4, 5), "pending spawn of the old generation refused");
        Expect(PoliceRules.IncidentOfficer(true, true, false) && PoliceRules.IncidentOfficer(true, false, true) && !PoliceRules.IncidentOfficer(true, false, false) && !PoliceRules.IncidentOfficer(false, true, true), "only incident officers; scene / permanent officers kept");
    }

    static void ArrestGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        var begin = Between(d, "void OnCaughtBegin(object gm, int reason)", "void RememberPresentation");
        int dup = begin.IndexOf("_dupBegin = true;", StringComparison.Ordinal), call = begin.IndexOf("pol.OnCaught(reason, !DeathRules.IsDeath(reason))", StringComparison.Ordinal);
        Expect(dup > 0 && call > dup, "terminated once per episode (first GotCaught), not on duplicates");
        Expect(Between(d, "bool RespawnInPlace(", "void CollectPolice(").Contains("polR.OnRespawned()"), "pending arrest cleared by the respawn");
        Expect(d.Contains("static void CaughtPrefix(object __instance, int __0)"), "runs in the GotCaught prefix (before the caught screen / hardcore transition)");
        var p = Src("Plugin", "PoliceIncidents.cs");
        var end = Between(p, "void EndLocal(IncidentState state, bool remove, string why)", "void RemoveEntities(");
        int ep = end.IndexOf("_epoch++", StringComparison.Ordinal), rm = end.IndexOf("RemoveEntities(_pm", StringComparison.Ordinal), snd = end.IndexOf("Send(i);", StringComparison.Ordinal);
        Expect(ep > 0 && rm > ep && snd > rm, "order: invalidate generation, remove entities, replicate");
        var rem = Between(p, "void RemoveEntities(", "// ---- network ----");
        Expect(rem.Contains("if (!Owned(cop)) continue;") && rem.Contains("cops.RemoveAt(k); UnityEngine.Object.Destroy(cop.gameObject);") && rem.Contains("_pmSetAmount(pm, 0); _pmSetHeli(pm, false);"), "only incident officers; registries cleaned");
        Expect(!p.Contains("StartCoroutine") && !p.Contains("WaitForSeconds") && !p.Contains("Invoke(\"") && !p.Contains("RetireAfter"), "no delayed cleanup");
        Expect(p.Contains("if (!PoliceRules.EndChaseAllowed(p._arrestPending)) { p._endChaseRefused++; return false; }"), "End_Chase refused while the arrest is pending");
        Expect(p.Contains("if (i.Target == Slot) { _ownRejected++; return; }"), "only the target's PC is the source of its incident");
        Expect(p.Contains("DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable"), "incident messages reliable");
        Expect(!p.Contains("FindObjectsOfType"), "no scene search");
    }
}

static partial class W10Tests
{
    static partial void PhasesNpc()
    {
        Add("12 NPC authority choice (W10.3): first active player keeps the region, no reclaim, frozen owner hands over, all frozen keeps the owner, alone = owner, nobody = none", AuthorityChoice);
        Add("13 NPC authority record: generations on owner / epoch change only, hysteresis, stale sender / generation refused, codec", AuthorityRecord);
        Add("14 NPC authority glue: host-only commit, WOBJ membership, frozen = Paused / Down / Busy, no scene search", AuthorityGlue);
        PhasesSync();
    }

    static partial void PhasesSync();

    static byte Bit(params int[] s) { int b = 0; foreach (var x in s) b |= 1 << x; return (byte)b; }

    static void AuthorityChoice()
    {
        // W10.3: first active player keeps the region (0.37.2 "Player 1 first" superseded)
        var p2first = NpcAuthorityRules.NewArrivals(); p2first[2] = 1.0; p2first[1] = 5.0;
        var tie = NpcAuthorityRules.NewArrivals(); tie[1] = 3.0; tie[2] = 3.0;
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), 0, 0, p2first) == 2 && NpcAuthorityRules.Choose(Bit(1, 2), 0, 2, p2first) == 2, "both present and running: the one who came first (P2) keeps it");
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), 0, 0, tie) == 1, "exact tie (same host poll): lower slot");
        Expect(NpcAuthorityRules.Choose(Bit(2), 0, 1, null) == 2 && NpcAuthorityRules.Choose(Bit(1), 0, 2, null) == 1, "alone in the region = owner (different regions: each its own)");
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), Bit(1), 1, tie) == 2, "owner P1 paused / caught: Player 2 simulates");
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), 0, 2, tie) == 2, "former owner P1 runs again: no reclaim");
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), Bit(1, 2), 2, tie) == 2 && NpcAuthorityRules.Choose(Bit(1, 2), Bit(1, 2), 0, p2first) == 2, "everyone frozen: keep / earliest (never a handover to a paused PC)");
        Expect(NpcAuthorityRules.Choose(0, 0, 1, null) == 0, "nobody present: none");
        Expect(NpcAuthorityRules.Frozen(LifeBits.Paused) && NpcAuthorityRules.Frozen(LifeBits.Down) && NpcAuthorityRules.Frozen(LifeBits.Busy) && !NpcAuthorityRules.Frozen(LifeBits.Pursuit) && !NpcAuthorityRules.Frozen(LifeBits.None), "frozen bits");
    }

    static void AuthorityRecord()
    {
        NpcAuthorityRecord n, cur = default(NpcAuthorityRecord);
        Expect(NpcAuthorityRules.Next(cur, false, 7, 1, out n) && n.Generation == 1 && n.Owner == 1 && n.RegionEpoch == 7, "first record gen 1");
        Expect(!NpcAuthorityRules.Next(n, true, 7, 1, out cur), "unchanged: no commit");
        Expect(NpcAuthorityRules.Next(n, true, 7, 2, out cur) && cur.Generation == 2 && cur.Owner == 2, "owner change: gen + 1");
        Expect(NpcAuthorityRules.Next(cur, true, 8, 2, out n) && n.Generation == 3, "new region epoch: gen + 1");
        Expect(!NpcAuthorityRules.TransferNow(1, 2, true, 10.0, 10.5) && NpcAuthorityRules.TransferNow(1, 2, true, 10.0, 11.0), "hysteresis 1 s");
        Expect(NpcAuthorityRules.TransferNow(1, 2, false, 10.0, 10.0) && NpcAuthorityRules.TransferNow(0, 1, false, 0, 0), "vanished / no owner: at once");
        Expect(NpcAuthorityRules.Accept(n, true, 2, 3) && !NpcAuthorityRules.Accept(n, true, 1, 3) && !NpcAuthorityRules.Accept(n, true, 2, 2) && !NpcAuthorityRules.Accept(n, false, 2, 3), "only the committed owner with the committed generation");
        NpcAuthorityRecord p;
        Expect(NpcAuthorityRecord.TryParse(n.ToBytes(), out p) && p.Owner == 2 && p.Generation == 3 && p.RegionEpoch == 8 && n.ToBytes().Length == NpcAuthorityRecord.Size, "codec");
        Expect(!NpcAuthorityRecord.TryParse(new byte[] { 2, 0, 0, 0, 0, 1 }, out p) && !NpcAuthorityRecord.TryParse(new byte[] { 1, 0, 0, 0, 0, 9 }, out p), "bad version / slot rejected");
        Expect(WorldKeys.IsW9(NpcAuthorityRules.Key), "host commits through CommitW9 (w9 key)");
    }

    static void AuthorityGlue()
    {
        var a = Src("Plugin", "NpcAuthoritySync.cs");
        Expect(a.Contains("if (_host && now >= _next)") && a.Contains("_world.Host.CommitW9(region, NpcAuthorityRules.Key, next.ToBytes())"), "only the host commits");
        Expect(a.Contains("byte present = (byte)(rr.Members & ~rr.Away);") && a.Contains("ObjectStateRules.RegionKey"), "membership from the host-committed WOBJ region record");
        Expect(a.Contains("NpcAuthorityRules.Frozen((LifeBits)LifeSync.LocalBits)") && a.Contains("!_players.RemoteFresh || NpcAuthorityRules.Frozen(_players.RemoteLifeBits)"), "frozen from both PCs' life bits");
        Expect(!a.Contains("FindObjectsOfType") && !a.Contains("GetComponent"), "no scene search");
        var l = Src("Plugin", "LifeSync.cs");
        Expect(l.Contains("if (!down && Time.timeScale <= 0f) b |= (byte)LifeBits.Paused;") && l.Contains("if (!loaded || sleeping) b |= (byte)LifeBits.Busy;"), "pause / loading / sleep bits exist in the snapshot");
        Expect(Src("Plugin", "WorldCensus.cs").Contains("public Component Npc(int ns, uint hash)"), "stable NPC identities from the census (path hash, duplicates refused)");
    }
}

static partial class W10Tests
{
    static partial void PhasesSync()
    {
        Add("15 AI.Update IL: observer anchors (IL_257c presentation start / IL_278c behaviour resume), block is presentation only, no handlers", ObserverIl);
        Add("16 NPC state codec + rules: 24 B entries, change detection, yaw / clip hash, blend / snap, sequence filter", NpcStateCodecRules);
        Add("17 observer refusals: decision entry points exist (void), door / light triggers and personal marking kept", ObserverRefusals);
        Add("18 NPC sync glue: authority-only stream, owner + generation acceptance, WOBJ relock follows the W10 authority, handover teleport", NpcSyncGlue);
        PhasesLater();
    }

    static partial void PhasesLater();

    static void ObserverIl()
    {
        var u = Method("AI", "Update"); var ins = u.Body.Instructions.ToList();
        Expect(u.Body.ExceptionHandlers.All(h => h.TryStart.Offset > 0 && (h.HandlerEnd == null || h.HandlerEnd.Offset <= 0x257c || h.TryStart.Offset > 0x278c)), "no exception region at the method start or around IL_257c..IL_278c (inserted ret / branches stay outside any try)");
        var det = ins.Select((i, k) => new { i, k }).Where(x => x.i.OpCode == OpCodes.Ldfld && ((FieldReference)x.i.Operand).Name == "detectNPCDistance").Select(x => x.k).ToList();
        Expect(det.Count == 2, "detectNPCDistance read twice (first = presentation block start)");
        int start = det[0] - 13;
        Expect(ins[start].OpCode == OpCodes.Ldarg_0 && ins[start].Offset == 0x257c && ins[start + 4].OpCode == OpCodes.Ldfld && ((FieldReference)ins[start + 4].Operand).Name == "player", "start IL_257c: distance to AI.player");
        int size = ins.FindLastIndex(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "Size" && ((FieldReference)i.Operand).DeclaringType.Name == "bl_MiniMapItem");
        int end = size + 5;
        Expect(ins[end].OpCode == OpCodes.Ldarg_0 && ins[end].Offset == 0x278c && ((FieldReference)ins[end + 1].Operand).Name == "catchedPlayer" && ((FieldReference)ins[end - 3].Operand).Name == "exclamation_sprite", "end IL_278c: behaviour resumes at catchedPlayer");
        var allowed = new HashSet<string> { "get_transform", "get_position", "Distance", "PlaySpotted", "set_highlighted", "set_enabled", "get_deltaTime" };   // timeReset counter
        var calls = ins.Skip(start).Take(end - start).Where(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt).Select(i => ((MethodReference)i.Operand).Name).Distinct().ToList();
        Expect(calls.All(allowed.Contains), "presentation block calls only presentation: " + string.Join(",", calls.ToArray()));
        var stores = ins.Skip(start).Take(end - start).Where(i => i.OpCode == OpCodes.Stfld).Select(i => ((FieldReference)i.Operand).Name).Distinct().ToList();
        Expect(stores.All(s => s == "spotted" || s == "timeReset" || s == "Size"), "presentation block writes only spotted / timeReset / minimap size: " + string.Join(",", stores.ToArray()));
        Expect(ins.Skip(start).Take(end - start).All(i => !(i.Operand is Instruction) || (((Instruction)i.Operand).Offset >= 0x257c && ((Instruction)i.Operand).Offset <= 0x278c)), "no branch leaves the block");
    }

    static void NpcStateCodecRules()
    {
        var list = new List<NpcState>();
        for (int i = 0; i < 3; i++) list.Add(new NpcState { Hash = (uint)(100 + i), X = i, Y = 2.5f, Z = -7f, Yaw = NpcStateRules.Yaw(90f * i), Clip = NpcStateRules.ClipHash("walk"), Flags = (byte)(NpcState.Active | NpcState.Sitting), Peace = 77 });
        var w = new NetDataWriter(); NpcStateCodec.Write(w, 97, 5, 2, 9, list, 0, 3);
        Expect(w.Length == NpcStateCodec.HeaderSize + 3 * NpcState.WireSize && NpcState.WireSize == 24 && (byte)MsgType.NpcState == 25, "15 + 24 n bytes (W10.1.2 part header), type 25");
        var r = new NetDataReader(w.CopyData()); r.GetByte();
        int region; ushort gen; byte sender; uint seq; var rx = new List<NpcState>();
        Expect(NpcStateCodec.TryRead(r, out region, out gen, out sender, out seq, rx) && region == 97 && gen == 5 && sender == 2 && seq == 9 && rx.Count == 3 && rx[2].X == 2f && rx[1].Peace == 77 && rx[0].Has(NpcState.Sitting), "round trip");
        var bad = w.CopyData(); bad[bad.Length - 20] = 0; bad[bad.Length - 19] = 0; bad[bad.Length - 18] = 0xC0; bad[bad.Length - 17] = 0x7F;   // X = NaN of the 3rd entry
        var rb = new NetDataReader(bad); rb.GetByte();
        Expect(!NpcStateCodec.TryRead(rb, out region, out gen, out sender, out seq, rx) && rx.Count == 0, "NaN rejected");
        var a = list[0]; var b = a;
        Expect(!NpcStateRules.Changed(a, b), "unchanged");
        b.X += 0.03f; Expect(NpcStateRules.Changed(a, b), "moved > 2 cm");
        b = a; b.Yaw = (ushort)(a.Yaw + 50); Expect(!NpcStateRules.Changed(a, b), "yaw jitter ignored");
        b.Yaw = (ushort)(a.Yaw + 200); Expect(NpcStateRules.Changed(a, b), "turn sent");
        b = a; b.Clip = NpcStateRules.ClipHash("idle"); Expect(NpcStateRules.Changed(a, b), "clip change sent");
        Expect(Math.Abs(NpcStateRules.Degrees(NpcStateRules.Yaw(271.3f)) - 271.3f) < 0.01f && NpcStateRules.Yaw(-90f) == NpcStateRules.Yaw(270f), "yaw round trip / wrap");
        Expect(NpcStateRules.ClipHash(null) == 0 && NpcStateRules.ClipHash("walk") != 0 && NpcStateRules.ClipHash("walk") != NpcStateRules.ClipHash("Walk"), "clip hash");
        Expect(NpcStateRules.Blend(0.016f, 5f) == 1f && NpcStateRules.Blend(0.016f, 1f) > 0.1f && NpcStateRules.Blend(0.016f, 1f) < 0.2f && NpcStateRules.Blend(0f, 1f) == 0f, "blend: smooth, frame-rate based, snap > 4 m");
        var f = new NpcStreamFilter();
        Expect(f.Accept(1, 1, 1, 10) && f.Accept(1, 1, 1, 11) && !f.Accept(1, 1, 1, 11) && !f.Accept(1, 1, 1, 5) && f.Stale == 2, "duplicates / reordered refused");
        Expect(f.Accept(1, 2, 1, 1), "new generation restarts the sequence");
        Expect(f.Accept(1, 2, 1, 0xFFFFFFFE) == false && new NpcStreamFilter().Accept(1, 1, 1, 0xFFFFFFFF), "fresh filter");
        var g = new NpcStreamFilter(); g.Accept(1, 1, 1, 0xFFFFFFFF); Expect(g.Accept(1, 1, 1, 0), "sequence wrap");
    }

    static void ObserverRefusals()
    {
        var s = Src("Plugin", "NpcSync.cs");
        var names = Between(s, "internal static readonly string[] ObserverRefused =", "};");
        foreach (var n in new[] { "Player_Is_Seen", "Player_Lost", "Player_In_Hear_Range", "Player_Out_Hear_Range", "HeardSoundAction", "Discover_Breakin", "BrokenWindowCallCops", "EscapeHomeAndCallCops", "GuardAlert", "FallAsleep", "DogSmellMeat" })
        {
            Expect(names.Contains("\"" + n + "\""), n + " refused for observed AIs");
            var m = Type("AI").Methods.FirstOrDefault(x => x.Name == n);
            Expect(m != null && m.ReturnType.FullName == "System.Void", n + " exists in AI and returns void (prefix may skip it)");
        }
        foreach (var keep in new[] { "OnTriggerEnter", "OnTriggerExit", "SpotNPC", "DiscoverHabit", "OnEnable" }) Expect(!names.Contains("\"" + keep + "\""), keep + " kept on the observer");
        Expect(Calls(Method("AI", "OnTriggerEnter"), "Door", "OpenDoorNPC") && Calls(Method("AI", "OnTriggerEnter"), "Door", "ResetLock") && Calls(Method("AI", "OnTriggerEnter"), "AI", "Discover_Breakin"), "door use in OnTriggerEnter (ResetLock gated by WOBJ, break-in discovery refused)");
        Expect(Calls(Method("AI", "Discover_Breakin"), "PlayerScript", "Detection") && Calls(Method("AI", "Discover_Breakin"), "Police_Manager", "NewHouseCalled"), "break-in discovery calls police: authority only");
        Expect(s.Contains("var call = AccessTools.Method(ps, \"StartPoliceChase\", new[] { typeof(int), ai });") && s.Contains("static bool CallPrefix(object __1) { if (_routing || __1 == null || !Observed(__1)) return true;"), "police calls from an observed AI's coroutine refused");
    }

    static void NpcSyncGlue()
    {
        var s = Src("Plugin", "NpcSync.cs");
        Expect(s.Contains("if (_mode == Mode.Authority && now >= _nextSend)") && s.Contains("DeliveryMethod.Unreliable, SessionNode.ChannelState"), "only the authority streams, unreliable state channel");
        Expect(s.Contains("return _mode == Mode.Observer && a != null && a.Accept(x.Region, x.Sender, x.Generation);") && s.Contains("SnapshotStream.ReceiveStates(r, _authFn, _model, _rx, _fresh, out h)") && s.Contains("if (rxr == SnapshotRx.NotAuthority) { _notAuthority++; return; }"), "outdated authority / generation refused; per-NPC snapshot model (W10.1.2) refuses older snapshots");
        Expect(s.Contains("n.Agent.enabled = false;") && s.Contains("\"Teleport\", new[] { typeof(Vector3), typeof(bool) }"), "observer disables the original RichAI; handover teleports it where the NPC stands");
        Expect(!s.Contains("FindObjectsOfType") && !s.Contains("GetComponentsInChildren"), "no scene search (census list)");
        Expect(s.Contains("_observed.Count != 0 && _observed.Contains(u.GetInstanceID())"), "one hash lookup per AI.Update; nothing when no NPC is observed");
        var wobj = Src("Plugin", "WorldObjectSync.cs");
        Expect(wobj.Contains("if (na != null && na.Known ? na.IsAuthority : _rec.Owner == _world.LocalSlot) return true;"), "NPC relock (ResetLock) only on the W10 authority");
        var rs = Src("Shared", "RegionState.cs");
        Expect(rs.Contains("byte npcOwner = NpcOwner != null ? NpcOwner(t.Ns) : (byte)0; if (npcOwner == 0) npcOwner = Owner(l);"), "host accepts NPC transitions from the W10 authority");
        Expect(Src("Plugin", "NpcAuthoritySync.cs").Contains("_world.Host.Objects.NpcOwner = HostNpcOwner;"), "host wires it");
    }
}

static partial class W10Tests
{
    static partial void PhasesLater()
    {
        Add("19 actor wire + rules: event / consequence codecs, perception kinds, first actor stays engaged, calm release", ActorRulesTest);
        Add("20 actor IL: AI.Update player-side writes / calls are exactly the routed set; sensor / hearing / sleep entry points", ActorIl);
        Add("21 actor glue: observer forwards, authority remote context restores everything, consequences run on the engaged player's PC", ActorGlue);
        PhasesWorld();
    }

    static partial void PhasesWorld();

    static void ActorRulesTest()
    {
        var w = new NetDataWriter();
        var e = new ActorEvent { Region = 97, Generation = 4, Npc = 0xABCDEF01, Kind = ActorEventKind.Heard, Actor = 2, X = 1, Y = 2, Z = 3, F = 0.5f, B = true };
        e.Write(w);
        Expect(w.Length == 1 + ActorEvent.WireSize && ActorEvent.WireSize == 29 && (byte)MsgType.ActorEvent == 26, "29 B event, type 26");
        var r = new NetDataReader(w.CopyData()); r.GetByte(); ActorEvent o;
        Expect(ActorEvent.TryRead(r, out o) && o.Npc == e.Npc && o.Kind == ActorEventKind.Heard && o.Actor == 2 && o.B && o.F == 0.5f && o.Generation == 4, "event round trip");
        var bad = w.CopyData(); bad[11] = 9; var rb = new NetDataReader(bad); rb.GetByte();
        Expect(!ActorEvent.TryRead(rb, out o), "bad kind rejected");
        w.Reset(); var c = new ActorConsequence { Region = 97, Npc = 7, Kind = ConsequenceKind.PoliceCall, Target = 1, Arg = 5 }; c.Write(w);
        Expect(w.Length == 1 + ActorConsequence.WireSize && (byte)MsgType.ActorConsequence == 27, "14 B consequence, type 27");
        r = new NetDataReader(w.CopyData()); r.GetByte(); ActorConsequence co;
        Expect(ActorConsequence.TryRead(r, out co) && co.Kind == ConsequenceKind.PoliceCall && co.Arg == 5 && co.Target == 1, "consequence round trip");
        w.Reset(); c.Arg = 9; c.Write(w); r = new NetDataReader(w.CopyData()); r.GetByte();
        Expect(!ActorConsequence.TryRead(r, out co), "police stars out of range rejected");
        Expect(ActorRules.Of("Player_Is_Seen") == ActorEventKind.Seen && ActorRules.Of("HeardSoundAction") == ActorEventKind.Heard && ActorRules.Of("FallAsleep") == ActorEventKind.Asleep && ActorRules.Of("Discover_Breakin") == null && ActorRules.Of("GuardAlert") == null, "forwarded kinds; break-in / alerts decided by the authority itself");
        Expect(ActorRules.Perception(ActorEventKind.Seen) && !ActorRules.Perception(ActorEventKind.Heard) && !ActorRules.Perception(ActorEventKind.Asleep), "noise / sleep do not engage a player");
        Expect(ActorRules.Engage(0, 2) == 2 && ActorRules.Engage(1, 2) == 1 && ActorRules.Applies(2, 2) && !ActorRules.Applies(1, 2), "first actor stays engaged (no switching)");
        Expect(!ActorRules.Release(true, 4.9, false) && ActorRules.Release(true, 5, false) && !ActorRules.Release(false, 100, false) && ActorRules.Release(false, 0, true), "calm 5 s or actor gone");
        Expect(ActorRules.LocalSensorIgnored(2, 1) && !ActorRules.LocalSensorIgnored(1, 1) && !ActorRules.LocalSensorIgnored(0, 1), "local sensors ignored only while engaged with the remote player");
    }

    static void ActorIl()
    {
        var u = Method("AI", "Update"); var ins = u.Body.Instructions;
        var psStores = ins.Where(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).DeclaringType.Name == "PlayerScript").Select(i => ((FieldReference)i.Operand).Name).Distinct().OrderBy(x => x).ToArray();
        Expect(string.Join(",", psStores) == "isSeenByNPC,wasSeenIllegal", "AI.Update writes exactly isSeenByNPC / wasSeenIllegal on the player (restored + routed): " + string.Join(",", psStores));
        var psCalls = ins.Where(i => (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call) && ((MethodReference)i.Operand).DeclaringType.Name == "PlayerScript").Select(i => ((MethodReference)i.Operand).Name).Distinct().OrderBy(x => x).ToArray();
        Expect(string.Join(",", psCalls) == "AlertNPCsOnPossesion,Detection,GetTazed,PlaySpotted,StartPoliceChase", "player-side calls: routed set + AlertNPCsOnPossesion (alerts NPCs of the property: stays with the simulation): " + string.Join(",", psCalls));
        Expect(ins.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "was_seen_stealth"), "GameManager.was_seen_stealth written (restored + routed)");
        Expect(Type("AI").Fields.First(f => f.Name == "player").FieldType.Name == "GameObject", "AI.player is a GameObject (remote avatar)");
        foreach (var c in new[] { "Brick", "Doorbell", "NoisyTalkie", "PlayerRemoteDrone" }) Expect(CallersOf("AI", "HeardSoundAction").Any(x => x.StartsWith(c + "::")), c + " makes noise through HeardSoundAction (forwarded from the observer)");
        foreach (var c in new[] { "CarController", "HitPersonTrigger", "PlayerScript::TranqShoot", "PlayerScript::CrowbarHit" }) Expect(CallersOf("AI", "FallAsleep").Any(x => x.StartsWith(c)), c + " knocks out through FallAsleep (forwarded from the observer)");
        Expect(Stores(Method("AI", "Player_Lost"), "isSeenByNPC"), "Player_Lost writes the player's isSeenByNPC: applied inside the remote context");
    }

    static void ActorGlue()
    {
        var a = Src("Plugin", "NpcSync.Actors.cs");
        var enter = Between(a, "bool EnterContext(N n, Eng e)", "void ExitContext(N n)");
        var exit = Between(a, "void ExitContext(N n)", "static bool ConsPolice(");
        foreach (var f in new[] { "Veh", "Hide", "Move", "Seen", "Illegal" }) Expect(enter.Contains("_sav" + f + " = _ps" + f + "(ps)") && exit.Contains("_psSet" + f + "(ps, _sav" + f + ")"), f + " saved and restored");
        Expect(enter.Contains("_aiSetPlayer(n.Ai, avatar.gameObject)") && exit.Contains("_aiSetPlayer(n.Ai, _savPlayer)") && exit.Contains("_gmSetStealth(gm, _savStealth)"), "AI.player / stealth restored");
        Expect(exit.IndexOf("Queue(ConsequenceKind.SeenByNpc", StringComparison.Ordinal) < exit.IndexOf("_psSetSeen(ps, _savSeen)", StringComparison.Ordinal), "remote sighting captured before restoring");
        Expect(a.Contains("static void UpdateFinalizer(object __instance, bool __state)") && a.Contains("finalizer: new HarmonyMethod"), "restored even if the original update throws (finalizer)");
        Expect(a.Contains("if (_ctxDepth > 0) { Queue(ConsequenceKind.PoliceCall, __0); return false; }") && a.Contains("if (s == null || !s.EngagedRemote(__1, out e)) return true;") && a.Contains("static bool CtxSkip() { return _ctxDepth == 0; }"), "player-side calls skipped inside the remote context; outside it only a delayed call of an NPC engaged with the teammate (W10.6, routed)");
        Expect(a.Contains("if (c.Target != _world.LocalSlot || c.Region != _region)") && a.Contains("_routing = true;") && a.Contains("_psStart.Invoke(ps, new object[] { c.Arg, n.Ai })"), "consequence runs the original on the engaged player's own PlayerScript");
        Expect(a.Contains("e.Generation != auth.Generation || e.Actor == _world.LocalSlot"), "events from an outdated authority period refused");
        Expect(a.Contains("_node.Send(_wa, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable)"), "events / consequences reliable");
        Expect(!a.Contains("FindObjectsOfType"), "no scene search");
    }
}

static partial class W10Tests
{
    static partial void PhasesWorld()
    {
        Add("22 police copies (rules): entity ids per incident, only the sender's active incident, despawn at termination / unseen, component policy", PoliceCopyRules);
        Add("23 police copies (IL + glue): original prefabs, inactive holder before strip (PolicemanAI.OnEnable never registers a copy), late packets never respawn", PoliceCopyGlue);
        PhasesFinal();
    }

    static partial void PhasesFinal();

    static void PoliceCopyRules()
    {
        uint inc = IncidentIds.Make(2, 0x10005);
        Expect(PoliceReplicaRules.EntityId(inc, 0) == 0x00050001u && PoliceReplicaRules.EntityId(inc, 2) == 0x00050003u && PoliceReplicaRules.Generation(inc) == 5, "id = incident sequence (16 bit) + index");
        Expect(PoliceReplicaRules.ValidKind(PoliceReplicaRules.Car | PoliceReplicaRules.Siren) && PoliceReplicaRules.ValidKind(PoliceReplicaRules.Officer) && !PoliceReplicaRules.ValidKind(0) && !PoliceReplicaRules.ValidKind(PoliceReplicaRules.Officer | PoliceReplicaRules.Car), "one kind per entity");
        Expect(PoliceReplicaRules.Accept(true, 5, 5, 97, 97) && !PoliceReplicaRules.Accept(false, 5, 5, 97, 97) && !PoliceReplicaRules.Accept(true, 6, 5, 97, 97) && !PoliceReplicaRules.Accept(true, 5, 5, 97, 1), "only the sender's active incident in this region");
        Expect(PoliceReplicaRules.Despawn(true, 0) && PoliceReplicaRules.Despawn(false, 2.5) && !PoliceReplicaRules.Despawn(false, 2.4), "removed at termination at once, or unseen 2.5 s");
        Expect(PoliceReplicaRules.KeepComponent("UnityEngine.AnimationModule", "Animation") && PoliceReplicaRules.KeepComponent("UnityEngine.CoreModule", "MeshRenderer") && PoliceReplicaRules.KeepComponent("UnityEngine.AudioModule", "AudioSource"), "presentation kept");
        Expect(!PoliceReplicaRules.KeepComponent("Assembly-CSharp", "PolicemanAI") && !PoliceReplicaRules.KeepComponent("Pathfinding.Core", "RichAI") && !PoliceReplicaRules.KeepComponent("UnityEngine.AIModule", "NavMeshAgent") && !PoliceReplicaRules.KeepComponent(null, "X"), "behaviour removed");
        // scenario: copies of P2's incident #5; P2 arrested -> termination booked -> copies removed, late batch refused
        var b = new IncidentBook(); b.Apply(new PoliceIncident { Id = inc, Target = 2, Generation = 1, State = IncidentState.Active, Region = 97 });
        PoliceIncident a; Expect(b.TryActive(2, out a) && PoliceReplicaRules.Accept(true, PoliceReplicaRules.Generation(a.Id), 5, 97, 97), "shown while active");
        b.Apply(new PoliceIncident { Id = inc, Target = 2, Generation = 2, State = IncidentState.Arrested, Region = 97 });
        Expect(!b.TryActive(2, out a) && b.IsTerminated(inc) && PoliceReplicaRules.Despawn(b.IsTerminated(inc), 0), "termination removes the copies");
    }

    static void PoliceCopyGlue()
    {
        Expect(Loads(Method("PolicemanAI", "OnEnable"), "spawned_policemen") && Type("Police_Manager").Fields.Any(f => f.Name == "policeWoman") && Type("Police_Manager").Fields.Any(f => f.Name == "PoliceCar") && Type("Police_Manager").Fields.Any(f => f.Name == "helicopter"), "original prefabs on Police_Manager; OnEnable self-registration exists");
        Expect(Type("CopCar").Fields.Any(f => f.Name == "sirensWorking") && Type("CopCar").Fields.Any(f => f.Name == "sirenLights") && Type("PolicemanAI").Fields.Any(f => f.Name == "anim"), "siren / officer animation fields");
        var s = Src("Plugin", "PoliceReplica.cs");
        var sp = Between(s, "Copy Spawn(NpcState s, uint incident)", "void Strip(GameObject go)");
        int inst = sp.IndexOf("Instantiate(prefab, pos, rot, _holder.transform)", StringComparison.Ordinal), strip = sp.IndexOf("Strip(go);", StringComparison.Ordinal), act = sp.IndexOf("go.transform.SetParent(null, true);", StringComparison.Ordinal);
        Expect(sp.Contains("_holder.SetActive(false)") && inst > 0 && strip > inst && act > strip, "inactive holder -> strip -> activate");
        Expect(s.Contains("_inc.Book.TryActive(sender, out inc)") && s.Contains("PoliceReplicaRules.Despawn(terminal, now - c.SeenAt)"), "accept / despawn by the incident book");
        Expect(s.Contains("if (c is Rigidbody) { ((Rigidbody)c).isKinematic = true; continue; }"), "kinematic copies");
        Expect(!s.Contains("FindObjectsOfType") && !s.Contains("spawned_policemen.Add"), "no scene search, never registered");
        var p = Src("Plugin", "PoliceIncidents.cs");
        Expect(Between(p, "void RemoveEntities(", "// ---- network ----").Contains("if (!Owned(cop)) continue;"), "an arrest never removes copies of the other player's incident (copies are not in the original lists)");
    }
}

static partial class W10Tests
{
    static partial void PhasesFinal()
    {
        Add("24 dogs + Dog Meat: dogs / jail guards are census AIs (one simulation), only the authority's dog may claim meat (one consumer)", DogsAndMeat);
        Add("25 cameras audit: detection per PC against its own player, sweep shared without touching disables", CamerasAudit);
        Add("26 associate audit: per-PC original associate, call-off ends only the hirer's incident, police copies untagged", AssociateAudit);
        PhasesIntegration();
    }

    static partial void PhasesIntegration();
    static partial void PhasesRepair();

    static void DogsAndMeat()
    {
        Expect(Type("AI").Fields.Any(f => f.Name == "isDog") && Type("AI").Fields.Any(f => f.Name == "isJailMan"), "dogs and jail guards are the same AI class");
        Expect(Src("Shared", "WorldIdentity.cs").Contains("new KindInfo(ObjectKind.Resident,       \"AI\""), "census identifies every AI component (residents, dogs, jail guards)");
        Expect(CallersOf("AI", "DogSmellMeat").All(c => c.StartsWith("Dog_Meat::")), "DogSmellMeat only from the meat's own sensor (Dog_Meat.DetectedDogs)");
        var u = Method("AI", "Update");
        Expect(u.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "durability"), "the original dog eats in AI.Update (authority only on the observer it never runs)");
        var w = Src("Plugin", "WorldItemSync.cs");
        var p = Between(w, "static bool DogSmellPrefix(object __instance, object __0)", "bool AllowDogMeat(");
        Expect(p.IndexOf("if (NpcSync.Observed(__instance)) return false;", StringComparison.Ordinal) < p.IndexOf("AllowDogMeat(", StringComparison.Ordinal), "observer never claims (consume transaction) for a dog it does not simulate");
        Expect(Src("Plugin", "NpcSync.cs").Contains("\"DogSmellMeat\""), "observer's dog copy never starts eating");
    }

    static void CamerasAudit()
    {
        var u = Method("SecurityCamera", "Update");
        Expect(Loads(u, "is_in_vehicle") && Calls(u, "SecurityCamera", "SpotCamera"), "camera detection reads the LOCAL PlayerScript and spots on this PC (per-actor by construction)");
        var c = Src("Plugin", "CameraSweepSync.cs");
        Expect(!c.Contains("_setDisabled") && c.Contains("CameraRules.Apply(false, _disabled(c.C)"), "sweep sync never writes isDisabled; a disabled camera is skipped");
        Expect(Src("Shared", "WorldIdentity.cs").Contains("SecurityCamera = 6"), "permanent DisableCamera shared by WOBJ (census kind)");
    }

    static void AssociateAudit()
    {
        var off = Method("CodenameAI", "CallOffPolice");
        Expect(Loads(off, "isPoliceChase") && off.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "Policeman") && Calls(off, "PolicemanAI", "SendBackToCar") && Calls(off, "CopCar", "DriveAway"), "call-off works on the hirer's PC (local isPoliceChase, original officers / cars by tag)");
        Expect(Loads(Method("CodenameAI", "CallOffPolice"), "actionsLeft"), "costs an associate action");
        Expect(Src("Plugin", "PoliceReplica.cs").Contains("if (!tr.CompareTag(\"Untagged\")) tr.tag = \"Untagged\";"), "police copies are never found by tag (no stripped copy in CallOffPolice)");
        Expect(Between(Src("Plugin", "PoliceIncidents.cs"), "static void EndPostfix(", "static void CoroutinePostfix(").Contains("EndLocal(IncidentState.Escaped, false"), "the call-off's original End_Chase ends the hirer's incident as an escape (nothing removed by the mod)");
    }
}

static partial class W10Tests
{
    static partial void PhasesIntegration()
    {
        Add("27 respawn: never next to a pursued / down teammate (own checkpoint instead), other teammate rules unchanged", RespawnPursued);
        Add("28 pause / caught screen: the frozen PC hands the shared NPC simulation to the running player; its pursuit ends at once", PauseIntegration);
        Add("29 versions: protocol 52 / mod 0.37.1, message types 24..29 unique, W10 suite wired into the build", Versions);
        PhasesRepair();
    }

    static void RespawnPursued()
    {
        var t = new TeammateView { Connected = true, HasData = true, Present = true, SameScene = true, AgeSeconds = 0.1 };
        Expect(RespawnRules.Teammate(t) == TeammateState.Available, "available teammate");
        t.Pursued = true; Expect(RespawnRules.Teammate(t) == TeammateState.Pursued, "pursued teammate is not an anchor");
        t.Pursued = false; t.Down = true; Expect(RespawnRules.Teammate(t) == TeammateState.Down, "down / being arrested teammate is not an anchor");
        Expect(Src("Plugin", "PlayerSync.cs").Contains("v.Pursued = (n.Life & LifeFlags.Pursuit) != 0;"), "pursuit bit of the teammate's snapshot (Police chase on that PC)");
        Expect(Src("Plugin", "LifeSync.cs").Contains("if (ps != null && _psChase != null && _psChase(ps)) b |= (byte)LifeBits.Pursuit;"), "each PC publishes its own pursuit");
    }

    static void PauseIntegration()
    {
        // P1 owner; P1 opens the caught screen / pause menu (timeScale 0 -> Down / Paused) -> P2 simulates after the hold
        byte present = Bit(1, 2);
        var since = NpcAuthorityRules.NewArrivals(); since[1] = 0; since[2] = 1;
        Expect(NpcAuthorityRules.Choose(present, Bit(1), 1, since) == 2 && NpcAuthorityRules.TransferNow(1, 2, true, 0, NpcAuthorityRules.HoldSeconds), "caught / paused P1: P2 takes the shared NPC simulation");
        Expect(NpcAuthorityRules.Choose(present, 0, 2, since) == 2, "P1 back: P2 stays authority (W10.3: no reclaim by the former owner / host)");
        Expect(Src("Plugin", "LifeSync.cs").Contains("if (down) b |= (byte)LifeBits.Down;"), "caught screen = Down bit");
        Expect(Src("Plugin", "DeathSync.cs").Contains("pol.OnCaught(reason, !DeathRules.IsDeath(reason))"), "the caught player's pursuit ends at the arrest, not when the screen closes");
        // pause menus / planning / drone do not change timeScale on the OTHER PC: each PC pauses only itself (original)
        Expect(!Src("Plugin", "NpcAuthoritySync.cs").Contains("Time.timeScale =") && !Src("Plugin", "NpcSync.cs").Contains("Time.timeScale =") && !Src("Plugin", "PoliceIncidents.cs").Contains("Time.timeScale ="), "W10 never changes timeScale");
    }

    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 57 && ProtocolInfo.ModVersion == "0.37.6", "protocol 57 / mod 0.37.6 (W10.5)");
        var vals = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(vals.Count == vals.Distinct().Count() && (byte)MsgType.PoliceIncident == 24 && (byte)MsgType.PoliceState == 28 && (byte)MsgType.NpcBehaviour == 29, "message types unique, W10 = 24..29");
        var b = File.ReadAllText(Path.Combine(Root(), "tools", "build.ps1"));
        Expect(b.Contains("'TS2MP.W10Tests', 'W10Tests*.cs'"), "W10 suite (all W10Tests*.cs parts) in the build");
    }
}
