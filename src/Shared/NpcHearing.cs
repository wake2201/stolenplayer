// W9.1 (WP11) resident hearing bridge (pure; Unity side src/Plugin/NpcHearSync.cs).
//   The original resident reaction to a noise is AI.HeardSoundAction(pos, flag, checkOutTime) (wakes a sleeper - moves it
//   off BedPointSit -, enables its RichAI, AllBoolsFalse, heardPos = pos -> walks to the noise). Whichever PC's own original
//   perception triggers it for a census-identified resident reports {resident id, pos, flag, time}; the host appends it to
//   a bounded, host-committed log (first committed order); the other PC replays the same original call on the same resident
//   (same census path id), so both PCs wake the same resident and send it to the same noise location (P1 noise and P2 noise
//   alike). Scope stated honestly: after the reaction each PC continues the original AI locally (no position authority).
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct NpcHeard
    {
        public int Ns; public uint Hash; public Vec3 Pos; public bool Flag; public float Time; public byte Origin;
        public const int WireSize = 4 + 4 + 12 + 1 + 4 + 1;   // 26 B

        public byte[] ToBytes() { var w = new NetDataWriter(); Put(w); return w.CopyData(); }
        public void Put(NetDataWriter w) { w.Put(Ns); w.Put(Hash); w.Put(Pos.X); w.Put(Pos.Y); w.Put(Pos.Z); w.Put(Flag); w.Put(Time); w.Put(Origin); }
        public static bool TryRead(NetDataReader r, out NpcHeard h)
        {
            h = default(NpcHeard);
            if (r.AvailableBytes < WireSize) return false;
            h.Ns = r.GetInt(); h.Hash = r.GetUInt(); h.Pos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat()); h.Flag = r.GetBool(); h.Time = r.GetFloat(); h.Origin = r.GetByte();
            return Valid(h);
        }
        public static bool TryParse(byte[] b, out NpcHeard h) { h = default(NpcHeard); return b != null && b.Length == WireSize && TryRead(new NetDataReader(b), out h); }
        public static bool Valid(NpcHeard h)
        {
            return h.Hash != 0 && (h.Origin == 1 || h.Origin == 2) && Finite(h.Pos.X) && Finite(h.Pos.Y) && Finite(h.Pos.Z)
                && Math.Abs(h.Pos.X) < 100000f && Math.Abs(h.Pos.Y) < 100000f && Math.Abs(h.Pos.Z) < 100000f && Finite(h.Time) && h.Time >= 0f && h.Time <= 600f;
        }
        static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }
    }

    // Host-committed window of the last reactions ("TSNH" v1): Seq = total appended; the observer replays Seq > its watermark.
    public sealed class NpcHearLog
    {
        public const uint Magic = 0x484E5354;   // "TSNH"
        public const byte Version = 1;
        public const int MaxItems = 16;
        public uint Seq; public readonly List<NpcHeard> Items = new List<NpcHeard>();

        public void Append(NpcHeard h) { Seq++; Items.Add(h); if (Items.Count > MaxItems) Items.RemoveAt(0); }

        // Entries after watermark `seen` (oldest first); a gap larger than the window replays only what is still there.
        public int From(uint seen) { long first = (long)Seq - Items.Count; long start = Math.Max((long)seen, first); return (int)(start - first); }

        public byte[] Encode()
        {
            var w = new NetDataWriter(); w.Put(Magic); w.Put(Version); w.Put(Seq); w.Put((byte)Items.Count);
            foreach (var h in Items) h.Put(w);
            return w.CopyData();
        }

        public static bool TryDecode(byte[] b, out NpcHearLog log)
        {
            log = null;
            try
            {
                if (b == null || b.Length < 10) return false;
                var r = new NetDataReader(b);
                if (r.GetUInt() != Magic || r.GetByte() != Version) return false;
                var l = new NpcHearLog { Seq = r.GetUInt() }; int n = r.GetByte();
                if (n > MaxItems || n > l.Seq) return false;
                for (int i = 0; i < n; i++) { NpcHeard h; if (!NpcHeard.TryRead(r, out h)) return false; l.Items.Add(h); }
                if (r.AvailableBytes != 0) return false;
                log = l; return true;
            }
            catch { return false; }
        }
    }
}
