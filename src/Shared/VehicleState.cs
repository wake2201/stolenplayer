// W9.3 complete vehicle state (protocol 47): pure rules + codecs shared by the plugin and the offline tests.
//   Audio block: the holder's ORIGINAL EVP.VehicleAudio continuous sources (role -> playing, pitch, volume), mirrored on the
//     observer's original sources. Appended to the 39 B VehicleSnapshot when VehicleStateFlags.HasAudio is set.
//   VehicleEvent (MsgType 19): bounded original one-shots of the holder (engine on / off sound, handbrake, crash effect,
//     EVP PlayOneTime clips), deduplicated per car sequence, expired against the car's stream clock.
//   VehicleDeform (MsgType 20): ImpactDeformable sparse vertex offsets (complete current damage state, not an impact window),
//     host-authoritative book with generations; a generation changes only on a genuine original reset (the car's committed
//     region changes = MainScene recreation of the car), never on a local object recreation.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    // Fixed role order of the original EVP.VehicleAudio continuous sources (verified field names, W9.3 plan §0.3).
    public static class VehicleAudioRoles
    {
        public const int Count = 8;
        public const int Engine = 0, Turbo = 1, Transmission = 2, Skid = 3, Offroad = 4, HardDrag = 5, SoftDrag = 6, Wind = 7;
        public static readonly string[] Names = { "engine", "turbo", "transmission", "skid", "offroad", "hardDrag", "softDrag", "wind" };
        public const float PitchScale = 16384f;   // u16 pitch: 0 .. 3.99 in 1/16384 steps
        public const float MaxPitch = 65535f / PitchScale;
        public const float MaxVolume = 1f;        // AudioSource.volume is clamped to 0..1 by Unity
        public static int PopCount(byte m) { int n = 0; while (m != 0) { n += m & 1; m >>= 1; } return n; }
    }

    // Allocation-free 8-role audio state (copied by value into the pose buffer).
    public struct VehicleAudioState
    {
        public byte Mask;            // bit i = role i playing
        ulong _p0, _p1, _v;          // 4 x u16 pitch, 4 x u16 pitch, 8 x u8 volume

        public ushort PitchQ(int i) { return (ushort)((i < 4 ? _p0 >> (16 * i) : _p1 >> (16 * (i - 4))) & 0xFFFF); }
        public byte VolumeQ(int i) { return (byte)((_v >> (8 * i)) & 0xFF); }
        public float Pitch(int i) { return PitchQ(i) / VehicleAudioRoles.PitchScale; }
        public float Volume(int i) { return VolumeQ(i) / 255f; }
        public bool Playing(int i) { return (Mask & (1 << i)) != 0; }

        public void SetQ(int i, ushort pitch, byte volume)
        {
            if (i < 4) _p0 = (_p0 & ~(0xFFFFUL << (16 * i))) | ((ulong)pitch << (16 * i));
            else _p1 = (_p1 & ~(0xFFFFUL << (16 * (i - 4)))) | ((ulong)pitch << (16 * (i - 4)));
            _v = (_v & ~(0xFFUL << (8 * i))) | ((ulong)volume << (8 * i));
        }

        public void Set(int i, bool playing, float pitch, float volume)
        {
            if (i < 0 || i >= VehicleAudioRoles.Count) return;
            if (!playing) { Mask = (byte)(Mask & ~(1 << i)); SetQ(i, 0, 0); return; }
            Mask = (byte)(Mask | (1 << i));
            SetQ(i, QPitch(pitch), QVolume(volume));
        }

        public static ushort QPitch(float p) { if (float.IsNaN(p) || p <= 0f) return 0; return (ushort)Math.Round(Math.Min(p, VehicleAudioRoles.MaxPitch) * VehicleAudioRoles.PitchScale); }
        public static byte QVolume(float v) { if (float.IsNaN(v) || v <= 0f) return 0; return (byte)Math.Round(Math.Min(v, VehicleAudioRoles.MaxVolume) * 255f); }

        public int WireSize { get { return 1 + 3 * VehicleAudioRoles.PopCount(Mask); } }

        public void Write(NetDataWriter w)
        {
            w.Put(Mask);
            for (int i = 0; i < VehicleAudioRoles.Count; i++) if (Playing(i)) { w.Put(PitchQ(i)); w.Put(VolumeQ(i)); }
        }

        // Exactly the bytes announced by the mask must remain (anything else is malformed).
        public static bool TryRead(NetDataReader r, out VehicleAudioState a)
        {
            a = default(VehicleAudioState);
            if (r.AvailableBytes < 1) return false;
            byte m = r.GetByte();
            if (r.AvailableBytes != 3 * VehicleAudioRoles.PopCount(m)) return false;
            a.Mask = m;
            for (int i = 0; i < VehicleAudioRoles.Count; i++) if ((m & (1 << i)) != 0) { ushort p = r.GetUShort(); byte v = r.GetByte(); a.SetQ(i, p, v); }
            return true;
        }

        // Send-worthy change: another set of playing roles, or a pitch / volume step the ear can follow.
        public const int PitchStep = 164;   // ~0.01 pitch
        public const int VolumeStep = 3;    // ~1.2 % volume
        public static bool Changed(VehicleAudioState a, VehicleAudioState b)
        {
            if (a.Mask != b.Mask) return true;
            for (int i = 0; i < VehicleAudioRoles.Count; i++)
            {
                if (!a.Playing(i)) continue;
                if (Math.Abs(a.PitchQ(i) - b.PitchQ(i)) >= PitchStep || Math.Abs(a.VolumeQ(i) - b.VolumeQ(i)) >= VolumeStep) return true;
            }
            return false;
        }

        public override string ToString()
        {
            var s = "";
            for (int i = 0; i < VehicleAudioRoles.Count; i++) if (Playing(i)) s += (s.Length > 0 ? " " : "") + VehicleAudioRoles.Names[i] + " p" + Pitch(i).ToString("0.00") + " v" + Volume(i).ToString("0.00");
            return s.Length == 0 ? "silent" : s;
        }
    }

    // ------------------------------------------------------------------------------------------- one-shot events
    public enum VehicleEventKind : byte { EngineStart = 1, EngineStop = 2, Handbrake = 3, Crash = 4, OneShot = 5 }
    // EVP.VehicleAudio one-shot clips (PlayOneTime callers): bump (FixedUpdate), hard / soft impact (onImpact), scratch, turbo dump.
    public enum VehicleClipRole : byte { None = 0, Bump = 1, HardImpact = 2, SoftImpact = 3, Scratch = 4, TurboDump = 5 }

    public struct VehicleEvent
    {
        public ushort Car;
        public ushort Seq;           // per car, sender side
        public uint TimeMs;          // sender clock (same clock as the car's VehicleSnapshot.TimeMs)
        public VehicleEventKind Kind;
        public VehicleClipRole Role; // OneShot only
        public Vec3 Local;           // car-local position (Crash, OneShot), metres, 1 cm steps
        public float Volume, Pitch;  // OneShot only
        public const int WireSize = 21;
        public const float MaxLocal = 30f;

        static short Cm(float v) { return (short)Math.Round(Math.Max(-MaxLocal, Math.Min(MaxLocal, float.IsNaN(v) ? 0f : v)) * 100f); }

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.VehicleEvent); w.Put(Car); w.Put(Seq); w.Put(TimeMs); w.Put((byte)Kind); w.Put((byte)Role);
            w.Put(Cm(Local.X)); w.Put(Cm(Local.Y)); w.Put(Cm(Local.Z));
            w.Put(VehicleAudioState.QPitch(Volume)); w.Put(VehicleAudioState.QPitch(Pitch));   // both 1/16384 steps, 0 .. 3.99
        }

        // Reader positioned after the message type byte.
        public static bool TryRead(NetDataReader r, out VehicleEvent e)
        {
            e = default(VehicleEvent);
            if (r.AvailableBytes != WireSize - 1) return false;
            e.Car = r.GetUShort(); e.Seq = r.GetUShort(); e.TimeMs = r.GetUInt(); e.Kind = (VehicleEventKind)r.GetByte(); e.Role = (VehicleClipRole)r.GetByte();
            e.Local = new Vec3(r.GetShort() / 100f, r.GetShort() / 100f, r.GetShort() / 100f);
            e.Volume = r.GetUShort() / VehicleAudioRoles.PitchScale; e.Pitch = r.GetUShort() / VehicleAudioRoles.PitchScale;
            if (e.Car == VehicleIds.None || e.Kind < VehicleEventKind.EngineStart || e.Kind > VehicleEventKind.OneShot) return false;
            if (e.Kind == VehicleEventKind.OneShot) return e.Role >= VehicleClipRole.Bump && e.Role <= VehicleClipRole.TurboDump && e.Pitch > 0f;
            return e.Role == VehicleClipRole.None;
        }
    }

    public enum VehicleEventVerdict { Accept, Duplicate, Expired, NoStream, TooMany }

    // Receiver side: per-car 64-entry sequence window (u16 wrap safe) + expiry against the newest snapshot time of that car.
    // An event is only replayed while the car's stream is live: nothing from before a reconnect / first snapshot.
    public sealed class VehicleEventFilter
    {
        public const uint MaxAgeMs = 1000;
        sealed class W { public ushort Last; public ulong Seen; public bool Has; }
        readonly Dictionary<ushort, W> _w = new Dictionary<ushort, W>();
        public int MaxTracked = FleetBook.MaxVehicles;

        public VehicleEventVerdict Check(VehicleEvent e, bool streamLive, uint lastSnapshotMs)
        {
            if (!streamLive) return VehicleEventVerdict.NoStream;
            if (unchecked((int)(lastSnapshotMs - e.TimeMs)) > (int)MaxAgeMs) return VehicleEventVerdict.Expired;
            W w;
            if (!_w.TryGetValue(e.Car, out w)) { if (_w.Count >= MaxTracked) return VehicleEventVerdict.TooMany; _w[e.Car] = w = new W(); }
            if (!w.Has) { w.Has = true; w.Last = e.Seq; w.Seen = 1; return VehicleEventVerdict.Accept; }
            int d = (short)(ushort)(e.Seq - w.Last);
            if (d > 0)
            {
                w.Seen = d >= 64 ? 1UL : (w.Seen << d) | 1UL;
                w.Last = e.Seq;
                return VehicleEventVerdict.Accept;
            }
            int back = -d;
            if (back >= 64) return VehicleEventVerdict.Expired;
            ulong bit = 1UL << back;
            if ((w.Seen & bit) != 0) return VehicleEventVerdict.Duplicate;
            w.Seen |= bit;
            return VehicleEventVerdict.Accept;
        }

        public void Forget(ushort car) { _w.Remove(car); }
        public void Clear() { _w.Clear(); }
    }

    // Sender side: at most Burst events per car per second (wheel bumps run in FixedUpdate); drops are counted, never queued.
    public sealed class VehicleEventLimiter
    {
        public int Burst = 10;
        readonly Dictionary<ushort, double> _start = new Dictionary<ushort, double>();
        readonly Dictionary<ushort, int> _n = new Dictionary<ushort, int>();
        public bool Allow(ushort car, double now)
        {
            double s; int n;
            if (!_start.TryGetValue(car, out s) || now - s >= 1.0) { _start[car] = now; _n[car] = 1; return true; }
            _n.TryGetValue(car, out n);
            if (n >= Burst) return false;
            _n[car] = n + 1;
            return true;
        }
    }

    // ------------------------------------------------------------------------------------------- deformation state
    public struct DeformEntry
    {
        public int Index; public short X, Y, Z;   // offset from the original vertex, mesh-local millimetres
        public bool Zero { get { return X == 0 && Y == 0 && Z == 0; } }
        public const float Scale = 1000f;
        public static short Q(float metres) { if (float.IsNaN(metres)) return 0; double v = Math.Round(metres * Scale); return (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, v)); }
    }

    public enum DeformKind : byte { Delta = 1, Full = 2, Request = 3 }

    // One VehicleDeform message. Full = complete state of (car, gen) in Parts parts (part 0 starts it, entries of later parts
    // follow; a Full with zero entries is a clean / reset state). Delta = absolute offsets of the listed vertices (zero offset =
    // vertex back at its original). Request = client asks the host for the Full state of a car (reconnect, gap, unknown gen).
    public struct DeformMsg
    {
        public DeformKind Kind;
        public ushort Car, Gen;
        public int Region, VertexCount;
        public uint Rev;
        public ushort Part, Parts;
        public List<DeformEntry> Entries;
        public const int HeaderSize = 1 + 1 + 2 + 2 + 4 + 4 + 4 + 2 + 2 + 2;   // type, kind, car, gen, region, vertexCount, rev, part, parts, count
        public const int MaxEntries = 100;     // <= 10 B each -> <= 1024 B per message (single UDP fragment group)
        public const int MaxVertices = 1 << 20;

        static void PutVar(NetDataWriter w, uint v) { while (v >= 0x80) { w.Put((byte)(v | 0x80)); v >>= 7; } w.Put((byte)v); }
        static bool GetVar(NetDataReader r, out uint v)
        {
            v = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                if (r.AvailableBytes < 1) return false;
                byte b = r.GetByte(); v |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
            }
            return false;
        }

        // Entries [start, start + count) of a list sorted by index.
        public void Write(NetDataWriter w, List<DeformEntry> src, int start, int count)
        {
            w.Put((byte)MsgType.VehicleDeform); w.Put((byte)Kind); w.Put(Car); w.Put(Gen); w.Put(Region); w.Put(VertexCount); w.Put(Rev); w.Put(Part); w.Put(Parts);
            w.Put((ushort)count);
            int prev = -1;
            for (int k = start; k < start + count; k++)
            {
                var e = src[k];
                PutVar(w, (uint)(e.Index - prev - 1)); prev = e.Index;
                w.Put(e.X); w.Put(e.Y); w.Put(e.Z);
            }
        }

        // Reader positioned after the message type byte. Indices strictly increasing and below VertexCount; exact length.
        public static bool TryRead(NetDataReader r, out DeformMsg m)
        {
            m = default(DeformMsg);
            if (r.AvailableBytes < HeaderSize - 1) return false;
            m.Kind = (DeformKind)r.GetByte(); m.Car = r.GetUShort(); m.Gen = r.GetUShort(); m.Region = r.GetInt(); m.VertexCount = r.GetInt(); m.Rev = r.GetUInt();
            m.Part = r.GetUShort(); m.Parts = r.GetUShort();
            int n = r.GetUShort();
            if (m.Kind < DeformKind.Delta || m.Kind > DeformKind.Request || m.Car == VehicleIds.None || n > MaxEntries) return false;
            if (m.VertexCount < 0 || m.VertexCount > MaxVertices || (m.Region != Regions.None && !Regions.IsKnown(m.Region))) return false;
            if (m.Kind == DeformKind.Full ? (m.Parts == 0 || m.Part >= m.Parts) : (m.Part != 0 || m.Parts != 1)) return false;
            if (m.Kind == DeformKind.Request && n != 0) return false;
            m.Entries = new List<DeformEntry>(n);
            int prev = -1;
            for (int k = 0; k < n; k++)
            {
                uint d; if (!GetVar(r, out d) || r.AvailableBytes < 6) return false;
                long idx = (long)prev + 1 + d;
                if (idx >= m.VertexCount) return false;
                prev = (int)idx;
                m.Entries.Add(new DeformEntry { Index = prev, X = r.GetShort(), Y = r.GetShort(), Z = r.GetShort() });
            }
            return r.AvailableBytes == 0;
        }

        public static int Size(List<DeformEntry> src, int start, int count)
        {
            int s = HeaderSize, prev = -1;
            for (int k = start; k < start + count; k++) { uint d = (uint)(src[k].Index - prev - 1); prev = src[k].Index; s += 6 + (d < 0x80 ? 1 : d < 0x4000 ? 2 : d < 0x200000 ? 3 : 4); }
            return s;
        }
    }

    // The complete damage state of one car generation: sparse non-zero offsets.
    public sealed class DeformState
    {
        public ushort Gen;            // 0 = unknown
        public int Region = Regions.None;
        public int VertexCount;       // 0 = not yet known (first report sets it)
        public uint Rev;
        public readonly SortedDictionary<int, DeformEntry> Offsets = new SortedDictionary<int, DeformEntry>();

        public void Reset(ushort gen, int region) { Gen = gen; Region = region; VertexCount = 0; Rev = 0; Offsets.Clear(); }

        public void Apply(List<DeformEntry> entries)
        {
            foreach (var e in entries)
            {
                if (e.Zero) Offsets.Remove(e.Index); else Offsets[e.Index] = e;
            }
            Rev++;
        }

        public List<DeformEntry> List() { return new List<DeformEntry>(Offsets.Values); }

        public static ushort NextGen(ushort g) { return g == ushort.MaxValue ? (ushort)1 : (ushort)(g + 1); }   // 0 stays "unknown"
    }

    public enum DeformVerdict { Accepted, NotHolder, StaleGeneration, WrongRegion, VertexMismatch, NoBook }

    // Host-authoritative book: one DeformState per car, memory only (the original never persists deformation).
    public sealed class DeformBook
    {
        readonly Dictionary<ushort, DeformState> _cars = new Dictionary<ushort, DeformState>();
        public IEnumerable<KeyValuePair<ushort, DeformState>> All { get { return _cars; } }
        public bool TryGet(ushort car, out DeformState s) { return _cars.TryGetValue(car, out s); }

        // The car's committed region (fleet record). First sight -> generation 1; another region -> genuine original reset
        // (the car travelled: MainScene recreated its object on the travelling PC) -> next generation, clean. Returns true when
        // a new generation started (the caller announces it). Reserved / unplaced cars keep their state until committed.
        public bool NoteRegion(ushort car, int region)
        {
            if (region == Regions.None || !Regions.IsKnown(region)) return false;
            DeformState s;
            if (!_cars.TryGetValue(car, out s)) { s = new DeformState(); s.Reset(1, region); _cars[car] = s; return true; }
            if (s.Region == region) return false;
            s.Reset(DeformState.NextGen(s.Gen), region);
            return true;
        }

        // A delta of the car's committed holder (sender slot) for the current generation and region.
        public DeformVerdict ApplyDelta(byte senderSlot, byte holderSlot, DeformMsg m)
        {
            DeformState s;
            if (!_cars.TryGetValue(m.Car, out s)) return DeformVerdict.NoBook;
            if (senderSlot == 0 || senderSlot != holderSlot) return DeformVerdict.NotHolder;
            if (m.Gen != s.Gen) return DeformVerdict.StaleGeneration;
            if (m.Region != s.Region) return DeformVerdict.WrongRegion;
            if (s.VertexCount != 0 && m.VertexCount != s.VertexCount) return DeformVerdict.VertexMismatch;
            s.VertexCount = m.VertexCount;
            s.Apply(m.Entries);
            return DeformVerdict.Accepted;
        }

        public void Clear() { _cars.Clear(); }
    }

    // Client mirror of the host book: Full parts (reliable ordered) assemble into a replacement; Delta applies only to the
    // same generation + region (else the client asks for a Full).
    public sealed class DeformMirror
    {
        readonly Dictionary<ushort, DeformState> _cars = new Dictionary<ushort, DeformState>();
        readonly Dictionary<ushort, DeformState> _pending = new Dictionary<ushort, DeformState>();
        readonly Dictionary<ushort, int> _nextPart = new Dictionary<ushort, int>();
        public bool TryGet(ushort car, out DeformState s) { return _cars.TryGetValue(car, out s); }

        public enum Result { Ignored, Partial, Replaced, Applied, NeedFull }

        public Result OnHost(DeformMsg m)
        {
            if (m.Kind == DeformKind.Full)
            {
                DeformState p; int next;
                if (m.Part == 0) { p = new DeformState(); p.Reset(m.Gen, m.Region); p.VertexCount = m.VertexCount; _pending[m.Car] = p; _nextPart[m.Car] = 0; }
                else if (!_pending.TryGetValue(m.Car, out p) || p.Gen != m.Gen || !_nextPart.TryGetValue(m.Car, out next) || next != m.Part) { _pending.Remove(m.Car); return Result.NeedFull; }
                foreach (var e in m.Entries) if (!e.Zero) p.Offsets[e.Index] = e;
                _nextPart[m.Car] = m.Part + 1;
                if (m.Part + 1 < m.Parts) return Result.Partial;
                p.Rev = m.Rev; _cars[m.Car] = p; _pending.Remove(m.Car); _nextPart.Remove(m.Car);
                return Result.Replaced;
            }
            if (m.Kind != DeformKind.Delta) return Result.Ignored;
            DeformState s;
            if (!_cars.TryGetValue(m.Car, out s) || s.Gen != m.Gen || s.Region != m.Region) return Result.NeedFull;
            if (s.VertexCount == 0) s.VertexCount = m.VertexCount;
            s.Apply(m.Entries); s.Rev = m.Rev;
            return Result.Applied;
        }

        // Own (holder) changes, sent to the host: kept so a local reload reconstructs them; a host rejection answers with a Full.
        public bool OnOwn(ushort car, ushort gen, int region, int vertexCount, List<DeformEntry> entries)
        {
            DeformState s;
            if (!_cars.TryGetValue(car, out s) || s.Gen != gen || s.Region != region) return false;
            if (s.VertexCount == 0) s.VertexCount = vertexCount;
            s.Apply(entries);
            return true;
        }

        public void Clear() { _cars.Clear(); _pending.Clear(); _nextPart.Clear(); }
    }

    // Holder-side diff: quantized current offsets vs. what the book already holds -> changed entries, sorted by index.
    // W9.3.1: application rules of the observer / reconstruct path (pure).
    public static class DeformApplyRules
    {
        // An empty authoritative state on a mesh nothing has deformed (fresh original object) is already shown: no vertex write,
        // no ImmediateApplyChanges (which rebuilds the mesh upload and replaces the shared MeshCollider mesh).
        public static bool SkipUpload(int stateEntries, bool localMeshClean) { return stateEntries == 0 && localMeshClean; }

        // Entries are applied only on a bound, initialised mesh of exactly the state's vertex count and only in range.
        public static bool Applicable(int stateVertexCount, int meshVertexCount, int index) { return meshVertexCount > 0 && (stateVertexCount == 0 || stateVertexCount == meshVertexCount) && index >= 0 && index < meshVertexCount; }
    }

    public static class DeformDiff
    {
        // cur[i * 3 + k] = quantized current offset; known = the state the book / mirror holds (updated in place).
        public static List<DeformEntry> Changes(short[] cur, int vertexCount, SortedDictionary<int, DeformEntry> known)
        {
            var list = new List<DeformEntry>();
            for (int i = 0; i < vertexCount; i++)
            {
                short x = cur[i * 3], y = cur[i * 3 + 1], z = cur[i * 3 + 2];
                DeformEntry k; bool has = known.TryGetValue(i, out k);
                if (has ? (k.X == x && k.Y == y && k.Z == z) : (x == 0 && y == 0 && z == 0)) continue;
                list.Add(new DeformEntry { Index = i, X = x, Y = y, Z = z });
            }
            return list;
        }
    }
}
