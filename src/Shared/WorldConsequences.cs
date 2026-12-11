// W10.4: world consequences + per-owner traffic (wire + pure rules). Unity side: src/Plugin/HitRouter.cs (entity hits),
// src/Plugin/TrafficSync.cs (traffic ownership), src/Plugin/NpcSync.Pedestrians.cs / PoliceReplica.cs (ragdolls).
//
// MsgType 34 EntityHit (reliable ordered): a consequence decided by the ORIGINAL code on one PC, replayed with the ORIGINAL
// method on the other PC.
//   Ragdoll (pedestrian SidewalkAI / officer PolicemanAI): the PC where CarController.OnCollisionEnter / HitPersonTrigger /
//     PlayerScript.CrowbarHit ran the original ActivateRagdoll (its own player = the hitter: original police consequence
//     there) tells the other PC, which runs ActivateRagdoll on its copy of that NPC with the player-side calls skipped.
//     Id = census hash (pedestrian) / police entity id (officer). Exactly once per (kind, id): the NPC is destroyed by the
//     original, a second message for the same id is ignored.
//   Impulse (traffic car / police car copy hit by this PC's driven car): sent to the car's owner, who applies the impulse
//     once to the ORIGINAL rigidbody (the copy is kinematic: no second impulse anywhere).
// MsgType 35 TrafficDigest / 36 TrafficResync: per-owner traffic registry digest (EntityDigests layout) and the viewer's
//   full-set request. Traffic cars belong to the PC whose original AITrafficController activated them.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum HitOp : byte { Impulse = 1, Ragdoll = 2 }

    public struct EntityHit
    {
        public int Region; public byte Sender, Target; public EntityKind Kind; public HitOp Op; public uint Id;
        public float Ax, Ay, Az;   // Impulse: impulse vector (N s); Ragdoll: hitter forward (unit)
        public float Px, Py, Pz;   // contact point / NPC position on the sender
        public float F;            // Ragdoll: the original force factor of the caller (informative); Impulse: relative speed m/s
        public const int WireSize = 4 + 1 + 1 + 1 + 1 + 4 + 12 + 12 + 4;   // 40 B (+ type)

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.EntityHit); w.Put(Region); w.Put(Sender); w.Put(Target); w.Put((byte)Kind); w.Put((byte)Op); w.Put(Id);
            w.Put(Ax); w.Put(Ay); w.Put(Az); w.Put(Px); w.Put(Py); w.Put(Pz); w.Put(F);
        }

        public static bool TryRead(NetDataReader r, out EntityHit h)
        {
            h = default(EntityHit);
            if (r.AvailableBytes != WireSize) return false;
            h.Region = r.GetInt(); h.Sender = r.GetByte(); h.Target = r.GetByte(); byte k = r.GetByte(); byte op = r.GetByte(); h.Id = r.GetUInt();
            h.Ax = r.GetFloat(); h.Ay = r.GetFloat(); h.Az = r.GetFloat(); h.Px = r.GetFloat(); h.Py = r.GetFloat(); h.Pz = r.GetFloat(); h.F = r.GetFloat();
            if (!EntityKinds.Valid(k) || (op != (byte)HitOp.Impulse && op != (byte)HitOp.Ragdoll) || h.Id == 0 || h.Sender < 1 || h.Sender > 7 || h.Target > 7) return false;
            foreach (var f in new[] { h.Ax, h.Ay, h.Az, h.Px, h.Py, h.Pz, h.F }) if (float.IsNaN(f) || float.IsInfinity(f) || Math.Abs(f) > 1e6f) return false;
            h.Kind = (EntityKind)k; h.Op = (HitOp)op;
            return HitRules.ValidPair(h.Kind, h.Op);
        }
    }

    public static class HitRules
    {
        // CarController.OnCollisionEnter IL_006d..IL_0081: below 7 m/s relative speed the original does nothing.
        public const float MinRelativeSpeed = 7f;
        public const float MaxImpulse = 60000f;          // N s (a 2 t car at 30 m/s); larger = corrupt / exploit, capped
        public const double ImpulseCooldown = 0.25;      // s per (car id): one contact = several OnCollisionEnter calls
        public const int MaxRemembered = 512;            // ragdoll ids kept (bounded; NPC ids are per region scene)

        public static bool ValidPair(EntityKind k, HitOp op)
        {
            if (op == HitOp.Ragdoll) return k == EntityKind.Pedestrian || k == EntityKind.PoliceOfficer;
            return k == EntityKind.TrafficCar || k == EntityKind.PoliceCar;
        }

        // Impulse vector for the owner: the magnitude PhysX applied to this PC's car, along this car's motion relative to
        // the copy (-relativeVelocity), capped. Zero when the original would ignore the contact.
        public static bool Impulse(float relVx, float relVy, float relVz, float impulseMag, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            float rv = (float)Math.Sqrt(relVx * relVx + relVy * relVy + relVz * relVz);
            if (rv < MinRelativeSpeed || float.IsNaN(impulseMag) || impulseMag <= 0f) return false;
            float m = Math.Min(impulseMag, MaxImpulse) / rv;
            x = -relVx * m; y = -relVy * m; z = -relVz * m;
            return true;
        }
    }

    // Exactly-once bookkeeping on the receiver (and the sender, so an echo is never re-sent).
    public sealed class HitBook
    {
        readonly HashSet<long> _done = new HashSet<long>(); readonly Queue<long> _order = new Queue<long>();
        readonly Dictionary<long, double> _last = new Dictionary<long, double>();
        public long Duplicates, Throttled;
        static long Key(EntityKind k, uint id) { return ((long)(byte)k << 32) | id; }

        // Ragdoll: true the first time for (kind, id); later calls false (the NPC is already destroyed by the original).
        public bool FirstRagdoll(EntityKind k, uint id)
        {
            long key = Key(k, id);
            if (_done.Contains(key)) { Duplicates++; return false; }
            _done.Add(key); _order.Enqueue(key);
            while (_order.Count > HitRules.MaxRemembered) _done.Remove(_order.Dequeue());
            return true;
        }
        public bool Known(EntityKind k, uint id) { return _done.Contains(Key(k, id)); }

        // Impulse: at most one per car per cooldown.
        public bool ImpulseAllowed(EntityKind k, uint id, double now)
        {
            long key = Key(k, id); double t;
            if (_last.TryGetValue(key, out t) && now - t < HitRules.ImpulseCooldown) { Throttled++; return false; }
            _last[key] = now;
            if (_last.Count > HitRules.MaxRemembered) _last.Clear();
            return true;
        }
        public void Clear() { _done.Clear(); _order.Clear(); _last.Clear(); }
    }

    // Traffic ownership: each PC owns the cars its original controller activates. Rules for the spawn gate and the viewer.
    public static class TrafficOwnerRules
    {
        public const float DefaultShareRadius = 150f;   // m, used when AITrafficController.spawnZone is unreadable
        public const double DigestSeconds = 5.0;

        // A PC does not activate own cars while its player is inside the traffic zone of the player whose PC owns the shared
        // street there (the region's NPC authority; host slot while no record exists): no double density, no overlapping
        // spawns. Apart (or the teammate elsewhere / absent) each PC fills the street around its own player.
        public static bool SpawnAllowed(bool live, bool teammateHere, bool localIsAuthority, float distance, float shareRadius)
        {
            if (!live || !teammateHere || localIsAuthority) return true;
            return !(distance < shareRadius);
        }

        // While the gate is closed, an own car inside the authority player's zone is returned to the original pool: the
        // authority's cars occupy that street (no two cars on one spawn point).
        public static bool PoolOwnCar(bool spawnAllowed, float carToTeammate, float shareRadius) { return !spawnAllowed && carToTeammate < shareRadius; }

        // Owner epoch (u16, carried in the generation field): restarted owners count up; the viewer accepts the current one
        // or a newer one (wrap-aware), never an older one (late packets of a previous visit).
        public static bool AcceptEpoch(bool has, ushort current, ushort incoming)
        {
            if (!has || incoming == current) return true;
            return (ushort)(incoming - current) < 0x8000;
        }
    }

    public static class TrafficResyncCodec
    {
        public const int Size = 1 + 4 + 2 + 1 + 1;
        public static void Write(NetDataWriter w, int region, ushort epoch, byte requester, byte owner) { w.Put((byte)MsgType.TrafficResync); w.Put(region); w.Put(epoch); w.Put(requester); w.Put(owner); }
        public static bool TryRead(NetDataReader r, out int region, out ushort epoch, out byte requester, out byte owner)
        {
            region = 0; epoch = 0; requester = 0; owner = 0;
            if (r.AvailableBytes != Size - 1) return false;
            region = r.GetInt(); epoch = r.GetUShort(); requester = r.GetByte(); owner = r.GetByte();
            return requester >= 1 && requester <= 7 && owner >= 1 && owner <= 7;
        }
    }
}

namespace TS2MP.Shared
{
    // W10.4: the viewer's acceptance of one owner's traffic stream (TrafficSync.OwnerOk uses exactly this): the teammate's
    // slot, the local region, the current or a newer owner epoch. A newer epoch / other owner starts a new period (the
    // caller resets its snapshot model; the EntityBook resets itself on the generation change).
    public sealed class TrafficOwnerGate
    {
        bool _has; ushort _epoch; byte _slot;
        public long Refused, EpochRefused, Periods;
        public bool Has { get { return _has; } }
        public ushort Epoch { get { return _epoch; } }
        public byte Slot { get { return _slot; } }

        public bool Accept(bool live, byte localSlot, int localRegion, int region, byte sender, ushort epoch, out bool newPeriod)
        {
            newPeriod = false;
            if (!live || sender == localSlot || region != localRegion) { Refused++; return false; }
            if (!TrafficOwnerRules.AcceptEpoch(_has && sender == _slot, _epoch, epoch)) { EpochRefused++; return false; }
            if (!_has || sender != _slot || epoch != _epoch) { _has = true; _slot = sender; _epoch = epoch; newPeriod = true; Periods++; }
            return true;
        }

        public void Reset() { _has = false; }
    }
}
