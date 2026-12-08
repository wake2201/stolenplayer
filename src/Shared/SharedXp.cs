// W9.1 (WP3) shared cooperative XP rewards (pure logic, offline-tested in tests/W91Tests.cs).
// W9.2 (supersedes W9.1 'two accounts'): ONE shared progression (src/Shared/Progression.cs). An original reward of EITHER
// player adds its ORIGINAL amount ONCE to the single shared XP total (the host's PlayerScript); Player 2 mirrors it.
// The weekly cat reward (CatAI.TouchCat) keeps its per-player eligibility (own 'catty1') and adds to the shared total.
// Verified original XP writers (Cecil scan of every stfld PlayerScript::currentXPPoints in Assembly-CSharp 1.27c):
//   ItemID.Item_Picked (loot pickup)             ReadNote.BeginRead -> GameManager.AddXP(xpAdd) (note discovery)
//   Mission_Item.MissionComplete1 (side mission) ContractUIObj.ClaimReward / JobOffer.ClaimRewards (contracts / jobs)
//   ATM_Minigame_Manager.Victory / Payphone.Success (hacks)        BlackBay_Object.SellIt (Blackbay sale)
//   CarController.HeavyItemPlaced / VanHeavyItems.SaveXPForItems / Inventory.FindHeavyInShopAndDestroy (heavy delivery)
//   PlayerScript.OpenTownSelectionNoDelay (stolen-car delivery)
//   NOT shared: CatAI.TouchCat (personal weekly cat), GameManager.SaveAll / SaveGame.LoadGame / Level_Up_Check
//   (bookkeeping), PlayerScript.Update (debug timer +75 / shop -5).
// Flow: the originator measures the original delta around the original method (no invented values). Host (P1): keeps
// its own XP, the reward is queued for Player 2. Player 2: its own delta is taken back in the same frame (no double
// count) and reported once per 64-bit id; the host decides (id seen -> stored outcome; one-time object key already
// rewarded -> Duplicate, nobody gets XP again), gives P1 the XP with the original AddXP and queues the SAME amount for
// Player 2, who applies each queue entry exactly once (seq watermark persisted on its PC, ack to the host).
using System;
using System.Collections.Generic;
using System.IO;

namespace TS2MP.Shared
{
    public enum XpSource : byte { Unknown = 0, Pickup = 1, Note = 2, Mission = 3, Contract = 4, Job = 5, Hack = 6, Sale = 7, Heavy = 8, CarTheft = 9, Cat = 10 }

    public static class XpRules
    {
        public const int MaxAmount = 100000;   // sanity bound for one original reward (largest original values are a few thousand)
        public const int QueueMax = 32;        // committed queue window for Player 2
        public const int SeenMax = 512, KeysMax = 4096;
        public static bool Shared(XpSource s) { return s != XpSource.Unknown; }
        public static bool ValidAmount(int a) { return a > 0 && a <= MaxAmount; }
        // FNV-1a 32 of a stable object identity ("note:<scene>/<path>"); 0 = no one-time identity (every event unique)
        public static uint Key(string identity)
        {
            if (string.IsNullOrEmpty(identity)) return 0;
            uint h = 2166136261;
            foreach (char c in identity) { h ^= c; h *= 16777619; }
            return h == 0 ? 1u : h;
        }
        public static string SourceName(XpSource s) { return s.ToString().ToLowerInvariant(); }
    }

    // Client proposal "w9xp" (Session, arg = sender slot 2): one reward Player 2 earned. 17 B.
    public struct XpReport
    {
        public ulong Id; public int Amount; public XpSource Source; public uint Key;
        public byte[] ToBytes()
        {
            var b = new byte[17];
            BitConverter.GetBytes(Id).CopyTo(b, 0); BitConverter.GetBytes(Amount).CopyTo(b, 8); b[12] = (byte)Source; BitConverter.GetBytes(Key).CopyTo(b, 13);
            return b;
        }
        public static bool TryParse(byte[] b, out XpReport r)
        {
            r = default(XpReport);
            if (b == null || b.Length != 17) return false;
            r.Id = BitConverter.ToUInt64(b, 0); r.Amount = BitConverter.ToInt32(b, 8); r.Source = (XpSource)b[12]; r.Key = BitConverter.ToUInt32(b, 13);
            return r.Id != 0 && XpRules.ValidAmount(r.Amount) && XpRules.Shared(r.Source) && b[12] <= (byte)XpSource.Cat;
        }
    }

