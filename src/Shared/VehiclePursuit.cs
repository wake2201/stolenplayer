// W10.4: one police pursuit simulation per pursued vehicle (pure rules; Unity side src/Plugin/WantedShare.cs).
// Original facts (Cecil 1.27c): PolicemanAI / CopCar bind the LOCAL player (fields player / PS), ramming and tasing a car
// happen only in CarController.OnCollisionEnter (tag PoliceCarCrash -> PS.GetTazed, IL_0007..IL_0067) which runs only while
// is_sitting_inside (IL_0001) = on the PC that simulates the car. A pursuit of a shared car therefore runs on the car's
// simulating PC (holder); the other occupant's PC must not run a second original pursuit (0.37.3: WantedShare raised the
// passenger with Activate_Chase -> two Police_Managers, duplicate police, duplicate collisions).
//   Shared car: holder PC simulates at Effective = max(personal levels); the other PC suppresses its own pursuit (no
//     Activate_Chase / AddNewStar there; an own pursuit already running is ended without escape credit) and keeps its personal
//     level in the book. On foot / different cars: each PC simulates its own player's pursuit (unchanged).
//   Separation: the holder keeps its own personal level (borrowed stars are not made personal: a borrowed pursuit of an innocent
//     holder is ended without credit); the other player's personal level > 0 resumes its own original pursuit on its PC.
namespace TS2MP.Shared
{
    public struct VehicleOccupancy { public bool Shared; public byte Holder, Driver, Passenger; }

    public struct PursuitDecision { public bool Simulate, Merged, SuppressOwn; public int Effective; }

    public struct PursuitSplit { public int DriverKeeps, PassengerResumes; public bool EndBorrowed; }

    public static class VehiclePursuitRules
    {
        public static int Max(int a, int b) { return a > b ? a : b; }

        public static PursuitDecision Decide(VehicleOccupancy o, int localPersonal, int teammatePersonal, byte local)
        {
            if (!o.Shared) return new PursuitDecision { Simulate = localPersonal > 0, Effective = localPersonal };
            int eff = Max(localPersonal, teammatePersonal);
            byte holder = o.Holder != 0 ? o.Holder : o.Driver;
            if (local == holder) return new PursuitDecision { Simulate = eff > 0, Merged = true, Effective = eff };
            return new PursuitDecision { Simulate = false, Merged = true, SuppressOwn = true, Effective = eff };
        }

        public static PursuitSplit OnSeparate(int holderPersonal, int otherPersonal)
        {
            return new PursuitSplit { DriverKeeps = holderPersonal, PassengerResumes = otherPersonal, EndBorrowed = holderPersonal <= 0 };
        }
    }

    // Personal wanted levels per slot (what each player earned himself); never raised by a shared car.
    public sealed class PersonalWanted
    {
        readonly int[] _lvl = new int[8];
        public void Set(byte slot, int stars) { if (slot < 8) _lvl[slot] = stars < 0 ? 0 : stars; }
        public int Of(byte slot) { return slot < 8 ? _lvl[slot] : 0; }
    }

    public enum PursuitAction { None, Raise, Suppress, EndBorrowed, Restart, Resume }

    // Per-PC state machine run every WantedShare tick (0.25 s). Inputs are the original state of this PC (chasing, current stars)
    // and the teammate's reported level. Reported level (player snapshot, 2 bits): the PERSONAL level, except on the holder of a
    // merged pursuit, which reports the vehicle level (so the passenger sees the vehicle escape: reported > 0 -> 0 while still
    // shared and not caught = the vehicle pursuit was escaped -> the passenger's personal level is cleared too).
    // W10.6 attribution (0.37.5 two-PC log: P1 rammed a pedestrian inside the shared car, a seat re-lease ended the merge and
    // EndBorrowed wiped the pursuit P1 had earned: "stars 1 -> 0", later "2 -> 0"): the ORIGINAL detection on a PC only ever
    // concerns that PC's own player or the car it simulates (CarController.OnCollisionEnter runs on the driver's PC, NPC sensors
    // report the local player). Therefore:
    //   holder: every star the original adds above the level this tracker itself requested (Raise) is this player's own;
    //   other occupant: an own original pursuit that starts while merged is this player's own personal level (kept, reported to
    //     the holder, then suppressed - one simulation per car);
    //   holder pursuit ends while merged (escape / arrest): personal 0 and no re-raise for HoldSteps ticks (the teammate's
    //     report needs a round trip to drop to 0 as well).
    public sealed class PursuitTracker
    {
        public const int HoldSteps = 12;   // 12 ticks x 0.25 s = 3 s
        public int Personal { get; private set; }
        public bool Merged { get; private set; }
        public bool Holder { get; private set; }
        public int Report { get; private set; }
        // W10.5: the level this PC's HUD must show. Holder of a merged pursuit: its own original pursuit (own UI). Other
        // occupant: the holder's reported vehicle level (presented on the original star UI by WantedShare, no pursuit runs
        // here - 0.37.4 showed nothing on the passenger). Not merged: the personal level (own original UI).
        public int Display { get; private set; }
        public long Attributed { get; private set; }   // stars made personal from an original raise while merged (diagnostics)
        int _team, _seen, _hold; bool _hChasing, _hInit;

