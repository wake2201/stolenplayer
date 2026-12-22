// 0.1.3 stolen cars of the campaign: one shared delivery, one shared sale, shared dismantling in the garage.
// Original facts (IL, Assembly-CSharp 1.27c):
//   PlayerScript.OpenTownSelectionNoDelay IL_0067..IL_00dd: car that is not a player car, no active police follow, garage bought or
//     canBeStolenWithoutGarage -> parcel string <car> (= 1 with the next save), Item_<car> = 1, addXP, GM.SelectHideout (saves first).
//   CarController.Start IL_00c5: Item_<car> >= 1 removes the car from its region. StolenCarHideout.Start: <car> == 1 shows it at home.
//   StoryManager.Update IL_005d..IL_00d9 polls Item_mecenas_benc (story41) or the raw key forklift / prospect_car (story34, story53) == 1.
//   ItemID.Drop_Item IL_0050 (sale at Car Service): StolenCarsManager.wasSold, mission string <car> (= 2 with the next save).
//   CMS_Part.PartDisabled(true): part key <CMS_Car.carName_forPref>_part<index> = 1 with the next save, part item +1 in the hideout locker.
// 0.1.2: all of it stayed on the PC that did it. Stages 39 / 46 / 58 (delivery), 47 (parts) and 59 (sale) could only be done by Player 1.
// Multiplayer: the host owns this small book; Player 2's step is proposed, checked against the catalog below and written once
// (durably, with the host keys); the original method then runs once on Player 2's PC.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public sealed class StolenCarInfo
    {
        public readonly int Index, Region, Parts; public readonly string Name, PartKey; public readonly bool NoGarage;
        readonly Dictionary<int, int> _items = new Dictionary<int, int>();
        // items = item id, count, ... of the garage model's CMS_Part list (0 = junk part, no item)
        public StolenCarInfo(int index, string name, int region, bool noGarage, string partKey, params int[] items)
        {
            Index = index; Name = name; Region = region; NoGarage = noGarage; PartKey = partKey;
            for (int i = 0; i + 1 < items.Length; i += 2) { _items[items[i]] = items[i + 1]; Parts += items[i + 1]; }
        }
        public int CountOf(int item) { int n; return _items.TryGetValue(item, out n) ? n : 0; }
        public string ItemKey { get { return "Item_" + Name; } }
        public string PartPref(int part) { return PartKey + "_part" + part; }
    }

    // MainScene StolenCarsManager.stolen_cars; regions and canBeStolenWithoutGarage from the CarController objects of the region
    // scenes; part lists from PlayerHideout "<car> Assembly" (golf cart and forklift have no garage model).
    public static class StolenCarCatalog
    {
        public const int PartBytes = 12;   // at most 96 parts per car
        static readonly StolenCarInfo[] _all =
        {
            new StolenCarInfo(0, "prospect_car", 97, false, "Prospect", 0,12, 97,1, 99,1, 100,1, 101,1, 102,1, 103,1, 104,1, 105,1, 106,1, 107,1, 108,1, 109,1, 110,4, 111,4, 112,4, 113,4, 114,4, 115,3, 116,1, 117,1, 118,1, 119,1, 120,1, 121,1, 122,1, 123,1),
            new StolenCarInfo(1, "forklift", 91, true, null),
            new StolenCarInfo(2, "mecenas_benc", 99, false, "mecenas", 0,14, 97,1, 99,1, 100,1, 101,1, 102,1, 103,1, 104,1, 105,1, 106,1, 108,1, 109,1, 114,4, 115,3, 116,1, 117,1, 118,1, 119,1, 120,1, 121,1, 122,1, 123,1, 218,4, 219,4, 220,1, 221,1, 222,1, 223,1, 224,1, 225,1, 226,1),
            new StolenCarInfo(3, "rover_rider", 99, false, "rover", 0,18, 99,1, 100,1, 101,1, 102,1, 103,1, 104,1, 105,1, 106,1, 108,1, 109,1, 114,4, 115,3, 116,1, 117,1, 118,1, 119,1, 120,1, 121,1, 122,1, 123,1, 218,7, 219,7, 220,1, 222,1, 223,1, 224,1, 225,1, 226,1, 322,1, 323,4, 324,4, 357,1, 358,1),
            new StolenCarInfo(4, "thunderdrive", 99, false, "thunderdrive_car", 0,12, 97,1, 99,1, 100,1, 101,1, 102,1, 103,1, 104,1, 105,1, 106,1, 107,1, 108,1, 109,1, 110,4, 111,4, 112,4, 113,8, 114,4, 115,3, 116,1, 117,1, 118,1, 119,1, 120,1, 121,1, 122,1, 123,1, 326,1, 327,4, 328,4, 329,4),
            new StolenCarInfo(5, "mecenas_benc_rs", 97, false, "mecenas_rs", 0,15, 97,1, 99,1, 100,1, 101,1, 102,1, 103,1, 104,1, 105,1, 106,1, 108,1, 109,1, 113,4, 114,4, 115,3, 116,1, 117,1, 118,1, 119,1, 120,1, 121,1, 122,1, 123,1, 218,5, 219,1, 220,1, 221,1, 222,1, 223,1, 224,1, 225,1, 226,1, 332,4, 333,4, 334,4),
            new StolenCarInfo(6, "vintage_vixen", 97, false, "vixen", 0,16, 97,1, 99,1, 100,1, 101,1, 102,1, 103,1, 104,1, 105,1, 106,1, 107,1, 108,1, 109,1, 110,4, 111,4, 112,4, 113,8, 114,4, 115,3, 116,1, 117,1, 118,1, 119,1, 120,1, 121,1, 122,1, 123,1, 218,4, 326,1, 333,4, 334,4, 336,4),
            new StolenCarInfo(7, "golf_cart", 94, false, null)
        };
        public static IList<StolenCarInfo> All { get { return _all; } }
        public static StolenCarInfo Find(string name) { foreach (var c in _all) if (c.Name == name) return c; return null; }
        // "<carName_forPref>_part<index>" -> car and part number
        public static StolenCarInfo FindPart(string pref, out int part)
        {
            part = -1; int cut = pref != null ? pref.LastIndexOf("_part", StringComparison.Ordinal) : -1; if (cut <= 0) return null;
            if (!int.TryParse(pref.Substring(cut + 5), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out part)) return null;
            string key = pref.Substring(0, cut); foreach (var c in _all) if (c.PartKey == key) return part < c.Parts ? c : null; return null;
        }
    }

    public enum StolenCarState : byte { InRegion = 0, Delivered = 1, Sold = 2 }
    public enum StolenCarOp : byte { Deliver = 1, Sell = 2, Unsell = 3, Part = 4 }   // Unsell: the granted original sale could not run any more

    public sealed class StolenCarBook
    {
        public readonly StolenCarState[] State = new StolenCarState[StolenCarCatalog.All.Count];
        readonly byte[] _parts = new byte[StolenCarCatalog.All.Count * StolenCarCatalog.PartBytes];
        public bool Removed(int car, int part) { return (_parts[car * StolenCarCatalog.PartBytes + (part >> 3)] & (1 << (part & 7))) != 0; }
        public void Remove(int car, int part) { _parts[car * StolenCarCatalog.PartBytes + (part >> 3)] |= (byte)(1 << (part & 7)); }
        public int RemovedCount(int car) { int n = 0; for (int i = 0; i < StolenCarCatalog.All[car].Parts; i++) if (Removed(car, i)) n++; return n; }

        public byte[] ToBytes()
        {
            var b = new byte[1 + State.Length + _parts.Length]; b[0] = 1;
            for (int i = 0; i < State.Length; i++) b[1 + i] = (byte)State[i];
            Buffer.BlockCopy(_parts, 0, b, 1 + State.Length, _parts.Length); return b;
        }
        public static bool TryParse(byte[] v, out StolenCarBook k)
        {
            k = null; var b = new StolenCarBook(); if (v == null || v.Length != 1 + b.State.Length + b._parts.Length || v[0] != 1) return false;
            for (int i = 0; i < b.State.Length; i++) { if (v[1 + i] > 2) return false; b.State[i] = (StolenCarState)v[1 + i]; }
            Buffer.BlockCopy(v, 1 + b.State.Length, b._parts, 0, b._parts.Length); k = b; return true;
        }
        // The campaign keys as the original writes them (missing Item_ key with a raw key, or the reverse, still means delivered).
        public static StolenCarBook FromKeys(Func<string, int> get)
        {
            var b = new StolenCarBook();
            foreach (var c in StolenCarCatalog.All)
            {
                int raw = get(c.Name); b.State[c.Index] = raw == 2 ? StolenCarState.Sold : raw == 1 || get(c.ItemKey) >= 1 ? StolenCarState.Delivered : StolenCarState.InRegion;
                for (int p = 0; p < c.Parts; p++) if (get(c.PartPref(p)) >= 1) b.Remove(c.Index, p);
            }
            return b;
        }
        public override string ToString() { var s = ""; foreach (var c in StolenCarCatalog.All) if (State[c.Index] != 0 || RemovedCount(c.Index) > 0) s += (s.Length > 0 ? ", " : "") + c.Name + " " + State[c.Index] + (c.Parts > 0 ? " parts " + RemovedCount(c.Index) + "/" + c.Parts : ""); return s.Length > 0 ? s : "none stolen"; }
    }

    // Proposal "w93carq" (Session, arg = sender slot 2), 12 bytes.
    public struct StolenCarRequest
    {
        public StolenCarOp Op; public byte Car, Part; public int Item; public uint Nonce;
        public const int WireSize = 12;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put((byte)1); w.Put((byte)Op); w.Put(Car); w.Put(Part); w.Put(Item); w.Put(Nonce); return w.CopyData(); }
        public static bool TryParse(byte[] v, out StolenCarRequest q)
        {
            q = default(StolenCarRequest); if (v == null || v.Length != WireSize || v[0] != 1 || v[1] < 1 || v[1] > 4 || v[2] >= StolenCarCatalog.All.Count) return false;
            q.Op = (StolenCarOp)v[1]; q.Car = v[2]; q.Part = v[3]; q.Item = BitConverter.ToInt32(v, 4); q.Nonce = BitConverter.ToUInt32(v, 8); return true;
        }
        public override string ToString() { return Op + " " + StolenCarCatalog.All[Car].Name + (Op == StolenCarOp.Part ? " part " + Part + " (item " + Item + ")" : ""); }
    }

    public static class StolenCarRules
    {
        // takenOfItem = parts of this item type already removed from the car as far as this host knows; mayUnsell = Player 2's own last sale.
        public static ProposalCode Decide(StolenCarBook b, StolenCarRequest q, int senderRegion, bool garage, int takenOfItem, bool mayUnsell, out string why)
        {
            why = null; var c = StolenCarCatalog.All[q.Car]; var s = b.State[q.Car];
            switch (q.Op)
            {
                case StolenCarOp.Deliver:
                    if (s != StolenCarState.InRegion) { why = "already delivered (first delivery wins)"; return ProposalCode.Stale; }
                    if (senderRegion != c.Region) { why = "player is not in " + Regions.Name(c.Region); return ProposalCode.NotAuthorized; }
                    if (!garage && !c.NoGarage) { why = "no garage yet"; return ProposalCode.NotAuthorized; }
                    return ProposalCode.Accepted;
                case StolenCarOp.Sell:
                    if (s != StolenCarState.Delivered) { why = s == StolenCarState.Sold ? "already sold (one payment)" : "not delivered"; return ProposalCode.Stale; }
                    return ProposalCode.Accepted;
                case StolenCarOp.Unsell:
                    if (s != StolenCarState.Sold || !mayUnsell) { why = "not this player's last sale"; return ProposalCode.Stale; }
                    return ProposalCode.Accepted;
                default:
                    if (q.Part >= c.Parts || c.CountOf(q.Item) == 0) { why = "no such original part"; return ProposalCode.Invalid; }
                    if (senderRegion != TravelRules.Hideout) { why = "player is not at the hideout"; return ProposalCode.NotAuthorized; }
                    if (s != StolenCarState.Delivered || b.Removed(q.Car, q.Part)) { why = "car sold or part already removed"; return ProposalCode.Stale; }
                    if (takenOfItem >= c.CountOf(q.Item)) { why = "every part of item " + q.Item + " is already removed"; return ProposalCode.Invalid; }
                    return ProposalCode.Accepted;
            }
        }
    }
}
