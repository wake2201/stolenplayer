// W10 phase 3: per-player police pursuit incidents (pure book, rules, wire codec). Unity side: src/Plugin/PoliceIncidents.cs.
// Original (1.27c IL): one Police_Manager per PC serves only the LOCAL PlayerScript - Activate_Chase (only while
// !PS.isPoliceChase) -> SpawnPoliceSimple -> coroutine SpawnDelayPolice (Instantiate PoliceCar at the closest policeSpawns,
// spawned_cars.Add, helicopter at 3 stars); AddNewStar (cap 2) -> SpawnNewPoliceCar; every PolicemanAI.OnEnable adds itself
// to spawned_policemen; CopCar.DriveAway -> One_Police_Less -> End_Chase at 0 (escape credit). So a pursuit is naturally
// personal: it lives on its target's PC. The incident record gives it an identity (id = target slot + sequence), a target
// slot, region, stars, entity counts, a state and a generation, shared with the other PC (reliable, MsgType 24).
//   Generation: every state change of an incident increments it; a packet with an older generation, or any non-terminal
//   packet for an incident already terminated, is rejected - an outdated packet can never revive a removed pursuit.
//   Termination is final for that id: a fresh pursuit after a respawn is a NEW incident (new sequence).
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum IncidentState : byte { Active = 1, Escaped = 2, Arrested = 3, Ended = 4 }

    public struct PoliceIncident
    {
        public uint Id; public byte Target; public int Region; public ushort Generation; public byte Stars, Officers, Cars; public bool Heli; public IncidentState State;
        public bool Terminal { get { return State != IncidentState.Active; } }
        public const int WireSize = 4 + 1 + 4 + 2 + 1 + 1 + 1 + 1 + 1;   // 16 B (+ type byte)
        public override string ToString()
        {
            return "#" + IncidentIds.Seq(Id) + " P" + Target + " " + State + " gen " + Generation + " stars " + Stars + " officers " + Officers + " cars " + Cars + (Heli ? " heli" : "") + " region " + Region;
        }
    }

    public static class IncidentIds
    {
        public static uint Make(byte slot, uint seq) { return ((uint)slot << 24) | (seq & 0xFFFFFFu); }
        public static byte Slot(uint id) { return (byte)(id >> 24); }
        public static uint Seq(uint id) { return id & 0xFFFFFFu; }
    }

    public enum IncidentApply : byte { Accepted = 0, Duplicate = 1, Stale = 2, AfterTermination = 3, Invalid = 4 }

    // One book per PC. Local incidents are opened / changed / terminated by the target's PC (its original Police_Manager);
    // remote ones arrive through Apply. At most one ACTIVE incident per target slot.
    public sealed class IncidentBook
    {
        readonly Dictionary<uint, PoliceIncident> _byId = new Dictionary<uint, PoliceIncident>();
        readonly Dictionary<byte, uint> _active = new Dictionary<byte, uint>();
        readonly Queue<uint> _order = new Queue<uint>();
        public const int MaxRemembered = 64;   // terminated ids kept for stale rejection (bounded)
        uint _seq;
        public long Opened, Terminated, Rejected;

        public int Count { get { return _byId.Count; } }

        public bool TryGet(uint id, out PoliceIncident i) { return _byId.TryGetValue(id, out i); }

        public bool TryActive(byte slot, out PoliceIncident i)
        {
            uint id; i = default(PoliceIncident);
            return _active.TryGetValue(slot, out id) && _byId.TryGetValue(id, out i) && !i.Terminal;
        }

        public bool IsTerminated(uint id) { PoliceIncident i; return _byId.TryGetValue(id, out i) && i.Terminal; }

        // Local: the target's original Police_Manager started a chase. An already active incident of that slot is returned
        // unchanged (Activate_Chase only runs while !isPoliceChase; never two incidents per player).
        public PoliceIncident Open(byte slot, int region, byte stars)
        {
            PoliceIncident cur;
            if (TryActive(slot, out cur)) return cur;
            var i = new PoliceIncident { Id = IncidentIds.Make(slot, ++_seq), Target = slot, Region = region, Generation = 1, Stars = stars, State = IncidentState.Active };
            Put(i); _active[slot] = i.Id; Opened++;
            return i;
        }

        // Local: stars / entity counts changed. False (nothing to send) when unchanged or not active.
        public bool Change(uint id, byte stars, byte officers, byte cars, bool heli, out PoliceIncident i)
        {
            if (!_byId.TryGetValue(id, out i) || i.Terminal) return false;
            if (i.Stars == stars && i.Officers == officers && i.Cars == cars && i.Heli == heli) return false;
            i.Stars = stars; i.Officers = officers; i.Cars = cars; i.Heli = heli; i.Generation++;
            _byId[id] = i;
            return true;
        }

        // Local: final. Returns false when the incident is unknown or already terminated (idempotent).
        public bool Terminate(uint id, IncidentState reason, out PoliceIncident i)
        {
            if (!_byId.TryGetValue(id, out i) || i.Terminal || reason == IncidentState.Active) return false;
            i.State = reason; i.Generation++; i.Officers = 0; i.Cars = 0; i.Heli = false;
            _byId[id] = i;
            uint a; if (_active.TryGetValue(i.Target, out a) && a == id) _active.Remove(i.Target);
            Terminated++;
            return true;
        }

        // Remote record (the other PC's incident). Older generation, a revival after termination, or a second active
        // incident for the same target are refused.
        public IncidentApply Apply(PoliceIncident r)
        {
            if (r.Id == 0 || IncidentIds.Slot(r.Id) != r.Target || r.Generation == 0 || r.State < IncidentState.Active || r.State > IncidentState.Ended) { Rejected++; return IncidentApply.Invalid; }
            PoliceIncident cur;
            if (_byId.TryGetValue(r.Id, out cur))
            {
                if (cur.Terminal) { Rejected++; return r.Terminal && r.Generation == cur.Generation ? IncidentApply.Duplicate : IncidentApply.AfterTermination; }
                if (r.Generation < cur.Generation) { Rejected++; return IncidentApply.Stale; }
                if (r.Generation == cur.Generation) return IncidentApply.Duplicate;
            }
            else if (!r.Terminal)
            {
                uint other;
                if (_active.TryGetValue(r.Target, out other) && other != r.Id)
                {
                    PoliceIncident o;
                    // a newer sequence of the same target supersedes the older (its termination was lost / reordered); older is stale
                    if (_byId.TryGetValue(other, out o) && IncidentIds.Seq(other) > IncidentIds.Seq(r.Id)) { Rejected++; return IncidentApply.Stale; }
                    if (_byId.TryGetValue(other, out o)) { o.State = IncidentState.Ended; o.Generation++; _byId[other] = o; Terminated++; }
                }
            }
            Put(r);
            if (r.Terminal) { uint a; if (_active.TryGetValue(r.Target, out a) && a == r.Id) _active.Remove(r.Target); Terminated += cur.Id == 0 || !cur.Terminal ? 1 : 0; }
            else _active[r.Target] = r.Id;
            return IncidentApply.Accepted;
        }

        // A disconnect / session end: the remote player's incidents are gone with its PC.
        public int DropSlot(byte slot)
        {
            int n = 0; var ids = new List<uint>();
            foreach (var kv in _byId) if (kv.Value.Target == slot && !kv.Value.Terminal) ids.Add(kv.Key);
            foreach (var id in ids) { var i = _byId[id]; i.State = IncidentState.Ended; i.Generation++; _byId[id] = i; n++; }
            _active.Remove(slot);
            return n;
        }

        void Put(PoliceIncident i)
        {
            if (!_byId.ContainsKey(i.Id)) { _order.Enqueue(i.Id); Trim(); }
            _byId[i.Id] = i;
        }

        void Trim()
        {
            int guard = _order.Count;
            while (_byId.Count >= MaxRemembered && guard-- > 0)
            {
                uint old = _order.Dequeue(); PoliceIncident o;
                if (_byId.TryGetValue(old, out o) && !o.Terminal) { _order.Enqueue(old); continue; }   // never forget an active one
                _byId.Remove(old);
            }
        }
    }

    public static class PoliceRules
    {
        // An officer belongs to an incident when the original registered it (spawned_policemen) AND its MyCar is one of the
        // incident's cars (instantiated by SpawnDelayPolice / SpawnNewPoliceCar). Scene officers without such a car, jail
        // guards (AI isJailMan) and other NPCs are never part of an incident.
        // An officer registered DURING the incident (not present when it opened) is also its own (MyCar may still be unset).
        public static bool IncidentOfficer(bool inSpawnedList, bool carOfIncident, bool joinedDuringIncident) { return inSpawnedList && (carOfIncident || joinedDuringIncident); }

        // A pending original coroutine step (SpawnDelayPolice / PolicemanKilledResponse) runs only within the generation it
        // was started in: an arrest invalidates it.
        public static bool StepAllowed(uint startedEpoch, uint currentEpoch) { return startedEpoch == currentEpoch; }

        // While the arrested player's caught screen is open the original End_Chase (7 s without cars, Police_Manager.Update
        // IL_019e..IL_01de) must not award an escape for the terminated incident.
        public static bool EndChaseAllowed(bool arrestPending) { return !arrestPending; }

        // Shared vehicle: the car is wanted with the HIGHEST star level of its occupants, never the sum; incidents stay separate.
        public static byte VehicleWanted(byte a, byte b) { return a > b ? a : b; }

        public static IncidentState CaughtState(bool police) { return police ? IncidentState.Arrested : IncidentState.Ended; }

        public static byte Clamp(int n) { return (byte)(n < 0 ? 0 : n > 255 ? 255 : n); }
    }

    public static class PoliceIncidentCodec
    {
        public static void Write(NetDataWriter w, PoliceIncident i)
        {
            w.Put((byte)MsgType.PoliceIncident);
            w.Put(i.Id); w.Put(i.Target); w.Put(i.Region); w.Put(i.Generation); w.Put(i.Stars); w.Put(i.Officers); w.Put(i.Cars); w.Put((byte)(i.Heli ? 1 : 0)); w.Put((byte)i.State);
        }

        // Reader positioned after the type byte.
        public static bool TryRead(NetDataReader r, out PoliceIncident i)
        {
            i = default(PoliceIncident);
            if (r.AvailableBytes != PoliceIncident.WireSize) return false;
            i.Id = r.GetUInt(); i.Target = r.GetByte(); i.Region = r.GetInt(); i.Generation = r.GetUShort(); i.Stars = r.GetByte(); i.Officers = r.GetByte(); i.Cars = r.GetByte();
            byte h = r.GetByte(), s = r.GetByte();
            if (h > 1 || s < 1 || s > 4) return false;
            i.Heli = h == 1; i.State = (IncidentState)s;
            return true;
        }
    }
}

