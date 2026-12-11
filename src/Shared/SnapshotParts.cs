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

    public enum SnapshotRx : byte { Malformed, NotAuthority, Stale, Fresh }

    // The production send / receive path shared by the plugin (NpcSync, PoliceReplica) and the transport integration test
    // (tests/NpcTransportTests.cs): limit = the connection's GetMaxSinglePacketSize(Unreliable), planned on real bytes,
    // sent through SessionNode.TrySend; received through the codec + authority check + SnapshotModel.
    public static class SnapshotStream
    {
        public struct Result { public bool Planned; public int Entries, Parts, Sent, Refused, Largest, Limit; }

        public static Result Send<T>(SessionNode node, NetDataWriter w, NetDataWriter scratch, List<int> ends, MsgType type, int region, ushort generation, byte sender, uint snapshot,
            List<T> list, SnapshotParts.Put<T> put, Func<NetDataWriter, bool> send, List<int> sizes)
        {
            var res = new Result { Entries = list.Count, Limit = node.MaxSinglePacket(LiteNetLib.DeliveryMethod.Unreliable) };
            if (list.Count == 0) { res.Planned = true; return res; }
            if (!SnapshotParts.Plan(scratch, list, put, res.Limit, ends)) return res;
            res.Planned = true; res.Parts = ends.Count;
            res.Sent = SnapshotParts.Send(w, type, region, generation, sender, snapshot, list, put, ends, send, ref res.Largest, ref res.Refused, sizes);
            return res;
        }

        public static SnapshotRx ReceiveStates(NetDataReader r, Func<SnapshotHeader, bool> authority, SnapshotModel<NpcState> model, List<NpcState> rx, List<NpcState> fresh, out SnapshotHeader h)
        {
            fresh.Clear();
            if (!NpcStateCodec.TryRead(r, out h, rx)) return SnapshotRx.Malformed;
            if (!authority(h)) return SnapshotRx.NotAuthority;
            return model.Accept(h, rx, fresh) > 0 ? SnapshotRx.Fresh : SnapshotRx.Stale;
        }

        public static SnapshotRx ReceiveBehaviour(NetDataReader r, Func<SnapshotHeader, bool> authority, SnapshotModel<NpcBehaviour> model, List<NpcBehaviour> rx, List<NpcBehaviour> fresh, out SnapshotHeader h)
        {
            fresh.Clear();
            if (!NpcBehaviourCodec.TryRead(r, out h, rx)) return SnapshotRx.Malformed;
            if (!authority(h)) return SnapshotRx.NotAuthority;
            return model.Accept(h, rx, fresh) > 0 ? SnapshotRx.Fresh : SnapshotRx.Stale;
        }
    }

    // Observer side: the newest accepted state per entity of the current authority period (region + generation + sender).
    // A packet changes an entity only when its snapshot number is newer than the one that entity was last set from.
    public sealed class SnapshotModel<T> where T : struct
    {
        struct Slot { public uint Snap; public T Value; }
        readonly Func<T, uint> _key;
        readonly Dictionary<uint, Slot> _slots = new Dictionary<uint, Slot>();
        int _region = int.MinValue; ushort _gen; byte _sender; bool _any; uint _newest;
        public long Packets, Accepted, Stale, PeriodResets;
        public SnapshotModel(Func<T, uint> key) { _key = key; }

        public int Count { get { return _slots.Count; } }
        public uint NewestSnapshot { get { return _newest; } }
        public bool Contains(uint key) { return _slots.ContainsKey(key); }
        public bool TryGet(uint key, out T value) { Slot s; if (_slots.TryGetValue(key, out s)) { value = s.Value; return true; } value = default(T); return false; }
        public void Keys(List<uint> into) { into.Clear(); foreach (var k in _slots.Keys) into.Add(k); }
        public void Reset() { _any = false; _slots.Clear(); _newest = 0; }

        // `fresh` receives the entries of this packet that are newer than what the model held (to apply to the game objects).
        public int Accept(SnapshotHeader h, List<T> rx, List<T> fresh)
        {
            fresh.Clear(); Packets++;
            if (!_any || h.Region != _region || h.Generation != _gen || h.Sender != _sender)
            { _slots.Clear(); _region = h.Region; _gen = h.Generation; _sender = h.Sender; _any = true; _newest = h.Snapshot; PeriodResets++; }
            else if (NpcStateRules.Newer(_newest, h.Snapshot)) _newest = h.Snapshot;
            for (int i = 0; i < rx.Count; i++)
            {
                var e = rx[i]; uint k = _key(e); Slot s;
                if (_slots.TryGetValue(k, out s) && !NpcStateRules.Newer(s.Snap, h.Snapshot)) { Stale++; continue; }
                _slots[k] = new Slot { Snap = h.Snapshot, Value = e }; fresh.Add(e); Accepted++;
            }
            return fresh.Count;
        }
    }

    // MsgType 30 NpcResync (reliable, observer -> authority): "send me a full snapshot now" (region, the generation the observer
    // accepts, requester slot, reason). The authority answers by forcing its next tick to a full state + behaviour snapshot.
    public static class NpcResyncCodec
    {
        public const byte ReasonNoState = 1, ReasonStale = 2, ReasonRecovered = 3, ReasonDigest = 4, ReasonJoin = 5;   // 4 / 5: W10.3 digest mismatch / observer start
        public const int Size = 1 + 4 + 2 + 1 + 1;
        public static void Write(NetDataWriter w, int region, ushort generation, byte requester, byte reason) { w.Put((byte)MsgType.NpcResync); w.Put(region); w.Put(generation); w.Put(requester); w.Put(reason); }
        public static bool TryRead(NetDataReader r, out int region, out ushort generation, out byte requester, out byte reason)
        {
            region = 0; generation = 0; requester = 0; reason = 0;
            if (r.AvailableBytes != Size - 1) return false;
            region = r.GetInt(); generation = r.GetUShort(); requester = r.GetByte(); reason = r.GetByte();
            return requester != 0 && requester <= 7;
        }
    }

    // Observer starvation rules: an observed NPC set must not stay without valid states.
    public static class ObserverRules
    {
        public const double ResyncAfterSeconds = 2.0, ResyncEverySeconds = 2.0, ReleaseAfterSeconds = 8.0;
        // Missing = observed NPCs never set / not refreshed for StaleSeconds while observing.
        public static bool AskResync(double observingFor, int missing, double sinceLastAsk) { return missing > 0 && observingFor >= ResyncAfterSeconds && sinceLastAsk >= ResyncEverySeconds; }
        // No accepted state at all for ReleaseAfterSeconds: hand the NPCs back to this PC's original AI (degraded, logged)
        // instead of freezing them; the next accepted packet observes them again.
        public static bool Release(double sinceLastRx, double observingFor) { return observingFor >= ReleaseAfterSeconds && sinceLastRx >= ReleaseAfterSeconds; }
    }

    // Controlled recovery of a per-frame subsystem after an exception: retry after a backoff, give up only after repeated
    // failures in a short window (never after one).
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
