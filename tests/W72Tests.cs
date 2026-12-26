// W7.2 / W8 offline tests: personal save rollback (PersonalSave.cs: XP / checkpoint codecs, rollback plan, request codec,
// nonce window), Player-2 book v6 (checkpoint / XP / nonces, v5 migration, exactly-once rollback, stale create), death-menu
// and pause rules, heavy-cargo scale rule, duplicate caught-event logging, jail Continue, Unity glue source scans.
// Real Shared code; in-game behaviour is PENDING MANUAL QA (TESTING.md section 61).
using System;
using System.Collections.Generic;
using System.IO;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W72Tests
{
    static int _passed, _failed;

    static int Main()
    {
        Run("01 cargo scale: own world scale kept within 1 %, never a reset, unknown / degenerate reference never touched", Scale);
        Run("02 duplicate GotCaught: logged once, then every 600th; Continue inside the jail returns to the cell", DuplicateAndJail);
        Run("03 XP codec: round trip, skills > 64, upgrades, invalid / absurd / NaN / oversized / wrong version refused", XpCodec);
        Run("04 personal keys: allowlist only (XP keys, Skill_<n>, Item_<id>, tools, known extra skills)", Keys);
        Run("05 checkpoint file: round trip, checksum / magic / truncation / trailing / version / foreign slot / profile refused", CheckpointFile);
        Run("06 rollback plan: items back to the checkpoint, shared moves kept, never below zero, untouched items unchanged", PlanItems);
        Run("07 rollback money: own net change undone, world money taken since kept, clamp, idempotent second rollback", PlanMoney);
        Run("08 P1 money mark: shared balance minus the Player-2 wallet; a Player-2 change never moves Player 1's mark", HostMark);
        Run("09 refusal: none / foreign slot / other campaign / invalid XP -> nothing applied", Refusals);
        Run("10 P2 book: checkpoint of the committed record only (stale rev refused), sequence increases", BookCreate);
        Run("11 P2 book rollback: exactly once per nonce, wallet journal entry, spend mark, XP restored, rev + 1", BookRollback);
        Run("12 P2 book: world pickups / storage moves since the checkpoint survive a rollback (no duplication / loss)", BookShared);
        Run("13 P2 book v6: round trip with checkpoint / XP / nonces; v5 file migrates; corrupt checkpoint block refused", BookFile);
        Run("14 P2 XP: persistent, unchanged report = Unchanged, invalid refused, fills a checkpoint without XP", BookXp);
        Run("15 request codec: 12 B, create / rollback, zero nonce / jail rollback / bad op / bad length refused", Request);
        Run("16 nonce window: bounded 32, oldest evicted, duplicates ignored", Nonces);
        Run("17 death menu rules: three actions on the police set except the bank heist, hardcore hides Load Save", DeathMenu);
        Run("18 pause rules: no save in a session (quit / quicksave key / slots), autosave kept, single-player unchanged", Pause);
        Run("19 glue: death menu (W9: no rollback, death charged once at episode begin, Home via LoadMenu -> SelectHideout, never LoadCheckpoint)", DeathGlue);
        Run("20 glue: pause menu (QuitGame forced no-save, quicksave refused with the original key, save tab hidden, restored)", PauseGlue);
        Run("21 glue: respawn repair (stale stars / taser cop / camera flags) never destroys police; a new crime keeps its chase", RepairGlue);
        Run("22 glue: heavy cargo keeps its world scale (SetParent worldPositionStays, no Vector3.one)", CargoGlue);
        Run("23 glue: W9 progression persistence (P1 record + watermark, never older than live, no rollback; P2 XP in the book)", PersistGlue);
        Run("24 versions: current protocol and mod version, keys registered", Versions);
        Run("25 drone crash: loss = flight off AND unassigned (landing keeps the drone), lost drone counted once until picked up", DroneRules_);
        Run("26 glue: crashed drone exact object allowed once for Player 2 only, original pickup / in-range branch mirrored once", DroneGlue);
        Run("27 observer engine audio: original sources mirrored (W9.3 supersedes the speed ranges); name tags / blip not tied to the debug overlay", AudioAndLabels);
        Run("28 cat: own weekly reward flag travels with the personal XP (rejoin never re-arms it), allowlisted", Cat);
        Console.WriteLine(_failed == 0 ? "W72 TESTS PASSED (" + _passed + ")" : "W72 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    static PersonalXp Xp(int lvl = 7)
    {
        var x = new PersonalXp { Lvl = lvl, XPPoints = 3, XP = 120.5f, MaxXP = 400f, SpecialPoints = 1, ThiefScore = 900, ExtraPoints = 2 };
        x.Learned.Add(0); x.Learned.Add(5); x.Learned.Add(70);
        x.Upgrades["Lockpicking"] = 2;
        return x;
    }

    static PersonalCheckpoint Cp(byte slot = 1, int profile = 4)
    {
        var c = new PersonalCheckpoint { Slot = slot, Profile = profile, Seq = 3, CreatedUtcTicks = 123456789L, Reason = CheckpointReason.OriginalSave, Region = 1, BatonLife = 80, CrowbarLife = 60, MoneyMark = 1000, SpendMark = 50, Xp = Xp() };
        c.Items[10] = 2; c.Items[20] = 1;
        return c;
    }

    // ---------------------------------------------------------------- 01
    static void Scale()
    {
        var own = new Vec3(0.8f, 0.8f, 0.8f);
        Expect(!ScaleRules.NeedsFix(own, new Vec3(0.805f, 0.8f, 0.799f)), "within 1 %: untouched");
        Expect(ScaleRules.NeedsFix(own, new Vec3(0.2f, 0.2f, 0.2f)), "tiny (inherited car-root scale): fixed");
        Expect(ScaleRules.NeedsFix(own, new Vec3(0.8f, 0.8f, float.NaN)), "NaN axis: fixed");
        Expect(!ScaleRules.NeedsFix(new Vec3(0, 1, 1), new Vec3(5, 5, 5)) && !ScaleRules.NeedsFix(new Vec3(float.NaN, 1, 1), new Vec3(5, 5, 5)), "unknown reference: never touched");
        Expect(ScaleRules.NeedsFix(new Vec3(2, 1, 0.5f), new Vec3(1, 1, 1)), "non-uniform own scale: a reset to one is detected as wrong");
        Expect(ScaleRules.Valid(new Vec3(-1, 1, 1)) && !ScaleRules.Valid(new Vec3(1, 0, 1)), "mirrored ok, zero axis invalid");
    }

    // ---------------------------------------------------------------- 02
    static void DuplicateAndJail()
    {
        int logged = 0; for (long i = 1; i <= 1800; i++) if (DeathRules.LogDuplicate(i)) logged++;
        Expect(DeathRules.LogDuplicate(1) && !DeathRules.LogDuplicate(2) && DeathRules.LogDuplicate(600) && logged == 4, "1 + every 600th (" + logged + " lines for 1800 frames)");
        Expect(!DeathRules.LogDuplicate(0), "no duplicate: nothing");
        Expect(DeathRules.ContinueReturnsToCell(DeathRules.JailRegion) && !DeathRules.ContinueReturnsToCell(1) && DeathRules.JailRegion == 93, "jail region 93");
    }

    // ---------------------------------------------------------------- 03
    static void XpCodec()
    {
        var x = Xp(); byte[] d; PersonalXp y;
        Expect(x.TryEncode(out d) && PersonalXp.TryParse(d, out y) && y.SameContent(x) && y.Learned.Contains(70) && y.Upgrades["Lockpicking"] == 2, "round trip");
        Expect(d.Length < PersonalXp.MaxWire, "small (" + d.Length + " B)");
        var bad = Xp(); bad.Lvl = -1; Expect(!bad.TryEncode(out d), "negative level refused");
        bad = Xp(); bad.XP = float.NaN; Expect(!bad.TryEncode(out d), "NaN refused");
        bad = Xp(); bad.Learned.Add(PersonalXp.MaxSkills); Expect(!bad.TryEncode(out d), "skill index out of range refused");
        bad = Xp(); for (int i = 0; i < PersonalXp.MaxUpgrades + 1; i++) bad.Upgrades["s" + i] = 1; Expect(!bad.TryEncode(out d), "too many upgrades refused");
        x.TryEncode(out d); var v = (byte[])d.Clone(); v[0] = 9; Expect(!PersonalXp.TryParse(v, out y), "unknown version refused");
        var tr = new byte[d.Length - 3]; Array.Copy(d, tr, tr.Length); Expect(!PersonalXp.TryParse(tr, out y), "truncated refused");
        var tail = new byte[d.Length + 1]; Array.Copy(d, tail, d.Length); Expect(!PersonalXp.TryParse(tail, out y), "trailing byte refused");
        Expect(!PersonalXp.TryParse(null, out y) && !PersonalXp.TryParse(new byte[PersonalXp.MaxWire + 1], out y), "null / oversized refused");
        var c = x.Clone(); c.Learned.Add(9); Expect(!c.SameContent(x) && x.Clone().SameContent(x), "clone independent");
    }

    // ---------------------------------------------------------------- 04
    static void Keys()
    {
        var extra = new HashSet<string> { "Lockpicking" };
        foreach (var k in PersonalKeys.XpKeys) Expect(PersonalKeys.IsPersonalKey(k, extra), k);
        Expect(PersonalKeys.IsPersonalKey("Skill_5", extra) && !PersonalKeys.IsPersonalKey("Skill_" + PersonalXp.MaxSkills, extra) && !PersonalKeys.IsPersonalKey("Skill_x", extra), "skills bounded");
        Expect(PersonalKeys.IsPersonalKey("Item_12", extra) && !PersonalKeys.IsPersonalKey("Item_TV_House3", extra), "numeric backpack keys only (Item_<name> = world loot flag)");
        Expect(PersonalKeys.IsPersonalKey("BatonLife", extra) && PersonalKeys.IsPersonalKey("Lockpicking", extra), "tools + known extra skills");
        foreach (var k in new[] { "moneyAm", "Story", "HouseNr", "HeavyVan_0", "Storage_1", "CarFuel", "", null })
            Expect(!PersonalKeys.IsPersonalKey(k, extra), "shared / world key never personal: " + k);
    }

    // ---------------------------------------------------------------- 05
    static void CheckpointFile()
    {
        var c = Cp(); c.NoteShared(10, -1); c.SharedMoney = 30;
        var f = c.EncodeFile(); PersonalCheckpoint r; string why;
        Expect(PersonalCheckpoint.TryDecodeFile(f, 1, 4, out r, out why) && r.Seq == 3 && r.CountOf(10) == 2 && r.SharedOf(10) == -1 && r.SharedMoney == 30 && r.Xp.SameContent(c.Xp) && r.BatonLife == 80, "round trip: " + why);
        var b = (byte[])f.Clone(); b[20] ^= 0x40; Expect(!PersonalCheckpoint.TryDecodeFile(b, 1, 4, out r, out why) && r == null && why == "checksum", "bit flip -> checksum: " + why);
        b = (byte[])f.Clone(); b[0] ^= 1; Expect(!PersonalCheckpoint.TryDecodeFile(b, 1, 4, out r, out why), "magic");
        var t = new byte[f.Length - 5]; Array.Copy(f, t, t.Length); Expect(!PersonalCheckpoint.TryDecodeFile(t, 1, 4, out r, out why), "truncated");
        Expect(!PersonalCheckpoint.TryDecodeFile(new byte[0], 1, 4, out r, out why) && !PersonalCheckpoint.TryDecodeFile(null, 1, 4, out r, out why), "empty");
        Expect(!PersonalCheckpoint.TryDecodeFile(f, 2, 4, out r, out why) && why.Contains("P1"), "other player's checkpoint refused");
        Expect(!PersonalCheckpoint.TryDecodeFile(f, 1, 5, out r, out why) && why.Contains("profile"), "other campaign refused");
        var w = new NetDataWriter(); c.Write(w); var body = w.CopyData(); body[0] = 7;
        var rd = new NetDataReader(body); Expect(!PersonalCheckpoint.TryRead(rd, out r, out why) && why.Contains("version"), "unknown version refused");
        var noXp = Cp(); noXp.Xp = null; Expect(PersonalCheckpoint.TryDecodeFile(noXp.EncodeFile(), 1, 4, out r, out why) && r.Xp == null, "checkpoint without XP");
    }

    // ---------------------------------------------------------------- 06
    static void PlanItems()
    {
        var c = Cp();
        var now = new SortedDictionary<int, int> { { 10, 5 }, { 30, 4 } };   // 10: +3 since, 20: used up, 30: new
        var p = PersonalRollback.Plan(c, now, 1000);
        Expect(p.Items[10] == 2 && p.Items[20] == 1 && !p.Items.ContainsKey(30), "back to the checkpoint backpack");
        Expect(p.UnitsRemoved == 3 + 4 && p.UnitsRestored == 1 && p.ItemTypesChanged == 3, "counts: " + p.Summary());
        c.NoteShared(10, -2);                       // two of item 10 went to the shared locker since
        c.NoteShared(30, +1);                       // one of item 30 picked up from the shared world
        p = PersonalRollback.Plan(c, now, 1000);
        Expect(!p.Items.ContainsKey(10) && p.Items[30] == 1, "shared moves kept: deposited units not restored, picked-up unit kept");
        c.NoteShared(20, -5); p = PersonalRollback.Plan(c, now, 1000);
        Expect(!p.Items.ContainsKey(20), "never below zero");
        var same = PersonalRollback.Plan(Cp(), new SortedDictionary<int, int> { { 10, 2 }, { 20, 1 } }, 1000);
        Expect(same.ItemTypesChanged == 0 && same.MoneyDelta == 0, "already at the checkpoint: nothing changes");
        Expect(p.BatonLife == 80 && p.CrowbarLife == 60 && p.Xp != null && p.Xp.Lvl == 7, "tools + XP from the checkpoint");
    }

    // ---------------------------------------------------------------- 07
    static void PlanMoney()
    {
        var c = Cp();                                // mark 1000
        var p = PersonalRollback.Plan(c, null, 1500);
        Expect(p.MoneyDelta == -500 && p.NewMoneyMark == 1000, "earned 500 since -> undone");
        p = PersonalRollback.Plan(c, null, 700);
        Expect(p.MoneyDelta == 300 && p.NewMoneyMark == 1000, "spent 300 since -> refunded");
        c.SharedMoney = 200; p = PersonalRollback.Plan(c, null, 1500);
        Expect(p.MoneyDelta == -300 && p.NewMoneyMark == 1200, "world money taken since (200) kept: shared world is not rolled back");
        var again = PersonalRollback.Plan(c, null, p.NewMoneyMark);
        Expect(again.MoneyDelta == 0, "second rollback: idempotent");
        p = PersonalRollback.Plan(Cp(), null, int.MaxValue);
        Expect(p.MoneyDelta == -WalletRules.MaxDelta, "clamped to the wallet delta limit");
    }

    // ---------------------------------------------------------------- 08
    static void HostMark()
    {
        int balance = 5000, p2w = 1200;
        int m = PersonalRollback.HostMoneyMark(balance, p2w);
        Expect(m == 3800, "balance - P2 wallet");
        Expect(PersonalRollback.HostMoneyMark(balance + 300, p2w + 300) == m && PersonalRollback.HostMoneyMark(balance - 700, p2w - 700) == m, "a Player-2 change / rollback moves both: P1 mark unchanged");
        Expect(PersonalRollback.HostMoneyMark(int.MinValue, int.MaxValue) == int.MinValue, "saturating");
    }

    // ---------------------------------------------------------------- 09
    static void Refusals()
    {
        Expect(PersonalRollback.Refusal(null, 1, 4) != null, "no checkpoint");
        Expect(PersonalRollback.Refusal(Cp(2, 4), 1, 4) != null, "foreign slot");
        Expect(PersonalRollback.Refusal(Cp(1, 9), 1, 4) != null, "other campaign");
        var c = Cp(); c.Xp.Lvl = -5; Expect(PersonalRollback.Refusal(c, 1, 4) != null, "invalid XP");
        Expect(PersonalRollback.Refusal(Cp(), 1, 4) == null, "valid");
    }

    static P2Book Book()
    {
        var r = P2Inventory.Initial(false); r.Id = 77; r.Rev = 5; r.Wallet = 300; r.Spend = 40; r.BatonLife = 90; r.CrowbarLife = 70;
        r.Set(10, 2); r.Set(20, 1);
        return new P2Book(r, 0) { HistoryId = 77 };
    }

    // ---------------------------------------------------------------- 10
    static void BookCreate()
    {
        var b = Book(); string why;
        Expect(b.CreateCheckpoint(4, CheckpointReason.OriginalSave, 1, 1, out why) == ProposalCode.Stale && b.Checkpoint == null, "older client rev: Stale, nothing stored");
        Expect(b.CreateCheckpoint(5, CheckpointReason.OriginalSave, 1, 1, out why) == ProposalCode.Accepted && b.Checkpoint.Seq == 1 && b.Checkpoint.Slot == 2 && b.Checkpoint.Profile == 77, "committed rev: stored");
        Expect(b.Checkpoint.CountOf(10) == 2 && b.Checkpoint.MoneyMark == 300 && b.Checkpoint.SpendMark == 40 && b.Checkpoint.BatonLife == 90, "snapshot of the record");
        Expect(b.CreateCheckpoint(5, CheckpointReason.SessionStart, 2, 2, out why) == ProposalCode.Accepted && b.Checkpoint.Seq == 2 && b.Checkpoint.Reason == CheckpointReason.SessionStart, "sequence increases");
        var nb = new P2Book(null, 0); Expect(nb.CreateCheckpoint(0, CheckpointReason.OriginalSave, 1, 1, out why) == ProposalCode.Busy, "no record: Busy");
    }

    // ---------------------------------------------------------------- 11
    static void BookRollback()
    {
        var b = Book(); string why; RollbackPlan plan; int wd; uint ws;
        Expect(b.Rollback(11, out plan, out wd, out ws, out why) == ProposalCode.Invalid && b.RollbacksRefused == 1, "no checkpoint: refused, nothing changed");
        bool ch; b.SetXp(Xp(3), out ch);
        b.CreateCheckpoint(5, CheckpointReason.OriginalSave, 1, 1, out why);
        // progress after the checkpoint: items, money, spend, XP
        var n = b.Rec.Clone(); n.Set(10, 6); n.Set(20, 0); n.Wallet = 900; n.Spend = 140; n.BatonLife = 10; n.Rev = 6; b.Rec = n;
        b.SetXp(Xp(9), out ch);
        uint wsBefore = b.WalletSeq; int logBefore = b.WalletLog.Count;
        Expect(b.Rollback(11, out plan, out wd, out ws, out why) == ProposalCode.Accepted, "rollback: " + why);
        Expect(b.Rec.CountOf(10) == 2 && b.Rec.CountOf(20) == 1 && b.Rec.Wallet == 300 && b.Rec.Spend == 40 && b.Rec.BatonLife == 90 && b.Rec.Rev == 7, "record = checkpoint, rev + 1 (" + b.Rec + ")");
        Expect(wd == -600 && ws == wsBefore + 1 && b.WalletLog.Count == logBefore + 1 && b.WalletLog[b.WalletLog.Count - 1].Delta == -600, "own net +600 undone through the wallet journal");
        Expect(b.Xp.Lvl == 3, "XP back to the checkpoint's");
        var rec = b.Rec;
        Expect(b.Rollback(11, out plan, out wd, out ws, out why) == ProposalCode.Unchanged && ReferenceEquals(b.Rec, rec) && wd == 0, "same nonce again: Unchanged, applied exactly once");
        Expect(b.Rollback(0, out plan, out wd, out ws, out why) == ProposalCode.Invalid, "zero nonce refused");
        Expect(b.Rollback(12, out plan, out wd, out ws, out why) == ProposalCode.Accepted && wd == 0 && b.Rec.CountOf(10) == 2, "new nonce at the checkpoint state: no money / item change");
        Expect(b.Checkpoint != null && b.Checkpoint.Seq == 1, "checkpoint kept after a rollback");
    }

    // ---------------------------------------------------------------- 12
    static void BookShared()
    {
        var b = Book(); string why; RollbackPlan plan; int wd; uint ws;
        b.CreateCheckpoint(5, CheckpointReason.OriginalSave, 1, 1, out why);
        Expect(b.ItemTxn(1, 30, +1) == ProposalCode.Accepted, "world pickup of item 30");
        Expect(b.ItemTxn(2, 10, -1) == ProposalCode.Accepted, "world drop of item 10");
        Expect(b.Checkpoint.SharedOf(30) == 1 && b.Checkpoint.SharedOf(10) == -1, "shared moves noted on the checkpoint");
        Expect(b.Rollback(21, out plan, out wd, out ws, out why) == ProposalCode.Accepted, "rollback");
        Expect(b.Rec.CountOf(30) == 1 && b.Rec.CountOf(10) == 1, "picked-up unit stays, dropped unit not restored (it lies in the shared world)");
    }

    // ---------------------------------------------------------------- 13
    static void BookFile()
    {
        var b = Book(); string why; bool ch;
        b.SetXp(Xp(4), out ch); b.CreateCheckpoint(5, CheckpointReason.OriginalSave, 1, 99, out why);
        b.Checkpoint.NoteShared(10, -1); b.RollbackNonces.Add(5); b.RollbackNonces.Add(6);
        var f = b.Serialize(3); P2Book r; string err;
        Expect(f[8] == 7, "file v7 (W7.2 layout + 0.1.3 starter state)");
        Expect(P2Book.TryDeserialize(f, 3, out r, out err) && r.Checkpoint != null && r.Checkpoint.Seq == 1 && r.Checkpoint.SharedOf(10) == -1 && r.Xp.Lvl == 4 && r.CheckpointSeq == 1, "round trip: " + err);
        Expect(r.RollbackNonces.Seen(5) && r.RollbackNonces.Seen(6) && r.Checkpoint.Xp.Lvl == 4, "nonces + checkpoint XP persisted");
        // v5: the same file without the personal block
        var v5 = AsV5(Book().Serialize(3));
        Expect(P2Book.TryDeserialize(v5, 3, out r, out err) && r.Checkpoint == null && r.Xp == null && r.CheckpointSeq == 0 && r.Rec.CountOf(10) == 2, "v5 file migrates (no checkpoint yet): " + err);
        Expect(r.Serialize(3)[8] == 7, "re-written as v7 (0.1.3)");
        // a corrupt checkpoint block inside a valid-checksum file is refused (never applied)
        var bad = Book(); bad.CreateCheckpoint(5, CheckpointReason.OriginalSave, 1, 1, out why); bad.CheckpointSeq = 0;
        Expect(!P2Book.TryDeserialize(bad.Serialize(3), 3, out r, out err) && err.Contains("checkpoint"), "checkpoint newer than its sequence refused: " + err);
        var x = (byte[])f.Clone(); x[x.Length - 6] ^= 0x10; Expect(!P2Book.TryDeserialize(x, 3, out r, out err), "bit flip -> refused");
        Expect(!P2Book.TryDeserialize(f, 4, out r, out err), "other profile refused");
    }

    // re-encode a v6 book file with an empty personal block as v5 (strip the 7-byte block, fix version + checksum)
    static byte[] AsV5(byte[] v7)
    {
        // empty personal block of an unused book = 7 bytes (seq 4 + 2 flags + nonce count 1), + 6 bytes v7 tail (0.1.3: starter
        // state 1, grant sequence 4, grant count 1)
        var rd = new NetDataReader(v7); int len = rd.GetInt(); var body = new byte[len]; rd.GetBytes(body, len);
        var b5 = new byte[len - 13]; Array.Copy(body, b5, b5.Length); b5[4] = 5;
        uint h = 2166136261; foreach (var c in b5) { h ^= c; h *= 16777619; }
        var w = new NetDataWriter(); w.Put(b5.Length); w.Put(b5); w.Put(h); return w.CopyData();
    }

    // ---------------------------------------------------------------- 14
    static void BookXp()
    {
        var b = Book(); bool ch; string why;
        b.CreateCheckpoint(5, CheckpointReason.SessionStart, 1, 1, out why);
        Expect(b.Checkpoint.Xp == null, "first session: XP unknown at creation");
        Expect(b.SetXp(Xp(2), out ch) == ProposalCode.Accepted && ch && b.Xp.Lvl == 2 && b.Checkpoint.Xp != null && b.Checkpoint.Xp.Lvl == 2, "first report: persistent + fills the checkpoint");
        Expect(b.SetXp(Xp(2), out ch) == ProposalCode.Unchanged && !ch, "same report: Unchanged");
        Expect(b.SetXp(Xp(5), out ch) == ProposalCode.Accepted && b.Checkpoint.Xp.Lvl == 2, "later progress does not change the checkpoint");
        var bad = Xp(); bad.MaxXP = float.PositiveInfinity; Expect(b.SetXp(bad, out ch) == ProposalCode.Invalid && b.Xp.Lvl == 5, "invalid refused");
        Expect(b.SetXp(null, out ch) == ProposalCode.Invalid, "null refused");
    }

    // ---------------------------------------------------------------- 15
    static void Request()
    {
        var q = new PersonalRequest { Op = PersonalOp.Rollback, Nonce = 0xABCDEF01, BaseRev = 9, Reason = CheckpointReason.Rollback, Action = DeathAction.Home };
        var d = q.Encode(); PersonalRequest r;
        Expect(d.Length == PersonalRequest.WireSize && PersonalRequest.TryParse(d, out r) && r.Op == PersonalOp.Rollback && r.Nonce == 0xABCDEF01 && r.BaseRev == 9 && r.Action == DeathAction.Home, "rollback round trip");
        var c = new PersonalRequest { Op = PersonalOp.Create, Nonce = 1, BaseRev = 4, Reason = CheckpointReason.OriginalSave }.Encode();
        Expect(PersonalRequest.TryParse(c, out r) && r.Op == PersonalOp.Create && r.Reason == CheckpointReason.OriginalSave, "create");
        Expect(!PersonalRequest.TryParse(new PersonalRequest { Op = PersonalOp.Rollback, Nonce = 0, Action = DeathAction.LoadSave }.Encode(), out r), "zero nonce");
        Expect(!PersonalRequest.TryParse(new PersonalRequest { Op = PersonalOp.Rollback, Nonce = 3, Action = DeathAction.Jail }.Encode(), out r), "jail never rolls back");
        var b = (byte[])d.Clone(); b[0] = 9; Expect(!PersonalRequest.TryParse(b, out r), "bad op");
        b = (byte[])d.Clone(); b[9] = 200; Expect(!PersonalRequest.TryParse(b, out r), "bad reason");
        Expect(!PersonalRequest.TryParse(new byte[11], out r) && !PersonalRequest.TryParse(null, out r), "bad length");
    }

    // ---------------------------------------------------------------- 16
    static void Nonces()
    {
        var w = new NonceWindow();
        for (uint i = 1; i <= 40; i++) w.Add(i);
        Expect(w.Items.Count == NonceWindow.Capacity && !w.Seen(1) && !w.Seen(8) && w.Seen(9) && w.Seen(40), "bounded, oldest evicted");
        w.Add(40); w.Add(0); Expect(w.Items.Count == NonceWindow.Capacity, "duplicate / zero ignored");
    }

    // ---------------------------------------------------------------- 17
    static void DeathMenu()
    {
        Expect(DeathMenuRules.UsePoliceSet("MainScene") && DeathMenuRules.UsePoliceSet("Hillville") && !DeathMenuRules.UsePoliceSet("BankScene"), "police set except the bank heist");
        Expect(DeathMenuRules.LoadSaveOffered(false) && !DeathMenuRules.LoadSaveOffered(true), "hardcore keeps its hidden Load");
        Expect(!DeathMenuRules.RollbackFor(DeathAction.LoadSave) && !DeathMenuRules.RollbackFor(DeathAction.Home) && !DeathMenuRules.RollbackFor(DeathAction.Jail), "W9: no death action rolls back personal progress");
        Expect(DeathMenuRules.LoadSaveKey == "Continue" && DeathMenuRules.HomeKey == "hideout" && DeathMenuRules.JailKey == "go_to_jail", "the game's own localization keys");
        Expect((byte)DeathChoice.Home == 3 && (byte)DeathChoice.Respawn == 0, "choice values stable");
    }

    // ---------------------------------------------------------------- 18
    static void Pause()
    {
        Expect(!PauseRules.ForceNoSave(true, true) && !PauseRules.ForceNoSave(true, false), "session: quit never saves");
        Expect(PauseRules.ForceNoSave(false, true) && !PauseRules.ForceNoSave(false, false), "single-player unchanged");
        Expect(PauseRules.QuicksaveAllowed(true, false) && !PauseRules.QuicksaveAllowed(true, true), "session: autosave kept, manual quicksave refused");
        Expect(PauseRules.QuicksaveAllowed(false, true) && PauseRules.SlotSaveAllowed(false) && !PauseRules.SlotSaveAllowed(true), "slots: refused only in a session");
        Expect(PauseRules.QuitLabel == "Return to Main Menu" && PauseRules.QuitConfirm.StartsWith("Leave the multiplayer session?"), "requested texts");
    }

    // ---------------------------------------------------------------- 19
    static void DeathGlue()
    {
        // W9 (WP1): the W7.2 personal rollback is gone - expectations changed from "rollback before the action" to
        // "no rollback at all; the death is charged once at episode begin (LifeSync.OnLocalDeath)".
        var d = Src("Plugin", "DeathSync.cs");
        string oc = Between(d, "bool OnLoadCheckpoint(object gm)", "        void Respawn(object gm)");
        Expect(oc.Contains("Respawn(gm);") && !oc.Contains("Rollback"), "Continue: respawn in place, no rollback");
        string mp = Between(d, "static bool MenuPrefix(object __instance)", "void GoHome(object gm)");
        Expect(mp.Contains("DeathChoice.Home") && mp.Contains("LifeSync.NoteHomeChoice(); d.GoHome(__instance);") && !mp.Contains("Rollback") && mp.Contains("return false;") && mp.Contains("return true;"), "Home: caught screen only, no rollback, no refill, original LoadMenu kept elsewhere");
        string gh = Between(d, "void GoHome(object gm)", "// ---- per frame");
        Expect(gh.Contains("_selectHideout.Invoke(gm, null);") && gh.Contains("_ep.Failed();") && !gh.Contains("\"LoadCheckpoint\"") && !gh.Contains("_loadCheckpoint"), "Home = original SelectHideout, failure re-opens");
        Expect(!d.Contains("PollRollback") && !d.Contains("BeginRollback") && !d.Contains("RollbackP1"), "W9: no rollback path left in DeathSync");
        string cb = Between(d, "void OnCaughtBegin(object gm, int reason)", "void RememberPresentation(object gm, object ps)");
        Expect(cb.IndexOf("LifeSync.OnLocalDeath(reason, _epLoc);", StringComparison.Ordinal) > cb.IndexOf("if (!_ep.Begin(reason, already))", StringComparison.Ordinal), "W9: one death transaction per episode, after the duplicate filter");
        string cs = Between(d, "void OnCaughtShown(object gm, int reason)", "string Loc(string key)");
        Expect(cs.Contains("DeathMenuRules.UsePoliceSet(map)") && cs.Contains("ns.SetActive(false); pset.SetActive(true)") && cs.Contains("DeathMenuRules.LoadSaveOffered(hardcore)"), "original police set, hardcore Load hidden");
        Expect(!d.Contains("_loadCheckpoint.Invoke") && !d.Contains("\"End_Chase\""), "never LoadCheckpoint / End_Chase");
    }

    // ---------------------------------------------------------------- 20
    static void PauseGlue()
    {
        var p = Src("Plugin", "PersonalSaveSync.cs");
        Expect(p.Contains("static bool QuitPrefix(ref bool __0)") && p.Contains("PauseRules.ForceNoSave(true, __0)"), "QuitGame / QuitGameDesktop: save flag forced off");
        Expect(p.Contains("PauseRules.QuicksaveAllowed(true,") && p.Contains("\"cant_save_now\""), "manual quicksave refused with the original warning key");
        Expect(p.Contains("PauseRules.QuitLabel") && p.Contains("PauseRules.QuitConfirm"), "quit dialog relabelled with the requested texts");
        Expect(p.Contains("GameButtons") && Between(p, "public void Dispose()", "}").Length > 0, "save tab hidden in the session, restored at the end");
        var pl = Src("Plugin", "Plugin.cs");
        Expect(pl.Contains("new PersonalSaveSync(node, log, _world)") && pl.Contains("Release(ref _personal, \"PERSONAL\")") && pl.Contains("_personal.Update()") && pl.Contains("_personal.Stats"), "registered with the session systems (single-player: never constructed)");
    }

    // ---------------------------------------------------------------- 21
    static void RepairGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        Expect(d.Contains("static bool OnePoliceLessPrefix(object __instance)") && d.Contains("_dismissedCars"), "stale DriveAway of a dismissed car never decrements a new chase");
        Expect(d.Contains("string RepairPlayerFlags(object ps)") && d.Contains("_pcbSetAllowRot") && d.Contains("_psSetDelayCam") && d.Contains("_pmbSetCanMove"), "camera / movement flags repaired");
        Expect(d.Contains("SanityAfterRespawn(ps)") && d.Contains("_ccSetGettingOut"), "late sanity pass incl. stuck CarController.gettingOut");
        string all = d.Replace("UnityEngine.Object.Destroy(g); areas++;", "");
        Expect(!all.Contains("Destroy("), "no police object destroyed (only End_Chase's own PoliceAreaUI markers)");
        Expect(d.Contains("_copSetShot") && d.Contains("_copBack"), "frozen taser cop released, then the original SendBackToCar");
    }

    // ---------------------------------------------------------------- 22
    static void CargoGlue()
    {
        var c = Src("Plugin", "HeavyCargoSync.cs");
        Expect(c.Contains("t.SetParent(_root, true);") && !c.Contains("t.SetParent(_root, false);"), "world scale kept when placed in the car");
        Expect(c.Contains("ScaleRules.NeedsFix") && !c.Contains("localScale = Vector3.one"), "own scale restored, never reset to Vector3.one");
    }

    // ---------------------------------------------------------------- 23
    static void PersistGlue()
    {
        // W9 (WP1/WP2): personal checkpoints replaced by a durable progression record (no rollback); expectations changed.
        var p = Src("Plugin", "PersonalSaveSync.cs");
        Expect(p.Contains("\"progress-p1-\"") && p.Contains("new FleetWriter(") && p.Contains("LifeRules.ProgressMarkKey"), "P1 progression record: atomic background writer + save-memory watermark");
        Expect(p.Contains("ProgressRecord.ShouldApply(r.Rev, mark) && !P2Book.Older(r.Xp, live)"), "applied only when newer than the save and never older than the live state");
        Expect(!p.Contains("RollbackP1") && !p.Contains("BeginP2Rollback"), "no personal rollback");
        var s = Src("Plugin", "Player2Sync.cs");
        Expect(s.Contains("HostSessionStartCheckpoint()") && s.Contains("CommitP2Xp"), "P2: persistent XP via the host book");
        var w = Src("Shared", "WorldTime.cs");
        Expect(w.Contains("WorldKeys.PersonalReq") && w.Contains("WorldKeys.P2XpReport") && w.Contains("WorldKeys.IsW9("), "host dispatch of the proposals (pcp now refused, W9 keys)");
    }

    // ---------------------------------------------------------------- 24
    static void Versions()
    {
        Expect(ProtocolInfo.ModVersion == "0.1.12" && ProtocolInfo.ProtocolVersion == 74, "mod " + ProtocolInfo.ModVersion + " protocol " + ProtocolInfo.ProtocolVersion);
        Expect(WorldKeys.PersonalReq == "pcp" && WorldKeys.P2XpReport == "p2xpRep" && WorldKeys.P2Xp == "p2xp", "keys");
    }


    // ---------------------------------------------------------------- 25
    static void DroneRules_()
    {
        Expect(DroneRecoveryRules.IsLoss(true, true, false, false), "out of range: flight off + unassigned = loss");
        Expect(!DroneRecoveryRules.IsLoss(true, true, false, true), "normal landing keeps the assignment");
        Expect(!DroneRecoveryRules.IsLoss(false, true, true, true) && !DroneRecoveryRules.IsLoss(false, false, false, false), "launch / idle call: no loss");
        Expect(DroneRecoveryRules.ReportCount(0, false, true) == 1 && DroneRecoveryRules.ReportCount(1, false, false) == 1 && DroneRecoveryRules.ReportCount(0, true, false) == 1, "owned once while lying / flying; after pickup the original count");
    }

    // ---------------------------------------------------------------- 26
    static void DroneGlue()
    {
        var d = Src("Plugin", "DroneRecovery.cs");
        Expect(d.Contains("AccessTools.Method(dm, \"ActivateDrone\", Type.EmptyTypes)") && d.Contains("DroneRecoveryRules.IsLoss("), "hooked on the original ActivateDrone, loss branch only");
        Expect(d.Contains("internal bool IsOwnLostDrone(Component pick) { return !_host") && d.Contains("pick.GetInstanceID() == _lostObj"), "exact object, Player 2 only");
        string u = Between(d, "public void Update()", "void Clear()");
        Expect(u.Contains("if (_lostGo != null) return;") && u.Contains("_itemAmount(_lostItem) + 1") && u.Contains("Clear();"), "in-range branch mirrored once, only after the copy is gone");
        Expect(!d.Contains("Destroy("), "never destroys a game object");
        var l = Src("Plugin", "WorldLootSync.cs");
        string cp = Between(l, "public bool AllowPick(Component pick)", "bool RefuseP2(");
        Expect(cp.IndexOf("drn.IsOwnLostDrone(pick)", StringComparison.Ordinal) > cp.IndexOf("if (_host)", StringComparison.Ordinal), "client branch only (host keeps the original)");
        var p = Src("Plugin", "Player2Sync.cs");
        Expect(p.Contains("drn.PendingLostItem") && p.Contains("DroneRecoveryRules.ReportCount(c, false, true)"), "report keeps the lying drone (disconnect-safe)");
    }

    // ---------------------------------------------------------------- 27
    static void AudioAndLabels()
    {
        // W9.3 supersedes the W7.2 speed approximation: the observer mirrors the holder's original EVP sources (VehicleSync.State.cs)
        var v = Src("Plugin", "VehicleSync.cs"); var st = Src("Plugin", "VehicleSync.State.cs");
        Expect(st.Contains("void BindAudio(LocalCar lc)") && st.Contains("\"EVP.VehicleAudio\"") && st.Contains("nf(\"Engine\", \"audioSource\")"), "original engine source (and the other EVP roles)");
        Expect(v.Contains("lc.AudTarget = (s.Flags & VehicleStateFlags.HasAudio) != 0 ? s.Audio : default(VehicleAudioState);") && st.Contains("if (!t.Playing(r)) { if (s.isPlaying) { s.Stop(); _audioStops++; } continue; }"), "plays only what the holder's original plays");
        Expect(Between(v, "void ExitObserved(LocalCar lc)", "lc.Observed = false;").Contains("StopMirroredAudio(lc);"), "stopped when the car is simulated locally again");
        var pl = Src("Plugin", "Plugin.cs");
        Expect(pl.Contains("Config.Bind(\"UI\", \"ShowPlayerNames\", true,") && pl.Contains("Config.Bind(\"UI\", \"ShowPlayerBlip\", true,"), "[UI] ShowPlayerNames / ShowPlayerBlip default true");
        string g = Between(pl, "void OnGUI()", "if (_node == null || !ShowDebugOverlay) return;");
        Expect(g.Contains("_labels.TryTag(") && g.Contains("EventType.Repaint"), "name tag drawn before (independent of) the debug overlay gate, Repaint only");
        var lb = Src("Plugin", "PlayerLabels.cs");
        Expect(lb.Contains("\"caughtTxt\"") && lb.Contains("MultiplayerMenu.GameFont"), "game font");
        Expect(lb.Contains("if (show) _blipGo.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));") && lb.Contains("if (_blipGo.activeSelf != show) SetBlipShown(show);") && lb.Contains("_nextBlip = now + 1.0;"), "blip (W9.3.3): one object kept while the pose is fresh, creation checked once per second (no per-frame recreation; W10.1: hidden, not recreated, while the teammate sits in a vehicle)");
    }

    // ---------------------------------------------------------------- 28
    static void Cat()
    {
        var x = Xp(); x.CatWeek = 13; byte[] d; PersonalXp y;
        Expect(x.TryEncode(out d) && PersonalXp.TryParse(d, out y) && y.CatWeek == 13 && y.SameContent(x), "cat week round trip");
        var z = x.Clone(); z.CatWeek = 14; Expect(!z.SameContent(x), "a new petting is a reported change");
        z.CatWeek = -1; Expect(!z.TryEncode(out d), "negative refused");
        Expect(PersonalKeys.IsPersonalKey("catty1", null) && PersonalKeys.CatWeek == "catty1", "allowlisted original key");
        var p = Src("Plugin", "PersonalSaveSync.cs");
        Expect(p.Contains("CatWeek = Math.Max(0, _getInt(PersonalKeys.CatWeek))") && p.Contains("_setInt(PersonalKeys.CatWeek, x.CatWeek);"), "captured / applied with the XP");
    }
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); Expect(i >= 0, "marker not found: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); Expect(j > i, "end marker not found: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src")) && Directory.Exists(Path.Combine(dir, "tests"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/')); }
        throw new Exception("repo root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
