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
}
