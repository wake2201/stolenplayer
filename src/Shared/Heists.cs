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

    // 0.1.15: the plans of the heists. HeistManager.SelectHeist reads item_amount of THIS player's own backpack: requiredItemIDs of every
    // heist gates its Start button, itemID_unlocksTenants / Loot / Hints its information pages. Tools (lockpick, stethoscope, glass cutter,
    // shovel ...) are each player's own equipment; the five plans are campaign progress that exists once in the original campaign
    // (cant_sell, shop buttons allow_only_one, pickups in Madison St. / Hillville / Jail), so both players hold them together.
    //   Warehouse 184 (pickup, required + pages), Central Bank 234 (pickup, required + pages),
    //   Museum 407, Gun Range 437, Drug Farm 451 (stealgear.xyz or pickup, pages). Forestside and the Haunted Mansion have no plan.
    // Nothing is unlocked from story or save flags: a player receives a plan only because the other one really holds it.
    public enum PlanStep : byte { None, OfferP2, GrantP1, DropOwed }

    public static class HeistPlans
    {
        public const int Warehouse = 184, Bank = 234, Museum = 407, GunRange = 437, DrugFarm = 451;
        public static readonly int[] Ids = { Warehouse, Bank, Museum, GunRange, DrugFarm };
        public static bool Is(int itemId) { return itemId == Warehouse || itemId == Bank || itemId == Museum || itemId == GunRange || itemId == DrugFarm; }

        // Host. p1 / p2 = units in the backpacks, owed = a unit is already granted to Player 2 and not claimed yet, stored = units in the shared
        // locker / car storage (taken out by whoever needs it, never multiplied).
        public static PlanStep Decide(int p1, int p2, bool owed, int stored)
        {
            if (owed && p2 > 0) return PlanStep.DropOwed;
            if (stored > 0) return PlanStep.None;
            if (p1 > 0 && p2 <= 0 && !owed) return PlanStep.OfferP2;
            if (p1 <= 0 && (p2 > 0 || owed)) return PlanStep.GrantP1;
            return PlanStep.None;
        }

        public static bool Owned(int p1, int p2, bool owed, int stored) { return p1 > 0 || p2 > 0 || owed || stored > 0; }

        // A Player-2 report that contains the purchase of this plan (count and purchase counter both grew on the current record).
        public static bool Bought(P2Inventory rec, P2Inventory rep, int itemId)
        {
            return rec != null && rep != null && rep.Id == rec.Id && rep.AppliedTxn == rec.AppliedTxn && rep.Rev == rec.Rev
                && rep.Spend > rec.Spend && rep.CountOf(itemId) > rec.CountOf(itemId);
        }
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
