// W9 offline tests: hearts / death penalty / regeneration / hideout refill (Lives.cs), shared bank rules and codecs,
// durable ledger file, exactly-once XP (P2Book.Older / SetXp), progression record, pursuit staleness rule, heart HUD rules,
// and source-glue scans of the Unity side (LifeSync, DeathSync, PursuitGuard, HeartHud, Plugin). Real Shared code; in-game
// behaviour is PENDING MANUAL QA (TESTING.md section 63).
using System;
using System.Collections.Generic;
using System.IO;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W9Tests
{
    static int _passed, _failed;

    static int Main()
    {
        Run("01 penalty: 5 % with a heart, 10 % without, floor rounding, never negative, never above 10 %, int range", Penalty);
        Run("02 death with 2 hearts: -1 heart, 5 %, timer starts at 20:00", DeathFirst);
        Run("03 second death while the timer runs: heart 0, 5 %, timer NOT reset / extended", DeathSecond);
        Run("04 death at 0 hearts: 10 %, hearts stay 0, timer unchanged", DeathZero);
        Run("05 exactly once: same event id again -> stored outcome, nothing charged twice (also after the file round trip)", Duplicate);
        Run("06 concurrent deaths of both players: independent records, bank charged sequentially in order", Concurrent);
        Run("07 regeneration: sequential, overshoot carried into the next heart, stops at 2 hearts", Regen);
        Run("08 eligibility: down / paused / pursuit / busy / disconnected / stale snapshot never count; step gap > 2 s ignored", Eligibility);
        Run("09 hideout refill: only a legit alive arrival from another region; death-screen Home / reconnect / same scene / down never", Home);
        Run("10 refill sets 2 hearts and stops the timer; no-op when full", Refill);
        Run("11 new Player-2 record: fresh 2 hearts once, same record never resets", BindP2);
        Run("12 ledger file: round trip incl. recent window + bank journal; checksum / magic / profile / version / trailing / bounds refused", LedgerFile);
        Run("13 bank journal: watermark replay returns only newer penalties in order; bounded", Journal);
        Run("14 bank ops: deposit / withdrawal validated against cash / bank, refused without change, overflow clamp", BankOps);
        Run("15 codecs: LifeView 12 B, DeathReport 10 B, BankOp 9 B, BankView 8 B; invalid values refused", Codecs);
        Run("16 nonce window: exactly-once answers, bounded capacity", Nonces);
        Run("17 exactly-once XP: stale / older reports refused (P2Book.Older + SetXp Stale), newer accepted", XpOnce);
        Run("18 progression record: round trip, applied only above the save watermark, corrupt / foreign refused", Progress);
        Run("19 pursuit rule: marked caller stale for 180 s; unmarked caller / later call always legit", Pursuit);
        Run("20 heart HUD rules: filled icons, -5 % / -10 % text, progress only while regenerating, mm:ss", Hud);
        Run("21 glue: DeathSync charges once at episode begin, no rollback, Continue key, status cleanup, pursuit guard armed", DeathGlue);
        Run("22 glue: LifeSync host ledger durable before the bank, watermark, replay per scene, proposals, bank prefixes, refill", LifeGlue);
        Run("23 glue: HUD near the original minimap only, hidden when paused / down / minimap hidden, config, one instance", HudGlue);
        Run("24 glue: host dispatch (slot 2 only, own slot), w9life / w9bank host-only, result hook 14, snapshot life bits", Dispatch);
        Run("25 glue: dev-test money top-up / skill unlock configurable; Darkbank host transaction policy", DevAndWallet);
        Run("27 jail objects (WP11.2): Jail shared, personal cell doors / associate cell / their locks stay local (census exclusion)", JailObjects);
        Run("28 cat (WP12): owner rule (host preferred), anim / event bits, snapshot cat block round trip + validation", Cat);
        Run("29 vehicle damage: W9 EVP impact log retired by W9.3 (EVP.VehicleDamage on no car), ImpactDeformable instead", Damage);
        Run("30 glue: cat / damage (W9.3 ImpactDeformable) / drone policy", W9Glue2);
        Run("26 versions: mod 0.34.0, protocol 44, W9 keys", Versions);
        Run("31 cash penalty: 5 % / 10 % of cash + bank, charged to the cash only (user example 80000 + 20000)", CashPenaltyRule);
        Run("32 cash penalty: capped at the available cash, never negative, never the bank", CashPenaltyCap);
        Run("33 cash penalty: exactly once (duplicate / retransmission / decoded ledger), journal kind 4 replay", CashPenaltyOnce);
        Run("34 cash penalty: ledger v1 (old bank penalties) still decodes, v2 round trip", CashPenaltyLedgerVersions);
        Run("35 cash penalty glue: host moneyAm only, Busy until cash bound, Money watermark, wallet published at once", CashPenaltyGlue);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---------------------------------------------------------------- 01
    static void Penalty()
    {
        Expect(LifeRules.PenaltyPct(2) == 5 && LifeRules.PenaltyPct(1) == 5 && LifeRules.PenaltyPct(0) == 10, "percent from the hearts BEFORE the death");
        Expect(LifeRules.Penalty(1000, 5) == 50 && LifeRules.Penalty(1000, 10) == 100, "5 % / 10 %");
        Expect(LifeRules.Penalty(999, 5) == 49 && LifeRules.Penalty(19, 5) == 0 && LifeRules.Penalty(9, 10) == 0, "floor rounding (in the player's favour)");
        Expect(LifeRules.Penalty(0, 10) == 0 && LifeRules.Penalty(-500, 10) == 0, "empty / negative bank: nothing");
        Expect(LifeRules.Penalty(1000, 50) == 100, "never more than 10 %");
        Expect(LifeRules.Penalty(int.MaxValue, 10) == int.MaxValue / 10, "no overflow");
        Expect(LifeRules.ApplyBank(10, -50) == 0 && LifeRules.ApplyBank(int.MaxValue, 5) == int.MaxValue, "bank clamped 0..int.Max");
    }

    // ---------------------------------------------------------------- 02..04
    static void DeathFirst()
    {
        var l = LifeLedger.Fresh(7);
        var o = l.Death(1, 0x11, 10000, 0);
        Expect(!o.Replayed && o.HeartsBefore == 2 && o.HeartsAfter == 1 && o.Pct == 5 && o.CashBefore == 10000 && o.CashAfter == 9500 && o.Penalty == 500, "first death: " + o);
        Expect(l.P1.Hearts == 1 && l.P1.RegenLeftMs == LifeRules.RegenMs && l.P1.Running && l.P1.Deaths == 1, "timer started");
        Expect(o.Seq == 1 && l.Bank.Count == 1 && l.Bank[0].Delta == -500 && l.Bank[0].Kind == LifeRules.KindCashPenalty, "journaled as a cash penalty");
        Expect(l.P2.Hearts == 2 && !l.P2.Running, "other player untouched");
    }

    static void DeathSecond()
    {
        var l = LifeLedger.Fresh(7);
        l.Death(1, 0x11, 10000, 0);
        l.Tick(1, 300000);   // 5 minutes elapsed
        int left = l.P1.RegenLeftMs;
        var o = l.Death(1, 0x12, 9500, 0);
        Expect(o.HeartsBefore == 1 && o.HeartsAfter == 0 && o.Pct == 5 && o.Penalty == 475, "second death 5 %: " + o);
        Expect(l.P1.RegenLeftMs == left && left == LifeRules.RegenMs - 300000, "running timer neither reset nor extended");
    }

    static void DeathZero()
    {
        var l = LifeLedger.Fresh(7);
        l.Death(2, 1, 1000, 0); l.Death(2, 2, 950, 0);
        int left = l.P2.RegenLeftMs;
        var o = l.Death(2, 3, 902, 0);
        Expect(o.HeartsBefore == 0 && o.HeartsAfter == 0 && o.Pct == 10 && o.CashAfter == 812, "0 hearts: 10 % " + o);
        Expect(l.P2.RegenLeftMs == left && l.P2.Hearts == 0, "timer unchanged, no negative hearts");
        var o2 = l.Death(2, 4, 812, 0);
        Expect(o2.Pct == 10 && o2.Penalty == 81, "stays 10 %");
    }

    // ---------------------------------------------------------------- 05
    static void Duplicate()
    {
        var l = LifeLedger.Fresh(7);
        var a = l.Death(2, 0xABC, 2000, 0);
        var b = l.Death(2, 0xABC, 1900, 0);   // retransmission after the bank already changed
        Expect(b.Replayed && b.CashAfter == a.CashAfter && b.Rev == a.Rev && l.P2.Hearts == 1 && l.P2.Deaths == 1 && l.Bank.Count == 1 && l.Replays == 1, "replay: stored outcome, nothing charged");
        LifeLedger r; string why;
        Expect(LifeLedger.TryDecode(l.Encode(), 7, out r, out why), "round trip: " + why);
        var c = r.Death(2, 0xABC, 1900, 0);
        Expect(c.Replayed && r.P2.Hearts == 1 && r.Bank.Count == 1, "still exactly once after a restart");
        var p1 = r.Death(1, 0xABC, 1900, 0);
        Expect(!p1.Replayed && r.P1.Hearts == 1, "event ids are per player");
        bool threw = false; try { r.Death(1, 0, 10, 0); } catch (ArgumentException) { threw = true; }
        Expect(threw, "zero event id refused");
    }

    // ---------------------------------------------------------------- 06
    static void Concurrent()
    {
        var l = LifeLedger.Fresh(1);
        int bank = 100000;
        var a = l.Death(1, 5, bank, 0); bank = a.CashAfter;
        var b = l.Death(2, 6, bank, 0); bank = b.CashAfter;
        Expect(a.CashAfter == 95000 && b.CashBefore == 95000 && b.CashAfter == 90250, "sequential on the current balance");
        Expect(l.P1.Hearts == 1 && l.P2.Hearts == 1 && a.Seq == 1 && b.Seq == 2, "independent hearts, ordered journal");
    }

    // ---------------------------------------------------------------- 07
    static void Regen()
    {
        var l = LifeLedger.Fresh(1);
        l.Death(1, 1, 0, 0); l.Death(1, 2, 0, 0);
        Expect(l.P1.Hearts == 0 && l.P1.RegenLeftMs == LifeRules.RegenMs, "two missing hearts, one timer");
        Expect(!l.Tick(1, LifeRules.RegenMs - 1000), "not yet");
        Expect(l.Tick(1, 3000) && l.P1.Hearts == 1 && l.P1.RegenLeftMs == LifeRules.RegenMs - 2000, "heart restored, 2 s overshoot carried into the next");
        Expect(l.Tick(1, LifeRules.RegenMs - 2000) && l.P1.Hearts == 2 && l.P1.RegenLeftMs == 0 && !l.P1.Running, "full: timer stops");
        Expect(!l.Tick(1, 60000) && l.P1.Hearts == 2, "no hearts above 2");
        Expect(l.Restored == 2, "counter");
    }

    // ---------------------------------------------------------------- 08
    static void Eligibility()
    {
        Expect(RegenRules.Eligible(LifeBits.None, true, true), "alive, playing");
        foreach (var b in new[] { LifeBits.Down, LifeBits.Paused, LifeBits.Pursuit, LifeBits.Busy, LifeBits.Down | LifeBits.Busy })
            Expect(!RegenRules.Eligible(b, true, true), b + " never counts");
        Expect(!RegenRules.Eligible(LifeBits.None, false, true) && !RegenRules.Eligible(LifeBits.None, true, false), "disconnected / stale snapshot never counts");
        Expect(RegenRules.Step(1.0) == 1000 && RegenRules.Step(0.016) == 16, "frame steps");
        Expect(RegenRules.Step(2.5) == 0 && RegenRules.Step(-1) == 0 && RegenRules.Step(600) == 0, "load / hitch / clock gaps are not play time");
    }

    // ---------------------------------------------------------------- 09..11
    static void Home()
    {
        Expect(HomeRules.Legit(5, HomeRules.Hideout, false, true), "travel from a region into the hideout");
        Expect(!HomeRules.Legit(5, HomeRules.Hideout, true, true), "death-screen Home action");
        Expect(!HomeRules.Legit(Regions.None, HomeRules.Hideout, false, true), "first scene / reconnect");
        Expect(!HomeRules.Legit(HomeRules.Hideout, HomeRules.Hideout, false, true), "same-scene reload");
        Expect(!HomeRules.Legit(5, HomeRules.Hideout, false, false), "down");
        Expect(!HomeRules.Legit(HomeRules.Hideout, 5, false, true), "leaving the hideout");
        Expect(HomeRules.Legit(HomeRules.Jail, HomeRules.Hideout, false, true), "jail release travel home counts (alive, not the death menu)");
    }

    static void Refill()
    {
        var l = LifeLedger.Fresh(1);
        Expect(!l.Refill(1), "full: no-op");
        l.Death(1, 1, 0, 0); l.Death(1, 2, 0, 0);
        uint rev = l.Rev;
        Expect(l.Refill(1) && l.P1.Hearts == 2 && l.P1.RegenLeftMs == 0 && l.Rev == rev + 1 && l.Refills == 1, "refilled, timer stopped");
        Expect(l.P2.Hearts == 2, "only that player");
    }

    static void BindP2()
    {
        var l = LifeLedger.Fresh(1);
        Expect(!l.BindP2(55) && l.P2RecId == 55, "first bind: migration, no reset needed");
        l.Death(2, 9, 0, 0);
        Expect(!l.BindP2(55) && l.P2.Hearts == 1, "same record: kept");
        Expect(l.BindP2(66) && l.P2.Hearts == 2 && l.P2.RegenLeftMs == 0 && l.Recent2.Count == 0, "another Player-2 record: fresh two hearts");
        Expect(!l.BindP2(0), "zero id ignored");
    }

    // ---------------------------------------------------------------- 12
    static void LedgerFile()
    {
        var l = LifeLedger.Fresh(42); l.BindP2(9);
        l.Death(1, 100, 5000, 0); l.Death(2, 200, 4750, 0); l.Death(2, 201, 4513, 0); l.Tick(1, 12345);
        var data = l.Encode(); LifeLedger r; string why;
        Expect(LifeLedger.TryDecode(data, 42, out r, out why), "round trip: " + why);
        Expect(r.P1.Hearts == l.P1.Hearts && r.P1.RegenLeftMs == l.P1.RegenLeftMs && r.P2.Hearts == 0 && r.P2RecId == 9 && r.Recent2.Count == 2 && r.Bank.Count == 3 && r.BankSeq == 3 && r.Rev == l.Rev, "content");
        Expect(!LifeLedger.TryDecode(data, 43, out r, out why) && why.StartsWith("profile"), "foreign campaign");
        var bad = (byte[])data.Clone(); bad[12] ^= 0x40; Expect(!LifeLedger.TryDecode(bad, 42, out r, out why), "checksum");
        bad = (byte[])data.Clone(); bad[0] ^= 1; Expect(!LifeLedger.TryDecode(bad, 42, out r, out why) && why == "magic", "magic");
        var trunc = new byte[data.Length - 3]; Array.Copy(data, trunc, trunc.Length); Expect(!LifeLedger.TryDecode(trunc, 42, out r, out why), "truncated");
        var trail = new byte[data.Length + 1]; Array.Copy(data, trail, data.Length); Expect(!LifeLedger.TryDecode(trail, 42, out r, out why), "trailing");
        Expect(!LifeLedger.TryDecode(null, 42, out r, out why) && !LifeLedger.TryDecode(new byte[LifeLedger.MaxWire + 1], 42, out r, out why), "size");
        // invalid record inside a valid frame (hearts 3) -> bounds
        var w = new NetDataWriter(); w.Put(LifeLedger.Version); w.Put(42); w.Put(0); w.Put(1u); w.Put(0u);
        w.Put((byte)3); w.Put(0); w.Put(0u); w.Put(0u); w.Put((byte)2); w.Put(0); w.Put(0u); w.Put(0u); w.Put((byte)0); w.Put((byte)0); w.Put((ushort)0);
        Expect(!LifeLedger.TryDecode(Frame(w.CopyData()), 42, out r, out why) && why == "record bounds", "hearts > 2 refused");
        var big = LifeLedger.Fresh(1);
        for (int i = 1; i <= 300; i++) big.Death((byte)(1 + i % 2), (ulong)i, 1000000, 0);
        Expect(big.Recent1.Count == LifeLedger.Window && big.Bank.Count == LifeLedger.MaxBank && big.Encode().Length < LifeLedger.MaxWire, "bounded file (" + big.Encode().Length + " B)");
        Expect(LifeLedger.TryDecode(big.Encode(), 1, out r, out why), "bounded file decodes: " + why);
    }

    static byte[] Frame(byte[] body)
    {
        uint h = 2166136261; foreach (var x in body) { h ^= x; h *= 16777619; }
        var o = new NetDataWriter(); o.Put(LifeLedger.Magic); o.Put(body.Length); o.Put(body); o.Put(h); return o.CopyData();
    }

    // ---------------------------------------------------------------- 13
    static void Journal()
    {
        var l = LifeLedger.Fresh(1);
        l.Death(1, 1, 10000, 0); l.Death(2, 2, 9500, 0); l.Death(1, 3, 9025, 0);
        var rep = l.Replay(1, true);
        Expect(rep.Count == 2 && rep[0].Seq == 2 && rep[1].Seq == 3, "only entries above the watermark, in order");
        Expect(l.Replay(3, true).Count == 0 && l.Replay(0, true).Count == 3 && l.Replay(0, false).Count == 0, "bounds; cash entries never replay into the bank");
        int bank = 10000; foreach (var e in l.Replay(0, true)) bank = LifeRules.ApplyBank(bank, e.Delta);
        Expect(bank == 10000 - 500 - 475 - 451, "replay reproduces the committed bank (" + bank + ")");
        var z = LifeLedger.Fresh(1); z.Death(1, 9, 0, 0);
        Expect(z.Bank.Count == 0 && z.BankSeq == 0, "no journal entry without a penalty");
    }

    // ---------------------------------------------------------------- 14
    static void BankOps()
    {
        int c, b; string why;
        Expect(BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Deposit, Amount = 300 }, 1000, 50, out c, out b, out why) && c == 700 && b == 350, "deposit");
        Expect(!BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Deposit, Amount = 1001 }, 1000, 50, out c, out b, out why) && c == 1000 && b == 50, "deposit above cash refused, unchanged");
        Expect(BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Withdraw, Amount = 50 }, 1000, 50, out c, out b, out why) && c == 1050 && b == 0, "withdrawal");
        Expect(!BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Withdraw, Amount = 51 }, 1000, 50, out c, out b, out why), "withdrawal above bank refused");
        Expect(!BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Withdraw, Amount = 0 }, 1000, 50, out c, out b, out why), "zero amount");
        Expect(BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Withdraw, Amount = 10 }, int.MaxValue, 50, out c, out b, out why) && c == int.MaxValue, "cash clamp");
    }

    // ---------------------------------------------------------------- 15
    static void Codecs()
    {
        var l = LifeLedger.Fresh(1); l.Death(1, 1, 0, 0);
        var v = LifeView.Of(l.P1, true); var vb = v.ToBytes(); LifeView v2;
        Expect(vb.Length == LifeView.WireSize && LifeView.TryParse(vb, out v2) && v2.Hearts == 1 && v2.Pct == 5 && (v2.Flags & 3) == 3 && v2.RegenLeftMs == LifeRules.RegenMs && v2.Rev == l.P1.Rev, "LifeView");
        vb[0] = 3; Expect(!LifeView.TryParse(vb, out v2), "hearts 3 refused");
        vb = v.ToBytes(); vb[1] = 7; Expect(!LifeView.TryParse(vb, out v2), "pct 7 refused");
        Expect(!LifeView.TryParse(new byte[11], out v2), "length");
        var d = new DeathReport { EventId = 0x0123456789ABCDEF, Reason = 6, Region = 4 }; var db = d.ToBytes(); DeathReport d2;
        Expect(db.Length == DeathReport.WireSize && DeathReport.TryParse(db, out d2) && d2.EventId == d.EventId && d2.Reason == 6 && d2.Region == 4, "DeathReport");
        Expect(!DeathReport.TryParse(new DeathReport { EventId = 0 }.ToBytes(), out d2), "zero event id refused");
        var o = new BankOp { Nonce = 9, Kind = BankOpKind.Withdraw, Amount = 1234 }; var ob = o.ToBytes(); BankOp o2;
        Expect(ob.Length == BankOp.WireSize && BankOp.TryParse(ob, out o2) && o2.Nonce == 9 && o2.Kind == BankOpKind.Withdraw && o2.Amount == 1234, "BankOp");
        Expect(!BankOp.TryParse(new BankOp { Nonce = 9, Kind = (BankOpKind)7, Amount = 1 }.ToBytes(), out o2), "bad kind");
        Expect(!BankOp.TryParse(new BankOp { Nonce = 9, Kind = BankOpKind.Deposit, Amount = -1 }.ToBytes(), out o2) && !BankOp.TryParse(new BankOp { Nonce = 9, Kind = BankOpKind.Deposit, Amount = BankOp.MaxAmount + 1 }.ToBytes(), out o2), "amount bounds");
        Expect(!BankOp.TryParse(new BankOp { Nonce = 0, Kind = BankOpKind.Deposit, Amount = 1 }.ToBytes(), out o2), "zero nonce");
        var bv = new BankView { Balance = 777, Seq = 3 }; BankView bv2;
        Expect(BankView.TryParse(bv.ToBytes(), out bv2) && bv2.Balance == 777 && bv2.Seq == 3 && bv.ToBytes().Length == BankView.WireSize, "BankView");
        Expect(!BankView.TryParse(new BankView { Balance = -1 }.ToBytes(), out bv2), "negative balance refused");
    }

    // ---------------------------------------------------------------- 16
    static void Nonces()
    {
        var s = new NonceSet(3); bool a;
        s.Add(1, true); s.Add(2, false);
        Expect(s.TryGet(1, out a) && a && s.TryGet(2, out a) && !a && !s.TryGet(3, out a), "stored answers");
        s.Add(3, true); s.Add(4, true);
        Expect(!s.TryGet(1, out a) && s.TryGet(4, out a), "bounded: oldest evicted");
    }

    // ---------------------------------------------------------------- 17
    static PersonalXp Xp(int lvl, float xp, params int[] skills)
    {
        var x = new PersonalXp { Lvl = lvl, XP = xp, MaxXP = 400f };
        foreach (var s in skills) x.Learned.Add(s);
        return x;
    }

    static void XpOnce()
    {
        Expect(P2Book.Older(Xp(3, 10), Xp(4, 0)), "lower level is older");
        Expect(P2Book.Older(Xp(4, 10), Xp(4, 50)), "less XP at the same level is older");
        Expect(P2Book.Older(Xp(4, 50), Xp(4, 50, 7)), "a missing learned skill is older");
        Expect(!P2Book.Older(Xp(4, 50, 7), Xp(4, 50, 7)) && !P2Book.Older(Xp(5, 0), Xp(4, 399)), "equal / newer accepted");
        var r = P2Inventory.Initial(false); r.Id = 77; r.Rev = 5;
        var b = new P2Book(r, 0) { HistoryId = 77 }; bool changed;
        Expect(b.SetXp(Xp(4, 50, 7), out changed) == ProposalCode.Accepted && changed, "first report stored");
        Expect(b.SetXp(Xp(1, 0), out changed) == ProposalCode.Stale && !changed && b.StaleXp == 1, "stale level-1 report (old rollback / reset client) refused");
        Expect(b.SetXp(Xp(4, 60, 7), out changed) == ProposalCode.Accepted && changed, "newer progress accepted");
        b.SetXp(Xp(4, 60, 7), out changed);
        Expect(!changed, "identical report: no change (XP never doubled)");
    }

    // ---------------------------------------------------------------- 18
    static void Progress()
    {
        var p = new ProgressRecord { Profile = 12, Rev = 9, Xp = Xp(6, 33, 1, 2) };
        ProgressRecord q; string why;
        Expect(ProgressRecord.TryDecode(p.Encode(), 12, out q, out why) && q.Rev == 9 && q.Xp.Lvl == 6 && q.Xp.Learned.Contains(2), "round trip: " + why);
        Expect(!ProgressRecord.TryDecode(p.Encode(), 13, out q, out why), "foreign campaign");
        var bad = p.Encode(); bad[bad.Length - 1] ^= 1; Expect(!ProgressRecord.TryDecode(bad, 12, out q, out why), "checksum");
        Expect(ProgressRecord.ShouldApply(9, 8) && !ProgressRecord.ShouldApply(9, 9) && !ProgressRecord.ShouldApply(9, 10) && !ProgressRecord.ShouldApply(0, 0), "only above the save watermark");
        Expect(!ProgressRecord.ShouldApply(9, -1), "negative watermark refused");
    }

    // ---------------------------------------------------------------- 19
    static void Pursuit()
    {
        Expect(PursuitRules.Engaged(true, false, false, false) && PursuitRules.Engaged(false, true, false, false) && PursuitRules.Engaged(false, false, true, false) && PursuitRules.Engaged(false, false, false, true), "engaged flags");
        Expect(!PursuitRules.Engaged(false, false, false, false), "calm");
        Expect(PursuitRules.Refuse(true, 0) && PursuitRules.Refuse(true, 179.9), "stale callback refused inside the window");
        Expect(!PursuitRules.Refuse(true, 180) && !PursuitRules.Refuse(false, 5) && !PursuitRules.Refuse(true, -1), "legit new pursuit never refused");
    }

    // ---------------------------------------------------------------- 20
    static void Hud()
    {
        var l = LifeLedger.Fresh(1); var v = LifeView.Of(l.P1, true);
        Expect(HeartHudRules.Filled(v, 0) && HeartHudRules.Filled(v, 1) && HeartHudRules.PctText(v) == "-5%" && !HeartHudRules.ShowProgress(v), "full");
        l.Death(1, 1, 0, 0); v = LifeView.Of(l.P1, true);
        Expect(HeartHudRules.Filled(v, 0) && !HeartHudRules.Filled(v, 1) && HeartHudRules.ShowProgress(v) && v.Progress == 0f, "one heart, regenerating");
        l.Death(1, 2, 0, 0); v = LifeView.Of(l.P1, false);
        Expect(!HeartHudRules.Filled(v, 0) && HeartHudRules.PctText(v) == "-10%" && HeartHudRules.ShowProgress(v), "no hearts: -10 %, bar while paused too");
        Expect(HeartHudRules.Time(LifeRules.RegenMs) == "20:00" && HeartHudRules.Time(61001) == "01:02" && HeartHudRules.Time(-5) == "00:00", "mm:ss");
    }

    // ---------------------------------------------------------------- 21..25 glue
    static void DeathGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        string cb = Between(d, "void OnCaughtBegin(object gm, int reason)", "void RememberPresentation(object gm, object ps)");
        int dup = cb.IndexOf("if (!_ep.Begin(reason, already))", StringComparison.Ordinal), call = cb.IndexOf("LifeSync.OnLocalDeath(reason, _epLoc);", StringComparison.Ordinal);
        Expect(dup >= 0 && call > dup && cb.IndexOf("LifeSync.OnLocalDeath", call + 10, StringComparison.Ordinal) < 0, "one death transaction per episode, after the duplicate filter");
        Expect(Count(d, "LifeSync.OnLocalDeath(") == 1, "exactly one call site (never on caught-screen choice / respawn / jail)");
        Expect(!d.Contains("Rollback"), "no rollback left");
        string rs = Between(d, "void Restore(object gm, object ps, GameObject caughtObj)", "string DropCarried(object ps)");
        Expect(rs.Contains("string status = ClearStatus(ps);"), "status cleanup on respawn");
        string cs = Between(d, "string ClearStatus(object ps)", "string DropCarried(object ps)");
        Expect(cs.Contains("_psSetSprayed(ps, false)") && cs.Contains("_pmbSetCanRun(pmb, _psCarryingFlag == null || !_psCarryingFlag(ps))") && cs.Contains("cough.Stop()") && cs.Contains("_psSetGas(ps, 0f)"), "pepper spray / gas ended like the original expiry");
        Expect(d.Contains("if (_guard != null) _guard.Arm();") && d.Contains("if (_guard != null) _guard.Update();") && d.Contains("_guard.Dispose()"), "pursuit guard armed after the in-place respawn, polled, disposed");
        Expect(Src("Shared", "PersonalSave.cs").Contains("LoadSaveKey = DeathRules.RespawnLabelKey"), "respawn button shows the original Continue key");
        var g = Src("Plugin", "PursuitGuard.cs");
        Expect(g.Contains("\"StartPoliceChase\", new[] { typeof(int), _aiT }") && g.Contains("PursuitRules.Refuse(true, age)") && !g.Contains("End_Chase(") && g.Replace(Between(g, "void RetireStale()", "static bool Visible("), "").IndexOf("Destroy(", StringComparison.Ordinal) < 0, "guard: prefix on the verified overload, no End_Chase, nothing destroyed outside the W9.3.3 original arrival step (RetireStale)");
        Expect(g.Contains("if (_esc(o) && !_called(o)) { _setCalled(o, true);"), "escaping NPC: original arrival skips the call and returns home");
    }

    static void LifeGlue()
    {
        var s = Src("Plugin", "LifeSync.cs");
        string hd = Between(s, "ProposalCode HostDeath(byte slot, DeathReport d, out DeathOutcome o)", "bool Persist(bool flush)");
        int persist = hd.IndexOf("Persist(true)", StringComparison.Ordinal), cash = hd.IndexOf("_setMoney(ps, o.CashAfter)", StringComparison.Ordinal), pub = hd.IndexOf("PublishWalletNow()", StringComparison.Ordinal);
        Expect(persist >= 0 && cash > persist && pub > cash && hd.IndexOf("PublishLife(true)", StringComparison.Ordinal) > cash, "durable ledger first, then the cash, then the views");
        Expect(!hd.Contains("_setInt(\"BankBalance\"") && hd.Contains("_led.Death(slot, d.EventId, cash, bank)"), "death penalty never writes the bank");
        Expect(hd.Contains("_cashApplied = o.Seq") && hd.Contains("_led.Known(slot, d.EventId, out o)") && hd.Contains("return ProposalCode.Unchanged;"), "cash watermark source; replay returns Unchanged");
        Expect(s.Contains("_led.Replay((uint)mark, false)") && s.Contains("!ReferenceEquals(gm, _bankGm) && _gmLoaded(gm)"), "bank journal replay once per loaded scene");
        Expect(s.Contains("_led.Replay((uint)cmark, true)") && s.Contains("!ReferenceEquals(gm, _cashGm) && _gmLoaded(gm)"), "cash journal replay once per loaded scene");
        Expect(s.Contains("Time.realtimeSinceStartup") && !s.Contains("Time.time ") && !s.Contains("Time.deltaTime"), "regeneration on real time, not the scaled clock");
        Expect(s.Contains("RegenRules.Eligible(_players.RemoteLifeBits, _node.IsConnected, _players.RemoteFresh)"), "Player 2 counts only with a live fresh snapshot");
        Expect(s.Contains("if (_led.Refill(slot))") && s.Contains("RegionDirectory.RegionOf(_world.Registry, slot)") && s.Contains("_players.RemoteDown"), "P2 home refill validated by the host");
        Expect(s.Contains("HomeRules.Legit(_lastRegion, region, _viaMenu, !down)"), "local refill rule");
        Expect(s.Contains("\"Darkbank.DepositMoney\"") && s.Contains("HostTxnHooks.Claim(") && s.Contains("HostTxnHooks.Release("), "Darkbank host transaction claimed / released");
        Expect(s.Contains("i._dbReload.Invoke(__instance, null)"), "host Darkbank reloads before the original writes (no stale overwrite)");
        Expect(s.Contains("_bankNonces.TryGet(op.Nonce, out acc)") && s.Contains("BankRules.Decide(op, cash, bank"), "bank ops exactly once and validated on the host");
        Expect(s.Contains("ClientSendDeath()") && s.Contains("_pendId = 0;               // lost with a disconnect: same event id again"), "client retries with the SAME event id");
        Expect(s.Contains("Persist(true);   // remaining regeneration time survives the session end"), "persisted at session end");
        Expect(!s.Contains("GUI."), "no UI in LifeSync");
    }

    static void HudGlue()
    {
        var h = Src("Plugin", "HeartHud.cs");
        Expect(h.Contains("\"bl_MiniMap\"") && h.Contains("\"MiniMapUIRoot\"") && h.Contains("\"RootAlpha\""), "anchored to the original minimap");
        Expect(h.Contains("if (Time.timeScale <= 0f || DeathSync.LocalDown) return;") && h.Contains("_alpha.alpha < 0.05f") && h.Contains("activeInHierarchy"), "hidden when paused / caught / minimap hidden");
        Expect(h.Contains("Event.current.type != EventType.Repaint"), "repaint only");
        string og = Between(h, "public void OnGUI(LifeSync life)", "public void Dispose()");
        Expect(!og.Contains("new Texture2D") && !og.Contains("new GUIStyle"), "no allocations per frame (textures / styles built once)");
        var p = Src("Plugin", "Plugin.cs");
        Expect(p.Contains("Config.Bind(\"UI\", \"ShowHearts\", true") && p.Contains("Config.Bind(\"UI\", \"ShowRegenTime\", false"), "config: hearts on, exact time off");
        Expect(Count(p, "new HeartHud(") == 1 && p.Contains("Release(ref _hearts, \"HEARTS\")"), "single instance, released");
        Expect(Src("..", "AGENTS.md").Contains("W9 WP6"), "AGENTS.md rule 4 exception documented");
    }

    static void Dispatch()
    {
        var w = Src("Shared", "WorldTime.cs");
        string br = Between(w, "else if (p.Scope == StateScope.Session && WorldKeys.IsW9(p.Key))", "else if");
        Expect(br.Contains("p.ScopeArg != senderSlot") || br.Contains("senderSlot != 2") || br.Contains("ScopeArg == senderSlot"), "own slot only");
        Expect(Src("Shared", "WorldState.cs").Contains("public const string Death = \"w9death\"") && Src("Shared", "WorldState.cs").Contains("Bank = \"w9bank\""), "keys");
        var s = Src("Plugin", "LifeSync.cs");
        Expect(s.Contains("return ProposalCode.NotAuthorized;   // w9life / w9bank are host-committed only"), "views host-only");
        var ws = Src("Plugin", "WorldSync.cs");
        Expect(ws.Contains("ProposalResultHook14 != null && ProposalResultHook14(id, code)") && ws.Contains("internal Func<uint, ProposalCode, bool> ProposalResultHook14;"), "result hook 14");
        var ps = Src("Plugin", "PlayerSync.cs");
        Expect(ps.Contains("LifeSync.LocalBits") && ps.Contains("DeathSync.LocalDown ? (byte)LifeFlags.Down"), "snapshot carries life bits, Down kept without LifeSync");
        Expect(Src("Shared", "PlayerState.cs").Contains("s.Life = (LifeFlags)(lb & 0x0F); s.Cat = (lb & CatBit) != 0;"), "receiver keeps the 4 known life bits + the W9 cat bit");
    }

    static void DevAndWallet()
    {
        var d = Src("Plugin", "DevTestMode.cs");
        Expect(d.Contains("if (TopUpActive && _money != null") && d.Contains("_skillsOk && SkillsActive") && d.Contains("_options.AutoRefill = MoneyTopUpEnabled; _options.AllSkills = SkillUnlockEnabled;") && d.Contains("!_client && Options.AutoRefill"), "top-up / unlock gated (config defaults + W9.3.1 host options, never on Player 2)");
        var p = Src("Plugin", "Plugin.cs");
        Expect(p.Contains("\"DevTestMoneyTopUp\"") && p.Contains("\"DevTestSkillUnlock\""), "config keys");
        Expect(p.IndexOf("_life = new LifeSync(", StringComparison.Ordinal) < p.IndexOf("_wallet = new WalletSync(", StringComparison.Ordinal), "LifeSync claims the bank before WalletSync installs its client policy");
        var wl = Src("Shared", "Wallet.cs");
        Expect(wl.Contains("\"DepositMoney\"") && wl.Contains("W9 shared bank"), "Darkbank policy documented as W9 host transaction");
    }

    // ---------------------------------------------------------------- 31..35 death penalty on the shared cash (2026-12-09)
    static void CashPenaltyRule()
    {
        int due;
        Expect(LifeRules.CashPenalty(80000, 20000, 5, out due) == 5000 && due == 5000, "user example: 5 % of 100000 = 5000 from the cash");
        var l = LifeLedger.Fresh(11);
        var a = l.Death(1, 0x101, 80000, 20000);
        Expect(!a.Replayed && a.HeartsBefore == 2 && a.HeartsAfter == 1 && a.Pct == 5 && a.CashBefore == 80000 && a.CashAfter == 75000 && a.Bank == 20000 && a.Due == 5000 && a.Penalty == 5000, "80000 + 20000, 5 %: cash 75000, bank 20000: " + a);
        var b = l.Death(1, 0x102, a.CashAfter, 20000);
        Expect(b.Pct == 5 && b.HeartsAfter == 0 && b.Due == 4750 && b.CashAfter == 70250, "second heart: 5 % of 95000: " + b);
        var c = l.Death(1, 0x103, b.CashAfter, 20000);
        Expect(c.Pct == 10 && c.HeartsBefore == 0 && c.HeartsAfter == 0 && c.Due == 9025 && c.CashAfter == 61225 && l.P1.Hearts == 0, "zero hearts: 10 % of 90250, no heart below 0: " + c);
        Expect(l.P2.Hearts == 2 && l.Death(2, 0x201, 61225, 20000).Pct == 5, "Player 2's personal hearts are independent");
        Expect(LifeRules.CashPenalty(999, 0, 5, out due) == 49 && LifeRules.CashPenalty(10, 9, 5, out due) == 0, "floor rounding on the wealth");
        Expect(LifeRules.CashPenalty(int.MaxValue, int.MaxValue, 10, out due) == due && due == (int)(((long)int.MaxValue * 2) / 10), "64-bit wealth, no overflow");
        Expect(LifeRules.CashPenalty(1000, 0, 50, out due) == 100, "never more than 10 %");
    }

    static void CashPenaltyCap()
    {
        int due;
        Expect(LifeRules.CashPenalty(1000, 99000, 5, out due) == 1000 && due == 5000, "due 5000 > cash 1000: only the remaining cash");
        Expect(LifeRules.CashPenalty(0, 100000, 10, out due) == 0 && due == 10000, "no cash: nothing charged, the bank is no fallback");
        Expect(LifeRules.CashPenalty(-300, 10000, 5, out due) == 0 && due == 500, "negative cash (original penalties) counts as 0, never charged below 0");
        Expect(LifeRules.CashPenalty(5000, -50, 10, out due) == 500 && due == 500, "negative bank counts as 0");
        var l = LifeLedger.Fresh(12);
        var o = l.Death(2, 0x301, 1000, 99000);
        Expect(o.CashAfter == 0 && o.Penalty == 1000 && o.Due == 5000 && o.Bank == 99000 && o.HeartsAfter == 1, "cash 0, bank unchanged in the outcome: " + o);
        Expect(o.ToString().Contains("capped at the available cash") && o.ToString().Contains("bank unchanged 99000"), "log explains the cap");
        Expect(l.Bank.Count == 1 && l.Bank[0].Delta == -1000 && l.Bank[0].Kind == LifeRules.KindCashPenalty, "only the charged amount is journaled");
        var z = l.Death(2, 0x302, 0, 99000);
        Expect(z.Penalty == 0 && z.Seq == 0 && l.Bank.Count == 1 && l.P2.Hearts == 0, "empty cash: heart consumed, no journal entry");
        Expect(LifeRules.ApplyBank(300, -1000) == 0, "replay clamps the cash at 0");
    }

    static void CashPenaltyOnce()
    {
        var l = LifeLedger.Fresh(13);
        var a = l.Death(1, 0xAA, 80000, 20000);
        var b = l.Death(1, 0xAA, 75000, 20000);   // retransmission after the cash already changed
        Expect(b.Replayed && b.CashAfter == a.CashAfter && b.Penalty == a.Penalty && l.P1.Hearts == 1 && l.P1.Deaths == 1 && l.Bank.Count == 1, "duplicate: stored outcome, nothing charged twice");
        LifeLedger r; string why;
        Expect(LifeLedger.TryDecode(l.Encode(), 13, out r, out why), "round trip: " + why);
        var c = r.Death(1, 0xAA, 75000, 20000);
        Expect(c.Replayed && c.CashAfter == 75000 && r.Bank.Count == 1 && r.P1.Hearts == 1, "after a restart: still a replay");
        l.Death(2, 0xBB, 75000, 20000);
        var cash = l.Replay(0, true); var bank = l.Replay(0, false);
        Expect(cash.Count == 2 && bank.Count == 0 && cash[0].Delta == -5000 && cash[1].Delta == -4750, "cash journal only, never a bank entry");
        Expect(l.Replay(1, true).Count == 1 && l.Replay(2, true).Count == 0, "the \"Money\" watermark stops a second application");
        int m = 80000; foreach (var e in cash) m = LifeRules.ApplyBank(m, e.Delta);
        Expect(m == 70250, "replay from the loaded save reproduces the committed cash (" + m + ")");
    }

    static void CashPenaltyLedgerVersions()
    {
        Expect(LifeLedger.Version == 2, "ledger v2");
        // a v1 ledger: one old bank penalty (bank 10000 -> 9500, kind 1, seq 1)
        var w = new NetDataWriter(); w.Put((byte)1); w.Put(14); w.Put(0); w.Put(1u); w.Put(1u);
        w.Put((byte)1); w.Put(LifeRules.RegenMs); w.Put(1u); w.Put(1u);
        w.Put((byte)2); w.Put(0); w.Put(0u); w.Put(0u);
        w.Put((byte)1); w.Put(0x55UL); w.Put((byte)1); w.Put((byte)2); w.Put((byte)1); w.Put((byte)5); w.Put(10000); w.Put(9500); w.Put(LifeRules.RegenMs); w.Put(1u); w.Put(1u);
        w.Put((byte)0);
        w.Put((ushort)1); w.Put(1u); w.Put(-500); w.Put((byte)1);
        LifeLedger r; string why;
        Expect(LifeLedger.TryDecode(Frame(w.CopyData()), 14, out r, out why), "v1 decodes: " + why);
        Expect(r.P1.Hearts == 1 && r.Bank.Count == 1 && r.Replay(0, false).Count == 1 && r.Replay(0, true).Count == 0, "old bank entry stays a bank replay");
        var old = r.Death(1, 0x55, 60000, 9500);
        Expect(old.Replayed && old.Penalty == 0 && r.P1.Hearts == 1, "an old event id is a replay: nothing charged");
        var n = r.Death(1, 0x56, 60000, 9500);
        Expect(!n.Replayed && n.Due == 3475 && n.CashAfter == 56525 && n.Seq == 2, "next death: cash rule, journal continues: " + n);
        LifeLedger r2;
        Expect(LifeLedger.TryDecode(r.Encode(), 14, out r2, out why) && r2.Recent1.Count == 2 && r2.Recent1[1].Due == 3475 && r2.Recent1[1].Bank == 9500, "written as v2: " + why);
        var bad = new NetDataWriter(); bad.Put((byte)3); bad.Put(14);
        Expect(!LifeLedger.TryDecode(Frame(bad.CopyData()), 14, out r2, out why) && why == "version", "unknown version refused");
    }

    static void CashPenaltyGlue()
    {
        var s = Src("Plugin", "LifeSync.cs");
        string hd = Between(s, "ProposalCode HostDeath(byte slot, DeathReport d, out DeathOutcome o)", "bool Persist(bool flush)");
        Expect(hd.Contains("int cash = _money(ps), bank = Math.Max(0, _getInt(\"BankBalance\"));"), "wealth base = host moneyAm + host BankBalance");
        Expect(hd.Contains("if (!CashBound) return ProposalCode.Busy;") && hd.IndexOf("_led.Known(", StringComparison.Ordinal) < hd.IndexOf("if (!CashBound)", StringComparison.Ordinal), "a duplicate answers at once; a new death waits until the scene's cash is bound");
        Expect(s.Contains("if (HostDeath(1, _hostPending[0], out o) == ProposalCode.Busy) return;"), "Player 1's death stays pending while Busy (never lost)");
        Expect(Count(s, "_setInt(\"BankBalance\"") == 3, "BankBalance written only by the old bank replay, the bank operation and the client mirror");
        string sp = Between(s, "static void SetIntPrefix(string __0)", "bool Persist(bool flush)");
        Expect(sp.Contains("\"Money\"") && sp.Contains("i._setInt(LifeRules.CashMarkKey, (int)i._cashApplied)") && sp.Contains("i.CashBound"), "cash watermark written with the original Money key");
        Expect(s.Contains("_h.Patch(si, new HarmonyMethod(AccessTools.Method(typeof(LifeSync), \"SetIntPrefix\")))"), "host SPrefs.SetInt prefix installed");
        Expect(s.Contains("p2w.HostWalletBound"), "cash replay after the wallet bind");
        Expect(Src("Plugin", "Player2Sync.cs").Contains("internal void PublishWalletNow() { if (!HostWalletBound) return; _pubForce = true; PublishWallet(true); }"), "wallet published at once (Player 2 mirror)");
        Expect(LifeRules.CashMarkKey == "TS2MP_CashTxn" && LifeRules.KindCashPenalty == 4, "keys");
    }

    static void Versions()
    {
        Expect(ProtocolInfo.ModVersion == "0.36.5" && ProtocolInfo.ProtocolVersion == 50, "mod " + ProtocolInfo.ModVersion + " protocol " + ProtocolInfo.ProtocolVersion);
        Expect(WorldKeys.IsW9(WorldKeys.Death) && WorldKeys.IsW9(WorldKeys.Life) && WorldKeys.IsW9(WorldKeys.BankOp) && WorldKeys.IsW9(WorldKeys.Bank) && WorldKeys.IsW9(WorldKeys.Home) && !WorldKeys.IsW9("p2xp"), "W9 keys");
    }


    // ---------------------------------------------------------------- 27..30
    static void JailObjects()
    {
        Expect(ObjectStateRules.SupportedNamespace(93) && ObjectStateRules.SupportedNamespace(ObjectKind.Door, 93) && !ObjectStateRules.SupportedNamespace(92), "Jail shared, Bank still not");
        var c = Src("Plugin", "WorldCensus.cs");
        Expect(c.Contains("if (scene.name != \"Jail\") return;") && c.Contains("Fast.Getter<object>(cellT, \"cellDoor\")") && c.Contains("Fast.Getter<object>(assocT, \"bailCellObject\")") && c.Contains("\"unlockDoor\""), "personal imprisonment objects from the verified fields");
        Expect(c.Contains("if (Shared(info.Kind) && res == AddResult.Added && !_personal.Contains(comp.GetInstanceID()))") && c.Contains("PersonalJailObjects(scene);"), "excluded from the shared objects (no census id), same rule on both PCs");
    }

    static void Cat()
    {
        Expect(CatRules.IsOwner(true, 0, 0) && !CatRules.IsOwner(false, 0, 0), "both in the hideout: the host simulates");
        Expect(CatRules.IsOwner(false, 0, 99) && CatRules.IsOwner(false, 0, Regions.None) && !CatRules.IsOwner(true, 99, 0) && !CatRules.IsOwner(false, 99, 99), "only Player 2 there: Player 2 simulates; nobody elsewhere");
        Expect(CatRules.Anim(true, false, true) == 5 && CatRules.Events(17, 3) == 0x31, "bits");
        Expect(CatRules.NewCount(0x0E, 0x01, false) == 3 && CatRules.NewCount(0x10, 0x30, true) == 2 && CatRules.NewCount(0x22, 0x22, false) == 0, "4-bit counters wrap");
        var s = new PlayerSnapshot { Slot = 1, Seq = 3, Pos = new Vec3(1, 2, 3), Flags = MoveFlags.Present, Life = LifeFlags.Down, Cat = true, CatPos = new Vec3(4, 5, 6), CatYaw = 90, CatAnim = 2, CatEvents = 0x12 };
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, s); var raw = w.CopyData();
        Expect(raw.Length == PlayerStateCodec.WireSize + PlayerStateCodec.CatBlockSize, "36 + 16 B with the cat block");
        var r = new NetDataReader(raw); r.GetByte(); PlayerSnapshot d;
        Expect(PlayerStateCodec.TryRead(r, out d) && d.Cat && d.CatPos.Z == 6 && Math.Abs(d.CatYaw - 90) < 0.1 && d.CatAnim == 2 && d.CatEvents == 0x12 && d.Life == LifeFlags.Down, "round trip");
        var shortRaw = new byte[raw.Length - 4]; Array.Copy(raw, shortRaw, shortRaw.Length); r = new NetDataReader(shortRaw); r.GetByte();
        Expect(!PlayerStateCodec.TryRead(r, out d), "truncated cat block refused");
        s.CatAnim = 9; Expect(SnapshotValidation.Check(s, 1, false, 0) == SnapshotVerdict.Invalid, "bad anim bits invalid");
        s.CatAnim = 1; s.CatPos = new Vec3(float.NaN, 0, 0); Expect(SnapshotValidation.Check(s, 1, false, 0) == SnapshotVerdict.Invalid, "NaN cat position invalid");
        s.Cat = false; w = new NetDataWriter(); PlayerStateCodec.Write(w, s); Expect(w.CopyData().Length == PlayerStateCodec.WireSize, "no block without the cat bit");
    }

    // W9.3: the W9 EVP impact log (DamageLog, "w9dmg" / "w9dmgLog") is retired - EVP.VehicleDamage exists on no car (W9.3 plan Â§0.2).
    // Its successor, the ImpactDeformable state book, is covered by W93Tests 13-20; this check pins the retirement.
    static void Damage()
    {
        var ws = Src("Shared", "WorldState.cs");
        Expect(!ws.Contains("public const string DamageLog") && !ws.Contains("public const string Damage ") && ws.Contains("\"w9dmg\" / \"w9dmgLog\" (W9 EVP impact replay) retired in protocol 47"), "retired keys documented, not registered");
        var d = Src("Plugin", "DamageSync.cs");
        Expect(!d.Contains("EVP.VehicleDamage\")") && d.Contains("AccessTools.TypeByName(\"ImpactDeformable\")"), "the real damage component");
    }

    static void W9Glue2()
    {
        var c = Src("Plugin", "CatSync.cs");
        Expect(c.Contains("_catB.enabled = false") && c.Contains("_aiB.enabled = false") && c.Contains("CatRules.StaleSeconds") && !c.Contains("Instantiate("), "observer pauses the original CatAI / RichAI, no second cat");
        Expect(c.Contains("i._meowTimer(__instance) > __state + 1f") && c.Contains("PlayOneShot("), "meow events from the original timer reset, original clips");
        var ps = Src("Plugin", "PlayerSync.cs");
        Expect(ps.Contains("CatSync.Fill(ref s);") && ps.Contains("if (s.Cat) CatSync.OnRemote(s, s.SceneHash == _sceneHash && _localPresent);"), "cat block on the player snapshot");
        var d = Src("Plugin", "DamageSync.cs");
        Expect(d.Contains("_applying = true;") && d.Contains("_veh.HolderOf(m.Car)") && d.Contains("static bool CollisionPrefix(Component __instance)"), "W9.3: original ImmediateApplyChanges upload under a guard, holder-only deltas, observer collisions skipped");
        var dr = Src("Plugin", "DroneRecovery.cs");
        Expect(dr.Contains("if (!_downSeen)") && dr.Contains("_abandoned++") && dr.Contains("if (DeathSync.LocalDown) _downSeen = true;"), "drone: free return only after a death transition");
        Expect(!Src("Plugin", "LifeSync.cs").Contains("DamageHook"), "W9.3: no damage proposal path any more (VehicleDeform messages)");
    }
    // ---------------------------------------------------------------- helpers
    static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); Expect(i >= 0, "marker not found: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); Expect(j > i, "end marker not found: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), dir == ".." ? "" : "src", dir == ".." ? "" : dir, f)).Replace("\r\n", "\n"); }
}