namespace TS2MP.Shared
{
    // W10 phase 7: the other player's incident entities (officers / cars / helicopter) shown on this PC. Same 24 B entry layout
    // as the NPC stream (MsgType 28): Hash = entity id (incident sequence << 16 | index + 1), Flags = kind bits.
    public static class PoliceReplicaRules
    {
        public const byte Officer = 1, Car = 2, Heli = 4, Siren = 8;
        public const double UnseenSeconds = 2.5;
        // W10.6 SELFTEST: a copy is verified gameplay-visible only when active, rendered, placed and within the snap distance of
        // the streamed pose (a farther copy is re-placed on the next batch, so a larger gap means the stream is not reaching it)
        public const float VerifyDistance = NpcStateRules.SnapDistance;
        public static bool Verified(bool active, bool rendered, bool placed, float distance) { return active && rendered && placed && distance <= VerifyDistance; }

        public static uint EntityId(uint incidentId, int index) { return ((IncidentIds.Seq(incidentId) & 0xFFFFu) << 16) | (uint)((index + 1) & 0xFFFF); }
        public static ushort Generation(uint incidentId) { return (ushort)(IncidentIds.Seq(incidentId) & 0xFFFF); }
        public static byte Kind(byte flags) { return (byte)(flags & (Officer | Car | Heli)); }
        public static bool ValidKind(byte flags) { byte k = Kind(flags); return k == Officer || k == Car || k == Heli; }

