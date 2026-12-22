// W9 personal hearts, exactly-once death penalty, sequential heart regeneration, shared bank (pure logic, offline-tested;
// Unity side: src/Plugin/LifeSync.cs, HUD: src/Plugin/HeartHud.cs).
//
// Approved product rules (W9 prompt, 2026-12-07; replace the W7.2 personal rollback, three shared lives and forced jail):
//  - Each player has TWO personal hearts (independent counts, timers, records). No shared pool, no respawn limit, no jail.
//  - Death (rule change 2026-12-09, replaces the W9 bank-only penalty): hearts before > 0 -> 5 % of the CURRENT total shared
//    wealth (shared cash PlayerScript.moneyAm + shared bank SPrefs "BankBalance"), one heart consumed; hearts before = 0 ->
//    10 %, hearts stay 0. The percentage is decided from the count BEFORE the death and never exceeds 10 %. The penalty is
//    deducted ONLY from the shared cash, never from the bank: if it exceeds the cash, only the remaining cash is taken (cash
//    -> 0, the rest is forgiven). Rounding: floor(wealth * pct / 100) in 64-bit integers; negative cash / bank count as 0;
//    the cash never becomes negative. Empty cash -> 0 money, the heart is still consumed.
//  - One sequential regeneration timer per player: 20 minutes of ELIGIBLE active play restore one missing heart; the next
//    interval starts immediately for a remaining missing heart (overshoot carried); a death never resets / extends a running
//    timer; full hearts stop it. Eligible time is host-measured real time (never the accelerated game clock), excluding
//    menu / disconnection / loading / that player's caught screen / pause / sleep / active pursuit.
//  - A legitimate, alive return to the original PlayerHideout region (travel, not the death-screen Home action, not a load of
//    the same scene, not a reconnect) refills only that player's hearts and clears the timer. Paid penalties stay paid.
//  - Exactly once: every death has a unique event id (client-generated 64-bit); the host keeps the outcome of the last 32 per
//    player, so a duplicate / replayed / retransmitted report returns the stored outcome without charging again. Concurrent
//    deaths are serialized by the host (each one reads the balance left by the previous one).
// Bank model (verified IL, Assembly-CSharp 1.27c): SPrefs "BankBalance" (int) is the only bank store; Darkbank.ReloadValues
// IL_000c reads it into Darkbank.balance; Darkbank.DepositMoney / WithdrawMoney IL_0000..IL_0048: amount =
// RoundToInt(slider), balance +/-= amount, PlayerScript.moneyAm -/+= amount, SPrefs BankIncrease = 0, BankBalance = balance;
// weekly interest DayNightTime.Update IL_02bc..IL_031f (x1.04, x1.08 with "reward_bank", RoundToInt). The host's BankBalance
// IS the shared bank. Durability without an original save: every death penalty is journaled (one sequence, BankSeq) in the
// lives file. Cash penalties (kind 4) carry the watermark "TS2MP_CashTxn", written into the save memory exactly when the
// original writes "Money" (SPrefs.SetInt prefix, the W4.1B wallet pattern); bank entries of older ledgers (kind 1..3) keep
// "TS2MP_BankTxn". After a load the entries the loaded save does not contain are replayed (clamped at 0).
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public static class LifeRules
    {
        public const byte MaxHearts = 2;
        public const int RegenMs = 20 * 60 * 1000;          // one heart per 20 minutes of eligible play
        public const int PctWithHeart = 5, PctNoHeart = 10;
        public const int MaxStepMs = 2000;                  // one eligible tick never counts more (a hitch / load gap is not play)
        public const string BankMarkKey = "TS2MP_BankTxn";   // host save memory: last journaled bank change contained in BankBalance
        public const string CashMarkKey = "TS2MP_CashTxn";   // host save memory: last journaled cash penalty contained in "Money"
        public const byte KindCashPenalty = 4;               // journal kind of a death penalty on the shared cash
        public const string ProgressMarkKey = "TS2MP_ProgRev"; // host save memory: Player-1 progression record revision contained in the save

        public static int PenaltyPct(int heartsBefore) { return heartsBefore > 0 ? PctWithHeart : PctNoHeart; }

        // floor(balance * pct / 100); never negative, never more than the balance
        public static int Penalty(int balance, int pct)
        {
            if (balance <= 0 || pct <= 0) return 0;
            if (pct > PctNoHeart) pct = PctNoHeart;
            long p = (long)balance * pct / 100;
            return (int)Math.Min(p, balance);
        }

        // Death penalty on the total shared wealth, charged to the cash only. due = floor((cash + bank) * pct / 100), negative
        // values count as 0; returns what is actually taken from the cash: min(due, cash), never negative. The bank is never a
        // fallback and is never changed.
        public static int CashPenalty(int cash, int bank, int pct, out int due)
        {
            if (pct < 0) pct = 0; if (pct > PctNoHeart) pct = PctNoHeart;
            long wealth = (long)Math.Max(0, cash) + Math.Max(0, bank);
            long d = wealth * pct / 100;                       // <= 10 % of 2 * int.MaxValue: fits an int
            due = (int)d;
            return (int)Math.Min(d, Math.Max(0, cash));
        }

        public static int ApplyBank(int balance, int delta)
        {
            long r = (long)balance + delta;
            if (r < 0) r = 0; if (r > int.MaxValue) r = int.MaxValue;
            return (int)r;
        }
    }

    // Eligibility bits carried in PlayerSnapshot.Life (bit 0 Down = W7). Old peers mask bit 0 only.
    [Flags]
    public enum LifeBits : byte { None = 0, Down = 1, Paused = 2, Pursuit = 4, Busy = 8 }

    public static class RegenRules
    {
        // Busy = loading / sleeping / time skip / main menu. A remote player additionally needs a live, fresh connection.
        public static bool Eligible(LifeBits bits, bool connected, bool fresh)
        {
            if (!connected || !fresh) return false;
            return (bits & (LifeBits.Down | LifeBits.Paused | LifeBits.Pursuit | LifeBits.Busy)) == 0;
        }

        public static int Step(double seconds)
        {
            if (seconds <= 0) return 0;
            double ms = seconds * 1000.0;
            return ms > LifeRules.MaxStepMs ? 0 : (int)ms;   // a gap longer than a hitch is never counted (load / stall)
        }
    }

    // A legitimate hideout arrival: a travel inside the session from another known region into PlayerHideout, alive, and not
    // the death-screen Home action. A reconnect / first scene of a session / reload of the same scene has prev = None or Hideout.
    public static class HomeRules
    {
        public const int Hideout = 0, Jail = 93;   // GameManager.currentLoc of PlayerHideout / Jail (CODEBASE_MAP 3.9)
        public static bool Legit(int prevRegion, int newRegion, bool viaDeathMenu, bool alive)
        {
            return alive && !viaDeathMenu && newRegion == Hideout && prevRegion != Regions.None && prevRegion != Hideout;
        }
    }

    public sealed class LifeRecord
    {
        public byte Hearts = LifeRules.MaxHearts;
        public int RegenLeftMs;        // > 0 while a heart is missing (the timer of the NEXT heart); 0 = full / not running
        public uint Deaths, Rev;
        public LifeRecord Clone() { return new LifeRecord { Hearts = Hearts, RegenLeftMs = RegenLeftMs, Deaths = Deaths, Rev = Rev }; }
        public int NextPct { get { return LifeRules.PenaltyPct(Hearts); } }
        public bool Running { get { return Hearts < LifeRules.MaxHearts && RegenLeftMs > 0; } }
        public bool Valid() { return Hearts <= LifeRules.MaxHearts && RegenLeftMs >= 0 && RegenLeftMs <= LifeRules.RegenMs && (Hearts < LifeRules.MaxHearts || RegenLeftMs == 0); }
        public override string ToString() { return "hearts " + Hearts + "/" + LifeRules.MaxHearts + " next -" + NextPct + "% regen " + (Running ? FormatMs(RegenLeftMs) + " left" : "off") + " deaths " + Deaths + " rev " + Rev; }
        public static string FormatMs(int ms) { int s = Math.Max(0, ms) / 1000; return (s / 60) + ":" + (s % 60).ToString("00"); }
    }

    public struct DeathOutcome
    {
        public ulong EventId;
        public byte Slot, HeartsBefore, HeartsAfter, Pct;
        public int CashBefore, CashAfter;   // shared cash (host PlayerScript.moneyAm) before / after: the only money charged
        public int Bank;                    // shared bank at the death: part of the wealth base, never charged
        public int Due;                     // floor((cash + bank) * pct / 100); Penalty < Due when the cash did not cover it
        public int RegenLeftMs;
        public uint Rev, Seq;               // Seq = journal sequence of the cash penalty (0 = nothing charged)
        public bool Replayed;          // a duplicate of an already committed death: nothing charged again
        public int Penalty { get { return CashBefore - CashAfter; } }
        public override string ToString()
        {
            return "P" + Slot + " death " + EventId.ToString("X16") + (Replayed ? " (REPLAY, nothing charged again)" : "") + ": hearts " + HeartsBefore + " -> " + HeartsAfter + ", -" + Pct + "% of wealth "
                + ((long)CashBefore + Bank) + " (cash " + CashBefore + " + bank " + Bank + ") = " + Due + ", cash " + CashBefore + " -> " + CashAfter + " (penalty " + Penalty + (Penalty < Due ? ", capped at the available cash" : "")
                + "), bank unchanged " + Bank + ", regen " + (RegenLeftMs > 0 ? LifeRecord.FormatMs(RegenLeftMs) + " left" : "off") + ", rev " + Rev + (Seq != 0 ? ", journal seq " + Seq : "");
        }
    }

    public struct BankEntry { public uint Seq; public int Delta; public byte Kind; }   // Kind: 1 bank death penalty (ledger v1), 2 deposit, 3 withdrawal, 4 cash death penalty

    // Host-owned durable ledger of one campaign (host profile history id): both players' hearts, the recent death outcomes and
    // the journal of mod-made money changes. File "lives-<profile>.dat": "TSLV" v2 (v1 still read), body, FNV-1a checksum
    // (atomic replace). v2 outcome = cash before / after + bank + due; a v1 outcome (old bank penalty) is read with bank = its
    // bank before and no cash values (only ever answered as a replay, never charged again).
    public sealed class LifeLedger
    {
        public const uint Magic = 0x564C5354;   // "TSLV"
        public const byte Version = 2;
        public const int Window = 32, MaxBank = 256, MaxWire = 16384;
        public int Profile;
        public int P2RecId;            // Player-2 record id the P2 hearts belong to (a different Player 2 starts at two hearts)
        public readonly LifeRecord P1 = new LifeRecord(), P2 = new LifeRecord();
        public readonly List<DeathOutcome> Recent1 = new List<DeathOutcome>(), Recent2 = new List<DeathOutcome>();
        public readonly List<BankEntry> Bank = new List<BankEntry>();
        public uint BankSeq, Rev;
        public long Replays, Refills, Restored;

        public static LifeLedger Fresh(int profile) { return new LifeLedger { Profile = profile }; }

        public LifeRecord Rec(byte slot) { return slot == 1 ? P1 : slot == 2 ? P2 : null; }
        List<DeathOutcome> Recent(byte slot) { return slot == 1 ? Recent1 : Recent2; }

        // A different Player-2 record (another client / a reset record) gets two fresh hearts exactly once.
        public bool BindP2(int recId)
        {
            if (recId == 0 || recId == P2RecId) return false;
            bool had = P2RecId != 0;
            P2RecId = recId; P2.Hearts = LifeRules.MaxHearts; P2.RegenLeftMs = 0; P2.Deaths = 0; Recent2.Clear(); P2.Rev = ++Rev;
            return had;
        }

        public bool Known(byte slot, ulong eventId, out DeathOutcome o)
        {
            o = default(DeathOutcome);
            var l = Recent(slot); if (l == null) return false;
            for (int i = 0; i < l.Count; i++) if (l[i].EventId == eventId) { o = l[i]; o.Replayed = true; return true; }
            for (int i = 0; i < _exempt.Count; i++) if (_exempt[i].EventId == eventId && _exempt[i].Slot == slot) { o = _exempt[i]; o.Replayed = true; return true; }
            return false;
        }

        // 0.1.4: a death inside the Jail (JailRules.PenaltyExempt): answered once per event id like every death, but nothing changes -
        // no money, no heart, no timer, no journal entry, no file change (kept in memory only, so the ledger format stays the same).
        readonly List<DeathOutcome> _exempt = new List<DeathOutcome>();
        public DeathOutcome ExemptDeath(byte slot, ulong eventId, int cash, int bank)
        {
            DeathOutcome o;
            if (Known(slot, eventId, out o)) { Replays++; return o; }
            var r = Rec(slot);
            if (r == null || eventId == 0) throw new ArgumentException("slot / event id");
            o = new DeathOutcome { EventId = eventId, Slot = slot, HeartsBefore = r.Hearts, HeartsAfter = r.Hearts, CashBefore = Math.Max(0, cash), CashAfter = Math.Max(0, cash), Bank = Math.Max(0, bank), RegenLeftMs = r.RegenLeftMs, Rev = r.Rev };
            _exempt.Add(o); if (_exempt.Count > Window * 2) _exempt.RemoveAt(0);
            return o;
        }

        // One death, exactly once per (slot, eventId). cash / bank = the current authoritative shared cash and bank. The caller
        // persists the ledger, then applies o.CashAfter to the cash (the bank is never touched) before acknowledging.
        public DeathOutcome Death(byte slot, ulong eventId, int cash, int bank)
        {
            DeathOutcome o;
            if (Known(slot, eventId, out o)) { Replays++; return o; }
            var r = Rec(slot);
            if (r == null || eventId == 0) throw new ArgumentException("slot / event id");
            o = new DeathOutcome { EventId = eventId, Slot = slot, HeartsBefore = r.Hearts };
            o.Pct = (byte)LifeRules.PenaltyPct(r.Hearts);
            o.CashBefore = Math.Max(0, cash); o.Bank = Math.Max(0, bank);
            int pen = LifeRules.CashPenalty(o.CashBefore, o.Bank, o.Pct, out o.Due);
            o.CashAfter = o.CashBefore - pen;
            if (r.Hearts > 0)
            {
                r.Hearts--;
                if (r.RegenLeftMs <= 0) r.RegenLeftMs = LifeRules.RegenMs;   // starts only when none runs (never reset / extended)
            }
            r.Deaths++; r.Rev = ++Rev;
            o.HeartsAfter = r.Hearts; o.RegenLeftMs = r.RegenLeftMs; o.Rev = r.Rev;
            if (pen > 0) o.Seq = Journal(-pen, LifeRules.KindCashPenalty);
            var l = Recent(slot); l.Add(o); if (l.Count > Window) l.RemoveAt(0);
            return o;
        }

        // Eligible play time for one player. Returns true when a heart was restored (one sequential timer).
        public bool Tick(byte slot, int ms)
        {
            var r = Rec(slot); if (r == null || ms <= 0) return false;
            if (r.Hearts >= LifeRules.MaxHearts) { if (r.RegenLeftMs != 0) { r.RegenLeftMs = 0; r.Rev = ++Rev; } return false; }
            if (r.RegenLeftMs <= 0) r.RegenLeftMs = LifeRules.RegenMs;     // a missing heart always has a running timer
            r.RegenLeftMs -= ms;
            if (r.RegenLeftMs > 0) return false;
            int over = -r.RegenLeftMs;
            r.Hearts++; Restored++;
            r.RegenLeftMs = r.Hearts < LifeRules.MaxHearts ? Math.Max(1, LifeRules.RegenMs - over) : 0;
            r.Rev = ++Rev;
            return true;
        }

        public bool Refill(byte slot)
        {
            var r = Rec(slot); if (r == null) return false;
            if (r.Hearts == LifeRules.MaxHearts && r.RegenLeftMs == 0) return false;
            r.Hearts = LifeRules.MaxHearts; r.RegenLeftMs = 0; r.Rev = ++Rev; Refills++;
            return true;
        }

        public uint Journal(int delta, byte kind)
        {
            var e = new BankEntry { Seq = ++BankSeq, Delta = delta, Kind = kind };
            Bank.Add(e); if (Bank.Count > MaxBank) Bank.RemoveAt(0);
            return e.Seq;
        }

        // Entries above the watermark stored with the loaded value, in journal order: cash = kind 4 against "TS2MP_CashTxn" /
        // "Money"; otherwise the bank kinds 1..3 against "TS2MP_BankTxn" / "BankBalance".
        public List<BankEntry> Replay(uint watermark, bool cash)
        {
            var l = new List<BankEntry>();
            foreach (var e in Bank) if (e.Seq > watermark && (e.Kind == LifeRules.KindCashPenalty) == cash) l.Add(e);
            return l;
        }

        // ---- file ----
        public byte[] Encode()
        {
            var w = new NetDataWriter();
            w.Put(Version); w.Put(Profile); w.Put(P2RecId); w.Put(Rev); w.Put(BankSeq);
            PutRec(w, P1); PutRec(w, P2);
            PutRecent(w, Recent1); PutRecent(w, Recent2);
            w.Put((ushort)Bank.Count); foreach (var e in Bank) { w.Put(e.Seq); w.Put(e.Delta); w.Put(e.Kind); }
            var body = w.CopyData();
            var o = new NetDataWriter(); o.Put(Magic); o.Put(body.Length); o.Put(body); o.Put(Fnv(body));
            return o.CopyData();
        }

        static void PutRec(NetDataWriter w, LifeRecord r) { w.Put(r.Hearts); w.Put(r.RegenLeftMs); w.Put(r.Deaths); w.Put(r.Rev); }
        static void PutRecent(NetDataWriter w, List<DeathOutcome> l)
        {
            w.Put((byte)l.Count);
            foreach (var o in l) { w.Put(o.EventId); w.Put(o.Slot); w.Put(o.HeartsBefore); w.Put(o.HeartsAfter); w.Put(o.Pct); w.Put(o.CashBefore); w.Put(o.CashAfter); w.Put(o.Bank); w.Put(o.Due); w.Put(o.RegenLeftMs); w.Put(o.Rev); w.Put(o.Seq); }
        }

        public static bool TryDecode(byte[] data, int profile, out LifeLedger l, out string why)
        {
            l = null; why = null;
            try
            {
                if (data == null || data.Length < 12 || data.Length > MaxWire) { why = "size"; return false; }
                var r = new NetDataReader(data);
                if (r.GetUInt() != Magic) { why = "magic"; return false; }
                int n = r.GetInt(); if (n <= 0 || n > r.AvailableBytes - 4) { why = "length"; return false; }
                var body = new byte[n]; r.GetBytes(body, n);
                if (r.GetUInt() != Fnv(body) || r.AvailableBytes != 0) { why = "checksum"; return false; }
                var b = new NetDataReader(body);
                byte ver = b.GetByte(); if (ver != 1 && ver != Version) { why = "version"; return false; }
                var x = new LifeLedger { Profile = b.GetInt() };
                if (x.Profile != profile) { why = "profile " + x.Profile + " != " + profile; return false; }
                x.P2RecId = b.GetInt(); x.Rev = b.GetUInt(); x.BankSeq = b.GetUInt();
                if (!GetRec(b, x.P1) || !GetRec(b, x.P2)) { why = "record bounds"; return false; }
                if (!GetRecent(b, x.Recent1, 1, ver) || !GetRecent(b, x.Recent2, 2, ver)) { why = "recent bounds"; return false; }
                int nb = b.GetUShort(); if (nb > MaxBank) { why = "bank bounds"; return false; }
                for (int i = 0; i < nb; i++) { var e = new BankEntry { Seq = b.GetUInt(), Delta = b.GetInt(), Kind = b.GetByte() }; if (e.Seq == 0 || e.Seq > x.BankSeq || e.Kind < 1 || e.Kind > LifeRules.KindCashPenalty) { why = "bank entry"; return false; } x.Bank.Add(e); }
                if (b.AvailableBytes != 0) { why = "trailing"; return false; }
                l = x; return true;
            }
            catch (Exception ex) { why = ex.GetType().Name; return false; }
        }

        static bool GetRec(NetDataReader b, LifeRecord r) { r.Hearts = b.GetByte(); r.RegenLeftMs = b.GetInt(); r.Deaths = b.GetUInt(); r.Rev = b.GetUInt(); return r.Valid(); }
        static bool GetRecent(NetDataReader b, List<DeathOutcome> l, byte slot, byte ver)
        {
            int n = b.GetByte(); if (n > Window) return false;
            for (int i = 0; i < n; i++)
            {
                var o = new DeathOutcome { EventId = b.GetULong(), Slot = b.GetByte(), HeartsBefore = b.GetByte(), HeartsAfter = b.GetByte(), Pct = b.GetByte() };
                if (ver == 1)
                {
                    // v1: an old bank penalty (bank before / after), kept only so a retransmitted old event id stays a replay
                    int bb = b.GetInt(), ba = b.GetInt();
                    if (ba > bb || ba < 0) return false;
                    o.Bank = bb;
                }
                else { o.CashBefore = b.GetInt(); o.CashAfter = b.GetInt(); o.Bank = b.GetInt(); o.Due = b.GetInt(); }
                o.RegenLeftMs = b.GetInt(); o.Rev = b.GetUInt(); o.Seq = b.GetUInt();
                if (o.Slot != slot || o.EventId == 0 || o.HeartsBefore > LifeRules.MaxHearts || o.HeartsAfter > LifeRules.MaxHearts || (o.Pct != LifeRules.PctWithHeart && o.Pct != LifeRules.PctNoHeart)
                    || o.CashAfter > o.CashBefore || o.CashAfter < 0 || o.Bank < 0 || o.Due < 0 || o.CashBefore - o.CashAfter > o.Due) return false;
                l.Add(o);
            }
            return true;
        }

        static uint Fnv(byte[] d) { uint h = 2166136261; foreach (var x in d) { h ^= x; h *= 16777619; } return h; }
    }

    // Registry "w9life" (Session scope, arg = slot), host-committed: what the HUD of that player shows. 12 B.
    public struct LifeView
    {
        public const int WireSize = 12;
        public byte Hearts, Pct, Flags;   // Flags bit 0 = regeneration running, bit 1 = counted (eligible) at the last tick
        public int RegenLeftMs; public uint Rev;
        public static LifeView Of(LifeRecord r, bool counting) { return new LifeView { Hearts = r.Hearts, Pct = (byte)r.NextPct, Flags = (byte)((r.Running ? 1 : 0) | (counting ? 2 : 0)), RegenLeftMs = r.RegenLeftMs, Rev = r.Rev }; }
        public float Progress { get { return (Flags & 1) == 0 ? 0f : 1f - (float)RegenLeftMs / LifeRules.RegenMs; } }
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(Hearts); w.Put(Pct); w.Put(Flags); w.Put((byte)0); w.Put(RegenLeftMs); w.Put(Rev); return w.CopyData(); }
        public static bool TryParse(byte[] v, out LifeView s)
        {
            s = default(LifeView);
            if (v == null || v.Length != WireSize) return false;
            s.Hearts = v[0]; s.Pct = v[1]; s.Flags = v[2]; s.RegenLeftMs = BitConverter.ToInt32(v, 4); s.Rev = BitConverter.ToUInt32(v, 8);
            return s.Hearts <= LifeRules.MaxHearts && (s.Pct == LifeRules.PctWithHeart || s.Pct == LifeRules.PctNoHeart) && s.RegenLeftMs >= 0 && s.RegenLeftMs <= LifeRules.RegenMs;
        }
    }

    // Client proposal "w9death" (Session scope, arg = sender slot): one death of the sender. 10 B.
    public struct DeathReport
    {
        public const int WireSize = 10;
        public ulong EventId; public byte Reason; public byte Region;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(EventId); w.Put(Reason); w.Put(Region); return w.CopyData(); }
        public static bool TryParse(byte[] v, out DeathReport d)
        {
            d = default(DeathReport);
            if (v == null || v.Length != WireSize) return false;
            d.EventId = BitConverter.ToUInt64(v, 0); d.Reason = v[8]; d.Region = v[9];
            return d.EventId != 0 && d.Reason <= 16;
        }
    }

    public enum BankOpKind : byte { Deposit = 1, Withdraw = 2 }

    // Client proposal "w9bankOp" (Session scope, arg = sender slot): one Darkbank operation, exactly once per nonce. 9 B.
    public struct BankOp
    {
        public const int WireSize = 9, MaxAmount = 100000000;
        public uint Nonce; public BankOpKind Kind; public int Amount;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(Nonce); w.Put((byte)Kind); w.Put(Amount); return w.CopyData(); }
        public static bool TryParse(byte[] v, out BankOp o)
        {
            o = default(BankOp);
            if (v == null || v.Length != WireSize) return false;
            o.Nonce = BitConverter.ToUInt32(v, 0); o.Kind = (BankOpKind)v[4]; o.Amount = BitConverter.ToInt32(v, 5);
            return o.Nonce != 0 && (o.Kind == BankOpKind.Deposit || o.Kind == BankOpKind.Withdraw) && o.Amount > 0 && o.Amount <= MaxAmount;
        }
    }

    // Host validation of one bank operation against the CURRENT authoritative cash (shared wallet) and bank. Serialized by the
    // host's single proposal loop, so concurrent operations / deaths always see the result of the previous one.
    public static class BankRules
    {
        public static bool Decide(BankOp op, int cash, int bank, out int newCash, out int newBank, out string why)
        {
            newCash = cash; newBank = bank; why = null;
            if (op.Amount <= 0) { why = "amount"; return false; }
            if (op.Kind == BankOpKind.Deposit)
            {
                if (op.Amount > cash) { why = "deposit " + op.Amount + " > cash " + cash; return false; }
                newCash = cash - op.Amount; newBank = LifeRules.ApplyBank(bank, op.Amount); return true;
            }
            if (op.Kind == BankOpKind.Withdraw)
            {
                if (op.Amount > bank) { why = "withdrawal " + op.Amount + " > bank " + bank; return false; }
                newCash = LifeRules.ApplyBank(cash, op.Amount); newBank = bank - op.Amount; return true;
            }
            why = "kind"; return false;
        }
    }

    // Bounded nonce window (exactly-once for bank operations; replay -> the stored answer).
    public sealed class NonceSet
    {
        readonly int _cap; readonly Queue<uint> _q = new Queue<uint>(); readonly Dictionary<uint, bool> _set = new Dictionary<uint, bool>();
        public NonceSet(int cap) { _cap = cap; }
        public bool TryGet(uint n, out bool accepted) { return _set.TryGetValue(n, out accepted); }
        public void Add(uint n, bool accepted)
        {
            if (_set.ContainsKey(n)) return;
            _set[n] = accepted; _q.Enqueue(n);
            while (_q.Count > _cap) _set.Remove(_q.Dequeue());
        }
    }

    // Registry "w9bank" (Session scope, arg 0), host-committed: the shared bank balance. 8 B.
    public struct BankView
    {
        public const int WireSize = 8;
        public int Balance; public uint Seq;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(Balance); w.Put(Seq); return w.CopyData(); }
        public static bool TryParse(byte[] v, out BankView s)
        {
            s = default(BankView);
            if (v == null || v.Length != WireSize) return false;
            s.Balance = BitConverter.ToInt32(v, 0); s.Seq = BitConverter.ToUInt32(v, 4);
            return s.Balance >= 0;
        }
    }

    // HUD state mapping (pure): which icons are filled and what the penalty text says.
    public static class HeartHudRules
    {
        public const string Pct5 = "-5%", Pct10 = "-10%";   // ASCII hyphen: the game font has no U+2212 guarantee
        public static string Time(int ms) { if (ms < 0) ms = 0; int s = (ms + 999) / 1000; return (s / 60).ToString("00") + ":" + (s % 60).ToString("00"); }
        public static bool Filled(LifeView v, int index) { return index < v.Hearts; }
        public static string PctText(LifeView v) { return v.Pct >= LifeRules.PctNoHeart ? Pct10 : Pct5; }
        public static bool ShowProgress(LifeView v) { return (v.Flags & 1) != 0 && v.Hearts < LifeRules.MaxHearts; }

        // W9.1 (WP1) layout in GUI coordinates (top-left origin, y down). The block (hearts + percentage + bar) sits ABOVE the
        // minimap's screen rectangle, left-aligned with it; if it would overlap the wanted stars it moves above them; with no
        // room above (minimap at the top edge) it goes to the LEFT of the minimap's top. Never below / inside the minimap.
        public static void Place(float mmLeft, float mmTop, float mmRight, bool haveStars, float sLeft, float sTop, float sRight, float sBottom,
                                 float blockW, float blockH, float gap, out float x, out float y)
        {
            x = mmLeft; y = mmTop - gap - blockH;
            if (haveStars && x < sRight && x + blockW > sLeft && y < sBottom && y + blockH > sTop) y = Math.Min(y, sTop - gap - blockH);
            if (y < gap) { x = mmLeft - gap - blockW; y = mmTop; }
            if (x < gap) x = gap;
        }
    }
}

