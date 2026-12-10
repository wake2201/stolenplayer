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
