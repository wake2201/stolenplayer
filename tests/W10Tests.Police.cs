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
        Add("12 NPC authority choice: Player 1 first, frozen PCs skipped, all frozen keeps the owner, alone = owner, nobody = none", AuthorityChoice);
        Add("13 NPC authority record: generations on owner / epoch change only, hysteresis, stale sender / generation refused, codec", AuthorityRecord);
        Add("14 NPC authority glue: host-only commit, WOBJ membership, frozen = Paused / Down / Busy, no scene search", AuthorityGlue);
        PhasesSync();
    }

    static partial void PhasesSync();

    static byte Bit(params int[] s) { int b = 0; foreach (var x in s) b |= 1 << x; return (byte)b; }

    static void AuthorityChoice()
    {
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), 0, 0) == 1 && NpcAuthorityRules.Choose(Bit(1, 2), 0, 2) == 1, "both present and running: Player 1");
        Expect(NpcAuthorityRules.Choose(Bit(2), 0, 1) == 2 && NpcAuthorityRules.Choose(Bit(1), 0, 2) == 1, "alone in the region = owner (different regions: each its own)");
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), Bit(1), 1) == 2, "Player 1 paused / caught: Player 2 simulates");
        Expect(NpcAuthorityRules.Choose(Bit(1, 2), Bit(1, 2), 2) == 2 && NpcAuthorityRules.Choose(Bit(1, 2), Bit(1, 2), 0) == 1, "everyone frozen: keep (never a handover to a paused PC)");
        Expect(NpcAuthorityRules.Choose(0, 0, 1) == 0, "nobody present: none");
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
