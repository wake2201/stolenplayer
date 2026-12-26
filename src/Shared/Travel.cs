// M4.2: host-authoritative travel, region car assignment, per-car parking/fuel, fleet persistence. Unity-free.
// Game facts: CODEBASE_MAP §3.7 (two permanent cars, carNr 0/1), §3.9 (GameManager.Select* save + reload MainScene,
// arrival in Madison/Hillville seats the player in GameManager.Car), PROJECT_PLAN "Region vehicle rule".
//
// Transaction (one host decision + arrival): the traveller's travel click is held (client) or decided in place (host);
// the host's TravelDesk decides against the registry in one serialized step and commits the vehicle records plus a
// per-player "travelGrant" entry; the traveller resumes the original travel exactly once; the traveller's confirmed
// region at the destination commits the reservation, anything else (other region after departure, cancel, disconnect,
// timeout) rolls it back.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public static class TravelRules
    {
        public const int Hideout = 0;
        public const int Jail = 93;
        public const int IntroRegion = -1;   // IntroHouse (original prologue, CurrentLocation -1)
        // V1.2: the Auto Shop scene (level5) has no MapBorder / LeavePoint / ExitMapDoor (scene scan): its only original travel
        // opener is the car (GameManager.Start sets open_town_selection_on_car for CurrentLocation 3, car at SpawnGarageCar).
        public const int AutoShop = 3;
        public static bool CarOnlyTravel(int r) { return r == AutoShop; }
        public const float MaxFuel = 100f;                 // SaveGame.Update refills an empty tank to 60
        public const double ReservationTimeout = 180;      // safety net only; normal end = arrival / failure event

        // 0.1.12: heists whose original arrival puts the current car at Heist.carSpawn (GameManager.Start: SetActive(true) + position).
        // Warehouse and Bank switch the player car off there and have no carSpawn: nothing to share but the forklift (a stealable car).
        public static bool HeistCarRegion(int r) { return r == HeistRegions.DrugFarm || r == HeistRegions.Forestside || r == HeistRegions.Mansion || r == HeistRegions.Museum || r == HeistRegions.GunRange; }
        // Regions where the mod controls player-car activation. Warehouse, Bank, Jail, IntroHouse and PawnShop (no own scene in
        // 1.27c, never confirmed) keep the original behaviour (mission-specific transport).
        public static bool IsFleetRegion(int r) { return r == Hideout || r == 1 || r == 3 || r == 97 || r == 99 || HeistCarRegion(r); }
        public static bool OneCarRegion(int r) { return IsFleetRegion(r) && r != Hideout; }   // the hideout garage stores both
        // 0.1.8: regions whose scene holds a stealable campaign car (StolenCarCatalog)
        public static bool StealRegion(int r) { return r == 91 || r == 94 || r == 97 || r == 99; }
        public static bool IsMenuDestination(int r) { return Regions.IsKnown(r) && r != Jail && r != -1; }
        public static bool SeatsOnArrival(int r) { return r == 97 || r == 99; }   // GameManager.Start -> CarController.IsStartingCar

        // Phone "fast travel to car" (PlayerScript.SpawnAtCar charges before checking the car): in fleet regions only when
        // this player simulates an active car of its own here; mission/special regions keep the original behaviour.
        public static bool FastTravelAllowed(int region, bool ownActiveCarHere) { return !IsFleetRegion(region) || ownActiveCarHere; }
    }

    // M4.2.1: how one local original car object is presented, derived only from the host's authoritative record and the
    // local region (never from the local save's CurrentCar). Pure.
    public enum CarPresentation : byte
    {
        Hidden = 0,        // original object inactive (car elsewhere outside the hideout, or not unlocked on the host)
        Real = 1,          // this instance simulates the real car (holder): original controller, driving, storage
        ParkedOther = 2,   // hideout: the real car is here but the other player simulates it -> frozen original object
                           //          following its pose; E requests the free driver seat (M4.2.2 handoff), no storage
        AwayProxy = 3,     // hideout (and V1.2 Auto Shop): the real car is in another region -> static travel access point, E opens the travel menu
        RemoteVisual = 4   // outside the hideout: the other player simulates it here -> stripped visual (M4.1 proxy) with a
                           //          kinematic collision shell and the original enter trigger (M4.2.2)
    }

    // M4.2.2: what E on a car presentation does.
    public enum EnterAction : byte
    {
        Original = 0,       // this instance simulates the car: original CarController.EnterVehicle
        TravelMenu = 1,     // hideout access point of a car in another region: original travel menu
        RequestDriver = 2,  // the car is here, simulated by the other instance, driver seat free and car settled
        Occupied = 3,       // driver and passenger seats taken
        Wait = 4,           // car still moving: no handoff / no entry
        Unavailable = 5,    // travelling / locked / not presented
        RequestPassenger = 6 // M4.3: the other player drives, passenger seat free, car stopped -> passenger seat request
    }

    // M4.2.2: local collision of a non-simulated presentation. Never physically authoritative.
    public enum CollisionMode : byte
    {
        None = 0,           // nothing presented
        Original = 1,       // this instance simulates the car (original physics)
        Solid = 2,          // static/parked: colliders on, body frozen (hideout) or kinematic shell (outside)
        Ghost = 3           // driven or moving remotely: colliders off (no pushing of local players, NPCs or traffic)
    }

    public static class PresentationRules
    {
        public static CarPresentation Decide(VehicleRecord r, int localRegion, byte mySlot) { return Decide(r, localRegion, mySlot, false); }

        // V1.2: 'travelProxy' = this car is the travel-only access point of a car-only-travel region (AutoShopProxyCar).
        public static CarPresentation Decide(VehicleRecord r, int localRegion, byte mySlot, bool travelProxy)
        {
            if (localRegion == Regions.None || !TravelRules.IsFleetRegion(localRegion) || r.Region == Regions.None) return CarPresentation.Hidden;
            bool here = r.Region == localRegion;
            if (here && r.Holder == mySlot && r.Unlocked) return CarPresentation.Real;
            if (travelProxy && !here && r.Unlocked && TravelRules.CarOnlyTravel(localRegion)) return CarPresentation.AwayProxy;
            if (localRegion == TravelRules.Hideout)
            {
                if (!r.Unlocked) return CarPresentation.Hidden;                 // never show an unbought car as owned
                return here ? CarPresentation.ParkedOther : CarPresentation.AwayProxy;
            }
            return here && r.Holder != 0 ? CarPresentation.RemoteVisual : CarPresentation.Hidden;
        }

        // V1.2: in a car-only-travel region (Auto Shop) without any fleet car present, ONE owned car elsewhere is shown as a
        // stationary travel-only proxy (AwayProxy: E opens the original travel menu, nothing else), so the player who stays can
        // leave on their own. Preferred = the car last presented in this region (it stays where it stood), else the lowest id.
        // Any owned car committed to the region (real or remote) replaces the proxy. Never a second drivable copy: the record,
        // holder and region of the car are untouched; the proxy is purely local presentation.
        public static ushort AutoShopProxyCar(IEnumerable<KeyValuePair<ushort, VehicleRecord>> fleet, int localRegion, ushort preferred)
        {
            if (!TravelRules.CarOnlyTravel(localRegion)) return VehicleIds.None;
            ushort best = VehicleIds.None; bool pref = false;
            foreach (var kv in fleet)
            {
                var r = kv.Value;
                if (!r.Unlocked || VehicleIds.IsStolen(kv.Key)) continue;
                if (r.Region == localRegion) return VehicleIds.None;          // a real car is here: no proxy
                if (r.Region == Regions.None) continue;
                if (kv.Key == preferred) pref = true;
                if (best == VehicleIds.None || kv.Key < best) best = kv.Key;
            }
            return pref ? preferred : best;
        }

        // M5.0: every non-simulated presentation uses the ORIGINAL scene object of the car. ParkedOther (hideout) and
        // RemoteVisual (other regions) are "observed": kinematic, driven by the holder's snapshots, original colliders,
        // doors and enter trigger. AwayProxy (hideout copy of a car that is elsewhere) is a frozen travel access point.
        public static bool IsTravelProxy(CarPresentation p) { return p == CarPresentation.AwayProxy; }
        public static bool IsObserved(CarPresentation p) { return p == CarPresentation.ParkedOther || p == CarPresentation.RemoteVisual; }
        public static bool AllowsDriving(CarPresentation p) { return p == CarPresentation.Real; }
        public static bool AllowsStorage(CarPresentation p) { return p == CarPresentation.Real; }
        public static bool EnterOpensTravelMenu(CarPresentation p) { return p == CarPresentation.AwayProxy; }
        public static bool FollowsRemotePose(CarPresentation p) { return p == CarPresentation.ParkedOther || p == CarPresentation.RemoteVisual; }
        public static bool IsSharedHere(CarPresentation p) { return p == CarPresentation.ParkedOther || p == CarPresentation.RemoteVisual; }

        // 'settled' = the observer saw no movement / driving of the car recently (the host re-checks with its own data).
        public static EnterAction Enter(CarPresentation p, VehicleRecord r, byte mySlot, bool settled) { return Enter(p, r, mySlot, settled, settled); }

        // M4.3: 'stopped' = no movement seen (a driver may sit inside). Occupied driver seat -> passenger request.
        public static EnterAction Enter(CarPresentation p, VehicleRecord r, byte mySlot, bool settled, bool stopped)
        {
            switch (p)
            {
                case CarPresentation.Real: return EnterAction.Original;
                case CarPresentation.AwayProxy: return EnterAction.TravelMenu;
                case CarPresentation.ParkedOther:
                case CarPresentation.RemoteVisual:
                    if (!r.Unlocked || r.Reserved) return EnterAction.Unavailable;
                    if (r.Passenger == mySlot) return EnterAction.Unavailable;
                    if (r.Driver != 0 && r.Driver != mySlot)
                    {
                        if (r.Passenger != 0) return EnterAction.Occupied;
                        return stopped ? EnterAction.RequestPassenger : EnterAction.Wait;
                    }
                    if (!settled) return EnterAction.Wait;
                    return EnterAction.RequestDriver;
                default: return EnterAction.Unavailable;
            }
        }

        // M5.0: a presented car is a physical obstacle in every state (parked, occupied, starting, driving), like the
        // original. The observed copy is a kinematic body moved to the holder's poses; it never simulates driving,
        // damage or repair costs (CarController.OnCollisionEnter charges only while the local player sits inside).
        // The plugin delays solidity only while the local player stands inside the car's bounds when it appears.
        public static CollisionMode Collision(CarPresentation p, VehicleRecord r, bool settled)
        {
            switch (p)
            {
                case CarPresentation.Real: return CollisionMode.Original;
                case CarPresentation.AwayProxy:
                case CarPresentation.ParkedOther:
                case CarPresentation.RemoteVisual:
                    return CollisionMode.Solid;
                default: return CollisionMode.None;
            }
        }
    }

    // M4.2.2 occupants. Seat roles are separate so a passenger seat can be added later without changing the driver path.
    public enum SeatRole : byte { None = 0, Driver = 1, Passenger = 2 }
    public enum SeatSource : byte { None = 0, MirroredAssociate = 1, TppCharacter = 2, SitTransform = 3, TppCalibrated = 4, AssociateSeat = 5 }

    // Car-local seat anchor for the remote character model (positions/rotations in the car's local space).
    public struct SeatSpec
    {
        public SeatSource Source;
        public Vec3 Pos;
        public Quat Rot;
        public bool CodenameRoot;    // anchor is for the Codename root (apply the anim child's local offset)
        public bool Valid { get { return Source != SeatSource.None; } }
        public override string ToString() { return Source + " local(" + Pos + ")"; }
    }

    public enum OccupantView : byte { Walking = 0, Seated = 1, Hidden = 2 }

    public static class SeatRules
    {
        // Driver anchor from the car's own seat transforms (verified fields, CODEBASE_MAP §3.7):
        //  1. CarController.associateSitPos is where CodenameAI puts the Codename root + Sitting clip (IL CodenameAI.Update).
        //     When it is the front passenger seat (same row as sit_transform, other side) its mirror image is the driver seat
        //     for the same model and clip.
        //  2. CarController.tpp_character: the original third-person driver model placed in the driver seat (Set_TPP).
        //  3. CarController.sit_transform: where the first-person player root is moved while seated (last resort).
        //  2b. M4.2.3: tpp_character height is a model reference, not a Codename seat (in game: the Ranger driver's head went
        //      through the roof). When some car has a front-row associate seat, the verified height of a seated Codename root
        //      below the first-person sit root ('codenameBelowSit' = associateSitPos.y - sit_transform.y; Shadowhawk: -0.52)
        //      is applied: anchor = (tpp.x, sit.y + codenameBelowSit, tpp.z), Codename-root semantics.
        public static SeatSpec Driver(bool hasAssoc, Vec3 assoc, Quat assocRot, bool hasSit, Vec3 sit, bool hasTpp, Vec3 tpp, Quat tppRot)
        {
            return Driver(hasAssoc, assoc, assocRot, hasSit, sit, hasTpp, tpp, tppRot, float.NaN);
        }

        public static bool FrontRowAssociate(bool hasAssoc, Vec3 assoc, bool hasSit, Vec3 sit)
        {
            return hasAssoc && hasSit && Math.Abs(assoc.Z - sit.Z) < 0.4f && assoc.X * sit.X < 0 && Math.Abs(assoc.X) > 0.15f;
        }

        public static float CodenameBelowSit(bool hasAssoc, Vec3 assoc, bool hasSit, Vec3 sit)
        {
            return FrontRowAssociate(hasAssoc, assoc, hasSit, sit) ? assoc.Y - sit.Y : float.NaN;
        }

        public static SeatSpec Driver(bool hasAssoc, Vec3 assoc, Quat assocRot, bool hasSit, Vec3 sit, bool hasTpp, Vec3 tpp, Quat tppRot, float codenameBelowSit)
        {
            if (FrontRowAssociate(hasAssoc, assoc, hasSit, sit))
                return new SeatSpec { Source = SeatSource.MirroredAssociate, Pos = new Vec3(-assoc.X, assoc.Y, assoc.Z), Rot = new Quat(assocRot.X, -assocRot.Y, -assocRot.Z, assocRot.W).Normalized(), CodenameRoot = true };
            bool tppOk = hasTpp && Math.Abs(tpp.X) + Math.Abs(tpp.Y) + Math.Abs(tpp.Z) > 0.2f;
            if (tppOk && hasSit && !float.IsNaN(codenameBelowSit))
                return new SeatSpec { Source = SeatSource.TppCalibrated, Pos = new Vec3(tpp.X, sit.Y + codenameBelowSit, tpp.Z), Rot = tppRot.Normalized(), CodenameRoot = true };
            if (tppOk)
                return new SeatSpec { Source = SeatSource.TppCharacter, Pos = tpp, Rot = tppRot.Normalized() };
            if (hasSit) return new SeatSpec { Source = SeatSource.SitTransform, Pos = sit, Rot = Quat.Identity };
            return default(SeatSpec);
        }

        // Manual calibration (BepInEx config Vehicles.DriverSeatAdjust): "carNr:dx,dy,dz;..." in car-local metres, each
        // component clamped to ±0.5 m. Invalid parts are ignored.
        public static Dictionary<int, Vec3> ParseAdjust(string s)
        {
            var d = new Dictionary<int, Vec3>();
            if (string.IsNullOrEmpty(s)) return d;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var part in s.Split(';'))
            {
                var kv = part.Split(':');
                int nr; if (kv.Length != 2 || !int.TryParse(kv[0].Trim(), out nr) || nr < 0 || nr > VehicleIds.MaxCarNr) continue;
                var c = kv[1].Split(',');
                float x, y, z;
                if (c.Length != 3 || !float.TryParse(c[0].Trim(), System.Globalization.NumberStyles.Float, inv, out x) || !float.TryParse(c[1].Trim(), System.Globalization.NumberStyles.Float, inv, out y)
                    || !float.TryParse(c[2].Trim(), System.Globalization.NumberStyles.Float, inv, out z)) continue;
                Func<float, float> cl = v => float.IsNaN(v) ? 0f : Math.Max(-0.5f, Math.Min(0.5f, v));
                d[nr] = new Vec3(cl(x), cl(y), cl(z));
            }
            return d;
        }

        public static SeatSpec Adjust(SeatSpec s, Vec3 delta)
        {
            if (!s.Valid) return s;
            s.Pos = new Vec3(s.Pos.X + delta.X, s.Pos.Y + delta.Y, s.Pos.Z + delta.Z);
            return s;
        }

        // 0.1.8 stolen cars: only the golf cart has an original associate seat; the forklift (index 1) has one seat. The other cars get the
        // driver anchor mirrored across the car's centre line (a derived position, not an original one).
        public static bool HasMirroredSeat(int stolenIndex, bool hasSit, Vec3 sit) { return stolenIndex >= 0 && stolenIndex != 1 && hasSit && Math.Abs(sit.X) > 0.15f; }
        public static SeatSpec Mirrored(SeatSpec driver)
        {
            driver.Pos = new Vec3(-driver.Pos.X, driver.Pos.Y, driver.Pos.Z); driver.Rot = new Quat(driver.Rot.X, -driver.Rot.Y, -driver.Rot.Z, driver.Rot.W).Normalized();
            return driver;
        }

        public static SeatRole RoleOf(VehicleRecord r, byte slot)
        {
            if (slot == 0) return SeatRole.None;
            return r.Driver == slot ? SeatRole.Driver : r.Passenger == slot ? SeatRole.Passenger : SeatRole.None;
        }

        // The car (in 'region') whose seat the slot occupies according to the host's records.
        public static bool Find(IEnumerable<KeyValuePair<ushort, VehicleRecord>> fleet, byte slot, int region, out ushort id, out SeatRole role)
        {
            id = VehicleIds.None; role = SeatRole.None;
            if (region == Regions.None) return false;
            foreach (var kv in fleet)
            {
                if (kv.Value.Region != region) continue;
                var r = RoleOf(kv.Value, slot);
                if (r == SeatRole.None) continue;
                id = kv.Key; role = r; return true;
            }
            return false;
        }

        // Remote avatar: walking outside cars; seated (driver or passenger) when the host's record puts it into a car presented
        // here and the role's anchor exists; otherwise hidden (stolen/NPC cars are not synchronized).
        public static OccupantView Occupant(bool remoteInVehicle, bool seatFound, SeatRole role, bool anchorAvailable)
        {
            if (!remoteInVehicle) return OccupantView.Walking;
            return seatFound && (role == SeatRole.Driver || role == SeatRole.Passenger) && anchorAvailable ? OccupantView.Seated : OccupantView.Hidden;
        }

        // M4.3 passenger seat = CarController.associateSitPos, the seat the original companion uses: CodenameAI.Update puts the
        // Codename ROOT at associateSitPos position + rotation and cross-fades its sit clip (IL). Ranger: "Female Sit
        // Position" (rear bench centre); Shadowhawk: "Associate Sit" (front passenger). Remote passenger = same model, clip
        // and anchor semantics (verified original behaviour, not an estimate).
        public static SeatSpec Passenger(bool hasAssoc, Vec3 assoc, Quat assocRot)
        {
            if (!hasAssoc) return default(SeatSpec);
            return new SeatSpec { Source = SeatSource.AssociateSeat, Pos = assoc, Rot = assocRot, CodenameRoot = true };
        }

        // Local passenger (first person): the player ROOT height in a seat. The original driver root is sit_transform; the
        // seated Codename root sits 'codenameBelowSit' below it (learned from a car whose associate seat is in the front row,
        // Shadowhawk: -0.52 m). Player root = associate seat raised by that difference, x/z of the associate seat. Without
        // the calibration value: associate x/z at the car's own sit_transform height. Needs in-game calibration (roof/eye
        // height on the Ranger rear bench) -> config Vehicles.PassengerSeatAdjust.
        public static Vec3 PassengerRoot(Vec3 assoc, bool hasSit, Vec3 sit, float codenameBelowSit)
        {
            if (!float.IsNaN(codenameBelowSit)) return new Vec3(assoc.X, assoc.Y - codenameBelowSit, assoc.Z);
            return new Vec3(assoc.X, hasSit ? sit.Y : assoc.Y, assoc.Z);
        }
    }

    // Detects per-vehicle changes of region/holder between registry views (the receiver then forgets the vehicle's last
    // snapshot sequence: a new holder or a holder after a scene reload starts a fresh sequence). Pure.
    public sealed class FleetChangeTracker
    {
        readonly Dictionary<ushort, long> _last = new Dictionary<ushort, long>();
        public List<ushort> Changed(IEnumerable<KeyValuePair<ushort, VehicleRecord>> records)
        {
            List<ushort> changed = null;
            foreach (var kv in records)
            {
                long key = ((long)kv.Value.Region << 8) | kv.Value.Holder;
                long old;
                if (_last.TryGetValue(kv.Key, out old) && old == key) continue;
                bool known = _last.ContainsKey(kv.Key);
                _last[kv.Key] = key;
                if (known) (changed ?? (changed = new List<ushort>())).Add(kv.Key);
            }
            return changed;
        }
        public void Clear() { _last.Clear(); }
    }

    // Last known parking state of one car (registry key "vpark", Session scope, arg = vehicle id). 29 bytes.
    public struct ParkRecord
    {
        public int Region;           // region the pose belongs to (a reserved car keeps its origin pose until arrival)
        public bool HasPose;
        public Vec3 Pos;
        public Quat Rot;
        public float Fuel;           // < 0 = unknown
        public const int WireSize = 29;

        static short Q(float v) { return (short)Math.Round(Math.Max(-1f, Math.Min(1f, v)) * 32767f); }

        public byte[] ToBytes()
        {
            var w = new NetDataWriter(); Write(w); return w.CopyData();
        }

        public void Write(NetDataWriter w)
        {
            var r = HasPose ? Rot.Normalized() : Quat.Identity;
            w.Put(Region); w.Put(HasPose); w.Put(Pos.X); w.Put(Pos.Y); w.Put(Pos.Z);
            w.Put(Q(r.X)); w.Put(Q(r.Y)); w.Put(Q(r.Z)); w.Put(Q(r.W)); w.Put(Fuel);
        }

        public static bool TryRead(NetDataReader r, out ParkRecord p)
        {
            p = default(ParkRecord);
            if (r.AvailableBytes < WireSize) return false;
            p.Region = r.GetInt(); p.HasPose = r.GetBool();
            p.Pos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat());
            float x = r.GetShort() / 32767f, y = r.GetShort() / 32767f, z = r.GetShort() / 32767f, ww = r.GetShort() / 32767f;
            p.Rot = new Quat(x, y, z, ww).Normalized();
            p.Fuel = r.GetFloat();
            return p.IsValid;
        }

        public static bool TryParse(byte[] b, out ParkRecord p)
        {
            p = default(ParkRecord);
            return b != null && b.Length == WireSize && TryRead(new NetDataReader(b), out p);
        }

        static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }

        public bool IsValid
        {
            get
            {
                if (Region != Regions.None && !Regions.IsKnown(Region)) return false;
                if (!Finite(Fuel) || Fuel > TravelRules.MaxFuel || (Fuel < 0 && Fuel != -1f)) return false;
                if (!HasPose) return true;
                return Finite(Pos.X) && Finite(Pos.Y) && Finite(Pos.Z) && Math.Abs(Pos.X) <= SnapshotValidation.MaxCoordinate
                    && Math.Abs(Pos.Y) <= SnapshotValidation.MaxCoordinate && Math.Abs(Pos.Z) <= SnapshotValidation.MaxCoordinate;
            }
        }

        public override string ToString()
        {
            return Regions.Name(Region) + (HasPose ? string.Format(" ({0:0.0},{1:0.0},{2:0.0})", Pos.X, Pos.Y, Pos.Z) : " (no pose)") + (Fuel >= 0 ? " fuel=" + Fuel.ToString("0.0") : " fuel=?");
        }
    }

    public enum TravelOutcome : byte
    {
        None = 0,      // arrive on foot, no permanent car brought or assigned to this traveller
        Carry = 1,     // the traveller's car moves to the (empty) destination with them (original travel behaviour)
        Join = 2,      // destination car is held by the other player: arrive on foot next to it
        Parked = 3,    // destination car is parked with nobody there: the traveller will simulate it where it was left
        Special = 4    // mission/special destination: original game behaviour, fleet untouched
    }

    // Client -> host proposal value (key "travel", Player scope, arg = sender slot; proposal id = request id). 35 bytes.
    public struct TravelRequest
    {
        public int Dest;
        public ushort Car;           // car the traveller would bring (sitting in / holding); 0 = none
        public ParkRecord Pose;      // final pose + fuel of that car when the traveller holds it (HasPose)

        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(Dest); w.Put(Car); Pose.Write(w); return w.CopyData(); }

        public static bool TryParse(byte[] b, out TravelRequest t)
        {
            t = default(TravelRequest);
            if (b == null || b.Length != 6 + ParkRecord.WireSize) return false;
            var r = new NetDataReader(b);
            t.Dest = r.GetInt(); t.Car = r.GetUShort();
            return ParkRecord.TryRead(r, out t.Pose);
        }
    }

    // Host decision, committed as Player-scope entry "travelGrant" (arg = slot) before the proposal result. 11 bytes.
    public struct TravelGrant
    {
        public uint Id;
        public int Dest;
        public TravelOutcome Outcome;
        public ushort Car;

        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(Id); w.Put(Dest); w.Put((byte)Outcome); w.Put(Car); return w.CopyData(); }

        public static bool TryParse(byte[] b, out TravelGrant g)
        {
            g = default(TravelGrant);
            if (b == null || b.Length != 11) return false;
            g.Id = BitConverter.ToUInt32(b, 0); g.Dest = BitConverter.ToInt32(b, 4); g.Outcome = (TravelOutcome)b[8]; g.Car = BitConverter.ToUInt16(b, 9);
            return (byte)g.Outcome <= (byte)TravelOutcome.Special && Regions.IsKnown(g.Dest);
        }

        public override string ToString() { return "#" + Id + " -> " + Regions.Name(Dest) + " " + Outcome + (Car != 0 ? " car#" + Car : ""); }
    }

    // Host-side reservations (pure). All decisions run on the host's main thread, one at a time.
    public sealed class TravelDesk
    {
        sealed class Res
        {
            public byte Slot; public uint Id; public int Dest, Origin; public TravelOutcome Outcome; public ushort Car;
            public int PrevRegion; public bool Departed; public double At;
        }

        readonly StateRegistry _reg;
        readonly FleetBook _fleet;
        readonly Dictionary<byte, Res> _res = new Dictionary<byte, Res>();
        public readonly List<string> Notes = new List<string>();   // decisions/commits/rollbacks for the log (bounded)
        public long Decisions, Commits, Rollbacks;

        public TravelDesk(StateRegistry reg, FleetBook fleet) { _reg = reg; _fleet = fleet; }

        // M4.3 Phase B: reservation end (traveller slot, request id, true = committed at the destination, false = rolled back).
        public Action<byte, uint, bool> Finished;

        void Note(string n) { if (Notes.Count < 32) Notes.Add(n); }
        public int Pending { get { return _res.Count; } }
        public bool HasReservation(byte slot) { return _res.ContainsKey(slot); }

        // M4.3 Phase B: true when Decide would answer this request with Carry of req.Car (same rules, no side effects).
        public bool WouldCarry(byte slot, TravelRequest req, int origin, Func<byte, int> regionOf)
        {
            if (!TravelRules.IsFleetRegion(req.Dest) || req.Dest == origin) return false;
            if (TravelRules.OneCarRegion(req.Dest) && _fleet.AssignedTo(req.Dest) != VehicleIds.None) return false;
            return Carriable(req.Car, slot, origin, regionOf) || StarterCarriable(req.Car, slot, origin);
        }

        // 0.1.2 PROLOGUE: the original intro (IntroHouse, CurrentLocation -1) ends with the player walking out to the city.
        // The original VehiclesManager.InitiateMainCar (IL_0000-0074) then activates SPrefs CurrentCar (firstCar = Ranger) at
        // the arrival region: the starter car is always where the player starts. The fleet placed it in the hideout without a
        // pose while the save was still in the prologue (FLEET_INIT: CurrentLocation -1 is no fleet region), so leaving
        // IntroHouse must hand the never-used starter car over to the destination exactly like a carried car. Only from the
        // intro region, only an unlocked car that was never parked (no pose), not reserved and not held by the other player.
        public bool StarterCarriable(ushort car, byte slot, int origin)
        {
            VehicleRecord r; ParkRecord p;
            if (origin != TravelRules.IntroRegion || car == VehicleIds.None || !_fleet.TryGet(car, out r)) return false;
            if (!r.Unlocked || r.Reserved || r.Region != TravelRules.Hideout || r.Driver != 0 || (r.Holder != 0 && r.Holder != slot)) return false;
            if (_fleet.TryGetPark(car, out p) && p.HasPose) return false;
            return true;
        }

        public bool Carriable(ushort car, byte slot, int origin, Func<byte, int> regionOf)
        {
            VehicleRecord r;
            if (car == VehicleIds.None || VehicleIds.IsStolen(car) || !_fleet.TryGet(car, out r) || !r.Unlocked || r.Reserved) return false;   // a stolen car only leaves through its delivery
            if (origin == Regions.None || r.Region != origin || !TravelRules.IsFleetRegion(origin)) return false;
            if ((r.Holder != 0 && r.Holder != slot) || (r.Driver != 0 && r.Driver != slot)) return false;
            if (r.Driver == slot) return true;   // M4.2.3 rule A: the confirmed driver takes the car, whoever stays behind
            byte other = (byte)(slot == 1 ? 2 : 1);
            return !TravelRules.OneCarRegion(origin) || regionOf(other) != origin;   // rule B: on foot, the region car stays with the player who stays
        }

        // 0.1.12: HeistManager.StartHeist runs on foot at the board in the hideout and the original brings the current car. The
        // requested car, else any garage car nobody sits in; the garage's simulation holder does not matter (the heist needs the car, and
        // the player who stays sees it as every car that is elsewhere).
        public ushort HeistCar(ushort wanted, int origin, int dest)
        {
            if (origin != TravelRules.Hideout || !TravelRules.HeistCarRegion(dest)) return VehicleIds.None;
            if (InGarage(wanted)) return wanted;
            ushort best = VehicleIds.None;
            foreach (var id in _fleet.VehiclesIn(origin)) if (InGarage(id) && (best == VehicleIds.None || id < best)) best = id;
            return best;
        }
        bool InGarage(ushort id)
        {
            VehicleRecord r;
            return id != VehicleIds.None && !VehicleIds.IsStolen(id) && _fleet.TryGet(id, out r) && r.Region == TravelRules.Hideout && r.Unlocked && !r.Reserved && r.Driver == 0 && r.Passenger == 0;
        }

        // M4.2.3 travel intent (host side, for the log and tests). The intent is the host-committed driver lease, which the
        // traveller's instance claims from the original CarController.is_sitting_inside + PlayerScript.current_vehicle and
        // releases on exit; client lease/release proposals share the travel request's ordered id sequence, so the lease seen
        // here is the state at the click. Never inferred from CurrentCar, the holder, region occupancy or a previous driver.
        public static string Intent(VehicleRecord r, byte slot) { return r.Driver == slot ? "driving" : "on foot"; }

        // One serialized decision. 'origin' = the traveller's committed region on the host.
        public TravelGrant Decide(byte slot, uint id, TravelRequest req, int origin, Func<byte, int> regionOf, double now, List<StateEntry> outbox)
        {
            Decisions++;
            Res old;
            if (_res.TryGetValue(slot, out old)) Rollback(old, "superseded by request #" + id, outbox);
            ApplyPose(slot, origin, req, outbox);
            VehicleRecord intentRec; string intent = req.Car != VehicleIds.None && _fleet.TryGet(req.Car, out intentRec) ? Intent(intentRec, slot) : "no car";
            var g = new TravelGrant { Id = id, Dest = req.Dest, Outcome = TravelOutcome.None };
            string why;
            if (!TravelRules.IsFleetRegion(req.Dest)) { g.Outcome = TravelOutcome.Special; why = "special destination (original behaviour)"; }
            else if (!TravelRules.OneCarRegion(req.Dest))
            {
                if (Carriable(req.Car, slot, origin, regionOf)) { Reserve(slot, id, req.Dest, origin, TravelOutcome.Carry, req.Car, now, outbox); g.Outcome = TravelOutcome.Carry; g.Car = req.Car; why = "car stored in the garage"; }
                else if (StarterCarriable(req.Car, slot, origin)) { why = "original prologue starter car stays in the garage"; }
                else why = req.Car == VehicleIds.None ? "no car" : "car #" + req.Car + " not available to carry";
            }
            else
            {
                ushort x = _fleet.AssignedTo(req.Dest);
                VehicleRecord xr;
                if (x != VehicleIds.None && _fleet.TryGet(x, out xr))
                {
                    if (xr.Holder != 0 && xr.Holder != slot) { g.Outcome = TravelOutcome.Join; g.Car = x; why = "destination car held by P" + xr.Holder + (xr.Reserved ? " (reserved)" : ""); }
                    else if (!xr.Unlocked) why = "destination car locked";
                    else { Reserve(slot, id, req.Dest, origin, TravelOutcome.Parked, x, now, outbox); g.Outcome = TravelOutcome.Parked; g.Car = x; why = "destination car parked there"; }
                }
                else if (Carriable(req.Car, slot, origin, regionOf)) { Reserve(slot, id, req.Dest, origin, TravelOutcome.Carry, req.Car, now, outbox); g.Outcome = TravelOutcome.Carry; g.Car = req.Car; why = "empty destination"; }
                else if (HeistCar(req.Car, origin, req.Dest) != VehicleIds.None) { g.Car = HeistCar(req.Car, origin, req.Dest); g.Outcome = TravelOutcome.Carry; Reserve(slot, id, req.Dest, origin, TravelOutcome.Carry, g.Car, now, outbox); why = "getaway car from the garage"; }
                else if (StarterCarriable(req.Car, slot, origin)) { Reserve(slot, id, req.Dest, origin, TravelOutcome.Carry, req.Car, now, outbox); g.Outcome = TravelOutcome.Carry; g.Car = req.Car; why = "original prologue starter car (InitiateMainCar activates CurrentCar at the arrival)"; }
                else why = req.Car == VehicleIds.None ? "empty destination, no car" : "empty destination, car #" + req.Car + " stays (not available to carry)";
            }
            HandOverStaying(slot, origin, g, regionOf, outbox);
            var e = _reg.Commit(StateScope.Player, slot, WorldKeys.TravelGrant, g.ToBytes());
            if (e != null && outbox != null) outbox.Add(e);
            Note("P" + slot + " " + g + " from " + Regions.Name(origin) + " (" + intent + "): " + why);
            return g;
        }

        void ApplyPose(byte slot, int origin, TravelRequest req, List<StateEntry> outbox)
        {
            VehicleRecord r;
            if (!req.Pose.HasPose || req.Car == VehicleIds.None || !_fleet.TryGet(req.Car, out r)) return;
            if (r.Holder != slot || r.Reserved || r.Region != origin || origin == Regions.None) return;   // only the simulating player reports a pose
            var p = req.Pose; p.Region = origin;
            _fleet.SetPark(req.Car, p, outbox);
        }

        // M4.2.2: a car the traveller simulates that stays behind (not carried) while the other player is in that region is
        // handed to the other player at decision time, at the pose the traveller just reported (ApplyPose). Before, it kept
        // its old holder until the traveller's scene unloaded, so the observer saw it frozen (possibly mid-air at a map
        // exit) for seconds and then jump to an older parking pose.
        void HandOverStaying(byte slot, int origin, TravelGrant g, Func<byte, int> regionOf, List<StateEntry> outbox)
        {
            if (origin == Regions.None || !TravelRules.IsFleetRegion(origin)) return;
            byte other = (byte)(slot == 1 ? 2 : 1);
            if (regionOf(other) != origin) return;
            foreach (var id in _fleet.VehiclesIn(origin))
            {
                VehicleRecord r;
                if (!_fleet.TryGet(id, out r) || r.Reserved || r.Holder != slot || !r.Unlocked) continue;
                if (g.Outcome == TravelOutcome.Carry && g.Car == id) continue;
                r.Holder = other; r.Driver = 0; r.Flags &= ~VehicleFlags.EngineOn;
                if (_fleet.Set(id, r, outbox)) Note("car#" + id + " stays in " + Regions.Name(origin) + ": now simulated by P" + other + " (P" + slot + " leaves)");
            }
        }

        void Reserve(byte slot, uint id, int dest, int origin, TravelOutcome o, ushort car, double now, List<StateEntry> outbox)
        {
            VehicleRecord r;
            if (!_fleet.TryGet(car, out r)) return;
            _res[slot] = new Res { Slot = slot, Id = id, Dest = dest, Origin = origin, Outcome = o, Car = car, PrevRegion = r.Region, At = now };
            r.Region = dest; r.Holder = slot; r.Driver = 0; r.Flags = (r.Flags | VehicleFlags.Reserved) & ~VehicleFlags.EngineOn;
            _fleet.Set(car, r, outbox);
        }

        // Committed region for persistence: a car reserved by a travel in progress is stored where it was before.
        public int CommittedRegion(ushort car, int recordRegion)
        {
            foreach (var r in _res.Values) if (r.Car == car && r.Outcome == TravelOutcome.Carry) return r.PrevRegion;
            return recordRegion;
        }

        public bool OnPlayerRegion(byte slot, int region, List<StateEntry> outbox)
        {
            Res r;
            if (!_res.TryGetValue(slot, out r)) return false;
            if (region == Regions.None) { r.Departed = true; return false; }
            if (region == r.Dest) { Commit(r, outbox); return true; }
            if (r.Departed) { Rollback(r, "arrived in " + Regions.Name(region) + " instead of " + Regions.Name(r.Dest), outbox); return true; }
            return false;   // still in the origin, the reload has not started yet
        }

        void Commit(Res r, List<StateEntry> outbox)
        {
            _res.Remove(r.Slot);
            VehicleRecord v;
            if (_fleet.TryGet(r.Car, out v) && v.Reserved) { v.Flags &= ~VehicleFlags.Reserved; _fleet.Set(r.Car, v, outbox); }
            Commits++;
            Note("P" + r.Slot + " arrived in " + Regions.Name(r.Dest) + ": reservation #" + r.Id + " committed (" + r.Outcome + " car#" + r.Car + ")");
            if (Finished != null) Finished(r.Slot, r.Id, true);
        }

        void Rollback(Res r, string why, List<StateEntry> outbox)
        {
            _res.Remove(r.Slot);
            VehicleRecord v;
            if (_fleet.TryGet(r.Car, out v) && v.Reserved && v.Holder == r.Slot)
            {
                if (r.Outcome == TravelOutcome.Carry) v.Region = r.PrevRegion;
                v.Holder = 0; v.Driver = 0; v.Flags &= ~(VehicleFlags.Reserved | VehicleFlags.EngineOn);
                _fleet.Set(r.Car, v, outbox);
            }
            Rollbacks++;
            Note("P" + r.Slot + " reservation #" + r.Id + " rolled back (" + why + "): car#" + r.Car + " stays in " + Regions.Name(r.Outcome == TravelOutcome.Carry ? r.PrevRegion : r.Dest));
            if (Finished != null) Finished(r.Slot, r.Id, false);
        }

        public ProposalCode Cancel(byte slot, uint id, List<StateEntry> outbox)
        {
            Res r;
            if (!_res.TryGetValue(slot, out r) || r.Id != id) return ProposalCode.Unchanged;
            Rollback(r, "cancelled by the traveller", outbox);
            return ProposalCode.Accepted;
        }

        public bool Abort(byte slot, string why, List<StateEntry> outbox)
        {
            Res r;
            if (!_res.TryGetValue(slot, out r)) return false;
            Rollback(r, why, outbox);
            return true;
        }

        public int Expire(double now, List<StateEntry> outbox)
        {
            List<Res> old = null;
            foreach (var r in _res.Values) if (now - r.At > TravelRules.ReservationTimeout) (old ?? (old = new List<Res>())).Add(r);
            if (old == null) return 0;
            foreach (var r in old) Rollback(r, "no arrival within " + TravelRules.ReservationTimeout + " s", outbox);
            return old.Count;
        }
    }

    // ======================================================================== M4.3 Phase B joint travel
    // One host-coordinated journey of one car with its driver and its seated passenger. The driver's original travel click
    // is decided by the TravelDesk as a normal Carry (the driver's path is unchanged); the host then records the joint trip
    // (registry "jointTrip", Session scope, arg 0). The passenger's instance starts its OWN original GameManager.Select<Dest>
    // once the host has seen the driver leave the origin (phase Travelling), so a driver travel that is cancelled before
    // departure never moves the passenger. Each instance loads at its own speed; the passenger is re-seated only when the
    // car is live at the destination (driver arrived, seated, simulating it). The passenger seat stays assigned on the host
    // through the scene loads (an unloaded scene is not an exit). Scene loads are not atomic across two processes: the trip
    // is a recoverable logical transaction - rollback before the passenger departs, forward recovery (arrive on foot)
    // after it. Invariants: one car identity, at most one driver, at most one passenger, no seat in a region nobody is in,
    // no trip blocked forever (timeouts), terminal phases are never left (stale ids/messages cannot resurrect a trip).
    public enum JointPhase : byte { None = 0, Authorized = 1, Travelling = 2, Arrived = 3, Committed = 4, Cancelled = 5, Failed = 6 }

    [Flags]
    public enum JointProgress : byte { None = 0, DriverLeft = 1, PassengerLeft = 2, DriverArrived = 4, PassengerArrived = 8, PassengerSeated = 16 }

    // Registry value, 18 bytes, host-committed only.
    public struct JointTrip
    {
        public uint Id;              // host-unique per host session (registry epoch)
        public ushort Car;
        public byte Driver, Passenger;
        public int Origin, Dest;
        public JointPhase Phase;
        public JointProgress Progress;
        public const int WireSize = 18;

        public bool Active { get { return Phase == JointPhase.Authorized || Phase == JointPhase.Travelling || Phase == JointPhase.Arrived; } }
        public bool Terminal { get { return Phase == JointPhase.Committed || Phase == JointPhase.Cancelled || Phase == JointPhase.Failed; } }
        public bool Has(JointProgress p) { return (Progress & p) == p; }
        public bool Involves(byte slot) { return slot != 0 && (slot == Driver || slot == Passenger); }

        public byte[] ToBytes()
        {
            var w = new NetDataWriter();
            w.Put(Id); w.Put(Car); w.Put(Driver); w.Put(Passenger); w.Put(Origin); w.Put(Dest); w.Put((byte)Phase); w.Put((byte)Progress);
            return w.CopyData();
        }

        public static bool TryParse(byte[] b, out JointTrip t)
        {
            t = default(JointTrip);
            if (b == null || b.Length != WireSize) return false;
            t.Id = BitConverter.ToUInt32(b, 0); t.Car = BitConverter.ToUInt16(b, 4); t.Driver = b[6]; t.Passenger = b[7];
            t.Origin = BitConverter.ToInt32(b, 8); t.Dest = BitConverter.ToInt32(b, 12); t.Phase = (JointPhase)b[16]; t.Progress = (JointProgress)b[17];
            return t.Id != 0 && t.Car != VehicleIds.None && t.Driver >= 1 && t.Driver <= 2 && t.Passenger >= 1 && t.Passenger <= 2 && t.Driver != t.Passenger
                && TravelRules.IsFleetRegion(t.Origin) && TravelRules.IsFleetRegion(t.Dest) && t.Origin != t.Dest
                && t.Phase != JointPhase.None && (byte)t.Phase <= (byte)JointPhase.Failed && ((byte)t.Progress & 0xE0) == 0;
        }

        public override string ToString()
        {
            return "trip#" + Id + " car#" + Car + " P" + Driver + " drives, P" + Passenger + " rides, " + Regions.Name(Origin) + " -> " + Regions.Name(Dest) + " " + Phase + " (" + Progress + ")";
        }
    }

    public enum JointStep : byte
    {
        None = 0,      // not a passenger of an active trip: normal behaviour
        Hold = 1,      // seated in the origin, waiting for the driver to leave: keep seat + car presentation, freeze exit
        Depart = 2,    // start the original Select<Dest> of this instance (once per trip id)
        Wait = 3,      // loading / arrived: on-foot player kept frozen until the car is live at the destination
        Seat = 4,      // ready: re-seat in the passenger seat (once), confirm to the host
        Recover = 5    // forward recovery: complete on-foot player at the destination (seat released by the host)
    }

    public static class JointRules
    {
        public const double TripTimeout = 150;        // whole journey (both loads), below TravelRules.ReservationTimeout
        public const double ArrivedTimeout = 30;      // both at the destination but the passenger not re-seated
        public const double PassengerWaitSeconds = 40; // passenger side: arrived, car never became ready
        public const double DepartStuckSeconds = 20;  // passenger side: Select invoked but the scene did not change

        // Passenger-side decision (pure). departed = this instance already started its Select for t.Id.
        public static JointStep Passenger(bool hasTrip, JointTrip t, byte me, int region, bool seatedInTripCar, bool departed, bool ready, bool timedOut)
        {
            if (!hasTrip || t.Passenger != me || me == 0) return departed ? JointStep.Recover : JointStep.None;
            if (!departed)
            {
                if (!t.Active || region != t.Origin || !seatedInTripCar) return JointStep.None;   // in-origin failures: normal seat rules
                return t.Has(JointProgress.DriverLeft) ? JointStep.Depart : JointStep.Hold;
            }
            if (region == Regions.None) return t.Terminal && t.Phase != JointPhase.Committed && timedOut ? JointStep.Recover : JointStep.Wait;
            if (region != t.Dest) return region == t.Origin && !timedOut ? JointStep.Wait : JointStep.Recover;   // origin: scene not unloaded yet
            if (t.Phase == JointPhase.Cancelled || t.Phase == JointPhase.Failed) return JointStep.Recover;
            if (!TravelRules.SeatsOnArrival(t.Dest)) return JointStep.Recover;                   // hideout/Verwood/Auto Shop: the original arrives on foot
            if (timedOut) return JointStep.Recover;
            return ready ? JointStep.Seat : JointStep.Wait;
        }

        // The car is live at the destination exactly as the host records it: driver arrived, seated and simulating it, the
        // passenger seat still assigned to this player, the local original object presented (observed) with its seat anchor,
        // and a pose from the driver received after this instance arrived.
        public static bool ReadyToSeat(VehicleRecord r, JointTrip t, byte me, int region, bool carPresented, bool anchor, bool freshPose)
        {
            return region == t.Dest && r.Region == t.Dest && !r.Reserved && r.Unlocked && r.Passenger == me && !r.PassengerPending
                && r.Holder == t.Driver && r.Driver == t.Driver && carPresented && anchor && freshPose;
        }
    }

    // Host-side joint trip bookkeeping (pure, host main thread, one trip at a time: there are two players).
    public sealed class JointTravel
    {
        readonly StateRegistry _reg;
        readonly FleetBook _fleet;
        readonly List<string> _notes;
        JointTrip _t; bool _has;
        uint _reqId;   // the driver's travel request (TravelDesk reservation id) this trip belongs to
        double _began, _arrivedAt, _travelAt;
        uint _nextId;
        public long Started, Committed, Cancelled, Failed, Refused;
        public double LastDuration = -1;

        public JointTravel(StateRegistry reg, FleetBook fleet, List<string> notes) { _reg = reg; _fleet = fleet; _notes = notes; }

        void Note(string n) { if (_notes != null && _notes.Count < 32) _notes.Add(n); }
        public bool Active { get { return _has && _t.Active; } }
        public JointTrip Current { get { return _t; } }
        public bool Blocks(byte slot) { return Active && _t.Involves(slot); }

        // The passenger seat of the trip car stays assigned while that passenger loads (region None) or is at the destination.
        public bool KeepsSeat(byte slot) { return Active && slot == _t.Passenger; }

        void Commit(List<StateEntry> outbox)
        {
            var e = _reg.Commit(StateScope.Session, 0, WorldKeys.JointTrip, _t.ToBytes());
            if (e != null && outbox != null) outbox.Add(e);
        }

        public JointTrip Begin(ushort car, byte driver, byte passenger, int origin, int dest, uint requestId, double now, List<StateEntry> outbox)
        {
            _reqId = requestId;
            _t = new JointTrip { Id = ++_nextId, Car = car, Driver = driver, Passenger = passenger, Origin = origin, Dest = dest, Phase = JointPhase.Authorized };
            _has = true; _began = now; _arrivedAt = -1; _travelAt = -1;
            Started++;
            Commit(outbox);
            Note("JOINT " + _t + ": authorized (passenger departs when the driver leaves " + Regions.Name(origin) + ")");
            return _t;
        }

        void End(JointPhase phase, string why, double now, List<StateEntry> outbox)
        {
            if (!Active) return;
            bool releaseSeat = phase != JointPhase.Committed || !TravelRules.SeatsOnArrival(_t.Dest);
            _t.Phase = phase;
            if (phase == JointPhase.Committed) { Committed++; LastDuration = now - _began; }
            else if (phase == JointPhase.Cancelled) Cancelled++;
            else Failed++;
            if (releaseSeat)
            {
                VehicleRecord r;
                if (_fleet.TryGet(_t.Car, out r) && r.Passenger == _t.Passenger) _fleet.ReleasePassenger(_t.Car, _t.Passenger, outbox);
            }
            Commit(outbox);
            Note("JOINT trip#" + _t.Id + " " + phase + " after " + (now - _began).ToString("0.0") + " s (" + why + ")" + (releaseSeat ? ": passenger seat released" : ": P" + _t.Passenger + " seated in car#" + _t.Car));
        }

        void Mark(JointProgress p) { _t.Progress |= p; }

        void Advance(double now, List<StateEntry> outbox)
        {
            var before = _t.Phase;
            if (_t.Phase == JointPhase.Authorized && _t.Has(JointProgress.DriverLeft)) { _t.Phase = JointPhase.Travelling; _travelAt = now; }
            if (_t.Phase == JointPhase.Travelling && _t.Has(JointProgress.DriverArrived | JointProgress.PassengerArrived)) { _t.Phase = JointPhase.Arrived; _arrivedAt = now; }
            if (_t.Phase == JointPhase.Arrived)
            {
                if (!TravelRules.SeatsOnArrival(_t.Dest)) { End(JointPhase.Committed, "both arrived; original arrival on foot at " + Regions.Name(_t.Dest), now, outbox); return; }
                if (_t.Has(JointProgress.PassengerSeated)) { End(JointPhase.Committed, "both arrived, passenger re-seated", now, outbox); return; }
            }
            if (_t.Phase != before) Note("JOINT trip#" + _t.Id + " " + before + " -> " + _t.Phase + " at " + (now - _began).ToString("0.0") + " s (" + _t.Progress + ")");
        }

        // Called from WorldHost.SetPlayerRegion before any seat release for that region change.
        public void OnRegion(byte slot, int region, double now, List<StateEntry> outbox)
        {
            if (!Active || !_t.Involves(slot)) return;
            bool driver = slot == _t.Driver;
            var left = driver ? JointProgress.DriverLeft : JointProgress.PassengerLeft;
            var arrived = driver ? JointProgress.DriverArrived : JointProgress.PassengerArrived;
            if (region == _t.Origin)
            {
                if (_t.Has(left)) End(JointPhase.Failed, "P" + slot + " returned to " + Regions.Name(region), now, outbox);
                return;
            }
            if (region == Regions.None)
            {
                // the passenger departs only after the driver left: an earlier unload (main menu, quit) is not this journey
                if (!driver && !_t.Has(JointProgress.DriverLeft)) { End(JointPhase.Cancelled, "P" + slot + " left before the driver departed", now, outbox); return; }
                Mark(left); Advance(now, outbox); if (Active) Commit(outbox); return;
            }
            if (region == _t.Dest) { Mark(left | arrived); Advance(now, outbox); if (Active) Commit(outbox); return; }
            End(JointPhase.Failed, "P" + slot + " arrived in " + Regions.Name(region) + " instead of " + Regions.Name(_t.Dest), now, outbox);
        }

        // The driver's TravelDesk reservation ended: a rollback (cancel, timeout, disconnect, wrong region) ends the trip.
        public void OnReservationEnded(byte slot, uint requestId, bool committed, double now, List<StateEntry> outbox)
        {
            if (!Active || slot != _t.Driver || committed || requestId != _reqId) return;   // an older, superseded reservation is not this trip
            End(_t.Has(JointProgress.PassengerLeft) ? JointPhase.Failed : JointPhase.Cancelled, "the driver's travel reservation was rolled back", now, outbox);
        }

        public void OnPassengerConfirmed(byte slot, double now, List<StateEntry> outbox)
        {
            if (!Active || slot != _t.Passenger || !_t.Has(JointProgress.PassengerArrived)) return;
            Mark(JointProgress.PassengerSeated);
            Advance(now, outbox);
            if (Active) Commit(outbox);
        }

        // A seat release by the passenger always wins (it raced the decision, or its instance gave up waiting).
        public void OnPassengerReleased(byte slot, double now, List<StateEntry> outbox)
        {
            if (!Active || slot != _t.Passenger) return;
            End(_t.Has(JointProgress.PassengerLeft) ? JointPhase.Failed : JointPhase.Cancelled, "the passenger left the seat", now, outbox);
        }

        public void Abort(string why, double now, List<StateEntry> outbox)
        {
            if (!Active) return;
            End(_t.Has(JointProgress.PassengerLeft) ? JointPhase.Failed : JointPhase.Cancelled, why, now, outbox);
        }

        public void OnDisconnect(byte slot, double now, List<StateEntry> outbox)
        {
            if (!Active || !_t.Involves(slot)) return;
            bool beforeDeparture = !_t.Has(JointProgress.PassengerLeft) && slot == _t.Passenger;
            End(beforeDeparture ? JointPhase.Cancelled : JointPhase.Failed, "P" + slot + " disconnected", now, outbox);
        }

        public bool Tick(double now, List<StateEntry> outbox)
        {
            if (!Active) return false;
            if (now - _began > JointRules.TripTimeout) { End(JointPhase.Failed, "no arrival within " + JointRules.TripTimeout + " s", now, outbox); return true; }
            if (_t.Phase == JointPhase.Arrived && _arrivedAt >= 0 && now - _arrivedAt > JointRules.ArrivedTimeout) { End(JointPhase.Failed, "passenger not re-seated within " + JointRules.ArrivedTimeout + " s of arrival", now, outbox); return true; }
            return false;
        }
    }

    // Client-side state of one held travel click (pure). The menu stays open, nothing is saved or loaded while pending.
    public enum GateAction { Ignore, Resume, Denied, CancelLate }

    public sealed class TravelGate
    {
        public double ResultTimeout = 15;    // failsafe only: the reliable channel delivers the result while connected
        public uint PendingId { get; private set; }
        public int PendingDest { get; private set; }
        uint _abandoned;
        double _at;

        public bool Pending { get { return PendingId != 0; } }

        public bool Begin(uint id, int dest, double now)
        {
            if (Pending || id == 0) return false;
            PendingId = id; PendingDest = dest; _at = now;
            return true;
        }

        public GateAction OnResult(uint id, bool accepted)
        {
            if (id != 0 && id == PendingId) { PendingId = 0; return accepted ? GateAction.Resume : GateAction.Denied; }
            if (id != 0 && id == _abandoned) { _abandoned = 0; return accepted ? GateAction.CancelLate : GateAction.Ignore; }
            return GateAction.Ignore;
        }

        public bool CheckTimeout(double now)
        {
            if (!Pending || now - _at <= ResultTimeout) return false;
            Abandon();
            return true;
        }

        // Gives up the pending click locally (timeout, menu closed, scene change); a late acceptance must be cancelled.
        public uint Abandon()
        {
            uint id = PendingId;
            if (id != 0) _abandoned = id;
            PendingId = 0;
            return id;
        }
    }

    // One-shot continuation guard for resuming an intercepted original method exactly once.
    public sealed class OneShot
    {
        object _armed;
        public bool Armed { get { return _armed != null; } }
        public void Arm(object key) { _armed = key; }
        public void Disarm() { _armed = null; }
        public bool TryConsume(object key)
        {
            if (_armed == null || !_armed.Equals(key)) return false;
            _armed = null;
            return true;
        }
    }

    // ---- persistent fleet record (host only) ----
    public sealed class FleetSaveCar
    {
        public ushort Id; public byte Kind; public bool Unlocked; public int Region; public ParkRecord Park;
    }

    public sealed class FleetSave
    {
        public const int Version = 2;   // v2 (0.1.2): + save-history id after SavedUtcTicks; v1 files stay readable
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("TS2MPFLT");
        public int Profile;          // PlayerPrefs "Profile" (InitializePrefs.Reinitialize: 0 -> saveData.thief, 1..4 -> saveData2..5)
        public int Story;            // SPrefs "Story" when written
        public int DayIndex;         // GameManager.currentWeek * 7 + currentDayInt when written
        public long SavedUtcTicks;
        public int HistoryId;        // host SPrefs "TS2MP_P2History" when written (0 = unknown / v1 file)
        public readonly List<FleetSaveCar> Cars = new List<FleetSaveCar>();

        public byte[] Serialize()
        {
            var w = new NetDataWriter();
            w.Put(Magic); w.Put((ushort)Version); w.Put(Profile); w.Put(Story); w.Put(DayIndex); w.Put(SavedUtcTicks); w.Put(HistoryId);
            w.Put((byte)Cars.Count);
            foreach (var c in Cars) { w.Put(c.Id); w.Put(c.Kind); w.Put(c.Unlocked); w.Put(c.Region); c.Park.Write(w); }
            var body = w.CopyData();
            var all = new byte[body.Length + 4];
            Buffer.BlockCopy(body, 0, all, 0, body.Length);
            Buffer.BlockCopy(BitConverter.GetBytes(Fnv(body, body.Length)), 0, all, body.Length, 4);
            return all;
        }

        static uint Fnv(byte[] b, int n) { uint h = 2166136261; for (int i = 0; i < n; i++) { h ^= b[i]; h *= 16777619; } return h; }

        public static bool TryParse(byte[] b, out FleetSave s, out string error)
        {
            s = null; error = null;
            const int header = 8 + 2 + 4 + 4 + 4 + 8 + 1;
            if (b == null || b.Length < header + 4) { error = "too short"; return false; }
            if (BitConverter.ToUInt32(b, b.Length - 4) != Fnv(b, b.Length - 4)) { error = "checksum mismatch"; return false; }
            for (int i = 0; i < 8; i++) if (b[i] != Magic[i]) { error = "bad magic"; return false; }
            var r = new NetDataReader(b, 8, b.Length - 4);
            ushort ver = r.GetUShort();
            if (ver != 1 && ver != Version) { error = "unsupported version " + ver; return false; }
            var x = new FleetSave { Profile = r.GetInt(), Story = r.GetInt(), DayIndex = r.GetInt(), SavedUtcTicks = r.GetLong() };
            if (ver >= 2) { if (r.AvailableBytes < 5) { error = "too short"; return false; } x.HistoryId = r.GetInt(); }
            int n = r.GetByte();
            if (n > FleetBook.MaxVehicles || r.AvailableBytes != n * (2 + 1 + 1 + 4 + ParkRecord.WireSize)) { error = "bad vehicle count/length"; return false; }
            var seen = new HashSet<ushort>();
            var oneCar = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                var c = new FleetSaveCar { Id = r.GetUShort(), Kind = r.GetByte(), Unlocked = r.GetBool(), Region = r.GetInt() };
                if (!ParkRecord.TryRead(r, out c.Park)) { error = "invalid parking record"; return false; }
                if (c.Id == VehicleIds.None || VehicleIds.ToCarNr(c.Id) != c.Kind || !seen.Add(c.Id)) { error = "invalid or duplicate vehicle id"; return false; }
                if (c.Region != Regions.None && !Regions.IsKnown(c.Region)) { error = "unknown region " + c.Region; return false; }
                if (TravelRules.OneCarRegion(c.Region) && !oneCar.Add(c.Region)) { error = "two cars in " + Regions.Name(c.Region); return false; }
                x.Cars.Add(c);
            }
            s = x;
            return true;
        }

        // Heuristic guard against applying a fleet record to a different game history in the same profile slot (new game
        // or an older backup restored): the game's Story and day counter only grow during play.
        public string StaleReason(int profile, int story, int dayIndex)
        {
            if (profile != Profile) return "profile " + Profile + " != " + profile;
            if (story < Story) return "save story " + story + " < recorded " + Story;
            if (dayIndex + 1 < DayIndex) return "save day " + dayIndex + " < recorded " + DayIndex;
            return null;
        }

        // 0.1.2: + the loaded save's location and save-history id. A save still in the original prologue (IntroHouse,
        // CurrentLocation -1) cannot own a fleet record: no car has moved yet in that history, and the starter car must come
        // from the original rule (new game in a slot whose old record had parked the Ranger in the hideout = the reported
        // missing starter car). A record written for another save history (TS2MP_P2History) is stale as well; a v1 record or
        // a record without an id falls back to the story / day heuristic above.
        public string StaleReason(int profile, int story, int dayIndex, int location, int saveHistoryId)
        {
            if (location == TravelRules.IntroRegion) return "save is in the original prologue (IntroHouse): no fleet history yet";
            if (HistoryId != 0 && saveHistoryId != HistoryId) return "save history " + saveHistoryId + " != recorded " + HistoryId;
            return StaleReason(profile, story, dayIndex);
        }
    }

    public sealed class FleetStore
    {
        public readonly string Path;
        public FleetStore(string dir, int profile) { Path = System.IO.Path.Combine(dir, "fleet-" + profile + ".dat"); }
        public FleetStore(string fullPath) { Path = fullPath; }   // M4.3.3: same atomic write/quarantine for other host files (p2inv)

        // Main file, else the previous version kept by the atomic replace (crash during a write / corrupted file).
        public bool TryLoad(out FleetSave s, out string info)
        {
            s = null; info = null;
            string err1 = "missing", err2 = "missing";
            if (File.Exists(Path) && FleetSave.TryParse(File.ReadAllBytes(Path), out s, out err1)) { info = "loaded"; return true; }
            var bak = Path + ".bak";
            if (File.Exists(bak) && FleetSave.TryParse(File.ReadAllBytes(bak), out s, out err2)) { info = "main file " + err1 + ", loaded backup"; return true; }
            info = File.Exists(Path) || File.Exists(bak) ? "unusable (main: " + err1 + ", backup: " + err2 + ")" : "missing";
            return false;
        }

        // temp file + flush + atomic replace (previous version kept as .bak)
        public void WriteAtomic(byte[] data)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            var tmp = Path + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { f.Write(data, 0, data.Length); f.Flush(true); }
            if (File.Exists(Path)) File.Replace(tmp, Path, Path + ".bak", true);
            else File.Move(tmp, Path);
        }

        // Keeps an unusable/stale record for inspection instead of deleting it.
        public string Quarantine(string tag)
        {
            if (!File.Exists(Path)) return null;
            var dst = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path), System.IO.Path.GetFileNameWithoutExtension(Path) + "." + tag + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".dat");
            File.Move(Path, dst);
            if (File.Exists(Path + ".bak")) File.Delete(Path + ".bak");
            return dst;
        }
    }

    // Coalescing background writer: the main thread hands over a byte[]; at most one write runs at a time and only the
    // newest pending payload is written. Flush() waits (shutdown only).
    public sealed class FleetWriter
    {
        readonly FleetStore _store;
        readonly object _lock = new object();
        byte[] _pending; bool _running;
        public long Writes, Failures;
        public string LastError;
        public FleetWriter(FleetStore store) { _store = store; }

        public void Queue(byte[] data)
        {
            lock (_lock) { _pending = data; if (_running) return; _running = true; }
            ThreadPool.QueueUserWorkItem(Work);
        }

        void Work(object state)
        {
            while (true)
            {
                byte[] d;
                lock (_lock) { d = _pending; _pending = null; if (d == null) { _running = false; Monitor.PulseAll(_lock); return; } }
                try { _store.WriteAtomic(d); Interlocked.Increment(ref Writes); }
                catch (Exception ex) { Interlocked.Increment(ref Failures); LastError = ex.Message; }
            }
        }

        public bool Flush(int timeoutMs)
        {
            lock (_lock) { while (_running) if (!Monitor.Wait(_lock, timeoutMs)) return false; }
            return true;
        }
    }

    // When a held car's parking record is committed (host): state flags change -> at once (the moment it stops /
    // the engine goes off), otherwise at most every MinInterval and only after a real change. Bounded registry traffic
    // while driving, a fresh pose for takeover/persistence once parked. Pure.
    public sealed class ParkPolicy
    {
        public double MinInterval = 2.0;
        public float MoveEpsilon = 0.5f, AngleEpsilon = 5f, FuelEpsilon = 0.5f;
        double _last = -1; Vec3 _pos; Quat _rot; float _fuel; byte _flags; bool _has;

        public bool ShouldCommit(double now, Vec3 pos, Quat rot, float fuel, byte flags)
        {
            bool flagChange = !_has || flags != _flags;
            bool changed = !_has || Vec3.Distance(pos, _pos) > MoveEpsilon || Quat.AngleDegrees(rot, _rot) > AngleEpsilon || Math.Abs(fuel - _fuel) > FuelEpsilon;
            if (!flagChange && (!changed || now - _last < MinInterval)) return false;
            _last = now; _pos = pos; _rot = rot; _fuel = fuel; _flags = flags; _has = true;
            return true;
        }

        public void Reset() { _has = false; _last = -1; }
    }

    // Candidate positions around an anchor for safe player placement (pure; the plugin applies the Unity checks).
    // M5 hotfix: when an on-foot player counts as lost below the map (VehicleSync.FallGuard). Conservative: no legitimate
    // movement in TS2 keeps a player airborne for 3 s while 60 m below where it last stood; without a grounded reference
    // only far below every map. Bounded recoveries prevent a teleport loop.
    public static class FallRules
    {
        public const double MinAirSeconds = 3.0, MinInterval = 10.0;
        public const float MaxDrop = 60f, AbsoluteFloor = -500f;
        public const int MaxPerRegion = 3;

        public static bool IsLost(double airborneSeconds, float feetY, bool hasSafe, float safeY)
        {
            if (float.IsNaN(feetY) || float.IsInfinity(feetY)) return true;
            if (airborneSeconds < MinAirSeconds) return false;
            return hasSafe ? feetY < safeY - MaxDrop : feetY < AbsoluteFloor;
        }

        public static bool MayRecover(int recoveriesThisRegion, double sinceLastRecovery)
        {
            return recoveriesThisRegion < MaxPerRegion && sinceLastRecovery >= MinInterval;
        }
    }

    public static class SpawnPlanner
    {
        public static readonly float[] Radii = { 2.0f, 3.0f, 4.5f };
        public const int Angles = 8;

        public static void Ring(Vec3 anchor, float startDeg, List<Vec3> output)
        {
            foreach (var rad in Radii)
                for (int i = 0; i < Angles; i++)
                {
                    double a = (startDeg + i * 360.0 / Angles) * Math.PI / 180.0;
                    output.Add(new Vec3(anchor.X + (float)(Math.Sin(a) * rad), anchor.Y, anchor.Z + (float)(Math.Cos(a) * rad)));
                }
        }

        public static int Choose(List<Vec3> candidates, Func<Vec3, bool> safe)
        {
            for (int i = 0; i < candidates.Count; i++) if (safe(candidates[i])) return i;
            return -1;
        }
    }
    // Where a player who arrives without a driver's seat is placed, best first.
    public enum ArrivalAnchor : byte { OriginalSpawn = 1, RegionCar = 2, LeavePoint = 3, Teammate = 4 }
    public static class ArrivalOrder
    {
        // 0.1.10 tried the teammate first: Player 1 landed beside Player 2 on a victim's property (seen there 2.6 s later: a star)
        // although the region car stood elsewhere. Now the original arrival comes first, the teammate is the last resort.
        public static void Fill(List<ArrivalAnchor> o, bool fixedSpawn, bool car, bool leave, bool mate)
        {
            o.Clear();
            if (fixedSpawn) o.Add(ArrivalAnchor.OriginalSpawn);
            if (car) o.Add(ArrivalAnchor.RegionCar);
            if (leave) o.Add(ArrivalAnchor.LeavePoint);
            if (mate) o.Add(ArrivalAnchor.Teammate);
        }
        // a car being driven is no place to stand; parked with somebody in it is
        public static bool CarUsable(bool poseKnown, bool driven, float speed) { return poseKnown && !(driven && speed > 1f); }
        // both players arriving together start on opposite sides of the car
        public static float StartAngle(byte slot) { return slot == 2 ? 0f : 180f; }
    }
    // V1.4: hideout parking layout of the original car objects (pure). The hideout is the one region where both player cars
    // can be present. The original VehiclesManager.InitiateMainCar + GameManager.Start put THIS save's CurrentCar at
    // GameManager.SpawnHideoutCar and the other car at VehiclesManager.secondCarHideoutPos - each PC from its own CurrentCar,
    // so the two PCs disagreed which car stands where (host: Ranger proxy at the main spot, Player 2: Shadowhawk there; the
    // Shadowhawk then followed Player 2's pose onto the host's Ranger proxy). The layout is derived only from shared data
    // (vehicle identity, committed hideout poses, the settled poses of cars that are physically here), never from CurrentCar:
    //   1. Fixed cars keep their pose and are obstacles: a car being driven / moving, a Real car already arranged in this
    //      scene, an observed car (ParkedOther) that follows its holder (snapshots or a committed hideout pose).
    //   2. Arrangeable cars that are physically here (a Real car of this instance on arrival, an observed car without any
    //      pose yet), lowest id first: its committed hideout pose if clear, else (V1.4.1) the main spot SpawnHideoutCar for
    //      whichever car arrives first (Ranger or Shadowhawk), else secondCarHideoutPos, else where it stands. (V1.4 used an
    //      identity spot here - Ranger main, others second.)
    //   3. Travel proxies (AwayProxy, the car itself is elsewhere), lowest id first: identity spot if clear, else the other
    //      spot, else where it stands. Recomputed when the obstacles change, always the same function of them -> both PCs
    //      show the proxy at the same spot; its car's record / park pose are never written.
    // "Clear" = horizontal distance >= Clearance to every car placed before (the original spots are ~12 m apart).
    public enum LayoutRole : byte { Fixed = 0, Arrange = 1, Proxy = 2 }
    public enum LayoutChoice : byte { Keep = 0, Pose = 1, MainSpot = 2, SecondSpot = 3 }

    public struct LayoutCar
    {
        public ushort Id; public LayoutRole Role;
        public Vec3 Pos;                       // where the object stands now
        public bool HasPose; public Vec3 Pose; // committed hideout pose (ParkRecord.Region == hideout)
    }

    public struct LayoutResult
    {
        public ushort Id; public LayoutChoice Choice; public Vec3 Target; public bool Overlapped;   // Overlapped: its current place collided
        public bool Moves(Vec3 from) { return Choice != LayoutChoice.Keep && Vec3.HorizontalDistance(from, Target) > HideoutLayout.MoveEpsilon; }
    }

    public static class HideoutLayout
    {
        public const float Clearance = 3.5f, MoveEpsilon = 0.5f;
        public const ushort MainSpotOwner = 1;   // VehicleIds.FromCarNr(0) = Ranger (firstCar): the original's default current car

        public static bool IdentityMain(ushort id) { return id == MainSpotOwner; }

        static bool Clear(Vec3 p, List<Vec3> taken) { for (int i = 0; i < taken.Count; i++) if (Vec3.HorizontalDistance(p, taken[i]) < Clearance) return false; return true; }

        public static LayoutResult[] Plan(IList<LayoutCar> cars, Vec3 main, Vec3 second) { return Plan(cars, main, second, false); }

        // holdProxies (V1.4.1): a car in the hideout is moving (driven, not an obstacle yet) -> proxies keep their place until it
        // settled, so a proxy never jumps around while someone drives off / past; the next pass after it stopped decides.
        public static LayoutResult[] Plan(IList<LayoutCar> cars, Vec3 main, Vec3 second, bool holdProxies)
        {
            var res = new LayoutResult[cars.Count];
            var taken = new List<Vec3>();
            for (int i = 0; i < cars.Count; i++)
            {
                res[i] = new LayoutResult { Id = cars[i].Id, Choice = LayoutChoice.Keep, Target = cars[i].Pos };
                if (cars[i].Role == LayoutRole.Fixed) taken.Add(cars[i].Pos);
            }
            foreach (var role in new[] { LayoutRole.Arrange, LayoutRole.Proxy })
            {
                var order = new List<int>();
                for (int i = 0; i < cars.Count; i++) if (cars[i].Role == role) order.Add(i);
                // V1.4.1: an arrangeable car with a committed hideout pose (settled earlier, e.g. the observed car of the first arrival on
                // a PC that just loaded) claims its place before cars without one; then lowest id first
                order.Sort((a, b) => { int pa = cars[a].HasPose ? 0 : 1, pb = cars[b].HasPose ? 0 : 1; return pa != pb ? pa.CompareTo(pb) : cars[a].Id.CompareTo(cars[b].Id); });
                foreach (int i in order)
                {
                    var c = cars[i];
                    res[i].Overlapped = !Clear(c.Pos, taken);
                    if (role == LayoutRole.Proxy && holdProxies) { taken.Add(c.Pos); continue; }
                    bool idMain = role == LayoutRole.Arrange || IdentityMain(c.Id);   // V1.4.1: a real car arriving takes the main spot first; proxies keep their identity preference and yield
                    Vec3 first = idMain ? main : second, other = idMain ? second : main;
                    LayoutChoice fc = idMain ? LayoutChoice.MainSpot : LayoutChoice.SecondSpot, oc = idMain ? LayoutChoice.SecondSpot : LayoutChoice.MainSpot;
                    if (role == LayoutRole.Arrange && c.HasPose && Clear(c.Pose, taken)) { res[i].Choice = LayoutChoice.Pose; res[i].Target = c.Pose; }
                    else if (Clear(first, taken)) { res[i].Choice = fc; res[i].Target = first; }
                    else if (Clear(other, taken)) { res[i].Choice = oc; res[i].Target = other; }
                    taken.Add(res[i].Target);
                }
            }
            return res;
        }
    }
}
