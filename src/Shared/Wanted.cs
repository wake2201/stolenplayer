// W9.1 (WP13) GTA-style shared vehicle wanted level (pure rules; Unity side: src/Plugin/WantedShare.cs).
//   Wanted stars stay individual (each PC runs its own original Police_Manager). Exception: two players in the SAME car
//   (committed fleet record: one is its Driver, the other its Passenger, car region = both players' region, same loaded
//   scene) share the HIGHEST active level: the lower occupant is raised to the teammate's level through the original
//   Police_Manager.Activate_Chase(stars, null, force) - real police behaviour, not only icons. Never added, never above the
//   original maximum (StarsPolice.Length, wire limit 3), never lowered: leaving the car keeps the inherited level until the
//   original escape / arrest logic clears it. Raising only towards a strictly higher teammate level cannot loop (equal
//   levels do nothing). A caught teammate (Down) or a teammate whose level dropped never changes this player's pursuit.
using System;

namespace TS2MP.Shared
{
    public static class WantedRules
    {
        public const byte WireMax = 3;

        // The level this player must be raised to, or 0 = no change.
        public static byte RaiseTo(bool sameCar, bool sameRegion, bool sameScene, bool teammateDown, byte mine, byte teammate, int originalMax)
        {
            if (!sameCar || !sameRegion || !sameScene || teammateDown) return 0;
            int max = Math.Min(originalMax, WireMax);
            int t = Math.Min((int)teammate, max);
            return t > mine ? (byte)t : (byte)0;
        }

        // Committed seat occupancy: both slots seated in this one record (driver and passenger, different players).
        public static bool SharedSeat(VehicleRecord r, byte me, int localRegion)
        {
            return r.Driver != 0 && r.Passenger != 0 && r.Driver != r.Passenger && (r.Driver == me || r.Passenger == me) && r.Region == localRegion && r.Region != Regions.None;
        }
    }

    // W10.5 passenger HUD plan (moved from TrafficFleet.cs in W11 with the wanted system it belongs to; unchanged).
    public enum HudAction { None, Show, Update, Hide, Release }

    public static class WantedHudRules
    {
        // shown: level currently presented by the mod (0 = nothing); target: vehicle level to present (0 = none);
        // ownChase: this PC's original pursuit runs (its own UI owns the HUD).
        public static HudAction Plan(int shown, int target, bool ownChase)
        {
            if (ownChase) return shown > 0 ? HudAction.Release : HudAction.None;   // own Activate_Chase already drew it: forget, no hide
            if (target <= 0) return shown > 0 ? HudAction.Hide : HudAction.None;
            if (shown <= 0) return HudAction.Show;
            return shown != target ? HudAction.Update : HudAction.None;
        }
    }

    // W10.6 police call gate (moved from Police.cs in W11; unchanged): one call per calling NPC per 2 s (the original surprise
    // cool-down, AI.Update IL_2da7 / IL_2a13) unless the stars escalate.
    public sealed class PoliceCallGate
    {
        public const double MinSeconds = 2.0;
        readonly System.Collections.Generic.Dictionary<int, double> _last = new System.Collections.Generic.Dictionary<int, double>();
        readonly System.Collections.Generic.Dictionary<int, int> _stars = new System.Collections.Generic.Dictionary<int, int>();
        readonly System.Collections.Generic.List<int> _old = new System.Collections.Generic.List<int>(8);
        public long Accepted { get; private set; }
        public long Duplicates { get; private set; }

        public bool Accept(int caller, int stars, double now)
        {
            double at; int had;
            if (_last.TryGetValue(caller, out at) && now - at < MinSeconds && now >= at && _stars.TryGetValue(caller, out had) && stars <= had) { Duplicates++; return false; }
            if (_last.Count >= 64)
            {
                _old.Clear(); foreach (var kv in _last) if (now - kv.Value >= MinSeconds) _old.Add(kv.Key);
                foreach (var k in _old) { _last.Remove(k); _stars.Remove(k); }
                if (_last.Count >= 64) { _last.Clear(); _stars.Clear(); }
            }
            _last[caller] = now; _stars[caller] = stars; Accepted++;
            return true;
        }

        public void Clear() { _last.Clear(); _stars.Clear(); }
    }
}