    public struct XpGrant { public uint Seq; public int Amount; public XpSource Source; public byte Origin; }

    // Host-committed "w9xpQ" (Session, arg 2): Player 2's undelivered grants (seq ascending). 4 + 10 n B.
    public sealed class XpQueue
    {
        public readonly List<XpGrant> Items = new List<XpGrant>();
        public byte[] ToBytes()
        {
            var b = new byte[4 + 10 * Items.Count];
            BitConverter.GetBytes(Items.Count).CopyTo(b, 0);
            for (int i = 0; i < Items.Count; i++)
            {
                int o = 4 + 10 * i; var g = Items[i];
                BitConverter.GetBytes(g.Seq).CopyTo(b, o); BitConverter.GetBytes(g.Amount).CopyTo(b, o + 4); b[o + 8] = (byte)g.Source; b[o + 9] = g.Origin;
            }
            return b;
        }
        public static bool TryParse(byte[] b, out XpQueue q)
        {
            q = null;
            if (b == null || b.Length < 4) return false;
            int n = BitConverter.ToInt32(b, 0);
            if (n < 0 || n > XpRules.QueueMax || b.Length != 4 + 10 * n) return false;
            q = new XpQueue();
            for (int i = 0; i < n; i++)
            {
                int o = 4 + 10 * i;
                q.Items.Add(new XpGrant { Seq = BitConverter.ToUInt32(b, o), Amount = BitConverter.ToInt32(b, o + 4), Source = (XpSource)b[o + 8], Origin = b[o + 9] });
            }
            return true;
        }
    }

    public enum XpDecision : byte { Granted, Replayed, Duplicate, Invalid }

    // Host-durable ledger "sharedxp-<profile>.dat" ("TSXP" v1).
    public sealed class XpLedger
    {
        const uint Magic = 0x50585354; const int Version = 1;   // "TSXP"
        public int Profile;
        public uint P2Seq, P2Acked;
        public long ToP1, ToP2, Dups;
        public readonly List<XpGrant> Pending = new List<XpGrant>();
        readonly List<ulong> _seenOrder = new List<ulong>();
        readonly Dictionary<ulong, XpDecision> _seen = new Dictionary<ulong, XpDecision>();
        readonly HashSet<uint> _keys = new HashSet<uint>();
        public int KeyCount { get { return _keys.Count; } }

        public static XpLedger Fresh(int profile) { return new XpLedger { Profile = profile }; }

        // one reward from slot (1 or 2); for P1 the host already has the XP, for P2 the XP comes back through the queue
        public XpDecision Decide(byte slot, ulong id, int amount, XpSource src, uint key, out XpGrant queued)
        {
            queued = default(XpGrant);
            XpDecision prev;
            if (id != 0 && _seen.TryGetValue(id, out prev)) return prev == XpDecision.Granted ? XpDecision.Replayed : prev;
            if ((slot != 1 && slot != 2) || !XpRules.ValidAmount(amount) || !XpRules.Shared(src)) return Remember(id, XpDecision.Invalid);
            if (key != 0 && _keys.Contains(key)) { Dups++; return Remember(id, XpDecision.Duplicate); }
            if (key != 0) { if (_keys.Count >= XpRules.KeysMax) _keys.Clear(); _keys.Add(key); }
            queued = new XpGrant { Seq = ++P2Seq, Amount = amount, Source = src, Origin = slot };
            Pending.Add(queued);
            while (Pending.Count > XpRules.QueueMax * 4) Pending.RemoveAt(0);   // never unbounded; the window keeps the newest
            ToP2 += amount; if (slot == 2) ToP1 += amount;
            return Remember(id, XpDecision.Granted);
        }

        XpDecision Remember(ulong id, XpDecision d)
        {
            if (id == 0) return d;
            if (_seenOrder.Count >= XpRules.SeenMax) { _seen.Remove(_seenOrder[0]); _seenOrder.RemoveAt(0); }
            _seenOrder.Add(id); _seen[id] = d;
            return d;
        }

        public bool Ack(uint seq)
        {
            if (seq <= P2Acked || seq > P2Seq) return false;
            P2Acked = seq;
            Pending.RemoveAll(g => g.Seq <= seq);
            return true;
        }

        public XpQueue Window()
        {
            var q = new XpQueue();
            foreach (var g in Pending) { if (g.Seq > P2Acked) q.Items.Add(g); if (q.Items.Count >= XpRules.QueueMax) break; }
            return q;
        }

