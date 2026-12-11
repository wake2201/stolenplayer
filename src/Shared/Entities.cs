// W10.3: regional entity registry (wire + pure rules). Unity side: src/Plugin/TrafficSync.cs (dynamic traffic),
// src/Plugin/NpcSync.cs (census residents / pedestrians), src/Plugin/EntityDiag.cs (per-category diagnostics + digest).
//   Two kinds of identity:
//   - scene entities (residents, dogs, jail guards, pedestrians): the census hash of the ORIGINAL scene object, equal on
//     both PCs (WorldCensus path + occurrence). Their existence is the scene; the state stream (25) carries them.
//   - dynamic entities (civilian traffic from the original pool): the region's simulation authority assigns an id for
//     every ACTIVATION (pool reuse = despawn of the old id + spawn of a new one) and announces it with reliable ordered
//     lifecycle messages (MsgType 31). A full set (flags FullBegin .. FullEnd) replaces the observer's set: ids not in it
//     are despawned. One channel, one sender, reliable ordered: spawns / despawns sent during a full set stay in order.
//   Every message carries region + authority generation; the receiver accepts only the committed owner / generation
//   (NpcAuthorityRules.Accept), so a former authority's late messages never create or remove anything.
// Registry digest (MsgType 33, reliable, every DigestSeconds): per category count + order-independent XOR / SUM of mixed
// ids. The observer compares with its own registry; a mismatch twice in a row asks for a full resync (NpcResync reason
// Digest). The digest is the comparable proof the log line "100/100 residents" never was.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum EntityKind : byte { None = 0, Resident = 1, Dog = 2, JailGuard = 3, Pedestrian = 4, TrafficCar = 5, PoliceOfficer = 6, PoliceCar = 7, Helicopter = 8 }

    public static class EntityKinds
    {
        public const int Count = 9;
        public static readonly EntityKind[] Synced = { EntityKind.Resident, EntityKind.Dog, EntityKind.JailGuard, EntityKind.Pedestrian, EntityKind.TrafficCar };
        public static bool Valid(byte k) { return k >= 1 && k < Count; }
        public static string Name(EntityKind k) { return k.ToString(); }
    }

    public struct EntityLife
    {
        public const byte Spawn = 1, Despawn = 2;
        public byte Op; public EntityKind Kind; public uint Id; public ushort Variant; public float X, Y, Z; public ushort Yaw;
        public const int WireSize = 1 + 1 + 4 + 2 + 12 + 2;   // 22 B
    }

    public struct EntityLifeHeader
    {
        public const byte FullBegin = 1, FullEnd = 2;
        public int Region; public ushort Generation; public byte Sender; public uint Seq; public byte Flags; public int Count;
        public bool Begin { get { return (Flags & FullBegin) != 0; } }
        public bool End { get { return (Flags & FullEnd) != 0; } }
    }

    // Layout: type u8 | region i32 | generation u16 | sender u8 | seq u32 | flags u8 | count u8 | count x 22 B.
    public static class EntityLifeCodec
    {
        public const int HeaderSize = 1 + 4 + 2 + 1 + 4 + 1 + 1;   // 14 B
        public const int MaxPerMessage = 40;                         // 14 + 40 x 22 = 894 B: one datagram even at MTU 1024

        public static void Write(NetDataWriter w, int region, ushort generation, byte sender, uint seq, byte flags, List<EntityLife> list, int from, int count)
        {
            w.Put((byte)MsgType.EntityLife); w.Put(region); w.Put(generation); w.Put(sender); w.Put(seq); w.Put(flags); w.Put((byte)count);
            for (int i = from; i < from + count; i++)
            {
                var e = list[i];
                w.Put(e.Op); w.Put((byte)e.Kind); w.Put(e.Id); w.Put(e.Variant); w.Put(e.X); w.Put(e.Y); w.Put(e.Z); w.Put(e.Yaw);
            }
        }

        // Reader positioned after the type byte.
        public static bool TryRead(NetDataReader r, out EntityLifeHeader h, List<EntityLife> into)
        {
            h = default(EntityLifeHeader); into.Clear();
            try
            {
                if (r.AvailableBytes < HeaderSize - 1) return false;
                h.Region = r.GetInt(); h.Generation = r.GetUShort(); h.Sender = r.GetByte(); h.Seq = r.GetUInt(); h.Flags = r.GetByte(); h.Count = r.GetByte();
                if (h.Sender < 1 || h.Sender > 7 || h.Flags > 3 || r.AvailableBytes != h.Count * EntityLife.WireSize) return false;
                for (int i = 0; i < h.Count; i++)
                {
                    var e = new EntityLife { Op = r.GetByte(), Kind = (EntityKind)r.GetByte(), Id = r.GetUInt(), Variant = r.GetUShort(), X = r.GetFloat(), Y = r.GetFloat(), Z = r.GetFloat(), Yaw = r.GetUShort() };
                    if ((e.Op != EntityLife.Spawn && e.Op != EntityLife.Despawn) || !EntityKinds.Valid((byte)e.Kind) || e.Id == 0
                        || float.IsNaN(e.X) || float.IsNaN(e.Y) || float.IsNaN(e.Z) || Math.Abs(e.X) > 1e5f || Math.Abs(e.Y) > 1e5f || Math.Abs(e.Z) > 1e5f) { into.Clear(); return false; }
                    into.Add(e);
                }
                return true;
            }
            catch { into.Clear(); return false; }
        }
    }

    // Authority side: ids for activations of dynamic entities + the outgoing lifecycle queue.
    public sealed class EntityLedger
    {
        public struct Live { public EntityKind Kind; public ushort Variant; public object Owner; }
        readonly Dictionary<uint, Live> _live = new Dictionary<uint, Live>();
        readonly List<EntityLife> _queue = new List<EntityLife>(32);
        uint _next = 1;
        public long Spawns, Despawns;
        public int Count { get { return _live.Count; } }
        public IEnumerable<KeyValuePair<uint, Live>> Active { get { return _live; } }
        public List<EntityLife> Queue { get { return _queue; } }
        public bool IsLive(uint id) { return _live.ContainsKey(id); }

        public uint Spawn(EntityKind kind, ushort variant, float x, float y, float z, ushort yaw, object owner)
        {
            uint id = _next++; if (_next == 0) _next = 1;
            _live[id] = new Live { Kind = kind, Variant = variant, Owner = owner };
            _queue.Add(new EntityLife { Op = EntityLife.Spawn, Kind = kind, Id = id, Variant = variant, X = x, Y = y, Z = z, Yaw = yaw });
            Spawns++; return id;
        }

        public bool Despawn(uint id)
        {
            Live l; if (!_live.TryGetValue(id, out l)) return false;
            _live.Remove(id);
            _queue.Add(new EntityLife { Op = EntityLife.Despawn, Kind = l.Kind, Id = id, Variant = l.Variant });
            Despawns++; return true;
        }

        // Every active entity as a spawn entry (pose from the caller), for a full set.
        public void FullSet(List<EntityLife> into, Func<uint, Live, EntityLife> pose)
        {
            into.Clear();
            foreach (var kv in _live) { var e = pose(kv.Key, kv.Value); e.Op = EntityLife.Spawn; e.Id = kv.Key; e.Kind = kv.Value.Kind; e.Variant = kv.Value.Variant; into.Add(e); }
        }

        public void Clear() { _live.Clear(); _queue.Clear(); }
    }

    // Observer side: the authority's dynamic entities as announced. Apply reports what to create / remove locally.
    public sealed class EntityBook
    {
        public struct Rec { public EntityKind Kind; public ushort Variant; public float X, Y, Z; public ushort Yaw; }
        readonly Dictionary<uint, Rec> _live = new Dictionary<uint, Rec>();
        readonly HashSet<uint> _full = new HashSet<uint>();
        readonly List<uint> _drop = new List<uint>();
        int _region = int.MinValue; ushort _gen; byte _sender; uint _seq; bool _hasSeq, _inFull;
        public long Spawns, Despawns, DuplicateSpawns, UnknownDespawns, FullSets, Resets, Stale, Messages;
        public int Count { get { return _live.Count; } }
        public bool Contains(uint id) { return _live.ContainsKey(id); }
        public bool TryGet(uint id, out Rec r) { return _live.TryGetValue(id, out r); }
        public IEnumerable<KeyValuePair<uint, Rec>> All { get { return _live; } }
        public int CountOf(EntityKind k) { int n = 0; foreach (var kv in _live) if (kv.Value.Kind == k) n++; return n; }

        // Everything is despawned (session end / region change / new authority). Removed ids go to 'despawned'.
        public void Reset(List<EntityLife> despawned)
        {
            if (despawned != null) foreach (var kv in _live) despawned.Add(new EntityLife { Op = EntityLife.Despawn, Kind = kv.Value.Kind, Id = kv.Key, Variant = kv.Value.Variant });
            if (_live.Count > 0) Resets++;
            _live.Clear(); _full.Clear(); _inFull = false; _hasSeq = false; _region = int.MinValue;
        }

        // h already passed the authority check. spawned / despawned receive the local changes (caller clears them).
        public void Apply(EntityLifeHeader h, List<EntityLife> list, List<EntityLife> spawned, List<EntityLife> despawned)
        {
            Messages++;
            if (h.Region != _region || h.Generation != _gen || h.Sender != _sender) { Reset(despawned); _region = h.Region; _gen = h.Generation; _sender = h.Sender; }
            else if (_hasSeq && !NpcStateRules.Newer(_seq, h.Seq)) { Stale++; return; }
            _seq = h.Seq; _hasSeq = true;
            if (h.Begin) { _full.Clear(); _inFull = true; }
            foreach (var e in list)
            {
                Rec cur; bool had = _live.TryGetValue(e.Id, out cur);
                if (e.Op == EntityLife.Spawn)
                {
                    if (_inFull) _full.Add(e.Id);
                    if (had && cur.Kind == e.Kind && cur.Variant == e.Variant) { DuplicateSpawns++; cur.X = e.X; cur.Y = e.Y; cur.Z = e.Z; cur.Yaw = e.Yaw; _live[e.Id] = cur; continue; }
                    if (had) { despawned.Add(new EntityLife { Op = EntityLife.Despawn, Kind = cur.Kind, Id = e.Id, Variant = cur.Variant }); Despawns++; }
                    _live[e.Id] = new Rec { Kind = e.Kind, Variant = e.Variant, X = e.X, Y = e.Y, Z = e.Z, Yaw = e.Yaw };
                    spawned.Add(e); Spawns++;
                }
                else
                {
                    if (_inFull) _full.Remove(e.Id);
                    if (!had) { UnknownDespawns++; continue; }
                    _live.Remove(e.Id); despawned.Add(e); Despawns++;
                }
            }
            if (h.End && _inFull)
            {
                _drop.Clear();
                foreach (var kv in _live) if (!_full.Contains(kv.Key)) _drop.Add(kv.Key);
                foreach (var id in _drop) { var r = _live[id]; _live.Remove(id); despawned.Add(new EntityLife { Op = EntityLife.Despawn, Kind = r.Kind, Id = id, Variant = r.Variant }); Despawns++; }
                _full.Clear(); _inFull = false; FullSets++;
            }
        }
    }

    public struct KindDigest
    {
        public EntityKind Kind; public ushort Count; public uint Xor, Sum;
        public const int WireSize = 1 + 2 + 4 + 4;   // 11 B
        public void Add(uint id) { uint m = EntityDigests.Mix(id); Count++; Xor ^= m; Sum += m; }
        public bool SameAs(KindDigest o) { return Count == o.Count && Xor == o.Xor && Sum == o.Sum; }
        public override string ToString() { return Kind + " " + Count + " " + Xor.ToString("X8"); }
    }

    public static class EntityDigests
    {
        public const double DigestSeconds = 5.0;
        public const int MismatchesForResync = 2;

        public static uint Mix(uint h) { h ^= h >> 16; h *= 0x85EBCA6B; h ^= h >> 13; h *= 0xC2B2AE35; h ^= h >> 16; return h; }   // murmur3 fmix32

        public static KindDigest Of(EntityKind k, IEnumerable<uint> ids) { var d = new KindDigest { Kind = k }; foreach (var id in ids) d.Add(id); return d; }

        // Layout: type u8 | region i32 | generation u16 | sender u8 | n u8 | n x 11 B.
        public static void Write(NetDataWriter w, int region, ushort generation, byte sender, List<KindDigest> list) { Write(w, MsgType.EntityDigest, region, generation, sender, list); }
        // W10.4: same layout for the per-owner traffic digest (MsgType 35)
        public static void Write(NetDataWriter w, MsgType type, int region, ushort generation, byte sender, List<KindDigest> list)
        {
            w.Put((byte)type); w.Put(region); w.Put(generation); w.Put(sender); w.Put((byte)list.Count);
            foreach (var d in list) { w.Put((byte)d.Kind); w.Put(d.Count); w.Put(d.Xor); w.Put(d.Sum); }
        }

        public static bool TryRead(NetDataReader r, out int region, out ushort generation, out byte sender, List<KindDigest> into)
        {
            region = 0; generation = 0; sender = 0; into.Clear();
            try
            {
                region = r.GetInt(); generation = r.GetUShort(); sender = r.GetByte(); int n = r.GetByte();
                if (sender < 1 || sender > 7 || r.AvailableBytes != n * KindDigest.WireSize) return false;
                for (int i = 0; i < n; i++)
                {
                    byte k = r.GetByte(); var d = new KindDigest { Kind = (EntityKind)k, Count = r.GetUShort(), Xor = r.GetUInt(), Sum = r.GetUInt() };
                    if (!EntityKinds.Valid(k)) { into.Clear(); return false; }
                    into.Add(d);
                }
                return true;
            }
            catch { into.Clear(); return false; }
        }

        // Compare the authority's digest with the local one; returns the number of mismatching categories and fills 'diff'
        // with "Kind authority/local" for the log.
        public static int Compare(List<KindDigest> remote, List<KindDigest> local, List<string> diff)
        {
            int bad = 0; if (diff != null) diff.Clear();
            foreach (var r in remote)
            {
                KindDigest l = new KindDigest { Kind = r.Kind }; foreach (var x in local) if (x.Kind == r.Kind) { l = x; break; }
                if (!r.SameAs(l)) { bad++; if (diff != null) diff.Add(r.Kind + " " + r.Count + "/" + l.Count + (r.Count == l.Count ? " (same count, other ids)" : "")); }
            }
            foreach (var l in local)
            {
                bool seen = false; foreach (var r in remote) if (r.Kind == l.Kind) { seen = true; break; }
                if (!seen && l.Count > 0) { bad++; if (diff != null) diff.Add(l.Kind + " 0/" + l.Count); }
            }
            return bad;
        }
        // W10.4: bit (1 << kind) for every category whose digests differ (also a local-only category) - the receiver asks
        // only the subsystem that owns that category for a resync (0.37.3 sent a full NPC snapshot for a traffic mismatch).
        public static int MismatchMask(List<KindDigest> remote, List<KindDigest> local)
        {
            int m = 0;
            foreach (var r in remote) { KindDigest l = new KindDigest { Kind = r.Kind }; foreach (var x in local) if (x.Kind == r.Kind) { l = x; break; } if (!r.SameAs(l)) m |= 1 << (int)r.Kind; }
            foreach (var l in local) { bool seen = false; foreach (var r in remote) if (r.Kind == l.Kind) { seen = true; break; } if (!seen && l.Count > 0) m |= 1 << (int)l.Kind; }
            return m;
        }
        public static bool NpcCategories(int mask) { return (mask & ((1 << (int)EntityKind.Resident) | (1 << (int)EntityKind.Dog) | (1 << (int)EntityKind.JailGuard) | (1 << (int)EntityKind.Pedestrian))) != 0; }
        public static bool TrafficCategory(int mask) { return (mask & (1 << (int)EntityKind.TrafficCar)) != 0; }
    }

    // Observer: consecutive digest mismatches -> resync.
    public sealed class DigestWatch
    {
        int _run; public long Checks, Mismatches, ResyncsAsked;
        public bool OnCompare(int badCategories)
        {
            Checks++;
            if (badCategories == 0) { _run = 0; return false; }
            Mismatches++; _run++;
            if (_run >= EntityDigests.MismatchesForResync) { _run = 0; ResyncsAsked++; return true; }
            return false;
        }
        public void Reset() { _run = 0; }
    }
}
