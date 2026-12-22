// W11.6 stage 2-3: jail recapture loop, associate.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W116Tests
{
    static partial void RegisterJail()
    {
        Run("J2.01 original: isInJailCell only while the cell door is closed; the jail guard ignores a prisoner only then; brokeHinge is only a flag (no original code repairs or destroys the door)", CellIl);
        Run("J2.02 logged loop: cell opened with the crowbar (door 5, lock 1), prisoner arrested again -> door closed, intact, locked again; 0.1.2 left it open", RecaptureLoop);
        Run("J2.03 both roles as the arrested player, either player as first owner of the region, three arrests in a row: the cell is closed after every arrival", RepeatedArrests);
        Run("J2.04 teammate still inside the open cell: the door closes, the picked lock (escape progress) stays unlocked; other jail objects and the associate cell are untouched", TeammateInside);
        Run("J2.05 the arrest reset is refused outside the Jail, without a fresh arrival, for other objects and other states; normal play still cannot repair a broken hinge", ArrestRefusals);
        Run("J2.06 a stale page cache (new scene) reports an open cell as closed: the re-imprisonment refreshes it first; Stale / Busy answers are retried (bounded)", CellGlue);
        Run("J3.01 original: the associate follows PlayerScript of her own PC (two PCs = two associates); freeing her activates that PC's object", AssociateIl);
        Run("J3.02 one owner per region through the proposal dispatch: the opener of her cell wins, whoever claims first; second claim Busy; only the owner ends it", AssociateClaims);
        Run("J3.03 she stays with her owner only: owner leaves / disconnects -> record cleared, new generation for the next one; the other player's travel changes nothing", AssociateLifetime);
        Run("J3.04 modes: owner runs the original AI, the other PC only shows it, an open claim holds still for at most 3 s, single player untouched", AssociateModes);
        Run("J3.05 state codec: round trip, wrong size, unknown clip and NaN refused; clip names are the original fields", AssociateCodec);
        Run("J3.06 glue: original Update / OnTriggerEnter / SendOff gated on the replica, a human passenger keeps the seat, menu tag only on the owner's PC", AssociateGlue3);
    }

    const uint CellDoor = 0xF2BD6778, CellLock = 0xF3BD690B, AssocDoor = 0x89846925, AssocLock = 0x88846792;

    static void CellIl()
    {
        var u = Il("JailCellTrigger", "Update"); Expect(u.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isOpen") && u.Count(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "isInJailCell") == 2, "door state decides the flag");
        var s = Il("AI", "Player_Is_Seen"); Expect(s.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isInJailCell"), "guard rule");
        var od = Il("Door", "OpenDestroyed"); Expect(od.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "brokeHinge") && !Calls(od, "::Destroy"), "break = open + flag");
        Expect(Calls(Il("GameManager", "SelectJail"), "GameManager::LoadWait"), "an arrest reloads the scene (intact cell)");
    }

    sealed class JailWorld
    {
        public WorldHost Wh; public double Now = 10; int _serial = 50; uint _txn = 1; public ushort Epoch;
        public JailWorld(byte first) { Wh = new WorldHost(5) { FallbackHours = 8f }; Wh.Objects.JailCell = (k, h) => h == CellDoor || h == CellLock; Arrive(first); Init(first); Arrive((byte)(3 - first)); }
        public void Arrive(byte slot)
        {
            Now += 3; Wh.SetPlayerRegion(slot, Regions.None, Now); Now += 2; Wh.SetPlayerRegion(slot, JailRegion, Now); string why;
            var c = Wh.ObjectScene(slot, new ObjectSceneReport { Ns = JailRegion, Serial = ++_serial, Digest = 0x182F0D29 }, Now, out why); Expect(c == ProposalCode.Accepted, "scene P" + slot + ": " + why);
        }
        void Init(byte slot)
        {
            Epoch = 1; string why; var ch = new ObjectInitChunk { Ns = JailRegion, Epoch = Epoch, Index = 0, Count = 1 };
            var c = Wh.ObjectInit(slot, ch, Now, out why); Expect(c == ProposalCode.Accepted, "init: " + why);
        }
        public byte State(ObjectKind k, uint h) { ObjectState s; return Wh.Objects.TryGet(k, JailRegion, h, out s) ? s.State : (byte)0; }
        public ProposalCode Set(byte slot, ObjectKind k, uint h, byte state, ObjectOp op, int ns = JailRegion)
        {
            ObjectState s; Wh.Objects.TryGet(k, JailRegion, h, out s); string why; Now += 0.2;
            return Wh.ObjectTransaction(slot, new ObjectTxnRequest { Txn = ++_txn, Op = op, Kind = (byte)k, Ns = ns, Hash = h, State = state, BaseVer = s.Ver, Epoch = Epoch }, Now, out why);
        }
        public void BreakOut(byte slot, uint door, uint lockId)
        {
            Expect(Set(slot, ObjectKind.Lockpick, lockId, 1, ObjectOp.Set) == ProposalCode.Accepted && Set(slot, ObjectKind.Door, door, 5, ObjectOp.Set) == ProposalCode.Accepted, "crowbar break-out by P" + slot);
        }
        // the arriving PC: CloseCell
        public int Close(byte slot, ReimprisonVerdict v)
        {
            int n = 0; byte next;
            if (JailRules.CellTarget(v, ObjectKind.Door, State(ObjectKind.Door, CellDoor), out next)) { Expect(Set(slot, ObjectKind.Door, CellDoor, next, ObjectOp.Arrest) == ProposalCode.Accepted, "door"); n++; }
            if (JailRules.CellTarget(v, ObjectKind.Lockpick, State(ObjectKind.Lockpick, CellLock), out next)) { Expect(Set(slot, ObjectKind.Lockpick, CellLock, next, ObjectOp.Arrest) == ProposalCode.Accepted, "lock"); n++; }
            return n;
        }
        public bool InCellFlag { get { return (State(ObjectKind.Door, CellDoor) & 1) == 0; } }   // JailCellTrigger.Update for a player on the spawn
    }

    static void RecaptureLoop()
    {
        var w = new JailWorld(1); w.BreakOut(1, CellDoor, CellLock);
        w.Arrive(2); Expect(!w.InCellFlag, "0.1.2: the prisoner stands in an open cell (guards see them -> next arrest)");
        Expect(w.Set(2, ObjectKind.Door, CellDoor, 0, ObjectOp.Set) == ProposalCode.Invalid, "0.1.2 transition refused: a broken hinge");
        Expect(w.Close(2, ReimprisonVerdict.Imprison) == 2 && w.InCellFlag && w.State(ObjectKind.Lockpick, CellLock) == 0, "closed and locked");
        Expect(w.Close(2, ReimprisonVerdict.Imprison) == 0, "nothing left to do");
    }

    static void RepeatedArrests()
    {
        foreach (byte owner in new byte[] { 1, 2 }) foreach (byte prisoner in new byte[] { 1, 2 })
        {
            var w = new JailWorld(owner);
            for (int i = 0; i < 3; i++) { w.BreakOut(prisoner, CellDoor, CellLock); w.Arrive(prisoner); w.Close(prisoner, ReimprisonVerdict.Imprison); Expect(w.InCellFlag && w.State(ObjectKind.Lockpick, CellLock) == 0, "owner P" + owner + " prisoner P" + prisoner + " arrest " + (i + 1)); }
        }
    }

    static void TeammateInside()
    {
        var w = new JailWorld(1); w.BreakOut(1, CellDoor, CellLock); w.BreakOut(1, AssocDoor, AssocLock); w.Arrive(2);
        Expect(w.Close(2, ReimprisonVerdict.TeammateInCell) == 1 && w.InCellFlag && w.State(ObjectKind.Lockpick, CellLock) == 1, "closed, lock stays picked");
        Expect(w.State(ObjectKind.Door, AssocDoor) == 5 && w.State(ObjectKind.Lockpick, AssocLock) == 1, "associate cell untouched");
        Expect(w.Set(1, ObjectKind.Door, CellDoor, 1, ObjectOp.Set) == ProposalCode.Accepted, "the teammate opens it again without a new minigame");
        byte n; Expect(!JailRules.CellTarget(ReimprisonVerdict.NotArrest, ObjectKind.Door, 5, out n), "no arrest: nothing");
    }

    static void ArrestRefusals()
    {
        var w = new JailWorld(1); w.BreakOut(1, CellDoor, CellLock); w.BreakOut(1, AssocDoor, AssocLock); w.Arrive(2);
        Expect(w.Set(2, ObjectKind.Door, AssocDoor, 0, ObjectOp.Arrest) == ProposalCode.Invalid, "associate cell");
        Expect(w.Set(2, ObjectKind.Door, CellDoor, 1, ObjectOp.Arrest) == ProposalCode.Invalid && w.Set(2, ObjectKind.Lockpick, CellLock, 1, ObjectOp.Arrest) == ProposalCode.Invalid, "never opens");
        Expect(w.Set(2, ObjectKind.Door, CellDoor, 0, ObjectOp.Arrest, Madison) != ProposalCode.Accepted, "other region");
        w.Now += JailRules.ArrivalSeconds + 1; Expect(w.Set(2, ObjectKind.Door, CellDoor, 0, ObjectOp.Arrest) == ProposalCode.Invalid, "no fresh arrival");
        Expect(ObjectStateRules.CheckTransition(ObjectKind.Door, 5, 0, ObjectOp.Set) != null, "normal rule kept");
        Expect(JailRules.ArrestRefusal(ObjectKind.Door, JailRegion, 0, 1, null) == null, "host without a Jail census: accepted (id unverified)");
    }

    static void AssociateIl()
    {
        var u = Il("CodenameAI", "Update"); Expect(u.Count(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "PS") > 5 && Calls(u, "set_destination"), "follows its own PS");
        Expect(Calls(Il("ActivateAssociateJail", "Update"), "GameObject::SetActive"), "activation per PC"); Expect(Calls(Il("GameManager", "GotCaught"), "CodenameAI::SendOff"), "an arrest sends her off (original)");
    }

    static ProposalCode AClaim(WorldHost wh, byte slot, AssociateOp op, int region, double now)
    {
        uint rev; int sr; float sh;
        return wh.HandleProposal("i" + slot, slot, ++_pid, new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.AssociateClaim, Value = new AssociateRequest { Op = op, Region = region }.ToBytes() }, now, out rev, out sr, out sh);
    }
    static WorldHost AHost(int p1, int p2) { var wh = new WorldHost(6) { FallbackHours = 9f }; wh.SetPlayerRegion(1, p1, 0); wh.SetPlayerRegion(2, p2, 0); return wh; }

    static void AssociateClaims()
    {
        foreach (byte opener in new byte[] { 1, 2 }) foreach (byte first in new byte[] { 1, 2 })
        {
            var wh = AHost(JailRegion, JailRegion); wh.AssociateOpener = () => opener;
            Expect(AClaim(wh, first, AssociateOp.Freed, JailRegion, 1) == ProposalCode.Accepted && wh.AssociateOf(JailRegion).Owner == opener, "opener P" + opener + ", first claim P" + first);
            var second = AClaim(wh, (byte)(3 - first), AssociateOp.Freed, JailRegion, 1.1); Expect(second == ProposalCode.Unchanged || second == ProposalCode.Busy, "second claim " + second); Expect(wh.AssociateOf(JailRegion).Owner == opener && wh.AssociateOf(JailRegion).Gen == 1, "one associate");
            Expect(AClaim(wh, (byte)(3 - opener), AssociateOp.Gone, JailRegion, 2) == ProposalCode.Unchanged && wh.AssociateOf(JailRegion).Owner == opener, "only the owner ends it");
            Expect(AClaim(wh, opener, AssociateOp.Gone, JailRegion, 3) == ProposalCode.Accepted && wh.AssociateOf(JailRegion).Owner == 0, "sent off");
        }
        var h = AHost(Madison, JailRegion); Expect(AClaim(h, 2, AssociateOp.Freed, JailRegion, 1) == ProposalCode.Accepted && h.AssociateOf(JailRegion).Owner == 2, "Player 2 alone in the Jail");
        Expect(AClaim(h, 1, AssociateOp.Invited, Madison, 1) == ProposalCode.Accepted && h.AssociateOf(Madison).Owner == 1, "one per region"); Expect(AClaim(h, 2, AssociateOp.Invited, Madison, 1) == ProposalCode.NotAuthorized, "not in that region");
        Expect(AClaim(h, 1, AssociateOp.Freed, Madison, 1) != ProposalCode.Accepted, "freed only in the Jail");
    }

    static void AssociateLifetime()
    {
        var wh = AHost(JailRegion, JailRegion); wh.AssociateOpener = () => 2; AClaim(wh, 2, AssociateOp.Freed, JailRegion, 1);
        wh.SetPlayerRegion(1, Regions.None, 2); wh.SetPlayerRegion(1, JailRegion, 3); Expect(wh.AssociateOf(JailRegion).Owner == 2, "Player 1 re-arrested: she stays with Player 2");
        wh.SetPlayerRegion(2, Regions.None, 4); Expect(wh.AssociateOf(JailRegion).Owner == 0, "owner left");
        wh.SetPlayerRegion(2, Madison, 5); AClaim(wh, 2, AssociateOp.Invited, Madison, 6); wh.PlayerDisconnected(2, 7); Expect(wh.AssociateOf(Madison).Owner == 0, "owner disconnected");
        wh.SetPlayerRegion(1, Madison, 8); AClaim(wh, 1, AssociateOp.Invited, Madison, 9); Expect(wh.AssociateOf(Madison).Owner == 1 && wh.AssociateOf(Madison).Gen == 2, "next generation");
    }

    static void AssociateModes()
    {
        Expect(AssociateRules.Mode(false, 2, 1, true, -1) == AssociateMode.Local, "offline"); Expect(AssociateRules.Mode(true, 1, 1, true, -1) == AssociateMode.Owner && AssociateRules.Mode(true, 2, 1, true, 0.1) == AssociateMode.Replica, "exactly one original AI");
        Expect(AssociateRules.Mode(true, 0, 1, true, 0.5) == AssociateMode.Hold && AssociateRules.Mode(true, 0, 1, true, 3.5) == AssociateMode.Local && AssociateRules.Mode(true, 0, 1, false, 0.5) == AssociateMode.Local, "bounded hold");
        Expect(AssociateRules.MayTakeSeat(0) && !AssociateRules.MayTakeSeat(2), "seat");
    }

    static void AssociateCodec()
    {
        var s = new AssociateState { Region = JailRegion, Gen = 3, Seq = 9, Pos = new Vec3(1, 2, 3), Yaw = 90, Anim = 6, InCar = true, Mask = true }; var w = new LiteNetLib.Utils.NetDataWriter(); s.Write(w); var b = w.CopyData();
        Func<byte[], bool> ok = x => { AssociateState q; var r = new LiteNetLib.Utils.NetDataReader(x); r.GetByte(); return AssociateState.TryRead(r, out q) && q.Pos.Y == 2 && q.InCar && q.Mask && !q.Sneak && q.Seq == 9; };
        Expect(b[0] == (byte)MsgType.Associate && b.Length == AssociateState.WireSize + 1 && ok(b), "round trip " + b.Length); Expect(!ok(b.Take(b.Length - 1).ToArray()), "short");
        var c = (byte[])b.Clone(); c[c.Length - 2] = 7; Expect(!ok(c), "clip"); c = (byte[])b.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(c, 11); Expect(!ok(c), "NaN");
        foreach (var f in AssociateState.AnimFields) Expect(T("CodenameAI").Fields.Any(x => x.Name == f), f);
        AssociateRequest a; AssociateRecord rec; Expect(!AssociateRequest.TryParse(new byte[] { 4, 0, 0, 0, 0 }, out a) && !AssociateRecord.TryParse(new byte[] { 3, 0, 0 }, out rec), "bounds");
    }

    static void AssociateGlue3()
    {
        var a = Src("src", "Plugin", "AssociateSync.cs");
        Expect(a.Contains("_h.Patch(upd, prefix: gate); _h.Patch(trig, prefix: gate); _h.Patch(off, prefix: gate);") && a.Contains("MayTakeSeat(_inst.HumanPassenger())") && a.Contains("_c.transform.tag = \"Untagged\""), "gates");
        Expect(!a.Contains("FindObject") && !a.Contains("AdvanceStory"), "no scene search, no story step of its own");
    }

    static void CellGlue()
    {
        var c = new ObjectPageCache(); ObjectState s; Expect(!c.TryGet(CellDoor, out s), "an unfilled cache knows nothing: state 0 = closed");
        var w = Src("src", "Plugin", "WorldObjectSync.cs"); int a = w.IndexOf("void CloseCell("), b = w.IndexOf("RefreshKind(ki);", a), d = w.IndexOf("JailRules.CellTarget(", a);
        Expect(a > 0 && b > a && d > b, "refresh before the decision"); Expect(w.Contains("_cellTries < JailRules.MaxCellTries) _cellAgain = true"), "bounded retry");
        Expect(w.Contains("JailCellObjects.Contains(door)) _b.Repair(door);"), "teammate's PC restores only the player cell door");
    }
}