        // A batch is shown only for the sender's ACTIVE incident (book), in this PC's region; a terminated incident never
        // respawns copies (late packets).
        public static bool Accept(bool senderIncidentActive, ushort activeGeneration, ushort packetGeneration, int localRegion, int packetRegion)
        {
            return senderIncidentActive && activeGeneration == packetGeneration && localRegion == packetRegion;
        }

        public static bool Despawn(bool incidentTerminal, double unseenSeconds) { return incidentTerminal || unseenSeconds >= UnseenSeconds; }

        // Components of an original prefab copy: UnityEngine presentation stays (renderers, Animation, audio, colliders);
        // every game / pathfinding script (PolicemanAI, CopCar, HelicopterAI, RichAI, sensors, minimap items) is removed so the
        // copy never acts, registers itself (PolicemanAI.OnEnable -> spawned_policemen) or perceives anyone.
        public static bool KeepComponent(string assemblyName, string typeName)
        {
            if (assemblyName == null) return false;
            if (!assemblyName.StartsWith("UnityEngine", System.StringComparison.Ordinal)) return false;
            return typeName != "NavMeshAgent" && typeName != "NavMeshObstacle";
        }
    }
}

namespace TS2MP.Shared
{
    public enum EntityDecision : byte { Ignore = 0, Record = 1, RemoveLate = 2 }

