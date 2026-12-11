// W10 phase 4: regional NPC simulation authority (pure rules + record). Unity side: src/Plugin/NpcAuthoritySync.cs.
// Exactly one PC simulates the ORIGINAL AI of a region's residents / dogs / jail guards (the "authority"); the other PC
// shows them (phase 5 observer mode). The host decides and commits one record per region (Session scope, key "w9npcA",
// arg = region id): owner slot + generation + the WOBJ region epoch it belongs to.
//   Owner choice (W10.3): the FIRST ACTIVE PLAYER of the region owns it - the current owner keeps it while present and
//   running; a frozen owner (paused / caught screen / loading or sleeping = LifeBits Paused | Down | Busy) or one that left
//   hands over to the running member that has been in the region longest (arrival order tracked by the host; exact tie =
//   lower slot). A former owner never reclaims just because it is the host or runs again. If every present member is
//   frozen the current owner is kept (no pointless handover). Alone in a region = owner. Different regions = each its own.
//   Transfer hysteresis: an owner change needs the candidate to be stable for HoldSeconds (no flapping on short pauses).
//   Generation: increments on every owner change and on a new region epoch; NPC state packets carry it, the receiver
//   applies only packets from the current owner with the current generation (outdated authority never overrides).
// Identities: the WOBJ census (scene name + transform path + occurrence hash, duplicates refused = ambiguous, never synced),
// see WorldCensus.TryNpcId / Npc(ns, hash) - reused, nothing new.
using System;

namespace TS2MP.Shared
{
    public struct NpcAuthorityRecord
    {
        public ushort RegionEpoch, Generation; public byte Owner;
        public const int Size = 6;
        public byte[] ToBytes() { return new byte[] { 1, (byte)RegionEpoch, (byte)(RegionEpoch >> 8), (byte)Generation, (byte)(Generation >> 8), Owner }; }
        public static bool TryParse(byte[] b, out NpcAuthorityRecord r)
        {
            r = default(NpcAuthorityRecord);
            if (b == null || b.Length != Size || b[0] != 1) return false;
            r.RegionEpoch = (ushort)(b[1] | (b[2] << 8)); r.Generation = (ushort)(b[3] | (b[4] << 8)); r.Owner = b[5];
            return r.Owner <= 7;
        }
        public override string ToString() { return "owner P" + Owner + " gen " + Generation + " (region epoch " + RegionEpoch + ")"; }
    }

    public static class NpcAuthorityRules
    {
        public const string Key = "w9npcA";
        public const double PollSeconds = 0.25, HoldSeconds = 1.0;
        public static readonly int[] KnownRegions = { 0, 1, 2, 3, 90, 91, 92, 93, 94, 95, 96, 97, 98, 99, -1 };

        public static bool Frozen(LifeBits b) { return (b & (LifeBits.Paused | LifeBits.Down | LifeBits.Busy)) != 0; }

        // W10.3: FIRST ACTIVE PLAYER rule (replaces "Player 1 first", 0.37.2 log: P1 reclaimed the region from a running P2).
        //   present = members & ~away (bit per slot); frozen = bit per slot; since[slot] = host time the slot became present
        //   in this region (double.MaxValue / missing = unknown, sorts last). Returns 0 when nobody is present.
        //   1. the current owner keeps the region while it is present and running (no host / slot preference, no reclaim);
        //   2. otherwise the running member that has been in the region longest; an exact tie (same host poll) goes to the
        //      lower slot (deterministic, the only place a slot number decides);
        //   3. every present member frozen: keep the current owner if present, else the earliest present member.
        public static byte Choose(byte present, byte frozen, byte current, double[] since)
        {
            if (present == 0) return 0;
            bool curPresent = current != 0 && current <= 7 && (present & (1 << current)) != 0;
            if (curPresent && (frozen & (1 << current)) == 0) return current;
            byte best = Earliest(present & ~frozen, since);
            if (best != 0) return best;
            return curPresent ? current : Earliest(present, since);
        }

        static byte Earliest(int mask, double[] since)
        {
            byte best = 0; double bestT = double.PositiveInfinity;
            for (int s = 1; s <= 7; s++)
            {
                if ((mask & (1 << s)) == 0) continue;
                double t = since != null && s < since.Length ? since[s] : double.MaxValue;
                if (best == 0 || t < bestT) { best = (byte)s; bestT = t; }
            }
            return best;
        }

        // Host bookkeeping of the arrival order: since[slot] is set when the slot becomes present, cleared when it leaves.
        public static void TrackArrivals(byte present, double[] since, double now)
        {
            for (int s = 1; s <= 7 && s < since.Length; s++)
            {
                bool p = (present & (1 << s)) != 0;
                if (p && since[s] == double.MaxValue) since[s] = now;
                else if (!p) since[s] = double.MaxValue;
            }
        }

        public static double[] NewArrivals() { var a = new double[8]; for (int i = 0; i < a.Length; i++) a[i] = double.MaxValue; return a; }

        // The committed record after a decision. Same owner + same epoch = unchanged (no commit).
        public static bool Next(NpcAuthorityRecord cur, bool hasCur, ushort regionEpoch, byte owner, out NpcAuthorityRecord next)
        {
            next = cur;
            if (hasCur && cur.Owner == owner && cur.RegionEpoch == regionEpoch) return false;
            next.Owner = owner; next.RegionEpoch = regionEpoch;
            next.Generation = (ushort)(!hasCur ? 1 : cur.Generation == ushort.MaxValue ? 1 : cur.Generation + 1);
            return true;
        }

        // Hysteresis: a different candidate replaces the owner only after it was the candidate for HoldSeconds; a vanished
        // owner (not present any more, or none yet) is replaced at once.
        public static bool TransferNow(byte current, byte candidate, bool currentPresent, double candidateSince, double now)
        {
            if (candidate == current) return false;
            if (current == 0 || !currentPresent || candidate == 0) return true;
            return now - candidateSince >= HoldSeconds;
        }

        // A state packet is applied only when it comes from the committed owner with the committed generation.
        public static bool Accept(NpcAuthorityRecord rec, bool hasRec, byte sender, ushort generation)
        {
            return hasRec && rec.Owner != 0 && sender == rec.Owner && generation == rec.Generation;
        }
    }
}