namespace TS2MP.Shared
{
    // W9 durable Player-1 progression (XP / level / skill points / skills / own cat week) between original saves. The original
    // campaign save is written only by the original save paths; a quit to the main menu during a session does not save
    // (W7.2 rule kept). The host therefore keeps "progress-p1-<profile>.dat" (written on change) and stores its revision in the
    // save memory ("TS2MP_ProgRev", persisted by the same original FBPP write as the XP keys). At the next session start a
    // record newer than the loaded save (rev > loaded watermark) is applied; an equal / older record is ignored (the save is
    // current). Never applied on death (no rollback). "TSPG" v1 + FNV-1a.
    public sealed class ProgressRecord
    {
        public const uint Magic = 0x47505354;   // "TSPG"
        public const byte Version = 1;
        public int Profile; public uint Rev; public PersonalXp Xp;

        public static bool ShouldApply(uint recordRev, int loadedWatermark) { return recordRev > 0 && loadedWatermark >= 0 && recordRev > (uint)loadedWatermark; }

        public byte[] Encode()
        {
            byte[] x; if (Xp == null || !Xp.TryEncode(out x)) return null;
            var w = new NetDataWriter(); w.Put(Version); w.Put(Profile); w.Put(Rev); w.Put((ushort)x.Length); w.Put(x);
            var body = w.CopyData();
            var o = new NetDataWriter(); o.Put(Magic); o.Put(body.Length); o.Put(body); o.Put(Fnv(body));
            return o.CopyData();
        }