    // W10.1 (0.37.0 QA: the second incident of the host found a leftover officer): which original police objects belong to
    // this PC's pursuit, and which arrive LATE for an already terminated one. Original facts (1.27c IL):
    //   Police_Manager.spawned_cars is only filled by <SpawnDelayPolice>d__46.MoveNext IL_0124 (the first car);
    //   AddNewStar IL_0055 / NewHouseCalled -> SpawnNewPoliceCar instantiate further cars that are in NO list;
    //   CopCar.Update IL_084c instantiates its officer on arrival and sets PolicemanAI.MyCar afterwards (IL_0863);
    //   PolicemanAI.OnEnable IL_012e adds every officer to spawned_policemen.
    // So a car is recorded when it is created (CopCar.Awake) while the pursuit is active; at the arrest all recorded cars are
    // removed (no car survives to spawn an officer later); an officer or car that still shows up after the arrest, before the
    // respawn, or whose car belongs to a terminated pursuit, is removed on arrival instead of joining the next pursuit.
    public sealed class IncidentEntities
    {
        public const int MaxDead = 64;
        readonly HashSet<int> _pre = new HashSet<int>(), _cars = new HashSet<int>(), _dead = new HashSet<int>();
        readonly Queue<int> _deadOrder = new Queue<int>();
        public bool Active { get; private set; }
        public bool ArrestPending { get; private set; }
        public int CarCount { get { return _cars.Count; } }
        public long LateRemoved;

        public void Open(IEnumerable<int> officersAlreadyThere)
        {
            _pre.Clear(); _cars.Clear(); Active = true; ArrestPending = false;
            if (officersAlreadyThere != null) foreach (var o in officersAlreadyThere) _pre.Add(o);
        }

        public bool IsPre(int officer) { return _pre.Contains(officer); }
        public bool IsCar(int car) { return _cars.Contains(car); }
        public bool IsDeadCar(int car) { return car != 0 && _dead.Contains(car); }

