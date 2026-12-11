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
}