        public byte[] Encode()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Magic); w.Write(Version); w.Write(Profile); w.Write(P2Seq); w.Write(P2Acked); w.Write(ToP1); w.Write(ToP2); w.Write(Dups);
                w.Write(Pending.Count); foreach (var g in Pending) { w.Write(g.Seq); w.Write(g.Amount); w.Write((byte)g.Source); w.Write(g.Origin); }
                w.Write(_seenOrder.Count); foreach (var id in _seenOrder) { w.Write(id); w.Write((byte)_seen[id]); }
                w.Write(_keys.Count); foreach (var k in _keys) w.Write(k);
                w.Flush(); return ms.ToArray();
            }
        }

        public static bool TryDecode(byte[] b, int profile, out XpLedger l, out string why)
        {
            l = null; why = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(b)))
                {
                    if (r.ReadUInt32() != Magic) { why = "magic"; return false; }
                    if (r.ReadInt32() != Version) { why = "version"; return false; }
                    var x = new XpLedger { Profile = r.ReadInt32() };
                    if (x.Profile != profile) { why = "profile " + x.Profile + " != " + profile; return false; }
                    x.P2Seq = r.ReadUInt32(); x.P2Acked = r.ReadUInt32(); x.ToP1 = r.ReadInt64(); x.ToP2 = r.ReadInt64(); x.Dups = r.ReadInt64();
                    int n = r.ReadInt32(); if (n < 0 || n > 4096) { why = "pending count"; return false; }
                    for (int i = 0; i < n; i++) x.Pending.Add(new XpGrant { Seq = r.ReadUInt32(), Amount = r.ReadInt32(), Source = (XpSource)r.ReadByte(), Origin = r.ReadByte() });
                    n = r.ReadInt32(); if (n < 0 || n > XpRules.SeenMax) { why = "seen count"; return false; }
                    for (int i = 0; i < n; i++) { ulong id = r.ReadUInt64(); var d = (XpDecision)r.ReadByte(); x._seenOrder.Add(id); x._seen[id] = d; }
                    n = r.ReadInt32(); if (n < 0 || n > XpRules.KeysMax) { why = "key count"; return false; }
                    for (int i = 0; i < n; i++) x._keys.Add(r.ReadUInt32());
                    if (x.P2Acked > x.P2Seq) { why = "ack beyond seq"; return false; }
                    l = x; return true;
                }
            }
            catch (Exception ex) { why = ex.Message; return false; }
        }
    }

    // Player 2's own durable delivery state "sharedxp-p2-<record>.dat" ("TSXQ" v1): applied seq + unsent reports.
    public sealed class XpClientState
    {
        const uint Magic = 0x51585354; const int Version = 1;   // "TSXQ"
        public uint Record; public uint Applied;
        public readonly List<XpReport> Unsent = new List<XpReport>();

        // the grants of a committed window that are still to apply (ascending, each exactly once)
        public List<XpGrant> ToApply(XpQueue q)
        {
            var r = new List<XpGrant>();
            if (q == null) return r;
            foreach (var g in q.Items) if (g.Seq > Applied) r.Add(g);
            r.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return r;
        }

        public byte[] Encode()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Magic); w.Write(Version); w.Write(Record); w.Write(Applied);
                w.Write(Unsent.Count); foreach (var u in Unsent) w.Write(u.ToBytes());
                w.Flush(); return ms.ToArray();
            }
        }

        public static bool TryDecode(byte[] b, uint record, out XpClientState s, out string why)
        {
            s = null; why = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(b)))
                {
                    if (r.ReadUInt32() != Magic) { why = "magic"; return false; }
                    if (r.ReadInt32() != Version) { why = "version"; return false; }
                    var x = new XpClientState { Record = r.ReadUInt32(), Applied = r.ReadUInt32() };
                    if (x.Record != record) { why = "record " + x.Record + " != " + record; return false; }
                    int n = r.ReadInt32(); if (n < 0 || n > 1024) { why = "unsent count"; return false; }
                    for (int i = 0; i < n; i++) { XpReport u; if (!XpReport.TryParse(r.ReadBytes(17), out u)) { why = "report"; return false; } x.Unsent.Add(u); }
                    s = x; return true;
                }
            }
            catch (Exception ex) { why = ex.Message; return false; }
        }
    }
}
