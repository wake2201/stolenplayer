// W9.1 offline tests: the defects of the 0.34.0 two-PC report. Real Shared code + source-glue scans of the Unity side.
// Pure checks prove rules / codecs / wiring only; audio, NPC behaviour, deformation, UI placement and door animation are
// PENDING MANUAL QA (TESTING.md section 64).
using System;
using System.Collections.Generic;
using System.IO;
using TS2MP.Shared;

static class W91Tests
{
    static int _passed, _failed;

    static int Main()
    {
        Run("01 penalty sequence 100000 -> 95000 -> 90250 -> 81225 (5 %, 5 %, 10 %), hearts 2 -> 1 -> 0 -> 0", PenaltySequence);
        Run("02 empty bank: 0 deducted, cash never charged (rule + log line)", EmptyBank);
        Run("03 economy QA: bank 100000 / cash 25000 seeded once, top-up and skill grants gated off, F10 button (no checkbox)", EconomyQa);
        Run("04 penalty logs authoritative bank + cash, Player-2 bank view applied log", BankLogs);
        Run("05 shared XP: P1 reward queued for P2 once, P2 reward to both once, replay -> Replayed, invalid refused", XpLedger_);
        Run("06 shared XP: one-time note key rewarded once (second reader Duplicate, no XP twice), random-id rewards independent", XpKeys);
        Run("07 shared XP: ack trims the queue, window <= 32, client applies each seq once (ascending), watermark survives restart", XpDelivery);
        Run("08 shared XP codecs: report 17 B, queue, ledger + client file round trip, corrupt / foreign refused", XpCodecs);
        Run("09 shared XP glue (W9.2): 12 original sources + cat hooked, P2 delta taken back, P2 reward via original AddXP on the host, keys w9", XpGlue);
        Run("10 Continue label kept over the Gley localization Refresh (first death)", LabelGlue);
        Run("11 respawn snaps the spray blur / gas dither filters to the original fade end state", SprayGlue);
        Run("12 stale officers: sight / hearing / alert / taser refused until the original Destroy; new pursuits unaffected", StaleCopGlue);
        Run("14 drone refused for the passenger too (original warning cant_launch_drone_location)", DronePassenger);
        Run("15 crashed drone = one shared world item (original drop object, host-committed, either player recovers once)", DroneShared);
        Run("16 observer engine audio: original audio object activated; damage: ImpactDeformable pipeline diagnostics (W9.3)", VehicleAudioDamage);
        Run("17 jail: player cell door + lock shared (census path ids), associate local, arrest re-imprisons, P2 beside the spawn", JailCell);
        Run("18 heart HUD above the minimap (not inside / below), above the wanted stars when they overlap, left at the top edge", HeartLayout);
        Run("19 shared vehicle wanted level: highest of the occupants, never added / lowered, same car + region only, 2 wire bits", Wanted);
        Run("20 resident reaction bridge: 26 B report, bounded host log, watermark replay, no loop, census identity", NpcHear);
        Run("13 versions: current mod 0.36.1, protocol 47 (W9.1 shipped 0.34.1 / 45), release timestamps per version (BepInEx cache)", Versions);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.1 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---------------------------------------------------------------- economy
    static void PenaltySequence()
    {
        var l = LifeLedger.Fresh(3);
        int bank = 100000;
        var a = l.Death(1, 0xA1, bank, 0); bank = a.CashAfter;
        Expect(a.HeartsBefore == 2 && a.HeartsAfter == 1 && a.Pct == 5 && bank == 95000, "first: " + a);
        var b = l.Death(1, 0xA2, bank, 0); bank = b.CashAfter;
        Expect(b.HeartsAfter == 0 && b.Pct == 5 && bank == 90250, "second: " + b);
        var c = l.Death(1, 0xA3, bank, 0); bank = c.CashAfter;
        Expect(c.HeartsAfter == 0 && c.Pct == 10 && bank == 81225, "third: " + c);
        var again = l.Death(1, 0xA3, bank, 0);
        Expect(again.Replayed && again.CashAfter == 81225, "same death id again charges nothing");
        var p2 = l.Death(2, 0xB1, bank, 0);
        Expect(p2.HeartsBefore == 2 && p2.Pct == 5 && l.P1.Hearts == 0, "Player 2 hearts independent of Player 1");
    }

    static void EmptyBank()
    {
        var l = LifeLedger.Fresh(3);
        var o = l.Death(1, 0xC1, 0, 50000);
        Expect(o.Penalty == 0 && o.CashAfter == 0 && o.Due == 2500 && o.Bank == 50000 && o.HeartsAfter == 1, "empty cash: heart used, 0 money, the bank is never a fallback");
        var s = Src("Plugin", "LifeSync.cs");
        Expect(s.Contains("shared cash was 0, nothing charged (the bank is never charged)") && s.Contains("bank (SPrefs BankBalance) unchanged"), "log explains a zero penalty");
    }

    static void EconomyQa()
    {
        var d = Src("Plugin", "DevTestMode.cs");
        // W9.3.1: the W9.1 toggle became the host preset "Herzen, Geld und XP testen" (src/Shared/DevTestOptions.cs)
        var q = DevTestOptions.HeartsMoneyXp();
        Expect(q.StartBank == 100000 && q.StartCash == 25000 && DevTestOptions.SeedMarkerKey == "TS2MP_DevSeed", "seed values + marker");
        Expect(!q.AutoRefill && !q.AllSkills && d.Contains("Options.AutoRefill") && d.Contains("Options.AllSkills"), "conveniences off in QA");
        Expect(d.Contains("\"BankBalance\", o.StartBank") && d.Contains("_setMoney(ps, o.StartCash)") && !q.SeedDue(1), "bank + cash seeded once");
        Expect(d.Contains("if (_client || (wal != null && wal.IsClient)) return;"), "host only");
        var m = Src("Plugin", "MultiplayerMenu.Dev.cs");
        Expect(m.Contains("DevOptionsSection();") && !m.Contains("GUILayout.Toggle("), "F10 buttons in the host section, no checkbox");
    }

    static void BankLogs()
    {
        var s = Src("Plugin", "LifeSync.cs");
        Expect(s.Contains("LIFE bank view applied on Player 2: shared bank"), "client UI reflection log");
    }

    // ---------------------------------------------------------------- shared XP
    static void XpLedger_()
    {
        var l = XpLedger.Fresh(9);
        XpGrant g;
        Expect(l.Decide(1, 0x1, 20, XpSource.Pickup, 0, out g) == XpDecision.Granted && g.Seq == 1 && g.Origin == 1 && g.Amount == 20, "P1 pickup queued for P2");
        Expect(l.ToP2 == 20 && l.ToP1 == 0, "P1 already had its XP from the original");
        Expect(l.Decide(2, 0x2, 35, XpSource.Mission, 0, out g) == XpDecision.Granted && g.Seq == 2 && g.Origin == 2, "P2 reward");
        Expect(l.ToP1 == 35 && l.ToP2 == 55, "P2 reward: P1 +35, P2 gets it back through the queue");
        Expect(l.Decide(2, 0x2, 35, XpSource.Mission, 0, out g) == XpDecision.Replayed && l.P2Seq == 2 && l.ToP1 == 35, "retransmitted report: nothing twice");
        Expect(l.Decide(2, 0x3, 0, XpSource.Mission, 0, out g) == XpDecision.Invalid && l.Decide(2, 0x4, 5, XpSource.Unknown, 0, out g) == XpDecision.Invalid
            && l.Decide(3, 0x5, 5, XpSource.Pickup, 0, out g) == XpDecision.Invalid && l.Decide(2, 0x6, XpRules.MaxAmount + 1, XpSource.Pickup, 0, out g) == XpDecision.Invalid, "invalid amount / source / slot");
        Expect(l.Decide(2, 0x3, 10, XpSource.Mission, 0, out g) == XpDecision.Invalid, "a refused id stays refused");
    }

    static void XpKeys()
    {
        var l = XpLedger.Fresh(9);
        XpGrant g;
        uint note = XpRules.Key("note:MadisonSt/DOMY/Dom 103/note");
        Expect(note != 0 && note == XpRules.Key("note:MadisonSt/DOMY/Dom 103/note") && XpRules.Key(null) == 0, "stable key");
        Expect(l.Decide(1, 0x10, 50, XpSource.Note, note, out g) == XpDecision.Granted, "first reader: both get it");
        Expect(l.Decide(2, 0x11, 50, XpSource.Note, note, out g) == XpDecision.Duplicate && l.ToP1 == 0 && l.P2Seq == 1, "second reader (P2): nobody gets it again");
        Expect(l.Decide(1, 0x12, 50, XpSource.Note, note, out g) == XpDecision.Duplicate, "P1 rereading: duplicate");
        Expect(l.Decide(1, 0x13, 20, XpSource.Pickup, 0, out g) == XpDecision.Granted && l.Decide(2, 0x14, 20, XpSource.Pickup, 0, out g) == XpDecision.Granted, "keyless rewards independent");
        Expect(l.Dups == 2, "dups counted");
    }

    static void XpDelivery()
    {
        var l = XpLedger.Fresh(9);
        XpGrant g;
        for (int i = 0; i < 40; i++) l.Decide(1, (ulong)(100 + i), 5, XpSource.Pickup, 0, out g);
        var w = l.Window();
        Expect(w.Items.Count == XpRules.QueueMax && w.Items[0].Seq == 1, "window bounded, oldest first");
        var c = new XpClientState { Record = 77 };
        var todo = c.ToApply(w);
        Expect(todo.Count == 32 && todo[0].Seq == 1 && todo[31].Seq == 32, "ascending");
        c.Applied = 32;
        Expect(c.ToApply(w).Count == 0, "applied entries never again");
        Expect(l.Ack(32) && !l.Ack(32) && !l.Ack(99) && l.P2Acked == 32, "ack monotonic, never beyond seq");
        w = l.Window();
        Expect(w.Items.Count == 8 && w.Items[0].Seq == 33, "rest delivered after the ack");
        XpClientState back; string why;
        Expect(XpClientState.TryDecode(c.Encode(), 77, out back, out why) && back.Applied == 32, "watermark survives restart: " + why);
        Expect(back.ToApply(w).Count == 8, "after restart only the new ones");
    }

    static void XpCodecs()
    {
        var r = new XpReport { Id = 0xABCDEF, Amount = 120, Source = XpSource.Hack, Key = 7 };
        XpReport r2;
        Expect(r.ToBytes().Length == 17 && XpReport.TryParse(r.ToBytes(), out r2) && r2.Id == r.Id && r2.Amount == 120 && r2.Source == XpSource.Hack && r2.Key == 7, "report round trip");
        var bad = r.ToBytes(); bad[12] = 99;
        Expect(!XpReport.TryParse(bad, out r2) && !XpReport.TryParse(new byte[16], out r2), "bad source / length");
        var q = new XpQueue(); q.Items.Add(new XpGrant { Seq = 4, Amount = 9, Source = XpSource.Note, Origin = 2 });
        XpQueue q2;
        Expect(XpQueue.TryParse(q.ToBytes(), out q2) && q2.Items.Count == 1 && q2.Items[0].Origin == 2 && q.ToBytes().Length == 14, "queue round trip");
        var l = XpLedger.Fresh(5); XpGrant g; l.Decide(1, 1, 10, XpSource.Note, 42, out g); l.Decide(2, 2, 11, XpSource.Pickup, 0, out g); l.Ack(1);
        XpLedger l2; string why;
        Expect(XpLedger.TryDecode(l.Encode(), 5, out l2, out why) && l2.P2Seq == 2 && l2.P2Acked == 1 && l2.Pending.Count == 1 && l2.KeyCount == 1 && l2.ToP1 == 11, "ledger round trip: " + why);
        Expect(l2.Decide(2, 2, 11, XpSource.Pickup, 0, out g) == XpDecision.Replayed && l2.Decide(2, 3, 10, XpSource.Note, 42, out g) == XpDecision.Duplicate, "seen ids + keys persisted");
        Expect(!XpLedger.TryDecode(l.Encode(), 6, out l2, out why) && !XpLedger.TryDecode(new byte[] { 1, 2, 3 }, 5, out l2, out why), "foreign profile / corrupt refused");
        var c = new XpClientState { Record = 3, Applied = 2 }; c.Unsent.Add(r);
        XpClientState c2;
        Expect(XpClientState.TryDecode(c.Encode(), 3, out c2, out why) && c2.Unsent.Count == 1 && c2.Unsent[0].Id == r.Id && !XpClientState.TryDecode(c.Encode(), 4, out c2, out why), "client file");
    }

    static void XpGlue()
    {
        var s = Src("Plugin", "SharedXpSync.cs");
        foreach (var h in new[] { "ItemID.Item_Picked", "ReadNote.BeginRead", "Mission_Item.MissionComplete1", "ContractUIObj.ClaimReward", "JobOffer.ClaimRewards", "ATM_Minigame_Manager.Victory", "Payphone.Success", "BlackBay_Object.SellIt", "CarController.HeavyItemPlaced", "VanHeavyItems.SaveXPForItems", "Inventory.FindHeavyInShopAndDestroy", "PlayerScript.OpenTownSelectionNoDelay" })
            Expect(s.Contains("\"" + h + "\""), "hook " + h);
        Expect(s.Contains("\"CatAI.TouchCat\""), "W9.2: the weekly cat reward (own eligibility) adds to the shared total");
        Expect(s.Contains("Revert(ps, amount);") && s.Contains("_cs.Unsent.Add(r); PersistClient();"), "P2 delta taken back and kept durable before sending");
        Expect(!s.Contains("Give(g.Amount") && s.Contains("_addXp.Invoke(_world.GameManagerObject") && s.Contains("Give(r.Amount, true);"), "W9.2: P2 rewards added once to the shared total via the original AddXP on the host; no queue apply on P2");
        Expect(s.Contains("if (_depth != 1) return;") && s.Contains("if (i == null || _applying) return;"), "outermost only, own grants never re-captured");
        Expect(s.Contains("pss != null && !pss.XpBaseApplied"), "reports sent only after the shared progression of the connection is in place");
        Expect(WorldKeys.IsW9(WorldKeys.Xp) && WorldKeys.IsW9(WorldKeys.XpAck) && WorldKeys.IsW9(WorldKeys.XpQueue), "w9 keys");
        var wt = Src("Shared", "WorldTime.cs");
        Expect(wt.Contains("p.Key == WorldKeys.Xp || p.Key == WorldKeys.XpAck || p.Key == WorldKeys.SkillOp) code = XpHook != null"), "host dispatch (own slot 2 only, inherited check)");
        Expect(Src("Plugin", "Plugin.cs").Contains("new SharedXpSync(node, log, _world)"), "built with the session systems");
    }

    // ---------------------------------------------------------------- respawn
    static void LabelGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        Expect(d.Contains("\"GleyLocalization.UnityUILocalizationComponent\", \"GleyLocalization.UnityUILocalizationComponent2\"") && d.Contains("\"LocRefreshPostfix\""), "Refresh postfix on both components");
        Expect(d.Contains("_ourText[c] = text;") && d.Contains("d._ourText.TryGetValue(c, out want)"), "relabelled text re-applied");
        Expect(DeathMenuRules.LoadSaveKey == "Continue", "original 'Continue' key");
    }

