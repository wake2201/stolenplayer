// 0.1.11 cooperative heists (game 1.27c: HeistManager.heists, GameManager.Start currentLoc 90..98).
// The seven heist scenes use the same original components as the towns (Door, Lockpick, LockedWindow, SecurityCamera, SecurityPanel, AI
// residents / guards of the MainScene, Pickupable loot), so they join the same region records, lease and books. Until 0.1.10 they had no
// region membership: no lease, both PCs simulated their own guards and doors.
// The mansion adds creatures without an AI component (PriestAI, ImpAI, MannequinAI): rules below, natives in Plugin/NerCreatures.cs.
namespace TS2MP.Shared
{
    public static class HeistRegions
    {
        public const int DrugFarm = 90, Warehouse = 91, Bank = 92, Forestside = 94, Mansion = 95, Museum = 96, GunRange = 98;
        public static readonly int[] All = { DrugFarm, Warehouse, Bank, Forestside, Mansion, Museum, GunRange };
        public static bool Is(int region) { return region == DrugFarm || region == Warehouse || region == Bank || region == Forestside || region == Mansion || region == Museum || region == GunRange; }
    }

    public static class CreatureBits
    {
        // NerState.Flags of a creature (0x0040 / 0x0080 are NerTransfer.Navigation)
        public const ushort Chasing = 0x0100, Rage = 0x0200, Caught = 0x0400, SeesPlayer = 0x0800;
        // NerAction.Arg of a perception report
        public const int Lit = 1;
    }

    public static class CreatureRules
    {
        public const float SwitchMargin = 3f;              // m the other player must be nearer before a free creature turns to them
        public const double SightSeconds = 0.6;            // a sight report of the other PC is valid this long (repeated every 0.25 s)
        public const double CaptureSeconds = 15.0;         // a capture whose player never went down is given up after this time

        // The original creature knows one player. With two it follows the nearer one; a running chase keeps its player.
        public static byte Target(byte current, bool engaged, byte me, bool meOk, float meDistance, byte other, bool otherOk, float otherDistance)
        {
            if (!otherOk) return me;
            if (!meOk) return other;
            if (engaged && (current == me || current == other)) return current;
            if (current == other) return meDistance + SwitchMargin < otherDistance ? me : other;
            return otherDistance + SwitchMargin < meDistance ? other : me;
        }

        // The original stays `caught` for good because the arrest reloads the scene; the respawn in place does not reload it.
        public static bool CaptureOver(ushort lifeAtCapture, ushort lifeNow, double seconds) { return lifeNow != lifeAtCapture || seconds >= CaptureSeconds; }

        // MannequinAI: moves only while nobody looks at it (original: one player, angle <= currentAngle).
        public static bool MannequinHeld(float angleOfTarget, bool otherHere, float angleOfOther, float limit) { return angleOfTarget <= limit || (otherHere && angleOfOther <= limit); }

        // PriestAI.Update checkSourcesGroup: muffled on another floor or on the other side of a wall / ceiling.
        public static bool Muffled(float heightDifference, bool inside, bool ceiling) { return heightDifference > 3f || heightDifference < -3f || inside != ceiling; }
    }
}
