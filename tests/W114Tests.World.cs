// W11.4 phase 4 tests: shared interactables (security panels + cables, light switches, fuse boxes, garage switches / doors, safes).
// 0.38.3: none of them was shared - PanelDeactivate / FlipSwitch / PowerOff / SwitchGarage / UnlockSafe changed only the PC that ran
// them (no proposal key, no census kind for garages, the safe census type was the scene's single SafeMaster).
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W114Tests
{
    static void Phase4()
    {
        Run("P4.01 rules: one hacker / safe cracker at a time (Busy for the other player, Stale once disarmed / open), holder-only progress + release, expiry after the reservation window, opened safe terminal, wrong epoch / absent requester refused; 0.38.3 had no decision at all (negative control)", InteractRulesTest);
        Run("P4.02 wire: 18 B request and 12 B page entries round-trip, malformed input refused, a full page fits StateEntry.MaxValueBytes", InteractWire);
        Run("P4.03 host book: epoch change starts every object fresh, holder leaving the region / disconnecting releases only its reservations, pages per kind sorted by hash", InteractBookTest);
        Run("P4.04 original IL anchors (Cecil 1.27c): PlayerScript.Update starts the panel minigame / flips lights / powers off / switches garages / cracks + opens safes; SafeMaster.Success -> UnlockSafe; PanelDeactivate clears working and gates Mission_Complete / AdvanceStory on complete_mission / advance_story; Garage_Switch.SwitchGarage toggles isOpen + OpenGarage(true)", InteractIl);
        Run("P4.05 every original member InteractSync binds exists with the accessor type (readiness: init refuses and rolls back otherwise)", InteractMembers);
        Run("P4.06 production: census kinds (SafeCrack, Garage_Switch, GarageDoor), WorldHost branch + page commit, proposal hook 18, plugin wiring, apply through the original methods under the bypass, client replica suppresses the story / mission step", InteractProductionScan);
    }

    static InteractRequest Req(InteractOp op, ObjectKind k, byte state = 0, byte aux = 0, ushort epoch = 3) { return new InteractRequest { Ns = 99, Epoch = epoch, Kind = k, Hash = 0xA1B2C3D4, Op = op, State = state, Aux = aux }; }

    static void InteractRulesTest()
    {
        string why; var none = new InteractEntry { Kind = ObjectKind.SecurityPanel, Hash = 0xA1B2C3D4 };
        Expect(InteractRules.Decide(Req(InteractOp.Reserve, ObjectKind.SecurityPanel), none, true, 1, 3, 999, out why) == ProposalCode.Accepted, "free panel reserved");
        var held = InteractRules.Apply(none, Req(InteractOp.Reserve, ObjectKind.SecurityPanel), 1);
        Expect(held.Holder == 1, "holder recorded");
        Expect(InteractRules.Decide(Req(InteractOp.Reserve, ObjectKind.SecurityPanel), held, true, 2, 3, 5, out why) == ProposalCode.Busy, "second hacker Busy: " + why);
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.SecurityPanel, 1), held, true, 2, 3, 5, out why) == ProposalCode.Busy, "other player cannot disarm while held");
        Expect(InteractRules.Decide(Req(InteractOp.Reserve, ObjectKind.SecurityPanel), held, true, 2, 3, InteractRules.ReservationSeconds + 1, out why) == ProposalCode.Accepted, "expired reservation free again");
        Expect(InteractRules.Decide(Req(InteractOp.Progress, ObjectKind.SecurityPanel, 0, 0x05), held, true, 2, 3, 5, out why) == ProposalCode.NotAuthorized, "progress only by the holder");
        Expect(InteractRules.Decide(Req(InteractOp.Progress, ObjectKind.SecurityPanel, 0, 0x05), held, true, 1, 3, 5, out why) == ProposalCode.Accepted, "holder cable progress");
        var prog = InteractRules.Apply(held, Req(InteractOp.Progress, ObjectKind.SecurityPanel, 0, 0x05), 1);
        Expect(prog.Aux == 0x05 && prog.Holder == 1, "cable mask kept with the reservation");
        Expect(InteractRules.Decide(Req(InteractOp.Release, ObjectKind.SecurityPanel), held, true, 2, 3, 5, out why) == ProposalCode.Unchanged, "release by a non-holder changes nothing");
        var done = InteractRules.Apply(prog, Req(InteractOp.Set, ObjectKind.SecurityPanel, InteractRules.PanelDisarmed, 0x05), 1);
        Expect(done.State == 1 && done.Holder == 0, "result ends the reservation");
        Expect(InteractRules.Decide(Req(InteractOp.Reserve, ObjectKind.SecurityPanel), done, true, 2, 3, 0, out why) == ProposalCode.Stale, "disarmed panel cannot be hacked again (Stale)");
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.SecurityPanel, 0), done, true, 1, 3, 0, out why) == ProposalCode.Accepted, "timed re-arm (original reenablePanel) accepted");
        // safes
        var safe = new InteractEntry { Kind = ObjectKind.Safe, Hash = 0xA1B2C3D4, State = InteractRules.SafeOpen };
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.Safe, 0), safe, true, 1, 3, 0, out why) == ProposalCode.Stale, "an opened safe never closes: " + why);
        Expect(InteractRules.Decide(Req(InteractOp.Reserve, ObjectKind.Safe), safe, true, 2, 3, 0, out why) == ProposalCode.Stale, "opened safe cannot be cracked");
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.Safe, 1), safe, true, 2, 3, 0, out why) == ProposalCode.Unchanged, "second unlock = Unchanged (no double)");
        // instant kinds
        var light = new InteractEntry { Kind = ObjectKind.LightSwitch, Hash = 0xA1B2C3D4 };
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.LightSwitch, 1), light, true, 2, 3, 0, out why) == ProposalCode.Accepted, "light on");
        Expect(InteractRules.Decide(Req(InteractOp.Reserve, ObjectKind.LightSwitch), light, true, 2, 3, 0, out why) == ProposalCode.Invalid, "light not reservable");
        Expect(InteractRules.Decide(Req(InteractOp.Set, InteractRules.GarageDoor, 1), new InteractEntry(), true, 2, 3, 0, out why) == ProposalCode.Accepted, "garage door open");
        // region / epoch
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.LightSwitch, 1, 0, 2), light, true, 2, 3, 0, out why) == ProposalCode.Stale, "other epoch Stale");
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.LightSwitch, 1), light, false, 2, 3, 0, out why) == ProposalCode.NotAuthorized, "requester not in the region");
        Expect(InteractRules.Decide(Req(InteractOp.Set, ObjectKind.Door, 1), light, true, 2, 3, 0, out why) == ProposalCode.Invalid, "doors stay with the W4.2B object registry");
        // NEGATIVE CONTROL: the 0.38.3 host had no branch for the key (the proposal fell through as unknown)
        var t = Src("Shared", "WorldTime.cs");
        Expect(t.Contains("p.Key == WorldKeys.InteractTxn"), "host branch present (0.38.3 had none: every panel / switch / garage / safe stayed local)");
    }

    static void InteractWire()
    {
        var r = new InteractRequest { Ns = -5, Epoch = 65000, Kind = ObjectKind.Safe, Hash = 0xFFFFFFFE, Op = InteractOp.Progress, State = 1, Aux = 0xA5 };
        var b = r.ToBytes(); Expect(b.Length == InteractRequest.Bytes, "18 B, got " + b.Length);
        InteractRequest x; Expect(InteractRequest.TryParse(b, out x) && x.Ns == -5 && x.Epoch == 65000 && x.Kind == ObjectKind.Safe && x.Hash == 0xFFFFFFFE && x.Op == InteractOp.Progress && x.State == 1 && x.Aux == 0xA5, "round trip");
        var bad = (byte[])b.Clone(); bad[6] = (byte)ObjectKind.Door; Expect(!InteractRequest.TryParse(bad, out x), "unsupported kind refused");
        bad = (byte[])b.Clone(); bad[11] = 9; Expect(!InteractRequest.TryParse(bad, out x), "unknown op refused");
        bad = (byte[])b.Clone(); bad[12] = 2; Expect(!InteractRequest.TryParse(bad, out x), "state 2 refused");
        Expect(!InteractRequest.TryParse(new byte[13], out x), "short refused");
        var l = new List<InteractEntry>(); for (int i = 0; i < InteractPage.PerPage; i++) l.Add(new InteractEntry { Kind = ObjectKind.LightSwitch, Hash = (uint)i, State = (byte)(i & 1), Holder = 0 });
        var page = InteractPage.Write(7, l, 0, l.Count);
        Expect(page.Length <= StateEntry.MaxValueBytes, "full page " + page.Length + " B fits");
        ushort ep; var back = new List<InteractEntry>();
        Expect(InteractPage.TryRead(page, out ep, back) && ep == 7 && back.Count == l.Count && back[5].Hash == 5 && back[5].State == 1, "page round trip");
        page[InteractPage.Header + 5] = 3; Expect(!InteractPage.TryRead(page, out ep, back) && back.Count == 0, "invalid state in a page refused whole");
        Expect(InteractRules.PageKey(ObjectKind.SecurityPanel, 0) == "wact7" && InteractRules.PageKey(ObjectKind.Safe, 2) == "wact5.2", "page keys");
        Expect(InteractPage.PerPage * InteractRules.MaxPages >= 400, "capacity per kind and region " + InteractPage.PerPage * InteractRules.MaxPages);
    }

    static void InteractBookTest()
    {
        var b = new InteractBook(); string why;
        b.SetEpoch(99, 3);
        Expect(b.Handle(2, Req(InteractOp.Reserve, ObjectKind.Safe), true, 10, out why) == ProposalCode.Accepted, "P2 cracks");
        Expect(b.Handle(1, Req(InteractOp.Reserve, ObjectKind.Safe), true, 11, out why) == ProposalCode.Busy, "P1 refused while P2 cracks");
        Expect(b.Handle(1, Req(InteractOp.Reserve, ObjectKind.Safe), true, 10 + InteractRules.ReservationSeconds + 1, out why) == ProposalCode.Accepted && b.Expired == 1, "abandoned reservation expires");
        var touched = new List<KeyValuePair<int, ObjectKind>>();
        Expect(b.ReleaseHolder(1, 99, touched) == 0, "holder still in the region keeps it");
        Expect(b.ReleaseHolder(1, 97, touched) == 1 && b.Get(99, ObjectKind.Safe, 0xA1B2C3D4).Holder == 0 && touched.Count == 1, "holder left -> released");
        Expect(b.Handle(2, Req(InteractOp.Set, ObjectKind.Safe, 1), true, 200, out why) == ProposalCode.Accepted, "open");
        Expect(b.Handle(1, Req(InteractOp.Set, ObjectKind.Safe, 1), true, 201, out why) == ProposalCode.Unchanged, "second open Unchanged (contents not doubled)");
        Expect(!b.SetEpoch(99, 3) && b.SetEpoch(99, 4) && b.Count == 0, "new region epoch (reload) starts fresh");
        Expect(b.Handle(2, Req(InteractOp.Set, ObjectKind.Safe, 1), true, 300, out why) == ProposalCode.Stale, "request of the old epoch Stale");
        b.Handle(2, new InteractRequest { Ns = 99, Epoch = 4, Kind = ObjectKind.LightSwitch, Hash = 9, Op = InteractOp.Set, State = 1 }, true, 0, out why);
        b.Handle(2, new InteractRequest { Ns = 99, Epoch = 4, Kind = ObjectKind.LightSwitch, Hash = 3, Op = InteractOp.Set, State = 1 }, true, 0, out why);
        var l = new List<InteractEntry>(); b.Entries(99, ObjectKind.LightSwitch, l);
        Expect(l.Count == 2 && l[0].Hash == 3 && l[1].Hash == 9, "page entries sorted");
    }

    static void InteractIl()
    {
        var ps = Body("PlayerScript", "Update");
        foreach (var m in new[] { "Begin_Minigame", "FlipSwitch", "PowerOff", "SwitchGarage", "CrackSafe", "UnlockSafe" })
            Expect(ps.Any(i => IsCall(i, m)), "PlayerScript.Update calls " + m);
        Expect(Body("SafeMaster", "Success").Any(i => IsCall(i, "UnlockSafe")), "SafeMaster.Success -> UnlockSafe");
        Expect(Body("HackingLaptop", "Panel_Deactivate").Any(i => IsCall(i, "PanelDeactivate")), "laptop hack -> PanelDeactivate");
        var pd = Body("SecurityPanel", "PanelDeactivate");
        Expect(pd.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "working")), "PanelDeactivate clears working");
        int cm = pd.FindIndex(i => i.OpCode == OpCodes.Ldfld && IsField(i, "complete_mission")), mc = pd.FindIndex(i => IsCall(i, "Mission_Complete"));
        int av = pd.FindIndex(i => i.OpCode == OpCodes.Ldfld && IsField(i, "advance_story")), st = pd.FindIndex(i => IsCall(i, "AdvanceStory"));
        Expect(cm >= 0 && mc > cm && av >= 0 && st > av, "Mission_Complete / AdvanceStory gated by complete_mission / advance_story (the client replica clears both)");
        var sw = Body("Garage_Switch", "SwitchGarage");
        Expect(sw.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "isOpen")) && sw.Any(i => IsCall(i, "OpenGarage")), "SwitchGarage toggles isOpen + OpenGarage");
        var og = Body("Garage_Switch", "OpenGarage");
        Expect(og.Any(i => IsCall(i, "AlertNPCsOnPossesion")), "OpenGarage(true) alerts NPCs (the replica passes false)");
        Expect(Body("LightSwitch", "FlipSwitch").Any(i => IsCall(i, "get_activeInHierarchy")), "FlipSwitch reads lightObject.activeInHierarchy (replica waits for a culled interior)");
        Expect(Body("Security_Panel_Minigame", "Close_Minigame").Any(i => IsCall(i, "LockpickDisable")), "Close_Minigame releases the player (refusal path)");
        var unlock = Body("SafeCrack", "UnlockSafe");
        Expect(unlock.Any(i => IsCall(i, "Destroy")), "UnlockSafe destroys the SafeCrack (terminal)");
    }

    static void InteractMembers()
    {
        var src = Src("Plugin", "InteractSync.cs"); var missing = new List<string>();
        var owners = new Dictionary<string, string> { { "_panelT", "SecurityPanel" }, { "_miniT", "Security_Panel_Minigame" }, { "_lightT", "LightSwitch" }, { "_fuseT", "FuseBoxSwitch" }, { "_gswT", "Garage_Switch" }, { "_gdoorT", "GarageDoor" }, { "_safeT", "SafeCrack" }, { "_masterT", "SafeMaster" } };
        int n = VerifyMembers(src, owners, missing);
        Expect(missing.Count == 0, "missing: " + string.Join(", ", missing));
        Expect(n >= 28, "members checked " + n);
        Expect(FindMethod(Types()["Security_Panel_Minigame"], "Detach_Cable", 1).Parameters[0].ParameterType.FullName == "System.Int32", "Detach_Cable(int)");
        Expect(FindMethod(Types()["Security_Panel_Minigame"], "Begin_Minigame", 1).Parameters[0].ParameterType.Name == "SecurityPanel", "Begin_Minigame(SecurityPanel)");
        Expect(FindField(Types()["SafeMaster"], "SC").FieldType.Name == "SafeCrack", "SafeMaster.SC");
        Expect(src.Contains("string missing = Missing()") || src.Contains("var missing = Missing()"), "readiness check before hooks");
        Expect(src.Contains("_h.UnpatchSelf()") && src.Contains("rolled back"), "failed init rolls back");
        Info(n + " members verified");
    }

    static void InteractProductionScan()
    {
        var id = Src("Shared", "WorldIdentity.cs");
        Expect(id.Contains("new KindInfo(ObjectKind.Safe,           \"SafeCrack\"") && id.Contains("\"Garage_Switch\"") && id.Contains("\"GarageDoor\""), "census kinds");
        var t = Src("Shared", "WorldTime.cs");
        var m = Method(t, "public ProposalCode Interact(byte slot, InteractRequest r, double now, out string why)");
        Expect(m.Contains("RegionObjectRecord.TryParse") && m.Contains("InteractBook.SetEpoch") && m.Contains("RegionOfSlot(slot) == r.Ns") && m.Contains("CommitInteract(r.Ns, r.Kind)"), "host decision bound to region epoch + presence");
        var ws = Src("Plugin", "WorldSync.cs");
        Expect(ws.Contains("ProposalResultHook18 != null && ProposalResultHook18(id, code)"), "client answers routed");
        var pl = Src("Plugin", "Plugin.cs");
        Expect(pl.Contains("_interact = new InteractSync(node, log, _world)") && pl.Contains("_interact.Update()") && pl.Contains("Release(ref _interact, \"INTERACT\")"), "plugin wiring");
        var s = Src("Plugin", "InteractSync.cs");
        var ap = Method(s, "bool Apply(InteractEntry x, Component c)");
        Expect(ap.Contains("_applying++") && ap.Contains("_panelDeactivate.Invoke") && ap.Contains("_flip.Invoke") && ap.Contains("_powerOff.Invoke") && ap.Contains("_gswOpenGarage.Invoke(c, new object[] { false })") && ap.Contains("_unlockSafe.Invoke"), "apply via original methods, no NPC alert on the garage replica");
        var pre = Method(s, "static void PanelPre(object __instance)");
        Expect(pre.Contains("!i._host") && pre.Contains("_setComplete(__instance, false)") && pre.Contains("_setAdvance(__instance, false)"), "client copy of PanelDeactivate never runs the story / mission step");
        Expect(Method(s, "static void PanelPost(object __instance)").Contains("_setComplete(__instance, _flags.Complete)"), "flags restored");
        Expect(Method(s, "static bool BeginPre(object __instance, object __0)").Contains("CancelMinigame"), "refused hack closes the original rig");
        Expect(Method(s, "static bool GarageNpcPre(object __instance)").Contains("owner == i._me"), "NPC garage use only on the simulation owner");
        foreach (var hook in new[] { "FlipPost", "PowerOffPost", "GaragePost", "GarageDoorPost", "CablePost" })
            Expect(Method(s, "static void " + hook + "(").Contains("Applying"), hook + " ignores replica application");
    }
}
