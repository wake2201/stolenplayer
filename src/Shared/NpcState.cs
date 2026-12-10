// W10 phase 5: resident / dog / jail-guard state stream (wire + pure rules). Unity side: src/Plugin/NpcSync.cs.
// The region's NPC authority (src/Shared/NpcAuthority.cs) runs the ORIGINAL AI.Update of every census-identified AI (residents,
// dogs = AI.isDog, jail guards = AI.isJailMan: one class). Every 0.1 s it sends the NPCs whose state changed, and all of
// them every HeartbeatSeconds (MsgType 25, unreliable, own sequence filter): position, yaw, the dominant playing legacy
// Animation clip (FNV-1a name hash), behaviour flags and peace_amount. The other PC (observer) skips the decision part of
// AI.Update (transpiler, the original per-player presentation block IL_257c..IL_278c still runs), interpolates the pose,
// cross-fades the same original clip and writes the streamed flags into the original fields.
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct NpcState
    {
        public uint Hash, Clip; public float X, Y, Z; public ushort Yaw; public byte Flags, Peace;
        public const int WireSize = 4 + 12 + 2 + 4 + 1 + 1;   // 24 B
        public const byte Active = 1, EscapeHome = 2, SeesPlayer = 4, CallingCops = 8, Asleep = 16, Sitting = 32, CheckItOut = 64, Dog = 128;
        public bool Has(byte f) { return (Flags & f) != 0; }
    }

    public static class NpcStateCodec
    {
        public const int MaxEntries = 48, HeaderSize = 1 + 4 + 2 + 1 + 4 + 1;   // 48 x 24 + 13 = 1165 B < one UDP MTU

        public static void Write(NetDataWriter w, int region, ushort generation, byte sender, uint seq, List<NpcState> list, int from, int count) { WriteAs(w, MsgType.NpcState, region, generation, sender, seq, list, from, count); }

        // W10 phase 7: the same layout carries the police entities of an incident (MsgType 28 PoliceState).
        public static void WriteAs(NetDataWriter w, MsgType type, int region, ushort generation, byte sender, uint seq, List<NpcState> list, int from, int count)
        {
            w.Put((byte)type); w.Put(region); w.Put(generation); w.Put(sender); w.Put(seq); w.Put((byte)count);
            for (int i = from; i < from + count; i++)
            {
                var s = list[i];
                w.Put(s.Hash); w.Put(s.X); w.Put(s.Y); w.Put(s.Z); w.Put(s.Yaw); w.Put(s.Clip); w.Put(s.Flags); w.Put(s.Peace);
            }
        }

        // Reader positioned after the type byte.
        public static bool TryRead(NetDataReader r, out int region, out ushort generation, out byte sender, out uint seq, List<NpcState> into)
        {
            region = 0; generation = 0; sender = 0; seq = 0; into.Clear();
            if (r.AvailableBytes < HeaderSize - 1) return false;
            region = r.GetInt(); generation = r.GetUShort(); sender = r.GetByte(); seq = r.GetUInt(); int n = r.GetByte();
            if (n == 0 || n > MaxEntries || r.AvailableBytes != n * NpcState.WireSize || sender == 0 || sender > 7) return false;
            for (int i = 0; i < n; i++)
            {
                var s = new NpcState { Hash = r.GetUInt(), X = r.GetFloat(), Y = r.GetFloat(), Z = r.GetFloat(), Yaw = r.GetUShort(), Clip = r.GetUInt(), Flags = r.GetByte(), Peace = r.GetByte() };
                if (s.Hash == 0 || float.IsNaN(s.X) || float.IsNaN(s.Y) || float.IsNaN(s.Z) || s.X > 1e5f || s.X < -1e5f || s.Y > 1e5f || s.Y < -1e5f || s.Z > 1e5f || s.Z < -1e5f) { into.Clear(); return false; }
                into.Add(s);
            }
            return true;
        }
    }

    public static class NpcStateRules
    {
        public const double SendSeconds = 0.1, HeartbeatSeconds = 1.0, StaleSeconds = 3.0;
        public const float MoveEpsilon = 0.02f, SnapDistance = 4f, Smoothing = 10f;
        public const int YawEpsilon = 92;   // ~0.5 degree in 1/65536 turns

        public static ushort Yaw(float degrees) { float d = degrees % 360f; if (d < 0) d += 360f; return (ushort)((int)(d / 360f * 65536f + 0.5f) & 0xFFFF); }
        public static float Degrees(ushort yaw) { return yaw * 360f / 65536f; }

        public static bool Changed(NpcState a, NpcState b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            if (dx * dx + dy * dy + dz * dz > MoveEpsilon * MoveEpsilon) return true;
            int dyaw = (a.Yaw - b.Yaw) & 0xFFFF; if (dyaw > 32768) dyaw = 65536 - dyaw;
            return dyaw > YawEpsilon || a.Clip != b.Clip || a.Flags != b.Flags || a.Peace != b.Peace;
        }

        public static byte Peace(float v) { return (byte)(v <= 0f ? 0 : v >= 255f ? 255 : (int)(v + 0.5f)); }

        // FNV-1a of the clip name (empty / null = 0 = no clip).
        public static uint ClipHash(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            uint h = 2166136261u;
            for (int i = 0; i < name.Length; i++) { h ^= name[i]; h *= 16777619u; }
            return h == 0 ? 1u : h;
        }

        // Exponential approach factor for one frame (frame-rate independent); 1 = snap.
        public static float Blend(float dt, float distance)
        {
            if (distance > SnapDistance) return 1f;
            double f = 1.0 - System.Math.Exp(-Smoothing * (dt < 0 ? 0 : dt));
            return (float)(f > 1.0 ? 1.0 : f);
        }

        // Newer sequence of the same authority generation (wrap-aware); a new generation / region resets the filter.
        public static bool Newer(uint last, uint seq) { return (int)(seq - last) > 0; }
    }

    public sealed class NpcStreamFilter
    {
        int _region = int.MinValue; ushort _gen; byte _sender; uint _last; bool _any;
        public long Stale;
        public bool Accept(int region, ushort gen, byte sender, uint seq)
        {
            if (!_any || region != _region || gen != _gen || sender != _sender) { _region = region; _gen = gen; _sender = sender; _last = seq; _any = true; return true; }
            if (!NpcStateRules.Newer(_last, seq)) { Stale++; return false; }
            _last = seq; return true;
        }
        public void Reset() { _any = false; }
    }
}
