// W11.4 phase 7: host-authoritative purchases that 0.38.3 refused on Player 2 (WalletPolicy Refuse rows), on the ORIGINAL methods.
// Original (Cecil, 1.27c) - what each purchase changes besides PlayerScript.moneyAm:
//   Whiplist.UpgradeEngine / UpgradeTraction / UpgradeBrakes: CarUpgrades.current<X>Upgrade++ (+ wasUpgradedNow); persisted by
//     CarUpgrades.SaveNewPref -> SPrefs <engine|traction|brake>UpgradePref; price Whiplist.<x>UpgradeCost (RefreshUpgrades).
//   ColorButton.BuyColor: CarPaint.saveColorPref = colorNr + SetColorRenderer, Whiplist.deductAmountColor = priceX;
//     Whiplist.DeductColorPrice (LeaveMechanic) charges it once. Persisted: SPrefs CarPaint.colorPref.
//   UpgradeIt.BuyUpgrade: UpgradeItem.currentUpgrade++ (or the colour cycle), SPrefs upgradePref = currentUpgrade (+ "_cost").
//   DroneUpgradePanel.BuyUpgrade: SPrefs DroneUpgrade.drone_upgrade_pref = 1 (+ AdvanceStory on its story step).
//   StockManager.BuyShares / SellShares: SPrefs playersharespref +/- amount at stockValuee each.
//   DroneTech.RestoreDrone: the drone item into the BUYER's inventory (item_IDs[item].item_amount++, SPrefs Item_<id>).
// Multiplayer: campaign state (upgrade levels, paint, drone upgrades, shares) is the host's - one shared campaign. Player 2 proposes
// "w114buy"; the host validates the request against ITS original objects (price, level = current + 1, cash, holding), charges /
// credits the shared cash once, writes the original keys + components and publishes "w114shop" (pref -> value). Player 2 then runs
// the ORIGINAL method with its own money change netted out (sound, UI, item delivery) and applies the published values (idempotent).
// The host's own purchases run the original and are published by a postfix.
using System;
using System.Collections.Generic;
using System.Text;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum ShopKind : byte { CarEngine = 1, CarTraction = 2, CarBrakes = 3, CarPaint = 4, ToolUpgrade = 5, DroneUpgrade = 6, SharesBuy = 7, SharesSell = 8, DroneRestore = 9, StockValue = 10 }   // 10: publish-only (the host market value "<company>_value")

    public struct ShopRequest
    {
        public const int MaxPref = 48;
        public ShopKind Kind; public uint Nonce; public int Price, Value, Amount; public string Pref;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put((byte)1); w.Put((byte)Kind); w.Put(Nonce); w.Put(Price); w.Put(Value); w.Put(Amount); w.Put(Pref ?? "", MaxPref); return w.CopyData(); }
        public static bool TryParse(byte[] b, out ShopRequest r)
        {
            r = default(ShopRequest);
            if (b == null || b.Length < 19 || b.Length > 19 + 4 + MaxPref * 4 || b[0] != 1) return false;
            try
            {
                var x = new NetDataReader(b); x.GetByte(); r.Kind = (ShopKind)x.GetByte(); r.Nonce = x.GetUInt(); r.Price = x.GetInt(); r.Value = x.GetInt(); r.Amount = x.GetInt(); r.Pref = x.GetString(MaxPref);
            }
            catch { return false; }
            return r.Kind >= ShopKind.CarEngine && r.Kind <= ShopKind.DroneRestore && r.Price >= 0 && r.Amount >= 0 && r.Amount <= 1000000 && !string.IsNullOrEmpty(r.Pref) && r.Pref.Length <= MaxPref;
        }
        public override string ToString() { return Kind + " '" + Pref + "' value " + Value + (Amount != 0 ? " x" + Amount : "") + " price " + Price + " #" + Nonce; }
    }

    // What the host sees on ITS original objects for the request's target.
    public struct ShopFacts
    {
        public bool Found, ChangeColor; public int Current, Max, HostPrice, Cash, Held;
    }

    public static class ShopRules
    {
        public static bool IsLevel(ShopKind k) { return k == ShopKind.CarEngine || k == ShopKind.CarTraction || k == ShopKind.CarBrakes || k == ShopKind.ToolUpgrade; }
        public static bool Publishes(ShopKind k) { return k != ShopKind.DroneRestore; }   // the restored drone goes into the buyer's inventory

        // UpgradeIt.BuyUpgrade IL_005b..IL_0134: currentUpgrade + 1; past the last level it stays at upgradesAmount, a colour item wraps to 0.
        public static int ToolNext(int cur, int amount, bool changeColor)
        {
            int n = cur + 1;
            if (n > amount - 1 && !changeColor) n = amount;
            if (n > amount && changeColor) n = 0;
            return n;
        }
        // Whiplist.RefreshUpgrades IL_0028..IL_006b: price x (current + 1), a flat 50 with the "reward_car_service" key.
        public static int CarUpgradeCost(int price, int current, bool reward) { return reward ? 50 : (int)Math.Round((double)price * (current + 1), MidpointRounding.ToEven); }
        public const int PaintPriceBound = 100000;   // ColorButton.priceX is set by the open Whiplist page only; the host bounds the client's price

        // Signed change of the shared cash (negative = charge).
        public static long CashDelta(ShopRequest r) { return r.Kind == ShopKind.SharesSell ? r.Price : -(long)r.Price; }

        public static ProposalCode Decide(ShopRequest r, ShopFacts f, out string why)
        {
            why = null;
            if (!f.Found) { why = "no such original object on the host"; return ProposalCode.Invalid; }
            switch (r.Kind)
            {
                case ShopKind.CarEngine: case ShopKind.CarTraction: case ShopKind.CarBrakes: case ShopKind.ToolUpgrade:
                    if (r.Value == f.Current) { why = "already at level " + f.Current; return ProposalCode.Unchanged; }
                    int next = r.Kind == ShopKind.ToolUpgrade ? ToolNext(f.Current, f.Max, f.ChangeColor) : f.Current + 1;
                    if (r.Kind != ShopKind.ToolUpgrade && next > f.Max) { why = "already at max " + f.Max; return ProposalCode.Stale; }
                    if (r.Value != next) { why = "level " + r.Value + " is not the original next level " + next + " after " + f.Current; return ProposalCode.Stale; }
                    break;
                case ShopKind.DroneUpgrade:
                    if (f.Current == 1) { why = "already bought"; return ProposalCode.Unchanged; }
                    if (r.Value != 1) { why = "drone upgrade value " + r.Value; return ProposalCode.Invalid; }
                    break;
                case ShopKind.CarPaint:
                    if (r.Value < 0 || r.Value >= f.Max) { why = "colour " + r.Value + " of " + f.Max; return ProposalCode.Invalid; }
                    break;
                case ShopKind.SharesBuy: case ShopKind.SharesSell:
                    if (r.Amount <= 0) { why = "no amount"; return ProposalCode.Invalid; }
                    if (r.Kind == ShopKind.SharesSell && f.Held < r.Amount) { why = "holding " + f.Held + " < " + r.Amount; return ProposalCode.Stale; }
                    if ((long)f.HostPrice * r.Amount != r.Price) { why = "price " + r.Price + " != host value " + f.HostPrice + " x " + r.Amount; return ProposalCode.Stale; }
                    break;
            }
            if (r.Kind != ShopKind.SharesBuy && r.Kind != ShopKind.SharesSell && r.Kind != ShopKind.CarPaint && r.Price != f.HostPrice) { why = "price " + r.Price + " != host price " + f.HostPrice; return ProposalCode.Stale; }
            if (r.Kind == ShopKind.CarPaint && (r.Price <= 0 || r.Price > f.HostPrice)) { why = "paint price " + r.Price + " outside 1.." + f.HostPrice; return ProposalCode.Invalid; }
            if (CashDelta(r) < 0 && f.Cash < r.Price) { why = "shared cash " + f.Cash + " < " + r.Price; return ProposalCode.Stale; }
            return ProposalCode.Accepted;
        }

        // Value the published record holds after an accepted request.
        public static int NewValue(ShopRequest r, ShopFacts f)
        {
            switch (r.Kind)
            {
                case ShopKind.SharesBuy: return f.Held + r.Amount;
                case ShopKind.SharesSell: return f.Held - r.Amount;
                default: return r.Value;
            }
        }
    }

    // Published campaign values (pref -> value) of shop purchases, host-committed as "w114shop" (Session scope, arg 0).
    // 0.1.9: when Player 2 applies the published purchases to its loaded objects. Until 0.1.8 every registry revision (clock, doors, loot, about
    // 2,100 in a logged session) started a complete pass, and each pass searched all loaded Unity objects once per entry. A changed page,
    // a new region / scene and a requested pass act at once as before; other revisions only repeat the idempotent pass every SelfHeal seconds.
    public sealed class ShopGate
    {
        public const double SelfHeal = 10;
        readonly uint[] _rev = new uint[ShopBook.MaxPages]; uint _head = uint.MaxValue, _seen = uint.MaxValue; int _region = int.MinValue; object _scene; double _next;
        public bool Due(uint head, Func<int, uint> pageRev, int region, object scene, bool force, double now)
        {
            if (!force && region == _region && ReferenceEquals(scene, _scene) && head == _seen && (head == _head || now < _next)) return false;
            bool due = force || region != _region || !ReferenceEquals(scene, _scene) || now >= _next;
            for (int p = 0; p < _rev.Length; p++) { uint r = pageRev(p); if (r != _rev[p]) { _rev[p] = r; due = true; } }
            _region = region; _scene = scene; _seen = head;
            if (!due) return false;   // _head stays behind: the first frame after SelfHeal repeats the pass
            _head = head; _next = now + SelfHeal; return true;
        }
    }

    public sealed class ShopBook
    {
        public sealed class Entry { public ShopKind Kind; public string Pref; public int Value; }
        readonly Dictionary<string, Entry> _e = new Dictionary<string, Entry>(StringComparer.Ordinal);
        public int Count { get { return _e.Count; } }
        public IEnumerable<Entry> Entries { get { return _e.Values; } }
        public bool Set(ShopKind k, string pref, int value)
        {
            Entry e; if (_e.TryGetValue(pref, out e) && e.Value == value && e.Kind == k) return false;
            _e[pref] = new Entry { Kind = k, Pref = pref, Value = value }; return true;
        }
        public bool TryGet(string pref, out int value) { Entry e; value = 0; if (!_e.TryGetValue(pref, out e)) return false; value = e.Value; return true; }
        public const int MaxPages = 8;
        public static string PageKey(int page) { return page == 0 ? "w114shop" : "w114shop." + page; }
        // Sorted entries split into pages of at most maxBytes (StateEntry.MaxValueBytes); always MaxPages pages (empty ones carry 0 entries).
        public List<byte[]> EncodePages(int maxBytes)
        {
            var keys = new List<string>(_e.Keys); keys.Sort(StringComparer.Ordinal);
            var pages = new List<byte[]>(); int k = 0;
            for (int p = 0; p < MaxPages; p++)
            {
                var w = new NetDataWriter(); var body = new NetDataWriter(); int n = 0;
                while (k < keys.Count)
                {
                    var e = _e[keys[k]]; var one = new NetDataWriter(); one.Put((byte)e.Kind); one.Put(e.Value); one.Put(e.Pref, ShopRequest.MaxPref);
                    if (3 + body.Length + one.Length > maxBytes) break;
                    body.Put(one.CopyData()); n++; k++;
                }
                w.Put((byte)1); w.Put((ushort)n); w.Put(body.CopyData()); pages.Add(w.CopyData());
            }
            return k == keys.Count ? pages : null;   // null = does not fit (the host logs it, nothing published)
        }
        public byte[] Encode() { var p = EncodePages(int.MaxValue); return p[0]; }
        public void Clear() { _e.Clear(); }
        public static bool TryDecode(byte[] b, ShopBook into) { into._e.Clear(); return TryDecodeAppend(b, into); }
        // Adds one page's entries (pages of one record never repeat a pref).
        public static bool TryDecodeAppend(byte[] b, ShopBook into)
        {
            if (b == null || b.Length < 3 || b[0] != 1) return false;
            try
            {
                var x = new NetDataReader(b); x.GetByte(); int n = x.GetUShort();
                for (int i = 0; i < n; i++) { var k = (ShopKind)x.GetByte(); int v = x.GetInt(); string p = x.GetString(ShopRequest.MaxPref); if (string.IsNullOrEmpty(p)) { into._e.Clear(); return false; } into._e[p] = new Entry { Kind = k, Pref = p, Value = v }; }
                if (!x.EndOfData) { into._e.Clear(); return false; }
                return true;
            }
            catch { into._e.Clear(); return false; }
        }
    }
}