        public void Reset() { Personal = 0; Merged = false; Holder = false; Report = 0; Display = 0; _team = 0; _seen = 0; _hold = 0; _hChasing = false; _hInit = false; }

        // shared: both players occupy the same car (committed seats); holder: this PC simulates that car.
        // Returns the action and the level for Raise / Restart / Resume (Level).
        public PursuitAction Step(bool shared, bool holder, bool chasing, int cur, int teammateReported, bool teammateFresh, bool teammateDown, int max, out int level)
        {
            level = 0;
            int cap = max < WantedRules.WireMax ? max : WantedRules.WireMax; if (cap < 0) cap = 0;
            int team = teammateFresh && !teammateDown ? Clamp(teammateReported, cap) : 0;
            PursuitAction a = PursuitAction.None;
            if (shared && !teammateFresh && Merged) return a;   // stale snapshot inside a shared car: hold, never a spurious separation
            if (shared && teammateFresh)
            {
                Merged = true;   // Personal stays what this player earned before (tracked below while not merged)
                int c = chasing ? Clamp(cur, cap) : 0;
                if (holder)
                {
                    if (!_hInit || !Holder) { _hInit = true; _seen = c; _hChasing = chasing; }   // merge start: nothing new yet
                    if (chasing && c > _seen) { int gain = c - _seen; Personal = Clamp(Personal + gain, cap); Attributed += gain; }   // original raise on this PC
                    if (_hChasing && !chasing) { Personal = 0; _hold = HoldSteps; }   // the vehicle pursuit ended here (escape / arrest)
                    _hChasing = chasing; _seen = c;
                    int eff = VehiclePursuitRules.Max(Personal, team);   // the passenger reports its personal level
                    if (_hold > 0) _hold--;
                    else if (eff > 0 && (!chasing || cur < eff)) { a = PursuitAction.Raise; level = eff; _seen = Clamp(eff, cap); }   // the level we request is not a gain
                }
                else
                {
                    _hInit = false;
                    // vehicle escape seen on the holder's report: > 0 -> 0, teammate not caught, still shared
                    if (_team > 0 && team == 0 && teammateFresh && !teammateDown) Personal = 0;
                    if (chasing)
                    {
                        if (c > Personal) { Attributed += c - Personal; Personal = c; }   // own original call while merged: earned, reported, then suppressed
                        a = PursuitAction.Suppress;
                    }
                }
                Holder = holder;
                _team = team;
                Report = Clamp(holder ? (chasing ? cur : 0) : Personal, cap);
                Display = holder ? Report : team;
                return a;
            }
            _hInit = false; _hold = 0;
            if (Merged)
            {
                Merged = false;
                if (Holder)
                {
                    if (chasing && Personal == 0) a = PursuitAction.EndBorrowed;
                    else if (chasing && cur > Personal) { a = PursuitAction.Restart; level = Personal; }
                    else if (!chasing) Personal = 0;   // escaped / caught during the merged pursuit
                }
                else if (Personal > 0 && !chasing) { a = PursuitAction.Resume; level = Personal; }
                Holder = false; _team = team;
                Report = Clamp(Personal, cap);
                Display = Clamp(chasing ? cur : 0, cap);
                return a;
            }
            Personal = chasing ? Clamp(cur, cap) : 0;
            Holder = false; _team = team;
            Report = Personal;
            Display = Personal;
            return PursuitAction.None;
        }

        static int Clamp(int v, int cap) { return v < 0 ? 0 : v > cap ? cap : v; }
    }
}