        public static bool TryDecode(byte[] data, int profile, out ProgressRecord p, out string why)
        {
            p = null; why = null;
            try
            {
                if (data == null || data.Length < 12 || data.Length > 4096) { why = "size"; return false; }
                var r = new NetDataReader(data);
                if (r.GetUInt() != Magic) { why = "magic"; return false; }
                int n = r.GetInt(); if (n <= 0 || n > r.AvailableBytes - 4) { why = "length"; return false; }
                var body = new byte[n]; r.GetBytes(body, n);
                if (r.GetUInt() != Fnv(body) || r.AvailableBytes != 0) { why = "checksum"; return false; }
                var b = new NetDataReader(body);
                if (b.GetByte() != Version) { why = "version"; return false; }
                var x = new ProgressRecord { Profile = b.GetInt(), Rev = b.GetUInt() };
                if (x.Profile != profile) { why = "profile"; return false; }
                int len = b.GetUShort(); var xb = new byte[len]; b.GetBytes(xb, len);
                PersonalXp xp; if (!PersonalXp.TryParse(xb, out xp)) { why = "xp"; return false; }
                if (b.AvailableBytes != 0) { why = "trailing"; return false; }
                x.Xp = xp; p = x; return true;
            }
            catch (Exception ex) { why = ex.GetType().Name; return false; }
        }