    static void SprayGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        Expect(d.Contains("SnapFilter(ps, \"blurHole\", \"Size\", 1f, false)") && d.Contains("SnapFilter(ps, \"dither_effect\", \"Distance\", 2f, true)") && d.Contains("b.enabled = false;"), "both filters snapped and disabled");
        Expect(d.Contains("string snap = SnapScreenEffects(ps);"), "called from the respawn status cleanup");
    }

    static void StaleCopGlue()
    {
        var g = Src("Plugin", "PursuitGuard.cs");
        foreach (var m in new[] { "\"Player_Is_Seen\"", "\"Player_Is_SeenChase\"", "\"WasAlerted\"", "\"Player_In_Hear_Range\"", "\"SeenPlayer\"", "\"GetTazed\"" }) Expect(g.Contains(m), "hook " + m);
        Expect(g.Contains("if (o == null || !o || !((Behaviour)o).isActiveAndEnabled) { _drop.Add(kv.Key); continue; }"), "released when the original Destroy removed the officer");
        Expect(Src("Plugin", "DeathSync.cs").Contains("_guard.MarkStaleCops(snap)"), "marked at the respawn's pursuit end");
        Expect(!g.Contains("StartPoliceChase\", new[] { typeof(int), _aiT }) != null) return false"), "new pursuits not blocked by the stale set");
    }

    static void DronePassenger()
    {
        var d = Src("Plugin", "DroneRecovery.cs");
        Expect(d.Contains("\"cant_launch_drone_location\""), "same original warning key as DroneManager.ActivateDrone IL_00b3");
        Expect(d.Contains("if (PassengerRefuses(__instance))"), "passenger check in the ActivateDrone prefix");
        Expect(Src("Plugin", "VehicleSync.cs").Contains("DroneRecovery.PassengerRiding = () => _ride != null;"), "riding = passenger seat of the original car");
        Expect(Src("Plugin", "VehicleSync.cs").Contains("DroneRecovery.PassengerRiding = null;"), "released on dispose");
    }

    static void DroneShared()
    {
        var d = Src("Plugin", "DroneRecovery.cs");
        var w = Src("Plugin", "WorldItemSync.cs");
        Expect(d.Contains("wis.RegisterLostDrone(found.GetComponent(_pickT), _preItem, out why)"), "crashed drone's original drop object registered");
        Expect(d.Contains("internal void SharedRegistered(bool ok)"), "client keeps the lost state until the host accepted");
        Expect(w.Contains("if (!Shareable(ItemOf(t.ItemId)) && !IsDrone(t.ItemId)) return ProposalCode.Invalid;"), "host accepts only drone drops of a drone item");
        Expect(w.Contains("if (t.Op == ItemOp.Drop && t.LostDrone != null)"), "client binds its existing object (no second spawn)");
        int a = w.IndexOf("internal bool RegisterLostDrone"); Expect(a > 0 && w.IndexOf("internal bool RegisterLostDrone", a + 1) < 0, "one registration method");
    }

    static void VehicleAudioDamage()
    {
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(Src("Plugin", "VehicleSync.State.cs").Contains("if (!s.gameObject.activeInHierarchy) ActivateAudioObj(lc, s);"), "observer activates the original audio object (CarController.Update IL_0190), now for every mirrored EVP source (W9.3)");
        Expect(v.Contains("for (var t = src.transform; t != null && t != lc.T; t = t.parent)"), "only the engine source's own parents below the car root");
        Expect(v.Contains("\" audioObjOn=\" + _audioObjActivations"), "counted in VEHICLE_STATS");
        var d = Src("Plugin", "DamageSync.cs");   // W9.3: ImpactDeformable state (the W9.1 VehicleDamage diagnostics proved the old path dead)
        Expect(d.Contains("\"VDAMAGE car \" + id + \" bound: ImpactDeformable \""), "per-car pipeline diagnostics");
        Expect(d.Contains("holder deformation on car") && d.Contains("deformation of car \" + m.Car + \" refused: \""), "report / refusal logged (bounded)");
    }

    static void JailCell()
    {
        var c = Src("Plugin", "WorldCensus.cs");
        Expect(c.Contains("AddDoors(cellDoor(c) as Component, doorT, cell, _cellObjs)"), "player cell door collected as a SHARED cell object");
        Expect(c.Contains("AddDoors(aDoor(c) as Component, doorT, _personal, null)") && c.Contains("AddDoors(aBail(c) as Component, doorT, _personal, null)"), "only the story associate stays local");
        Expect(c.Contains("if (cell.Contains(d.GetInstanceID())) { _cellObjs.Add(lp); break; }"), "the cell's own lock is shared with it");
        Expect(c.Contains("!_personal.Contains(comp.GetInstanceID())"), "census path identity (no name matching) for every non-personal object");
        var w = Src("Plugin", "WorldObjectSync.cs");
        Expect(w.Contains("Reimprison(census, now);\n            Reconcile(census, true);"), "arrest arrival re-imprisons BEFORE reconciling");
        Expect(w.Contains("Propose(kind, id.Hash, 0, ObjectOp.Set)") && w.Contains("Propose(kind, id.Hash, ObjectStateRules.LockLocked, ObjectOp.Set)"), "closed door + relocked lock as original transitions");
        Expect(ObjectStateRules.CheckTransition(ObjectKind.Lockpick, ObjectStateRules.LockUnlocked, ObjectStateRules.LockLocked, ObjectOp.Set) == null, "relock is an allowed original transition");
        Expect(ObjectStateRules.CheckTransition(ObjectKind.Door, ObjectStateRules.DoorOpen, 0, ObjectOp.Set) == null, "closing is allowed");
        var d = Src("Plugin", "DeathSync.cs");
        Expect(d.Contains("WorldObjectSync.JailArrestAt = Time.realtimeSinceStartup;"), "only an arrest (original SelectJail started) re-imprisons");
        // W9.3.2 supersedes the Player-2-only move: the arriving player (P1 or P2) moves when the teammate stands on the spawn
        Expect(d.Contains("JailPlacement.KeepSpawn(") && d.Contains("_vehicles.JailSpot("), "the arriving player takes a validated free spot inside the cell beside the original spawn");
        Expect(d.Contains("JailPlacement.Candidates(V(anchor), right.x, right.z, _world.LocalSlot, haveCell, V(cell.min), V(cell.max), _jailCand)"), "inside the cell trigger bounds (JailPlacement.InsideCell, inset 0.3 m)");
        Expect(Campaign_IsJailSlot(), "confiscation slots stay the arrested player's own (ItemJail = PlayerOwnP1)");
    }

    static bool Campaign_IsJailSlot() { return CampaignPolicy.IsJailSlot("ItemJail0") && CampaignPolicy.IsJailSlot("ItemJail29") && !CampaignPolicy.IsJailSlot("ItemJail"); }

    static void HeartLayout()
    {
        float x, y;
        // bottom-right minimap 1600..1880 x 760..1040, block 120 x 30, gap 8: above it, left-aligned, never overlapping it
        HeartHudRules.Place(1600, 760, 1880, false, 0, 0, 0, 0, 120, 30, 8, out x, out y);
        Expect(x == 1600 && y == 722 && y + 30 <= 760, "above the minimap: " + x + "," + y);
        // wanted stars directly above the minimap (1600..1800 x 700..740): block moves above the stars
        HeartHudRules.Place(1600, 760, 1880, true, 1600, 700, 1800, 740, 120, 30, 8, out x, out y);
        Expect(y + 30 <= 700 - 8 + 0.01f && y + 30 <= 760, "above the stars: " + y);
        // stars elsewhere (left side): unchanged
        HeartHudRules.Place(1600, 760, 1880, true, 20, 700, 200, 740, 120, 30, 8, out x, out y);
        Expect(y == 722, "stars elsewhere ignored");
        // minimap at the top edge: left of the minimap top, still not inside it
        HeartHudRules.Place(1600, 10, 1880, false, 0, 0, 0, 0, 120, 30, 8, out x, out y);
        Expect(x + 120 <= 1600 && y == 10, "left of a top-edge minimap: " + x + "," + y);
        var h = Src("Plugin", "HeartHud.cs");
        Expect(h.Contains("HeartHudRules.Place(left, top, right, stars"), "drawn with the tested layout");
        Expect(h.Contains("_pmStars = Fast.Getter<object>(_pmT, \"stars_parent\")"), "original wanted stars avoided");
        Expect(!h.Contains("below the minimap when there is room"), "old below-the-minimap layout gone");
        Expect(h.Contains("const int TW = 40, TH = 36, SS = 4;"), "supersampled icons");
    }

    static void Wanted()
    {
        // Example A / B: the lower occupant is raised to the higher level, never added
        Expect(WantedRules.RaiseTo(true, true, true, false, 0, 2, 3) == 2, "A: P2 0 -> 2 in P1's car");
        Expect(WantedRules.RaiseTo(true, true, true, false, 0, 3, 3) == 3, "B: P1 0 -> 3 when P2 enters");
        Expect(WantedRules.RaiseTo(true, true, true, false, 1, 2, 3) == 2, "C: new level in the car follows (highest, 1 -> 2, not 3)");
        Expect(WantedRules.RaiseTo(true, true, true, false, 2, 2, 3) == 0 && WantedRules.RaiseTo(true, true, true, false, 3, 1, 3) == 0, "equal / lower: nothing (no loop, never lowered)");
        Expect(WantedRules.RaiseTo(true, true, true, false, 0, 3, 2) == 2, "capped at the original maximum");
        Expect(WantedRules.RaiseTo(false, true, true, false, 0, 3, 3) == 0, "near the car / another car: nothing");
        Expect(WantedRules.RaiseTo(true, false, true, false, 0, 3, 3) == 0 && WantedRules.RaiseTo(true, true, false, false, 0, 3, 3) == 0, "other region / scene: nothing");
        Expect(WantedRules.RaiseTo(true, true, true, true, 0, 3, 3) == 0, "caught teammate: nothing");
        var r = new VehicleRecord { Driver = 1, Passenger = 2, Holder = 1, Region = 0 };
        Expect(WantedRules.SharedSeat(r, 1, 0) && WantedRules.SharedSeat(r, 2, 0), "both occupants (driver / passenger roles)");
        Expect(!WantedRules.SharedSeat(r, 2, Regions.None) && !WantedRules.SharedSeat(new VehicleRecord { Driver = 1, Holder = 1, Region = 0 }, 1, 0), "no passenger / other region: not shared");
        // wire: life byte bits 5-6, no extra bytes, cat / life bits untouched
        var s = new PlayerSnapshot { Slot = 2, Seq = 7, Pos = new Vec3(1, 2, 3), Life = LifeFlags.Down, Cat = false, Stars = 3, Lean = -5 };
        var w = new LiteNetLib.Utils.NetDataWriter(); PlayerStateCodec.Write(w, s);
        Expect(w.Length == PlayerStateCodec.WireSize, "wire size unchanged " + w.Length);
        var rd = new LiteNetLib.Utils.NetDataReader(w.CopyData()); rd.GetByte(); PlayerSnapshot b;
        Expect(PlayerStateCodec.TryRead(rd, out b) && b.Stars == 3 && b.Life == LifeFlags.Down && !b.Cat && b.Lean == -5, "stars round trip");
        var g = Src("Plugin", "WantedShare.cs");
        Expect(g.Contains("_activate.Invoke(pm, new object[] { (int)target, null, false })") && g.Contains("_addStar.Invoke(pm, null)"), "original Activate_Chase / AddNewStar (real police)");
        Expect(Src("Plugin", "PlayerSync.cs").Contains("s.Stars = WantedShare.LocalStars;"), "own level reported");
        Expect(Src("Plugin", "Plugin.cs").Contains("_wanted = new WantedShare(log, _world, _sync, _vehicles)"), "built with the session systems");
    }

    static void NpcHear()
    {
        var h = new NpcHeard { Ns = 7, Hash = 0xABCD1234, Pos = new Vec3(10, 1, -5), Flag = true, Time = 12f, Origin = 2 };
        NpcHeard b; Expect(h.ToBytes().Length == NpcHeard.WireSize && NpcHeard.TryParse(h.ToBytes(), out b) && b.Hash == h.Hash && b.Origin == 2 && b.Flag, "26 B report round trip");
        Expect(!NpcHeard.Valid(new NpcHeard { Hash = 1, Origin = 3 }) && !NpcHeard.Valid(new NpcHeard { Hash = 0, Origin = 1 }) && !NpcHeard.Valid(new NpcHeard { Hash = 1, Origin = 1, Pos = new Vec3(float.NaN, 0, 0) }), "invalid refused");
        var log = new NpcHearLog();
        for (int i = 0; i < 20; i++) log.Append(new NpcHeard { Ns = 1, Hash = (uint)(i + 1), Origin = (byte)(1 + i % 2), Time = 1 });
        Expect(log.Seq == 20 && log.Items.Count == NpcHearLog.MaxItems, "bounded window");
        Expect(log.From(18) == 14 && log.From(0) == 0 && log.From(20) == 16, "replay from the watermark (gap: what is left)");
        NpcHearLog d; Expect(NpcHearLog.TryDecode(log.Encode(), out d) && d.Seq == 20 && d.Items[15].Hash == 20, "log round trip");
        var bad = log.Encode(); bad[0] ^= 1; Expect(!NpcHearLog.TryDecode(bad, out d), "foreign bytes refused");
        var s = Src("Plugin", "NpcHearSync.cs");
        Expect(s.Contains("\"HeardSoundAction\", new[] { typeof(Vector3), typeof(bool), typeof(float) }"), "original reaction hooked");
        Expect(s.Contains("if ((_heardPos(ai) - pos).sqrMagnitude > 0.01f) return;"), "early returns of the original are not reported");
        Expect(s.Contains("if (h.Origin == _world.LocalSlot || census == null) continue;") && s.Contains("_replaying = true;"), "own reactions not replayed, replay not re-reported (no loop)");
        Expect(Src("Plugin", "WorldCensus.cs").Contains("info.Kind == ObjectKind.Resident && res == AddResult.Added && comp.GetType().Name == \"AI\""), "census path identity (never instance ids)");
        Expect(Src("Plugin", "LifeSync.cs").Contains("if (p.Key == WorldKeys.NpcHear) return NpcHook"), "host routes the proposal");
    }

    static void Versions()
    {
        Expect(ProtocolInfo.ModVersion == "0.37.4" && ProtocolInfo.ProtocolVersion == 55, "mod " + ProtocolInfo.ModVersion + " protocol " + ProtocolInfo.ProtocolVersion);
        var p = File.ReadAllText(Path.Combine(Root(), "tools", "package.ps1"));
        Expect(p.Contains("VersionStamp"), "ZIP entry timestamps derived from the version (BepInEx chainloader cache keys on the DLL write time)");
    }

    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
