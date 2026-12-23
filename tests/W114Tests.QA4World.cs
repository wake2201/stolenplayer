using System;
using System.Collections.Generic;
using System.Linq;
using TS2MP.Shared;

static partial class W114Tests
{
    static void WorldRespawn()
    {
        for (int mask = 0; mask < 32; mask++)
            Expect(RespawnRules.RepairOnFoot((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, (mask & 8) != 0, (mask & 16) != 0) == (mask == 0), "avoid unlocking a new interaction");
        var b = new InteractBook(); b.SetEpoch(99, 3); string why;
        var panel = Req(InteractOp.Reserve, ObjectKind.SecurityPanel);
        var safe = Req(InteractOp.Reserve, ObjectKind.Safe);
        b.Handle(1, safe, true, 0, out why); b.Handle(2, panel, true, 0, out why);
        panel.Op = InteractOp.Release;
        Expect(b.Handle(2, panel, true, 1, out why) == ProposalCode.Accepted && b.Get(99, safe.Kind, safe.Hash).Holder == 1, "arrest releases only interrupted player");
        foreach (var m in new[] { "UnhidePlayer", "SelectHand", "HackingPuzzleDisable", "PDADisable", "LockpickDisable", "AutoPickDisable", "MedLockDisable", "CutDisable", "CarAlarmDisable" })
            Expect(FindMethod(Types()["PlayerScript"], m, 0) != null, "native " + m);
        Expect(Body("Security_Panel_Minigame", "Close_Minigame").Any(x => IsCall(x, "LockpickDisable")) &&
            Body("SafeMaster", "StopCracking").Any(x => IsCall(x, "SafeDisable")) &&
            Body("PlayerScript", "HackingPuzzleDisable").Any(x => IsCall(x, "CloseHackingPuzzle")), "native teardown");
        var d = Src("Plugin", "DeathSync.cs");
        Expect(Method(d, "void Restore(").Contains("CloseLocalInteraction(ps)") && Method(d, "void OnCaughtShown(").Contains("InterruptLocalReservations()") &&
            !Method(d, "void SanityAfterRespawn(").Contains("FindObjectsOfType"), "local-only respawn");
        Expect(Method(Src("Plugin", "InteractSync.cs"), "internal bool OnProposalResult(").Contains("p.Interrupted || DeathSync.LocalDown"), "late grant cancelled");
    }

    static void WorldInteractions()
    {
        foreach (var edge in new[] {
            "HackingLaptop Update HackingPuzzleEnable", "GameManagerPuzzle FinishLevel Hacking_Complete",
            "PlayerScript Hacking_Complete Panel_Deactivate", "HackingLaptop Panel_Deactivate PanelDeactivate",
            "SecurityPanel PanelDeactivate HackedOpen", "Garage_Switch HackedOpen OpenGarage",
            "Garage_Switch OpenGarage SwitchOpen", "Garage_Switch OpenGarage Play", "CarGate Update set_localPosition",
            "SecurityPanel PanelDeactivate DisableCamera", "FuseBoxSwitch PowerOff PowerOut",
            "MailBox PlaceCamera RemoveItem", "MailBox RetrieveCamera AddItem", "MailBox RetrieveCamera DiscoverAllHabits",
            "Security_Panel_Minigame Detach_Cable set_isKinematic", "Security_Panel_Minigame Failure StartPoliceChase",
            "SafeCrack UnlockSafe set_enabled", "LightSwitch FlipSwitch SetActive" })
        {
            var p = edge.Split(' ');
            Expect(Body(p[0], p[1]).Any(x => IsCall(x, p[2])), edge);
        }
        foreach (byte actor in new byte[] { 1, 2 })
        {
            byte other = (byte)(3 - actor);
            var b = new InteractBook(); b.SetEpoch(99, 3); string why;
            var panel = ObjectKind.SecurityPanel;
            Expect(b.Handle(actor, Req(InteractOp.Reserve, panel), true, 1, out why) == ProposalCode.Accepted, "puzzle");
            Expect(b.Handle(other, Req(InteractOp.Reserve, panel), true, 2, out why) == ProposalCode.Busy, "locked");
            foreach (byte mask in new byte[] { 1, 8, 1 })
                b.Handle(actor, Req(InteractOp.Progress, panel, 0, mask), true, 3, out why);
            Expect(b.Handle(actor, Req(InteractOp.Set, panel, 1), true, 4, out why) == ProposalCode.Accepted && b.Get(99, panel, 0xA1B2C3D4).Aux == 9, "combined detached slots");
            var gate = ObjectKind.GarageSwitch;
            Expect(b.Handle(actor, Req(InteractOp.Set, gate, 1, 1), true, 5, out why) == ProposalCode.Accepted, "HackedOpen");
            Expect(b.Handle(other, Req(InteractOp.Set, gate, 0), true, 6, out why) == ProposalCode.Accepted && b.Get(99, gate, 0xA1B2C3D4).Aux == 1, "close retains hack");
            Expect(b.Handle(actor, Req(InteractOp.Set, ObjectKind.LightSwitch, 0), true, 7, out why) == ProposalCode.Accepted, "first off is a real transition");
            foreach (byte state in new byte[] { 1, 0 })
                Expect(b.Handle(actor, Req(InteractOp.Set, ObjectKind.FuseBox, state), true, 8, out why) == ProposalCode.Accepted, "power edge");
            var box = ObjectKind.MailBox;
            foreach (byte state in new byte[] { 1, 0 })
            {
                byte slot = state == 1 ? actor : other;
                var r = Req(InteractOp.Reserve, box, state);
                Expect(b.Handle(slot, r, true, 9, out why) == ProposalCode.Accepted && b.Handle((byte)(3-slot), r, true, 10, out why) == ProposalCode.Busy, "only one camera actor");
                r.Op = InteractOp.Set; r.Due = state == 1 ? 12345 : 0;
                InteractRequest parsed;
                Expect(InteractRequest.TryParse(r.ToBytes(), out parsed) && parsed.Due == r.Due, "native due hour");
                Expect(b.Handle(slot, parsed, true, 11, out why) == ProposalCode.Accepted && b.Handle(slot, parsed, true, 12, out why) != ProposalCode.Accepted, "single camera mutation");
                var items = new List<InteractEntry>(); b.Entries(99, box, items); ushort epoch;
                var page = InteractPage.Write(3, items, 0, 1);
                Expect(InteractPage.TryRead(page, out epoch, items) && items[0].Due == r.Due && items[0].Holder == 0, "late join");
            }
        }
        string src = Src("Plugin", "InteractSync.cs");
        Expect(Method(src, "static bool PuzzlePre(").Contains("InteractOp.Reserve") && Method(Src("Plugin", "InteractSync.Mail.cs"), "void MailShow(").Contains("_checkMail.Invoke") && !Method(src, "bool Apply(InteractEntry").Contains("_retrieve.Invoke"), "reservation and inventory-free replica");
    }

    static void WorldTransfer()
    {
        for (byte owner = 1; owner <= 2; owner++)
        {
            byte next = (byte)(3 - owner);
            var b = new NerLeaseBook();
            var players = new NerPlayer[3];
            players[1] = players[2] = new NerPlayer { Connected = true, FrozenSince = -1 };
            NerLease first, revoke, last;
            Expect(b.Tick(97, (byte)(1 << owner), players, 0, out first) && first.Holds(owner), "first owner");
            players[owner].FrozenSince = 1;
            Expect(b.Tick(97, 6, players, 90, out revoke) && NerTransfer.Advance(first, revoke), "revoked");
            Expect(NerTransfer.Matches(revoke, first.Epoch, owner, true) && !NerTransfer.Matches(revoke, first.Epoch, owner, false), "release only");
            NerLease premature;
            Expect(!b.TickConnected(97, 6, players, 100, out premature), "timeout never bypasses connected release");
            Expect(b.OnRelease(new NerRelease { Region = 97, Epoch = first.Epoch, Slot = owner }, 91, out last) && last.Holds(next), "takeover");
            Expect(NerTransfer.Advance(revoke, last) && !NerTransfer.Advance(last, revoke) && !NerTransfer.Advance(revoke, first) && !NerTransfer.Matches(last, first.Epoch, owner, true), "stale grant/revoke/release");
            var book = new NerBook();
            var state = new NerState { Kind = NerKind.Resident, Id = 123, Life = 1 };
            var baseSet = new List<NerRecord> { new NerRecord { State = state } };
            var removed = new List<ulong>(); var added = new List<ulong>(); NerEntry entry;
            book.ApplyBaseline(owner, baseSet, 1, removed, added, 12);
            Expect(book.ApplyState(owner, state, 11, 2, out entry) == NerApply.OldSnapshot, "late snapshot discarded after baseline");
            state.X = 9;
            Expect(book.ApplyState(owner, state, 15, 3, out entry) == NerApply.Applied, "new pose");
            book.ApplyBaseline(owner, baseSet, 4, removed, added, 13);
            Expect(book.TryGet(state.Key, out entry) && entry.Rec.State.X == 9, "overtaking pose preserved");
            var inbound = new NerInbound(97, owner);
            var records = new List<NerRecord>(); var complete = new List<NerRecord>();
            var h = new NerBaselineHeader { Region = 97, Owner = owner, Id = 3, Epoch = 1, Parts = 1 };
            Expect(inbound.OnBaselinePart(h, records, complete), "empty scene");
            h.Id--; Expect(!inbound.OnBaselinePart(h, records, complete), "old baseline");
            h.Id = 4; h.Parts = 2;
            Expect(!inbound.OnBaselinePart(h, records, complete), "partial");
            h.Part++; h.Epoch++;
            Expect(!inbound.OnBaselinePart(h, records, complete) && inbound.NeedsResync, "mixed epoch");
            Expect(NerTransfer.Restore(NerTransfer.Navigation(true), false) && !NerTransfer.Restore(NerTransfer.Navigation(false), true), "native agent state wins over pre-gate LOD");
        }
        var world = Src("Plugin", "NerWorld.cs");
        Expect(!Method(world, "void Release(").Contains("HostCommit(") && Method(world, "void ChangeRegion(").Contains("a.LeaveRegion()"), "no recursion, native caches invalidated");
        foreach (var adapter in new[] { "Residents", "Pedestrians", "Traffic" })
            Expect(Method(Src("Plugin", "Ner" + adapter + ".cs"), "void LeaveRegion(").Contains("_byIid.Clear()"), "rebind " + adapter);
    }
}
