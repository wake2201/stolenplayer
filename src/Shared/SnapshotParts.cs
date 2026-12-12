// W10.1.2 (0.37.2): size-bounded snapshot streaming for the unreliable entity streams (MsgType 25 NpcState, 28 PoliceState,
// 29 NpcBehaviour) + the observer's per-entity state model + controlled recovery.
//
// Root cause (0.37.1 two-PC QA, both logs): NpcSync.Stream wrote a fixed 48 NPC entries per datagram (13 + 48 x 24 = 1165 B)
// and StreamBehaviour 64 entries (13 + 64 x 16 = 1037 B). LiteNetLib 1.3.1 never fragments Unreliable datagrams; its limit is
// NetPeer.GetMaxSinglePacketSize(Unreliable) = Mtu - 1 = 1023 B at connect (InitialMtu 1024). Send threw
// TooBigPacketException, NpcWorld caught it and disposed the whole NPC sync for the rest of the session.
//
// Now: every stream tick is ONE snapshot number; SnapshotParts.Plan measures the real serialized length on the writer (header
// + entry by entry) and closes a part before it would exceed the connection's limit (asked per tick: MTU discovery may raise
// it). Parts are self-contained (header carries region, authority generation, sender, snapshot, part / parts). The receiver
// (SnapshotModel) keeps the newest snapshot number PER ENTITY, so parts of one snapshot never discard each other, a late part
// of an older snapshot only loses against entities a newer snapshot already updated, and a lost part is healed by the next
// change / heartbeat (full snapshot every 1 s) or an explicit resync request (MsgType 30).
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct SnapshotHeader
    {
        public int Region; public ushort Generation; public byte Sender; public uint Snapshot; public byte Part, Parts, Count;
        public override string ToString() { return "region " + Region + " gen " + Generation + " P" + Sender + " snapshot " + Snapshot + " part " + (Part + 1) + "/" + Parts + " (" + Count + " entries)"; }
    }

    public static class SnapshotParts
    {
        public const int HeaderSize = 1 + 4 + 2 + 1 + 4 + 1 + 1 + 1;   // 15 B
        public const int MaxPartsPerSnapshot = 255, MaxEntriesPerPart = 255;
        public delegate void Put<T>(NetDataWriter w, T e);

        public static void WriteHeader(NetDataWriter w, MsgType type, int region, ushort generation, byte sender, uint snapshot, byte part, byte parts, byte count)
        {
            w.Put((byte)type); w.Put(region); w.Put(generation); w.Put(sender); w.Put(snapshot); w.Put(part); w.Put(parts); w.Put(count);
        }

        // Reader positioned after the type byte.
        public static bool ReadHeader(NetDataReader r, out SnapshotHeader h)
        {
            h = default(SnapshotHeader);
            if (r.AvailableBytes < HeaderSize - 1) return false;
            h.Region = r.GetInt(); h.Generation = r.GetUShort(); h.Sender = r.GetByte(); h.Snapshot = r.GetUInt(); h.Part = r.GetByte(); h.Parts = r.GetByte(); h.Count = r.GetByte();
            return h.Count != 0 && h.Parts != 0 && h.Part < h.Parts && h.Sender != 0 && h.Sender <= 7;
        }

        // Splits list into parts whose REAL serialized size (header + entries, measured on `scratch`) stays <= maxPacket.
        // `ends` receives the exclusive end index of each part. False: one entry + header alone exceeds maxPacket, or more than
        // 255 parts would be needed (the caller logs and sends nothing).
        public static bool Plan<T>(NetDataWriter scratch, List<T> list, Put<T> put, int maxPacket, List<int> ends)
        {
            ends.Clear();
            if (list.Count == 0) return true;
            scratch.Reset(); WriteHeader(scratch, 0, 0, 0, 1, 0, 0, 1, 0);
            int inPart = 0;
            for (int i = 0; i < list.Count; i++)
            {
                put(scratch, list[i]);
                if (scratch.Length > maxPacket || inPart == MaxEntriesPerPart)
                {
                    if (inPart == 0) { ends.Clear(); return false; }
                    ends.Add(i);
                    scratch.Reset(); WriteHeader(scratch, 0, 0, 0, 1, 0, 0, 1, 0); put(scratch, list[i]);
                    if (scratch.Length > maxPacket) { ends.Clear(); return false; }
                    inPart = 0;
                }
                inPart++;
            }
            ends.Add(list.Count);
            if (ends.Count > MaxPartsPerSnapshot) { ends.Clear(); return false; }
            return true;
        }

        // Writes every planned part of one snapshot and hands it to `send` (false = transport refused it). Returns parts sent.
        public static int Send<T>(NetDataWriter w, MsgType type, int region, ushort generation, byte sender, uint snapshot, List<T> list, Put<T> put, List<int> ends,
            Func<NetDataWriter, bool> send, ref int largest, ref int refused, List<int> sizes)
        {
            int sent = 0, from = 0;
            for (int p = 0; p < ends.Count; p++)
            {
                int to = ends[p];
                w.Reset(); WriteHeader(w, type, region, generation, sender, snapshot, (byte)p, (byte)ends.Count, (byte)(to - from));
                for (int i = from; i < to; i++) put(w, list[i]);
                if (sizes != null) sizes.Add(w.Length);
                if (w.Length > largest) largest = w.Length;
                if (send(w)) sent++; else refused++;
                from = to;
            }
            return sent;
        }
    }

    // W10.1.2: controlled recovery of a per-frame system after an exception (retry after a backoff, disabled only after
    // MaxFailures failures in a short window, never after one).
    public sealed class RecoveryGate
    {
        public const int MaxFailures = 5; public const double WindowSeconds = 60, BackoffSeconds = 2;
        readonly Queue<double> _recent = new Queue<double>();
        double _resumeAt; public bool Disabled, Recovering; public long Failures, Recoveries;
        public bool CanRun(double now) { return !Disabled && now >= _resumeAt; }
        // Records one failure; false = disabled for good (MaxFailures within WindowSeconds).
        public bool OnFailure(double now)
        {
            Failures++; _recent.Enqueue(now);
            while (_recent.Count > 0 && now - _recent.Peek() > WindowSeconds) _recent.Dequeue();
            if (_recent.Count >= MaxFailures) { Disabled = true; return false; }
            _resumeAt = now + BackoffSeconds; Recovering = true; return true;
        }
        // Call after a successful run; true once when a recovery completed.
        public bool OnSuccess() { if (!Recovering) return false; Recovering = false; Recoveries++; return true; }
    }
}
