// W9.3.2 thrown objects (Dog Meat): wire event + pure rules. The thrower's PC owns the ORIGINAL projectile (PlayerScript
// <Attack>d__703 IL_04c5..IL_0520: Instantiate(meat_prefab) + AddForce(forward * 900) + AddTorque(right * 200)); its pose is
// streamed as ItemMotion kind Projectile (MsgType 21), discrete events (spawn, landing sound, gone) travel as ThrowEvent
// (MsgType 22, reliable). The observer shows its own instance of the same original prefab, kinematic (no second physics).
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum ThrowOp : byte { Spawn = 1, Sound = 2, Gone = 3 }   // Gone: the thrower's original projectile no longer exists (eaten by a dog there)
    public enum ThrowKind : byte { DogMeat = 1 }

    public struct ThrowEvent
    {
        public ThrowOp Op; public ThrowKind Kind; public int Region; public uint Id; public Vec3 Pos; public Quat16 Rot;
        public const int WireSize = 31;

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.ThrowEvent); w.Put((byte)Op); w.Put((byte)Kind); w.Put(Region); w.Put(Id);
            w.Put(Pos.X); w.Put(Pos.Y); w.Put(Pos.Z); Rot.Write(w);
        }

        // Reader positioned after the message type byte.
        public static bool TryRead(NetDataReader r, out ThrowEvent e)
        {
            e = default(ThrowEvent);
            if (r.AvailableBytes != WireSize - 1) return false;
            byte op = r.GetByte(), k = r.GetByte(); e.Op = (ThrowOp)op; e.Kind = (ThrowKind)k; e.Region = r.GetInt(); e.Id = r.GetUInt();
            e.Pos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat()); e.Rot = Quat16.Read(r);
            float n = e.Rot.Fx * e.Rot.Fx + e.Rot.Fy * e.Rot.Fy + e.Rot.Fz * e.Rot.Fz + e.Rot.Fw * e.Rot.Fw;
            return op >= 1 && op <= 3 && k == 1 && e.Id != 0 && n > 0.9f && n < 1.1f && WorldItemList.Finite(e.Pos);
        }
    }

    public static class ThrowRules
    {
        public const int MaxOwn = 16, MaxCopies = 16;     // bounded book-keeping per PC (oldest dropped first)
        public const double MaxFlightSeconds = 10;        // a projectile that never rests stops streaming
        public const double MinFlightSeconds = 0.3;       // before this a slow sample is the release, not the rest
        public const float RestSpeed = 0.15f;             // m/s
        public const double RestHold = 0.5;               // s below RestSpeed (or asleep) = at rest

        // Owner: is the original projectile at rest (send the Final pose, stop streaming)?
        public static bool AtRest(double flight, bool sleeping, float speed, double slowFor)
        {
            if (flight >= MaxFlightSeconds) return true;
            if (flight < MinFlightSeconds) return false;
            return sleeping || (speed < RestSpeed && slowFor >= RestHold);
        }

        // Observer: show a thrown object only in the region shown here.
        public static bool Show(int localRegion, int eventRegion) { return localRegion != Regions.None && localRegion == eventRegion; }

        // The original landing sound is only made above 2 m/s with canMakeSound (Dog_Meat.OnCollisionEnter IL_0011..IL_002b).
        public static bool LandingSound(float speed, bool canMakeSound) { return speed > 2f && canMakeSound; }
    }

    // Observer book of the other player's projectiles: id -> slot, oldest evicted at the bound. Pure (generic payload).
    public sealed class ThrowBook<T> where T : class
    {
        readonly Dictionary<uint, T> _map = new Dictionary<uint, T>();
        readonly List<uint> _order = new List<uint>();   // oldest first, <= max entries
        readonly int _max;
        public ThrowBook(int max) { _max = max; }
        public int Count { get { return _map.Count; } }

        // Returns the evicted payload (to destroy) or null.
        public T Add(uint id, T v)
        {
            T evicted = null;
            if (_map.ContainsKey(id)) { _map[id] = v; return null; }
            if (_map.Count >= _max && _order.Count > 0) { uint old = _order[0]; _order.RemoveAt(0); evicted = _map[old]; _map.Remove(old); }
            _map[id] = v; _order.Add(id);
            return evicted;
        }
        public bool TryGet(uint id, out T v) { return _map.TryGetValue(id, out v); }
        public bool Remove(uint id, out T v) { if (!_map.TryGetValue(id, out v)) return false; _map.Remove(id); _order.Remove(id); return true; }
        public IEnumerable<KeyValuePair<uint, T>> All { get { return _map; } }
        public void Clear() { _map.Clear(); _order.Clear(); }
    }
}
