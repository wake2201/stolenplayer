// 0.1.9: the parked robbable van of a town, identical on both PCs.
// Original (1.27c): GameManager.SelectTestMap (MadisonSt) / SelectHillville write SPrefs "RandomVan" = Random.Range(0, 13) at every travel.
//   The scene object "VANS" (RandomVan) turns all its vans off in Start and shows one: roll 7..9 -> van 0, 10 -> 1, 11 -> 2, 12 -> 3,
//   only while SPrefs "Item_<itemPrefs[i]>" is 0 (its main item was never stolen); any other roll: no van today.
// Each PC rolled for itself, so the two players saw different vans or none. The host now takes that decision once per region epoch (the
// lifetime of doors, locks and loot of that region) and publishes it ("wvan", Region scope); both PCs show that van object. Its doors,
// locks, weld lock and loot are census objects like all others and need nothing special.
// CourierCar (the driving courier van) is not started: its only route in MadisonSt is inactive in the scene and nothing activates it.
using System;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct VanChoice { public ushort Epoch; public sbyte Van; }   // Van -1 = none

    public static class VanRules
    {
        public const string Key = "wvan", RollPref = "RandomVan";
        public const int Rolls = 13, Vans = 4;
        public static readonly int[] Regions = { 99, 97 };   // MadisonSt, Hillville: the scenes with a RandomVan object
        // RandomVan.itemPrefs of the two scenes (the host may not have the scene loaded; tests compare them with the scene files)
        static readonly string[] Madison = { "TV Van1", "PrinterVan2", "3dprinter_van", "game_console_1_7jrrr84" };
        static readonly string[] Hillville = { "Printer_a0nkl1y", "tv_mu$931n", "Turbocharger_apepo3m", "Turbocharger_apepo3m" };
        public static string[] Items(int region) { return region == 99 ? Madison : region == 97 ? Hillville : null; }

        // RandomVan.Start; taken = the original key of the van's main item is set
        public static int Select(int roll, int region, Func<string, bool> taken)
        {
            var items = Items(region); int i = roll >= 7 && roll < 10 ? 0 : roll >= 10 && roll < 13 ? roll - 9 : -1;
            return items == null || i < 0 || taken("Item_" + items[i]) ? -1 : i;
        }
        public static byte[] Write(VanChoice c) { var w = new NetDataWriter(); w.Put((byte)1); w.Put(c.Epoch); w.Put(c.Van); return w.CopyData(); }
        public static bool TryRead(byte[] b, out VanChoice c)
        {
            c = default(VanChoice); if (b == null || b.Length != 4 || b[0] != 1) return false;
            var r = new NetDataReader(b); r.GetByte(); c.Epoch = r.GetUShort(); c.Van = r.GetSByte();
            return c.Van >= -1 && c.Van < Vans;
        }
    }
}
