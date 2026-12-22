// W9.2 (WP7): independent imprisonment on ONE shared player cell (pure logic, offline-tested; Unity side:
// src/Plugin/WorldObjectSync.cs Reimprison, src/Plugin/PlayerSync.cs remote position).
//
// The Jail scene has one player cell (JailCellTrigger.cellDoor + its Lockpick), shared since W9.1. A fresh arrest loads
// the original Jail scene with the cell closed + locked; W9.1 then committed "closed + locked" for the arrested player.
// That also reset a teammate who was still INSIDE the cell and had already opened / unlocked it (their escape progress
// was taken away by someone else's arrest). W9.2 rule: the re-imprisonment is skipped only while the teammate is a
// prisoner of that same cell right now (connected, in the jail region, fresh position inside the cell bounds). A teammate
// who already left the cell, is elsewhere, is disconnected or has no fresh position is unaffected by a closed door, so
// the arrested player is imprisoned as in the original.
namespace TS2MP.Shared
{
    // 0.1.3 recapture loop (two-PC run 0.1.2, host log 4771..5221): 1. the re-imprisonment read the committed cell state before the page
    // cache of the new scene was filled, so an open cell was reported as "already closed and locked" and then opened again by the
    // reconcile; 2. a cell door opened with the crowbar (brokeHinge) was left out. JailCellTrigger.Update only sets isInJailCell while
    // the cell door is closed, so the guards saw the prisoner in the cell and arrested again. 3. With the teammate inside the open
    // cell nothing was closed at all: now the door closes (both are prisoners again) and the picked lock, the actual escape
    // progress, stays unlocked.
    public enum ReimprisonVerdict { Imprison, TeammateInCell, NotArrest }

    public static class JailRules
    {
        public const int JailRegion = 93;
        public const double PositionFreshSeconds = 3.0;

        // 0.1.4: a death or recapture inside the Jail costs neither money nor a heart. The report names the region where the episode
        // began; the host also needs its own committed record: the player is (or, while its scene reloads, last was) in the Jail. The
        // arrest that leads to the Jail began in another region and stays a normal death, also when its report arrives late.
        public static bool PenaltyExempt(int reportedRegion, int hostLastRegion)
        {
            return reportedRegion == JailRegion && (hostLastRegion == JailRegion || hostLastRegion == Regions.None);
        }
        public const double ArrestWindowSeconds = 180.0;

        public static ReimprisonVerdict Decide(bool arrestPending, double sinceArrest, bool teammateConnected, int teammateRegion,
                                               double teammatePosAge, bool teammateInsideCell)
        {
            if (!arrestPending || sinceArrest < 0 || sinceArrest > ArrestWindowSeconds) return ReimprisonVerdict.NotArrest;
            if (teammateConnected && teammateRegion == JailRegion && teammatePosAge >= 0 && teammatePosAge <= PositionFreshSeconds && teammateInsideCell)
                return ReimprisonVerdict.TeammateInCell;
            return ReimprisonVerdict.Imprison;
        }

        public const double ArrivalSeconds = 60.0; public const int MaxCellTries = 5;

        // What a fresh arrest commits for one player-cell object; false = nothing to change.
        public static bool CellTarget(ReimprisonVerdict v, ObjectKind k, byte committed, out byte next)
        {
            next = 0;
            if (v == ReimprisonVerdict.NotArrest) return false;
            if (k == ObjectKind.Door) return (committed & (ObjectStateRules.DoorOpen | ObjectStateRules.DoorBroken)) != 0;
            if (k == ObjectKind.Lockpick) { next = ObjectStateRules.LockLocked; return v == ReimprisonVerdict.Imprison && committed != ObjectStateRules.LockLocked; }
            return false;
        }

        // Host validation of ObjectOp.Arrest (null = allowed).
        public static string ArrestRefusal(ObjectKind k, int ns, byte state, double sinceArrival, bool? cellObject)
        {
            if (ns != JailRegion) return "arrest reset only in the Jail";
            if (!(k == ObjectKind.Door && state == 0) && !(k == ObjectKind.Lockpick && state == ObjectStateRules.LockLocked)) return "an arrest only closes the cell door / relocks its lock";
            if (sinceArrival < 0 || sinceArrival > ArrivalSeconds) return "the requester did not just arrive in the Jail";
            if (cellObject == false) return "not an object of the player cell";
            return null;
        }

        // Horizontal bounds test with a small margin (the trigger collider is the cell interior).
        public static bool InsideCell(Vec3 p, Vec3 min, Vec3 max, float margin)
        {
            return p.X >= min.X - margin && p.X <= max.X + margin && p.Z >= min.Z - margin && p.Z <= max.Z + margin
                && p.Y >= min.Y - 2f && p.Y <= max.Y + 2f;
        }
    }
}
