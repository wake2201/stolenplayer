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
    public enum ReimprisonVerdict { Imprison, TeammateInCell, NotArrest }

    public static class JailRules
    {
        public const int JailRegion = 93;
        public const double PositionFreshSeconds = 3.0;
        public const double ArrestWindowSeconds = 180.0;

        public static ReimprisonVerdict Decide(bool arrestPending, double sinceArrest, bool teammateConnected, int teammateRegion,
                                               double teammatePosAge, bool teammateInsideCell)
        {
            if (!arrestPending || sinceArrest < 0 || sinceArrest > ArrestWindowSeconds) return ReimprisonVerdict.NotArrest;
            if (teammateConnected && teammateRegion == JailRegion && teammatePosAge >= 0 && teammatePosAge <= PositionFreshSeconds && teammateInsideCell)
                return ReimprisonVerdict.TeammateInCell;
            return ReimprisonVerdict.Imprison;
        }

        // Horizontal bounds test with a small margin (the trigger collider is the cell interior).
        public static bool InsideCell(Vec3 p, Vec3 min, Vec3 max, float margin)
        {
            return p.X >= min.X - margin && p.X <= max.X + margin && p.Z >= min.Z - margin && p.Z <= max.Z + margin
                && p.Y >= min.Y - 2f && p.Y <= max.Y + 2f;
        }
    }
}