        static uint Fnv(byte[] d) { uint h = 2166136261; foreach (var x in d) { h ^= x; h *= 16777619; } return h; }
    }
}

namespace TS2MP.Shared
{
    // W9 (WP8) police after respawn: a homeowner engaged in the episode that ended with the death (escaping to call, already
    // calling, seeing / checking the player) keeps acting on that old encounter: its Delayed_Police_Call coroutine or its
    // escape-point arrival (AI.Update IL_3173..IL_31af) calls PlayerScript.StartPoliceChase again once the respawn reset
    // isPoliceChase. Such a call is stale for StaleSeconds or until the AI was calm (no engaged flag) once after the respawn;
    // any other caller (a new witness, an alarm, a camera, a null caller) is a legitimate new pursuit and is never refused.
    public static class PursuitRules
    {
        public const double StaleSeconds = 180.0;
        public static bool Engaged(bool escapeHome, bool callingCops, bool seesPlayer, bool checkItOut) { return escapeHome || callingCops || seesPlayer || checkItOut; }
        public static bool Refuse(bool callerMarked, double secondsSinceRespawn) { return callerMarked && secondsSinceRespawn >= 0 && secondsSinceRespawn < StaleSeconds; }
        // W9.3.3 timed retirement (6 s / 30 s) removed in W10: the incident's officers leave at the arrest (src/Shared/Police.cs).
    }
}

