// W11.5 stage 4: heavy object identity / sale integrity. 0.1.1 host log: 'tv110' (MadisonSt census CB860795) loaded by
// Player 1 as cargo #3 -> next host save "(1 shared + 1 host-local)"; Player 2 took cargo #3 (801C0003) out in the hideout and
// sold it (+198) -> every later host save "(0 shared + 1 host-local)": a second, untracked TV the host saved into the original
// HeavyVan_ keys and Player 1 could sell as an "untracked host original". Same family: computer cargo #2 (80860002).
// Cause (HeavyCargo.cs HeavyIdentityRules): the hidden consumed census object stays listed by the original TriggerSensor, the
// original BlockHeavyFromMoving (RunCar / VanDoor.UseDoors) parents it to the MainScene car, the region change un-hides it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W115Tests
{
    const uint KTv = 0xCB860795, KComp = 0x52A6D781, KDigest = 0x1234;
    const int KTvItem = 28, KCompItem = 134;

    static partial void RegisterCargo()
    {
        Run("K4.01 original: BlockHeavyFromMoving (callers CarController.RunCar + VanDoor.UseDoors) parents EVERY sensor-listed object to the car, kinematic + trigger + weight x10; HeavySync hides by disabling renderers / colliders only", CargoIl);
        Run("K4.02 identity rules: a hidden object never rides in the car, a census object outside its home scene is removed, a consumed object is never saved or paid again", CargoRules);
        Run("K4.03 lifecycle of the log: census TV -> carried -> cargo #3 -> unloaded by Player 2 in the hideout -> sold once; every later path (P1 lease / sale of the census id, cargo id replay, re-load, undo) refused", CargoLifecycle);
        Run("K4.04 simultaneous sales by both roles, separate regions, reconnect: exactly one sale per object", CargoConcurrent);
        Run("K4.05 reload: the host save carries only the committed list; a host restart seeds no sold object; new ids never collide with a world record", CargoReload);
        Run("K4.06 plugin guards wired: BlockHeavyFromMoving pre/postfix, consumed marking on Removed, stale replica removal at region exit, save filter, Player-1 sale refusal", CargoGlue);
    }

    static void CargoIl()
    {
        var callers = new List<string>();
        foreach (var t in T("CarController").Module.Types.SelectMany(x => new[] { x }.Concat(x.NestedTypes)))
            foreach (var m in t.Methods) if (m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).FullName.Contains("VanHeavyItems::BlockHeavyFromMoving"))) callers.Add(t.Name + "::" + m.Name);
        Expect(callers.Any(c => c.StartsWith("<RunCar>")) && callers.Contains("VanDoor::UseDoors"), "callers: " + string.Join(", ", callers.ToArray()));
        var il = Il("VanHeavyItems", "BlockHeavyFromMoving");
        Expect(Calls(il, "Sensor::get_DetectedObjects") && Calls(il, "Transform::set_parent") && Calls(il, "Rigidbody::set_isKinematic") && Calls(il, "Pickupable::SetTriggerCollider") && Calls(il, "Rigidbody::set_mass"), "every listed object: parent, kinematic, trigger, mass");
        Expect(il.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 10f) && il.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "item_weight"), "mass += item_weight x 10 (the guard subtracts the same share)");
        var hs = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Plugin", "HeavySync.cs"));
        int hide = hs.IndexOf("void Hide(Obj o", StringComparison.Ordinal);
        string body = hs.Substring(hide, hs.IndexOf("void Unhide(", hide, StringComparison.Ordinal) - hide);
        Expect(body.Contains("r.enabled = false") && body.Contains("c.enabled = false") && !body.Contains("SetActive(false)"), "hiding keeps the object active (still listed by the original sensor)");
    }

    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "tools", "build.ps1"))) d = d.Parent;
        return d != null ? d.FullName : Directory.GetCurrentDirectory();
    }

    static void CargoRules()
    {
        Expect(HeavyIdentityRules.KeepOutOfCar(true, true), "hidden tracked object stays out of the car");
        Expect(!HeavyIdentityRules.KeepOutOfCar(true, false) && !HeavyIdentityRules.KeepOutOfCar(false, false), "visible / untracked objects are blocked as in the original");
        Expect(HeavyIdentityRules.OnExit(false, false) == ExitAction.Destroy, "census object outside its home scene: stale replica removed");
        Expect(HeavyIdentityRules.OnExit(false, true) == ExitAction.Unhide, "inside its home scene: original scene state");
        Expect(HeavyIdentityRules.OnExit(true, false) == ExitAction.Unhide, "cargo objects: HeavyCargoSync decides");
        Expect(!HeavyIdentityRules.SaveHostLocal(false, true, false, false, true), "negative control of the 0.1.1 save: a consumed replica is never written");
        Expect(HeavyIdentityRules.SaveHostLocal(false, true, false, false, false), "a genuinely host-local heavy object is still saved (MainScene objects as before H2)");
        Expect(!HeavyIdentityRules.SaveHostLocal(true, true, false, false, false) && !HeavyIdentityRules.SaveHostLocal(false, true, true, false, false) && !HeavyIdentityRules.SaveHostLocal(false, true, false, true, false), "carried / committed / shared objects are not extras");
        Expect(!HeavyIdentityRules.UntrackedSaleAllowed(true) && HeavyIdentityRules.UntrackedSaleAllowed(false), "Player 1's untracked sale refused only for a consumed object");
        var c = new ConsumedObjects();
        Expect(c.Add(7) && !c.Add(7) && c.Contains(7) && c.Count == 1, "set");
        for (int i = 0; i < ConsumedObjects.Max + 10; i++) c.Add(1000 + i);
        Expect(c.Count == ConsumedObjects.Max && !c.Contains(7) && c.Contains(1000 + ConsumedObjects.Max + 9), "bounded, oldest first");
        c.Clear(); Expect(c.Count == 0, "session end clears");
    }

    static WorldHost KHost(int p1, int p2, int car)
    {
        var wh = new WorldHost(9) { FallbackHours = 12f };
        wh.SetPlayerRegion(1, p1, 0);
        if (p2 != Regions.None) wh.SetPlayerRegion(2, p2, 0);
        wh.Fleet.Register(Ranger, 0, true, wh.Outbox);
        wh.Fleet.Place(Ranger, car, wh.Outbox);
        wh.CargoVehicles.Add(Ranger);
        wh.HeavyCatalog = (int ns, uint hash, uint digest, out string why) => { why = null; return digest == KDigest && (hash == KTv || hash == KComp) ? ProposalCode.Accepted : ProposalCode.NotAuthorized; };
        wh.HeavyItemId = (ns, hash) => hash == KTv ? KTvItem : hash == KComp ? KCompItem : 0;
        wh.CargoSeed(Ranger, new List<CargoEntry>());
        wh.Outbox.Clear();
        return wh;
    }
    static HeavyTxnRequest KReq(HeavyOp op, uint hash, ushort lease, int ns, bool cargo, float x = 0, ushort car = 0)
    {
        return new HeavyTxnRequest { Op = op, Ns = ns, Hash = hash, Digest = op == HeavyOp.Load ? car : cargo ? 0u : KDigest, Lease = lease, Pos = op == HeavyOp.Load ? new Vec3(-0.14f, 0.21f, -2.63f) : new Vec3(x, 1, 2), Rot = Quat16.From(0, 0, 0, 1), Cargo = cargo };
    }
    static uint _kpid = 5000;
    static ProposalCode KP2(WorldHost wh, HeavyTxnRequest t, double now = 1)
    {
        uint rev; int sr; float sh;
        return wh.HandleProposal("cli", 2, ++_kpid, new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.HeavyTxn, Value = t.Encode() }, now, out rev, out sr, out sh);
    }
    static ProposalCode KP1(WorldHost wh, HeavyTxnRequest t, out ushort lease, double now = 1) { string why; return wh.HeavyTransaction(1, t, now, out lease, out why); }
    static ProposalCode KP1(WorldHost wh, HeavyTxnRequest t, double now = 1) { ushort l; return KP1(wh, t, out l, now); }
    static bool KRec(WorldHost wh, uint hash, int ns, out HeavyRecord rec)
    {
        rec = default(HeavyRecord);
        var e = wh.Reg.Get(StateScope.Region, ns, WorldKeys.Heavy);
        List<HeavyRecord> l; if (e == null || !HeavyList.TryParse(e.Value, out l)) return false;
        foreach (var r in l) if (r.Hash == hash) { rec = r; return true; }
        return false;
    }
    static List<CargoEntry> KCargo(WorldHost wh)
    {
        var e = wh.Reg.Get(StateScope.Session, Ranger, WorldKeys.Cargo);
        List<CargoEntry> l; return e != null && HeavyCargo.TryParse(e.Value, out l) ? l : new List<CargoEntry>();
    }
    // Player 1 carries a census object to the car in 'ns' and it comes to rest in the bed: one Load
    static void KLoadByP1(WorldHost wh, uint hash, int ns)
    {
        ushort l; Expect(KP1(wh, KReq(HeavyOp.Lease, hash, 0, ns, false), out l) == ProposalCode.Accepted, "P1 carries " + hash.ToString("X8"));
        Expect(KP1(wh, KReq(HeavyOp.Drop, hash, l, ns, false)) == ProposalCode.Accepted, "drop");
        Expect(KP1(wh, KReq(HeavyOp.Load, hash, l, ns, false, 0, Ranger)) == ProposalCode.Accepted, "loaded into the Ranger");
    }
    // Player 2 takes cargo object 'index' out of the car in 'ns', puts it down and returns (synthetic id, lease)
    static uint KUnloadByP2(WorldHost wh, int index, int ns, out ushort lease)
    {
        var e = KCargo(wh)[index]; uint syn = HeavyCargo.Synthetic(e.ItemId, e.Id);
        Expect(KP2(wh, KReq(HeavyOp.Lease, syn, 0, ns, true)) == ProposalCode.Accepted, "P2 takes cargo #" + e.Id + " out");
        HeavyRecord r; Expect(KRec(wh, syn, ns, out r), "record"); lease = r.Lease;
        Expect(KP2(wh, KReq(HeavyOp.Drop, syn, lease, ns, true, 3)) == ProposalCode.Accepted && KP2(wh, KReq(HeavyOp.Settle, syn, lease, ns, true, 3.2f)) == ProposalCode.Accepted, "drop + settle");
        return syn;
    }

    static void CargoLifecycle()
    {
        var wh = KHost(Madison, Madison, Madison);
        KLoadByP1(wh, KTv, Madison);
        HeavyRecord tv; Expect(KRec(wh, KTv, Madison, out tv) && tv.State == HeavyState.Removed, "census record consumed (Removed) by the load");
        Expect(KCargo(wh).Count == 1 && KCargo(wh)[0].ItemId == KTvItem, "one cargo entry");
        ushort l; Expect(KP1(wh, KReq(HeavyOp.Lease, KTv, 0, Madison, false), out l) != ProposalCode.Accepted, "P1 cannot pick the consumed census TV up again");
        Expect(KP1(wh, KReq(HeavyOp.Sell, KTv, 0, Madison, false)) == ProposalCode.Stale && KP2(wh, KReq(HeavyOp.Sell, KTv, 0, Madison, false)) == ProposalCode.Stale, "the consumed census id never sells (either role)");
        Expect(wh.Heavy.IsConsumed(Madison, KTv), "the census TV is terminal for this region lifetime");
        // the car goes to the hideout (P1 elsewhere), Player 2 unloads cargo #3 and sells it
        wh.Fleet.Place(Ranger, Hideout, wh.Outbox); wh.SetPlayerRegion(2, Regions.None, 2); wh.SetPlayerRegion(2, Hideout, 3);
        ushort sl; uint syn = KUnloadByP2(wh, 0, Hideout, out sl);
        Expect(KP2(wh, KReq(HeavyOp.Sell, syn, sl, Hideout, true)) == ProposalCode.Accepted, "P2 sells the TV once");
        Expect(!KRec(wh, syn, Hideout, out tv) && KCargo(wh).Count == 0, "no record, no cargo entry left");
        Expect(KP2(wh, KReq(HeavyOp.Sell, syn, sl, Hideout, true)) == ProposalCode.Stale, "retransmitted sale: no second payment");
        wh.SetPlayerRegion(1, Regions.None, 4); wh.SetPlayerRegion(1, Hideout, 5);
        Expect(KP1(wh, KReq(HeavyOp.Sell, syn, sl, Hideout, true)) == ProposalCode.Stale && KP1(wh, KReq(HeavyOp.Sell, syn, 0, Hideout, true)) == ProposalCode.Stale, "Player 1 later: sold id refused");
        Expect(KP1(wh, KReq(HeavyOp.Lease, syn, 0, Hideout, true), out l) != ProposalCode.Accepted, "a stale cargo replica cannot be picked up");
        Expect(KP1(wh, KReq(HeavyOp.Load, syn, sl, Hideout, true, 0, Ranger)) != ProposalCode.Accepted && KCargo(wh).Count == 0, "nor loaded back into the car");
        Expect(KP2(wh, KReq(HeavyOp.Unsell, syn, sl, Hideout, true), 1 + HeavyBook.UnsellWindow + 1) == ProposalCode.Stale, "undo of an old paid sale refused");
        Expect(wh.Heavy.ConsumedRefused >= 1, "refused as a consumed census id");
        // control: the host's own host-local storage (original Remove: trunk / shop) stays re-leasable by Player 1 only (H1)
        var w3 = KHost(Madison, Madison, Madison);
        ushort rl; Expect(KP1(w3, KReq(HeavyOp.Lease, KComp, 0, Madison, false), out rl) == ProposalCode.Accepted && KP1(w3, KReq(HeavyOp.Remove, KComp, rl, Madison, false)) == ProposalCode.Accepted, "host-local storage");
        Expect(KP2(w3, KReq(HeavyOp.Lease, KComp, 0, Madison, false)) == ProposalCode.Stale && KP1(w3, KReq(HeavyOp.Lease, KComp, 0, Madison, false), out rl) == ProposalCode.Accepted, "host takes it out again, Player 2 cannot");
        // a region reset (nobody there: the original scene reload) ends the region lifetime as before
        Expect(!wh.Heavy.IsConsumed(Madison, KTv), "MadisonSt emptied (both players left): consumed marks ended with the region records");
    }

    static void CargoConcurrent()
    {
        // both players in the hideout, the computer resting there (Player 1 unloaded it): the first committed sale wins
        var wh = KHost(Madison, Madison, Madison);
        KLoadByP1(wh, KComp, Madison);
        wh.Fleet.Place(Ranger, Hideout, wh.Outbox);
        foreach (byte s in new byte[] { 1, 2 }) { wh.SetPlayerRegion(s, Regions.None, 2); wh.SetPlayerRegion(s, Hideout, 3); }
        ushort sl; uint syn = KUnloadByP2(wh, 0, Hideout, out sl);
        Expect(KP2(wh, KReq(HeavyOp.Sell, syn, sl, Hideout, true)) == ProposalCode.Accepted, "Player 2's sale commits first");
        Expect(KP1(wh, KReq(HeavyOp.Sell, syn, sl, Hideout, true)) == ProposalCode.Stale, "Player 1's simultaneous sale of the same view: Stale (no second payment)");
        // separate regions: a seller elsewhere is never authorized
        var w2 = KHost(Madison, Madison, Madison);
        KLoadByP1(w2, KTv, Madison);
        w2.Fleet.Place(Ranger, Hideout, w2.Outbox); w2.SetPlayerRegion(2, Regions.None, 2); w2.SetPlayerRegion(2, Hideout, 3);
        ushort tl; uint tsyn = KUnloadByP2(w2, 0, Hideout, out tl);
        Expect(KP1(w2, KReq(HeavyOp.Sell, tsyn, tl, Hideout, true)) == ProposalCode.NotAuthorized, "Player 1 in MadisonSt cannot sell the hideout object");
        Expect(KP2(w2, KReq(HeavyOp.Sell, tsyn, tl, Hideout, true)) == ProposalCode.Accepted, "Player 2 in the hideout sells it once");
        // reconnect: Player 2 drops and rejoins; its pending undo is gone, the sale stays consumed
        w2.SetPlayerRegion(2, Regions.None, 10); Expect(w2.Heavy.PendingSales == 0, "disconnect drops the undo right"); w2.SetPlayerRegion(2, Hideout, 11);
        Expect(KP2(w2, KReq(HeavyOp.Unsell, tsyn, tl, Hideout, true), 11) == ProposalCode.Stale, "after a reconnect the paid sale cannot be undone");
        Expect(KP2(w2, KReq(HeavyOp.Sell, tsyn, tl, Hideout, true), 11) == ProposalCode.Stale, "nor repeated");
    }

    static void CargoReload()
    {
        var wh = KHost(Madison, Madison, Madison);
        KLoadByP1(wh, KTv, Madison); KLoadByP1(wh, KComp, Madison);
        wh.Fleet.Place(Ranger, Hideout, wh.Outbox); wh.SetPlayerRegion(2, Regions.None, 2); wh.SetPlayerRegion(2, Hideout, 3);
        ushort sl; uint syn = KUnloadByP2(wh, 0, Hideout, out sl);
        Expect(KP2(wh, KReq(HeavyOp.Sell, syn, sl, Hideout, true)) == ProposalCode.Accepted, "TV sold");
        var saved = wh.Cargo.Of(Ranger);
        Expect(saved.Count == 1 && saved[0].ItemId == KCompItem, "the host save list (WriteSave) holds only the computer still in the car");
        // host restart: the session's cargo list comes from those keys only
        var w2 = KHost(Hideout, Hideout, Hideout);
        var fresh = new WorldHost(9); fresh.Fleet.Register(Ranger, 0, true, fresh.Outbox); fresh.Fleet.Place(Ranger, Hideout, fresh.Outbox); fresh.CargoVehicles.Add(Ranger);
        Expect(fresh.CargoSeed(Ranger, saved), "seeded from the save");
        var l = fresh.Cargo.Of(Ranger);
        Expect(l.Count == 1 && l[0].ItemId == KCompItem, "no sold TV after the reload");
        Expect(!fresh.CargoSeed(Ranger, new List<CargoEntry> { new CargoEntry { ItemId = KTvItem } }) && fresh.Cargo.Of(Ranger).Count == 1, "a second seed in the same host session is ignored (stale keys cannot add objects)");
        var inUse = new HashSet<ushort> { 1, 2, 3 };
        var cb = new CargoBook(); ushort id = cb.NextId(inUse);
        Expect(!inUse.Contains(id), "a new cargo id never collides with a synthetic record still in the world");
    }

    static void CargoGlue()
    {
        string root = RepoRoot();
        var cs = File.ReadAllText(Path.Combine(root, "src", "Plugin", "HeavyCargoSync.cs"));
        var hs = File.ReadAllText(Path.Combine(root, "src", "Plugin", "HeavySync.cs"));
        var sale = File.ReadAllText(Path.Combine(root, "src", "Plugin", "HeavySaleSync.cs"));
        Expect(cs.Contains("\"BlockHeavyFromMoving\"") && cs.Contains("\"BlockPrefix\"") && cs.Contains("\"BlockPostfix\"") && cs.Contains("rigid.mass -= k.Weight * 10f"), "guard patched around the original, mass share returned");
        Expect(cs.Contains("HeavyIdentityRules.SaveHostLocal(") && cs.Contains("WasConsumed(p)"), "save filter");
        Expect(hs.Contains("r.State == HeavyState.Removed && o.Pick != null) _consumed.Add(") && hs.Contains("HeavyIdentityRules.OnExit(false, InHome(o)) == ExitAction.Destroy") && hs.Contains("KeepHome(o);"), "consumed marking, stale removal, home scene");
        Expect(sale.Contains("HeavyIdentityRules.UntrackedSaleAllowed(WasConsumed(pick))"), "Player-1 untracked sale refuses consumed objects");
    }
}
