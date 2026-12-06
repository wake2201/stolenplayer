// W7.2 / W8 Unity-free rules (unit-tested in tests/W72Tests.cs). The Unity side: DeathSync (respawn repair), HeavyCargoSync
// (cargo scale), PlayerLabels (nametags / minimap blips).
using System;

namespace TS2MP.Shared
{
    // A heavy object keeps its OWN world scale whatever it is parented to (original LoadItems: Transform.parent = car keeps the
    // world scale; PickUpHeavy: parent = null keeps it). Never a reset to Vector3.one: the drop_object's scale is the reference.
    public static class ScaleRules
    {
        public const float Tolerance = 0.01f;   // 1 % per axis

        public static bool NeedsFix(Vec3 own, Vec3 now)
        {
            if (!Valid(own)) return false;          // unknown reference: never touch
            return Off(own.X, now.X) || Off(own.Y, now.Y) || Off(own.Z, now.Z);
        }

        public static bool Valid(Vec3 s)
        {
            return Fin(s.X) && Fin(s.Y) && Fin(s.Z) && Math.Abs(s.X) > 1e-4f && Math.Abs(s.Y) > 1e-4f && Math.Abs(s.Z) > 1e-4f;
        }

        static bool Fin(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }
        static bool Off(float a, float b) { return !Fin(b) || Math.Abs(b - a) > Math.Abs(a) * Tolerance; }
    }
}

namespace TS2MP.Shared
{
    // Part 5: DroneManager.ActivateDrone out-of-range branch (IL_0589..IL_05e5): the flight ends (activated off) AND the drone is
    // unassigned (UnassignDrone) - the only ActivateDrone path that does both. A normal landing keeps the assignment.
    public static class DroneRecoveryRules
    {
        public static bool IsLoss(bool activeBefore, bool assignedBefore, bool activeAfter, bool assignedAfter)
        {
            return activeBefore && assignedBefore && !activeAfter && !assignedAfter;
        }

        // Player-2 report count of the drone item: in flight or lying crashed in this world = still owned (once).
        public static int ReportCount(int amountNow, bool flyingThis, bool lostThis) { return flyingThis || lostThis ? amountNow + 1 : amountNow; }
    }
}

namespace TS2MP.Shared
{
    // Part 6 observer engine audio: rendered speed (m/s) -> 0..1 between the original Engine idle and max pitch / volume.
    public static class VehicleAudioRules
    {
        public const float FullSpeed = 30f;   // ~108 km/h: max pitch (the original reaches maxRpm in the top gears)
        public static float Ratio(float speed)
        {
            if (float.IsNaN(speed) || speed <= 0f) return 0f;
            return speed >= FullSpeed ? 1f : speed / FullSpeed;
        }
    }
}
