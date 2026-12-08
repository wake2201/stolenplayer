// W9.3.1 (WP4): developer test-campaign options (F10, host only). Replace the W9.1 "Wirtschafts-QA" toggle (one switch that
// silently overrode two config conveniences and had to be set on BOTH PCs).
//   StartCash / StartBank  - seeded ONCE per fresh isolated test scenario by the host (marker SPrefs "TS2MP_DevSeed" in the
//                            isolated save; -1 = keep the original new-game / copied value).
//   AutoRefill             - host keeps the shared cash >= StartCash / 2 by topping it up to StartCash (never when off).
//   AllSkills              - host learns every original skill on each world load (Skill_Manager.Start); Player 2 receives them
//                            through the host-authoritative shared progression, it never grants skills itself.
// Transport: Welcome trailer (host -> Player 2), so both PCs agree; Player 2 never chooses options.
using System;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public sealed class DevTestOptions
    {
        public const int MaxAmount = 100000000, Keep = -1;
        public const byte WireVersion = 1;
        public const string SeedMarkerKey = "TS2MP_DevSeed";

        public int StartCash = 2000000, StartBank = 0;
        public bool AutoRefill = true, AllSkills = true;

        // previous convenient developer behaviour (0.33 .. 0.36.0 default): 2,000,000 cash, refill, all skills; bank 0 (= new game)
        public static DevTestOptions Defaults() { return new DevTestOptions(); }
        // "Herzen, Geld und XP testen" (the former economy QA values): 25,000 cash, 100,000 bank, no refill, no skills
        public static DevTestOptions HeartsMoneyXp() { return new DevTestOptions { StartCash = 25000, StartBank = 100000, AutoRefill = false, AllSkills = false }; }
        // "Normaler Fortschritt": no artificial grant at all (original new-game / copied values, real XP)
        public static DevTestOptions Normal() { return new DevTestOptions { StartCash = Keep, StartBank = Keep, AutoRefill = false, AllSkills = false }; }

        public DevTestOptions Clone() { return new DevTestOptions { StartCash = StartCash, StartBank = StartBank, AutoRefill = AutoRefill, AllSkills = AllSkills }; }

        public bool Same(DevTestOptions o) { return o != null && o.StartCash == StartCash && o.StartBank == StartBank && o.AutoRefill == AutoRefill && o.AllSkills == AllSkills; }

        public static int ClampAmount(int v) { return v < 0 ? Keep : (v > MaxAmount ? MaxAmount : v); }

        public bool Valid { get { return (StartCash == Keep || (StartCash >= 0 && StartCash <= MaxAmount)) && (StartBank == Keep || (StartBank >= 0 && StartBank <= MaxAmount)); } }

        // Refill rule (host only): below half the start cash -> back to the start cash. Off / no start cash -> never.
        public bool RefillDue(int cash, out int target)
        {
            target = cash;
            if (!AutoRefill || StartCash <= 0) return false;
            if (cash >= StartCash / 2) return false;
            target = StartCash;
            return true;
        }

        // One-time seed (host, fresh isolated scenario): due only when the marker is not set and something is to be seeded.
        public bool SeedDue(int marker) { return marker != 1 && (StartCash != Keep || StartBank != Keep); }

        public void Write(NetDataWriter w)
        {
            w.Put(WireVersion);
            byte f = (byte)((AutoRefill ? 1 : 0) | (AllSkills ? 2 : 0));
            w.Put(f); w.Put(StartCash); w.Put(StartBank);
        }

        public static bool TryRead(NetDataReader r, out DevTestOptions o)
        {
            o = null;
            byte v, f; int cash, bank;
            if (!r.TryGetByte(out v) || v != WireVersion) return false;
            if (!r.TryGetByte(out f) || (f & ~3) != 0) return false;
            if (!r.TryGetInt(out cash) || !r.TryGetInt(out bank)) return false;
            var x = new DevTestOptions { AutoRefill = (f & 1) != 0, AllSkills = (f & 2) != 0, StartCash = cash, StartBank = bank };
            if (!x.Valid) return false;
            o = x; return true;
        }

        static string Amount(int v) { return v == Keep ? "original" : v.ToString("N0", System.Globalization.CultureInfo.InvariantCulture); }

        public string LogText { get { return "cash " + Amount(StartCash) + ", bank " + Amount(StartBank) + ", refill " + (AutoRefill ? "on" : "off") + ", all skills " + (AllSkills ? "on" : "off"); } }

        public string GermanText
        {
            get
            {
                return "Bargeld " + (StartCash == Keep ? "unverändert" : StartCash.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " $")
                    + " · Bank " + (StartBank == Keep ? "unverändert" : StartBank.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " $")
                    + " · Auffüllen " + (AutoRefill ? "an" : "aus") + " · alle Fähigkeiten " + (AllSkills ? "an" : "aus");
            }
        }

        // Preset name for the menu (null = custom values).
        public string PresetName
        {
            get
            {
                if (Same(Defaults())) return "Standard (bequem)";
                if (Same(HeartsMoneyXp())) return "Herzen, Geld und XP testen";
                if (Same(Normal())) return "Normaler Fortschritt";
                return null;
            }
        }
    }
}