        // A police car was created (CopCar.Awake) or found in spawned_cars.
        public EntityDecision CarCreated(int car)
        {
            if (car == 0) return EntityDecision.Ignore;
            if (Active) { _cars.Add(car); return EntityDecision.Record; }
            if (ArrestPending || _dead.Contains(car)) { LateRemoved++; return EntityDecision.RemoveLate; }
            return EntityDecision.Ignore;   // no pursuit of this player (scene cars, the other PC's copies never run CopCar)
        }

        // An officer is in spawned_policemen (car = its MyCar, 0 while CopCar.Update has not set it yet).
        public EntityDecision Officer(int officer, int car)
        {
            if (Active) return car != 0 && _cars.Contains(car) || !_pre.Contains(officer) ? EntityDecision.Record : EntityDecision.Ignore;
            if (car != 0 && _dead.Contains(car)) { LateRemoved++; return EntityDecision.RemoveLate; }
            if (ArrestPending && !_pre.Contains(officer)) { LateRemoved++; return EntityDecision.RemoveLate; }
            return EntityDecision.Ignore;
        }

        public bool Owned(int officer, int car) { return Active && (car != 0 && _cars.Contains(car) || !_pre.Contains(officer)); }

        // The pursuit ended. markDead (arrest / end, NOT an original escape): every recorded car becomes a dead car - its late
        // officer is removed on arrival. After an escape the original drive-away / return-to-car of those officers stays.
        public List<int> Terminate(bool markDead)
        {
            var list = new List<int>(_cars);
            if (markDead) foreach (var c in _cars) { if (_dead.Add(c)) _deadOrder.Enqueue(c); }
            while (_deadOrder.Count > MaxDead) _dead.Remove(_deadOrder.Dequeue());
            _cars.Clear(); Active = false;
            return list;
        }

        public void ArrestBegin() { ArrestPending = true; }
        public void Respawned() { ArrestPending = false; }
        public void SceneChanged() { _pre.Clear(); _cars.Clear(); _dead.Clear(); _deadOrder.Clear(); Active = false; ArrestPending = false; }
    }
}

namespace TS2MP.Shared
{
    // W10.6 (R3): one police call per calling NPC per MinSeconds. Original fact (Cecil 1.27c): an NPC escalates its own calls only
    // through AI.<Delayed_Police_Call>d__277 (IL_0093..IL_00a5 policeStarsAmount++), started by SurpriseMotherfucka (IL_00e7),
    // which is gated by surprise_moment until 2 s / 3 s have passed (AI.Update IL_2da7 / IL_2a13). In single player one NPC
    // therefore never calls more than once per 2 s; the 0.37.5 host log shows 85 calls of 'NPC_Dog 2' (1, 2, 3, 3, ... stars) in
    // one burst. A call with MORE stars than the caller's last accepted one always passes (the original escalation 1 -> 2 -> 3
    // is never delayed); an equal / lower repeat inside MinSeconds is the duplicate. Calls without a calling NPC (car crash,
    // alarm, camera: caller null) are not gated here.
    public sealed class PoliceCallGate
    {
        public const double MinSeconds = 2.0;
        readonly Dictionary<int, double> _last = new Dictionary<int, double>();
        readonly Dictionary<int, int> _stars = new Dictionary<int, int>();
        readonly List<int> _old = new List<int>(8);
        public long Accepted { get; private set; }
        public long Duplicates { get; private set; }

        public bool Accept(int caller, int stars, double now)
        {
            double at; int had;
            if (_last.TryGetValue(caller, out at) && now - at < MinSeconds && now >= at && _stars.TryGetValue(caller, out had) && stars <= had) { Duplicates++; return false; }
            if (_last.Count >= 64)
            {
                _old.Clear(); foreach (var kv in _last) if (now - kv.Value >= MinSeconds) _old.Add(kv.Key);
                foreach (var k in _old) { _last.Remove(k); _stars.Remove(k); }
                if (_last.Count >= 64) { _last.Clear(); _stars.Clear(); }
            }
            _last[caller] = now; _stars[caller] = stars; Accepted++;
            return true;
        }

        public void Clear() { _last.Clear(); _stars.Clear(); }
    }
}
