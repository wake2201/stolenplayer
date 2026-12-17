// W11.4 QA3 seat reliability (pure rules, no Unity). Plugin side: src/Plugin/VehicleSync.Seats.cs.
//   SeatWanted     tri-state occupant status: a CONFIRMED pursuit is the only reason to remove a passenger; an UNKNOWN or temporarily
//                  unavailable state (no data yet, stale stream, other scene, caught screen, unresolved original fields) only blocks
//                  NEW shared seating.
//   ExitStopGate   holder-side standstill for the passenger release: measured on the simulating PC's original body, short dwell,
//                  no second stationary check on the observer.
//   StopPick       which occupied car the holder brakes (QA3 took whichever car the loop saw last).
//   ClaimRetry     a driver lease refused as Busy is retried until committed (QA3 retried once).
//   ReleaseTimeline per-PC monotonic timing of one release sequence (Stopwatch ticks; never compared across PCs).
using System;
using System.Text;

namespace TS2MP.Shared
{
    public enum SeatWanted : byte { Clear = 0, Unknown = 1, Wanted = 2 }

    public static class SeatStatus
    {
        // One player's status. known = the original fields / a current report are available.
        public static SeatWanted Of(bool known, int stars, bool pursuit)
        {
            if (!known) return SeatWanted.Unknown;
            return SeatSafety.Clear(stars, pursuit) ? SeatWanted.Clear : SeatWanted.Wanted;
        }

        // A confirmed pursuit on either side wins; otherwise any unknown side keeps the pair unknown.
        public static SeatWanted Combine(SeatWanted a, SeatWanted b)
        {
            if (a == SeatWanted.Wanted || b == SeatWanted.Wanted) return SeatWanted.Wanted;
            if (a == SeatWanted.Unknown || b == SeatWanted.Unknown) return SeatWanted.Unknown;
            return SeatWanted.Clear;
        }

        // The teammate from its two reports: the reliable, ordered encounter book (MsgType 45, sent at once on the original
        // Activate_Chase) and the frequent player snapshot (LifeBits.Pursuit = PlayerScript.isPoliceChase, stars). Either report of a
        // pursuit is a confirmed pursuit (the book is reliable; a fresh snapshot is current). Clear needs the book AND a fresh snapshot
        // of the same scene, and a teammate that is not down. A stale snapshot or a missing book is unknown, never a pursuit.
        public static SeatWanted Remote(bool bookKnown, int bookStars, bool bookActive, bool snapFresh, bool sameScene, int snapStars, bool snapChase, bool snapDown)
        {
            if (bookKnown && !SeatSafety.Clear(bookStars, bookActive)) return SeatWanted.Wanted;
            if (snapFresh && sameScene && !SeatSafety.Clear(snapStars, snapChase)) return SeatWanted.Wanted;
            if (!bookKnown || !snapFresh || !sameScene || snapDown) return SeatWanted.Unknown;
            return SeatWanted.Clear;
        }

        public static bool MayEnter(SeatWanted s) { return s == SeatWanted.Clear; }
        public static bool MustRelease(SeatWanted s) { return s == SeatWanted.Wanted; }
    }

    public sealed class ExitStopGate
    {
        public const float StillSpeed = 0.1f;     // m/s (speed already includes 1.5 x angular speed)
        public const double Dwell = 0.1;          // s below StillSpeed on the simulating PC
        double _since = -1;

        public bool Update(float speed, double now)
        {
            if (!(speed < StillSpeed)) { _since = -1; return false; }
            if (_since < 0) _since = now;
            return now - _since >= Dwell;
        }
        public bool Still(double now) { return _since >= 0 && now - _since >= Dwell; }
        public void Reset() { _since = -1; }
    }

    public static class StopPick
    {
        // Priority of a candidate the holder may brake: a committed release first, then the car this player drives, then any other
        // occupied car. -1 = not a candidate.
        public static int Rank(bool candidate, bool releaseRider, bool drivenByMe)
        {
            if (!candidate) return -1;
            return (releaseRider ? 2 : 0) + (drivenByMe ? 1 : 0);
        }
    }

    public sealed class ClaimRetry
    {
        public const double Interval = 0.5;
        public double Next = -1; public int Tries;
        public bool Pending { get { return Next >= 0; } }
        public static bool Refused(ProposalCode code)
        {
            return code != ProposalCode.Accepted && code != ProposalCode.Unchanged;
        }
        public static bool Committed(byte driver, VehicleRecord seat, int region)
        {
            return driver != 0 && seat.Driver == driver && seat.Holder == driver && seat.Region == region && !seat.Reserved && seat.Unlocked;
        }
        public void Busy(double now) { Tries++; Next = now + Interval; }
        public bool Due(double now) { return Next >= 0 && now >= Next; }
        public void Clear() { Next = -1; Tries = 0; }
        // Log the first refusal and every 10th one (the retry runs until committed or the driver leaves).
        public bool ShouldLog { get { return Tries <= 1 || Tries % 10 == 0; } }
    }

    public enum ReleaseMark : byte { Wanted, Latched, LatchSeen, Brake, Stationary, FlagSent, FlagSeen, ExitStart, SeatFreed, Control, Count }

    public sealed class ReleaseTimeline
    {
        readonly long[] _t = new long[(int)ReleaseMark.Count];
        readonly double _msPerTick;
        long _origin; bool _open;
        public ushort Car { get; private set; }
        public bool Open { get { return _open; } }

        public ReleaseTimeline(long ticksPerSecond) { _msPerTick = 1000.0 / Math.Max(1, ticksPerSecond); }

        // Returns the milliseconds since the first mark of this sequence, or -1 if the mark was already set.
        public double Mark(ushort car, ReleaseMark m, long ticks)
        {
            if (!_open) { _open = true; _origin = ticks; Car = car; }
            int i = (int)m;
            if (_t[i] != 0) return -1;
            _t[i] = ticks == 0 ? 1 : ticks;
            return (ticks - _origin) * _msPerTick;
        }

        public bool Has(ReleaseMark m) { return _t[(int)m] != 0; }
        public double Ms(ReleaseMark m) { return _t[(int)m] == 0 ? -1 : (_t[(int)m] - _origin) * _msPerTick; }

        public string Summary()
        {
            var sb = new StringBuilder(160);
            for (int i = 0; i < (int)ReleaseMark.Count; i++)
            {
                if (_t[i] == 0) continue;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(((ReleaseMark)i).ToString()).Append(" +").Append(((_t[i] - _origin) * _msPerTick).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).Append(" ms");
            }
            return sb.ToString();
        }

        public void Reset() { Array.Clear(_t, 0, _t.Length); _open = false; _origin = 0; Car = 0; }
    }
}