namespace TS2MP.Shared
{
    // W9 (WP12) one hideout cat simulation (verified 1.27c CatAI: RichAI thisAI walks to random walkPoints, Animator bools
    // "walking" / "sleeping" / "sitting", random meow timer -> meowSource.PlayOneShot, TouchCat -> personal weekly XP via the
    // own CatPref + ultraMeow). The hideout simulation owner runs the original CatAI; the other PC shows the same cat.
    public static class CatRules
    {
        public const byte Walking = 1, Sleeping = 2, Sitting = 4;
        public const double StaleSeconds = 1.5;   // no owner block for this long -> the observer resumes its own original CatAI
        // Host preferred: the host simulates while it is in the hideout; Player 2 only when the host is elsewhere / unknown.
        public static bool IsOwner(bool host, int myRegion, int hostRegion) { return myRegion == HomeRules.Hideout && (host || hostRegion != HomeRules.Hideout); }
        public static byte Anim(bool walking, bool sleeping, bool sitting) { return (byte)((walking ? Walking : 0) | (sleeping ? Sleeping : 0) | (sitting ? Sitting : 0)); }
        public static byte Events(int meows, int pets) { return (byte)((meows & 0x0F) | ((pets & 0x0F) << 4)); }
        // New events since the last applied counter value (4-bit wrap; at most 15 per interval).
        public static int NewCount(byte prev, byte now, bool high) { int a = high ? prev >> 4 : prev & 0x0F, b = high ? now >> 4 : now & 0x0F; return (b - a + 16) & 0x0F; }
    }
}
