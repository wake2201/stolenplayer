// 0.1.3 shared excavation. Original (1.27c IL + scene files):
//   PlayerScript.StartDigging / Update IL_007c..IL_00ef: the digging itself (fill bar of the acting player) -> DigHole.WasDug().
//   DigHole.WasDug: trigger.DestroyIcon() (key 1), dugHoles + 1, then either activateSomeObject on, or ONE random item of
//   randomItemsSpawnIDs as its drop_object at spawnPos, message + sound, Destroy(mainObject). DigHole.Start: key 1 -> no mound.
// The key was shared (discovery book) but not the hole: the other PC kept a mound without its icon object (digging it threw in
// DestroyIcon, no loot) and never saw the loot.
// Multiplayer: digging stays the original on the digger's PC. Its result is ONE host transaction per hole: first finished dig wins,
// the key is committed, the mound disappears on both PCs and the one original loot item is a shared world item for either player.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public sealed class DigSpot
    {
        public readonly string Key; public readonly int Region; public readonly int[] Items; public readonly bool SceneObject;
        public DigSpot(int region, string key, params int[] items) { Region = region; Key = key; Items = items; SceneObject = items.Length == 0; }
    }

    // Every DigHole of the game's scene files (27): region, StashTrigger.pref, randomItemsSpawnIDs. Empty = activates an object of the
    // scene (PlayerHideout "Stash Hideout" with its original Pickupable, an ordinary shared census object).
    public static class DigCatalog
    {
        static readonly DigSpot[] _all =
        {
            new DigSpot(0, "dig_hideout"),
            new DigSpot(99, "dig_madison1", 45, 54), new DigSpot(99, "dig_madison2", 65, 69), new DigSpot(99, "dig_madison3", 68, 81), new DigSpot(99, "dig_madison4", 169, 172),
            new DigSpot(99, "dig_madison5", 39, 37), new DigSpot(99, "dig_madison6", 56, 64), new DigSpot(99, "dig_madison7", 68, 70), new DigSpot(99, "dig_madison8", 158, 149),
            new DigSpot(97, "hillville_dig1", 232, 178), new DigSpot(97, "hillville_dig2", 189, 191), new DigSpot(97, "hillville_dig3", 190, 175), new DigSpot(97, "hillville_dig4", 196, 205),
            new DigSpot(97, "hillville_dig5", 215, 236), new DigSpot(97, "hillville_dig6", 278, 291), new DigSpot(97, "hillville_dig7", 268, 262),
            new DigSpot(92, "dig_bank1", 252, 262), new DigSpot(92, "dig_bank2", 280, 303), new DigSpot(92, "dig_bank3", 290, 199),
            new DigSpot(94, "dig1", 32, 201), new DigSpot(94, "dig2", 72, 73), new DigSpot(94, "dig3", 173, 177), new DigSpot(94, "dig4", 151, 152), new DigSpot(94, "dig_key", 379),
            new DigSpot(95, "dig_haunted1", 389, 393), new DigSpot(95, "dig_haunted2", 392, 392), new DigSpot(95, "dig_haunted3", 394)
        };
        public static IList<DigSpot> All { get { return _all; } }
        public static DigSpot Find(string key) { foreach (var s in _all) if (s.Key == key) return s; return null; }
    }

    // Proposal "w93dig" (Session, arg = sender slot 2): version, region, item id (-1 = scene object), spawn position, nonce, key.
    public struct DigRequest
    {
        public string Key; public int Region, ItemId; public Vec3 Pos; public uint Nonce;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put((byte)1); w.Put(Region); w.Put(ItemId); w.Put(Pos.X); w.Put(Pos.Y); w.Put(Pos.Z); w.Put(Nonce); w.Put(Key ?? "", DiscoveryBook.MaxKey); return w.CopyData(); }
        public static bool TryParse(byte[] v, out DigRequest q)
        {
            q = default(DigRequest); if (v == null || v.Length < 27 || v.Length > 27 + DiscoveryBook.MaxKey || v[0] != 1) return false;
            try
            {
                var r = new NetDataReader(v); r.GetByte(); q.Region = r.GetInt(); q.ItemId = r.GetInt(); q.Pos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat()); q.Nonce = r.GetUInt(); q.Key = r.GetString(DiscoveryBook.MaxKey);
                return r.AvailableBytes == 0 && DiscoveryBook.Valid(DiscoveryKind.Stash, q.Key) && WorldItemList.Finite(q.Pos);
            }
            catch { return false; }
        }
        public override string ToString() { return "dig '" + Key + "' in " + Regions.Name(Region) + (ItemId >= 0 ? " item " + ItemId : " (scene object)"); }
    }

    public static class DigRules
    {
        // Host: one finished dig. dug = key already committed / set in the campaign.
        public static ProposalCode Decide(DigRequest q, int senderRegion, bool dug, out string why)
        {
            why = null; var s = DigCatalog.Find(q.Key);
            if (s == null) { why = "no such original hole"; return ProposalCode.Invalid; }
            if (s.Region != q.Region || senderRegion != s.Region) { why = "player is not in " + Regions.Name(s.Region); return ProposalCode.NotAuthorized; }
            if (dug) { why = "already dug (first finished dig wins)"; return ProposalCode.Stale; }
            if (s.SceneObject ? q.ItemId != -1 : Array.IndexOf(s.Items, q.ItemId) < 0) { why = "not an original item of this hole"; return ProposalCode.Invalid; }
            return ProposalCode.Accepted;
        }
    }
}
