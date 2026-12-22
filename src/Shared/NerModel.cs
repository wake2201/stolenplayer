// W11 Native Entity Replication - model and rules (pure C#, used by the plugin and by tests/W11Tests.cs over real LiteNetLib).
//   NerLeaseBook   host: region simulation lease (first present player keeps it; revoke -> release -> grant; epochs).
//   NerInbound     receiver of ONE owner's region stream: baseline assembly, event buffering while loading, strict per-owner
//                  ordering (duplicates dropped, gaps -> resync, never local simulation).
//   NerOutbound    owner side: event sequence + baseline ids.
//   NerBook        receiver's book of the entities another PC simulates (owner, life, newest state per entity).
//   NerLedger      owner side: lives of its entities (+1 per spawn), dynamic ids.
//   NerClock / NerInterp   timestamped interpolation of the owner's states (owner timeline mapped to local time).
//   NerRate        adaptive per-entity send interval by relevance (distance to the other player) + change thresholds.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    // ------------------------------------------------------------------ lease (host)
    public struct NerPlayer
    {
        public bool Connected;     // session peer connected (host: always true for itself)
        public bool Loading;       // LifeBits.Busy: loading / time skip / menu - not simulating
        public double FrozenSince; // first time LifeBits Paused / Down was seen (timeScale 0 on that PC); < 0 = running
    }

    public static class NerTransfer
    {
        public static bool Advance(NerLease old, NerLease next)
        {
            if (next.Epoch == 0) return false;
            if (next.Phase == NerLeasePhase.None) { if (next.Owner != 0 || next.Next != 0) return false; }
            else if (next.Owner < 1 || next.Owner > 2) return false;
            else if (next.Phase == NerLeasePhase.Granted) { if (next.Next != 0) return false; }
            else if (next.Phase != NerLeasePhase.Revoking || next.Next != 3 - next.Owner) return false;
            if (old.Epoch == 0) return true; // reconnect snapshot
            if (old.Region != next.Region) return false;
            if (old.Epoch != next.Epoch) return (ushort)(next.Epoch - old.Epoch) < 32768 && next.Phase == NerLeasePhase.Granted;
            return (next.Phase == NerLeasePhase.None && old.Phase != NerLeasePhase.None)
                || (next.Phase == NerLeasePhase.Revoking && old.Holds(next.Owner));
        }

        public static bool Matches(NerLease lease, ushort epoch, byte sender, bool final)
        {
            return epoch != 0 && epoch == lease.Epoch && sender == lease.Owner &&
                lease.Phase == (final ? NerLeasePhase.Revoking : NerLeasePhase.Granted);
        }

        public const ushort AgentKnown = 0x40, AgentEnabled = 0x80;
        public static ushort Navigation(bool enabled) { return (ushort)(AgentKnown | (enabled ? AgentEnabled : 0)); }
        public static bool Restore(ushort flags, bool previous)
        {
            return (flags & AgentKnown) == 0 ? previous : (flags & AgentEnabled) != 0;
        }

        // NPCFIX: a takeover from a final baseline waits only for natives that exist on the new simulator and still lack the final
        // state, and never longer than HandoverWaitSeconds (QA4WORLD: forever, also for keys without a native on that PC).
        public const double HandoverWaitSeconds = 3.0;
        public static bool HandoverReady(int existingWithoutState, double waitedSeconds)
        {
            return existingWithoutState <= 0 || waitedSeconds >= HandoverWaitSeconds;
        }
    }

    // NPCFIX diagnostics: why a perception / hit action of the other player did not reach the original AI on the simulating PC.
    // Same checks and order as NerWorld.OnAction before (region, own echo, entity, native, simulated here, encounter life).
    public static class NerActionDrop
    {
        public const byte None = 0, OtherRegion = 1, OwnAction = 2, UnknownEntity = 3, NoNative = 4, NotSimulatedHere = 5, StaleLife = 6, EndedAttempt = 7, Count = 8;
        static readonly string[] _names = { "-", "other region", "own action", "unknown entity", "no native", "not simulated here", "stale life", "ended jail attempt" };

        public static byte Classify(bool sameRegion, bool fromMe, bool known, bool alive, bool local, bool lifeOk)
        {
            if (!sameRegion) return OtherRegion;
            if (fromMe) return OwnAction;
            if (!known) return UnknownEntity;
            if (!alive) return NoNative;
            if (!local) return NotSimulatedHere;
            return lifeOk ? None : StaleLife;
        }

        public static string Name(byte reason) { return reason < _names.Length ? _names[reason] : "r" + reason; }

        public static string Summary(long[] counts)
        {
            long total = 0; for (int i = 1; i < counts.Length; i++) total += counts[i];
            if (total == 0) return "0";
            var sb = new System.Text.StringBuilder(); sb.Append(total).Append(" (");
            bool first = true;
            for (int i = 1; i < counts.Length; i++) if (counts[i] != 0) { if (!first) sb.Append(", "); sb.Append(Name((byte)i)).Append(' ').Append(counts[i]); first = false; }
            return sb.Append(')').ToString();
        }
    }

    public sealed class NerLeaseBook
    {
        public const double FrozenGraceSeconds = 5.0;   // a short pause / caught screen does not move the region (A1)
        public const double ReleaseTimeoutSeconds = 3.0;
        public const double LoadingGraceSeconds = 1.0;
        sealed class R { public NerLease L; public readonly double[] Arrived = NewArrivals(); public double RevokeAt; public double LoadingSince = -1; }
        readonly Dictionary<int, R> _r = new Dictionary<int, R>();
        public long Grants, Revokes, Releases, Timeouts, Departures;

        static double[] NewArrivals() { var a = new double[8]; for (int i = 0; i < a.Length; i++) a[i] = double.MaxValue; return a; }
        public bool TryGet(int region, out NerLease l) { R r; if (_r.TryGetValue(region, out r)) { l = r.L; return true; } l = default(NerLease); return false; }
        public void All(List<NerLease> into) { into.Clear(); foreach (var r in _r.Values) into.Add(r.L); }
        public byte Owner(int region) { R r; return _r.TryGetValue(region, out r) && r.L.Phase == NerLeasePhase.Granted ? r.L.Owner : (byte)0; }

        static bool Available(NerPlayer p, double now) { return p.Connected && !p.Loading && (p.FrozenSince < 0 || now - p.FrozenSince < FrozenGraceSeconds); }

        // A live pair requires the ordered release. A timeout alone does not prove that the simulator stopped.
        public bool TickConnected(int region, byte present, NerPlayer[] players, double now, out NerLease changed)
        {
            NerLease active;
            if (TryGet(region, out active) && active.Phase == NerLeasePhase.Revoking &&
                (present & 6) == 6 && players[1].Connected && players[2].Connected)
            { changed = default(NerLease); return false; }
            return Tick(region, present, players, now, out changed);
        }

        // One host tick for a region. present: bit per slot (host-committed WOBJ membership, not away); players indexed by slot.
        // Returns true and the new lease when the record changed (to be broadcast).
        public bool Tick(int region, byte present, NerPlayer[] players, double now, out NerLease changed)
        {
            changed = default(NerLease);
            R r; if (!_r.TryGetValue(region, out r)) { r = new R(); r.L.Region = region; _r[region] = r; }
            byte cands = 0;
            for (int s = 1; s <= 7 && s < players.Length; s++)
            {
                bool p = (present & (1 << s)) != 0 && players[s].Connected;
                if (p) { cands |= (byte)(1 << s); if (r.Arrived[s] == double.MaxValue) r.Arrived[s] = now; }
                else r.Arrived[s] = double.MaxValue;
            }
            var l = r.L; byte owner = l.Owner;
            bool ownerHere = owner != 0 && (cands & (1 << owner)) != 0;
            switch (l.Phase)
            {
                case NerLeasePhase.None:
                    if (cands == 0) return false;
                    return Grant(r, Best(cands, r, players, now, 0), now, out changed);
                case NerLeasePhase.Granted:
                    if (!ownerHere)
                    {
                        Departures++;
                        if (cands == 0) { r.L.Phase = NerLeasePhase.None; r.L.Owner = 0; r.L.Next = 0; changed = r.L; return true; }
                        return Grant(r, Best(cands, r, players, now, 0), now, out changed);
                    }
                    var op = players[owner];
                    if (op.Loading) { if (r.LoadingSince < 0) r.LoadingSince = now; } else r.LoadingSince = -1;
                    bool unavailable = (op.Loading && now - r.LoadingSince >= LoadingGraceSeconds) || (op.FrozenSince >= 0 && now - op.FrozenSince >= FrozenGraceSeconds);
                    if (!unavailable) return false;
                    byte next = Best((byte)(cands & ~(1 << owner)), r, players, now, owner);
                    if (next == 0 || !Available(players[next], now)) return false;   // nobody better: the owner keeps it
                    r.L.Phase = NerLeasePhase.Revoking; r.L.Next = next; r.RevokeAt = now; Revokes++;
                    changed = r.L; return true;
                case NerLeasePhase.Revoking:
                    byte target = r.L.Next;
                    bool targetOk = target != 0 && (cands & (1 << target)) != 0;
                    if (!ownerHere)
                    {
                        Departures++;
                        if (cands == 0) { r.L.Phase = NerLeasePhase.None; r.L.Owner = 0; r.L.Next = 0; changed = r.L; return true; }
                        return Grant(r, targetOk ? target : Best(cands, r, players, now, 0), now, out changed);
                    }
                    if (now - r.RevokeAt < ReleaseTimeoutSeconds) return false;
                    Timeouts++;
                    return Grant(r, targetOk ? target : owner, now, out changed);
            }
            return false;
        }

        // The holder released (final baseline already sent before this message on the same ordered channel).
        public bool OnRelease(NerRelease rel, double now, out NerLease changed)
        {
            changed = default(NerLease);
            R r; if (!_r.TryGetValue(rel.Region, out r)) return false;
            if (r.L.Phase != NerLeasePhase.Revoking || r.L.Epoch != rel.Epoch || r.L.Owner != rel.Slot) return false;
            Releases++;
            return Grant(r, r.L.Next != 0 ? r.L.Next : rel.Slot, now, out changed);
        }

        bool Grant(R r, byte slot, double now, out NerLease changed)
        {
            changed = default(NerLease);
            if (slot == 0) return false;
            r.L.Epoch = (ushort)(r.L.Epoch == ushort.MaxValue ? 1 : r.L.Epoch + 1);
            r.L.Owner = slot; r.L.Phase = NerLeasePhase.Granted; r.L.Next = 0; r.LoadingSince = -1; Grants++;
            changed = r.L; return true;
        }

        // Available candidates first (earliest arrival), else any present candidate (earliest arrival).
        static byte Best(byte mask, R r, NerPlayer[] players, double now, byte exclude)
        {
            byte best = 0; double t = double.MaxValue; bool bestAvail = false;
            for (int s = 1; s <= 7 && s < players.Length; s++)
            {
                if ((mask & (1 << s)) == 0 || s == exclude) continue;
                bool a = Available(players[s], now);
                if (best == 0 || (a && !bestAvail) || (a == bestAvail && r.Arrived[s] < t)) { best = (byte)s; t = r.Arrived[s]; bestAvail = a; }
            }
            return best;
        }

        public void Forget(int region) { _r.Remove(region); }
        public void Clear() { _r.Clear(); }
    }

    // ------------------------------------------------------------------ receiver: one owner's region stream
    public enum NerInboundResult : byte { Ignored, Buffered, Ready, Duplicate, Gap, Overflow }

    public sealed class NerInbound
    {
        public const int MaxBuffered = 2048;
        public readonly int Region; public readonly byte Owner;
        public bool Live { get; private set; }
        public uint NextSeq { get; private set; }
        public uint BaselineId { get; private set; }
        public uint BaselineSeq { get; private set; }
        public bool NeedsResync { get; private set; }
        NerBaselineHeader _hdr; bool _assembling; int _nextPart;
        readonly List<NerRecord> _parts = new List<NerRecord>(128);
        readonly List<NerEvent> _buffer = new List<NerEvent>(64);
        public long Baselines, Events, Buffered, Duplicates, Gaps, Overflows, DroppedByBaseline, PartErrors;

        public NerInbound(int region, byte owner) { Region = region; Owner = owner; }

        // Baseline parts arrive in order on the ordered entity channel. Returns true when a COMPLETE baseline is in `complete`
        // (the caller applies it, then calls DrainAfterBaseline).
        public bool OnBaselinePart(NerBaselineHeader h, List<NerRecord> recs, List<NerRecord> complete)
        {
            complete.Clear();
            if (h.Region != Region || h.Owner != Owner || h.Parts == 0 || h.Parts > 256 || h.Part >= h.Parts || h.Id == 0 ||
                (Baselines != 0 && (unchecked((int)(h.Id - BaselineId)) <= 0 || h.EventSeq < BaselineSeq)) ||
                (_assembling && unchecked((int)(h.Id - _hdr.Id)) < 0)) return false;
            if (h.Part == 0) { _hdr = h; _assembling = true; _nextPart = 0; _parts.Clear(); }
            if (!_assembling || h.Id != _hdr.Id || h.Epoch != _hdr.Epoch || h.EventSeq != _hdr.EventSeq || h.Snapshot != _hdr.Snapshot || h.Reason != _hdr.Reason || h.Parts != _hdr.Parts || h.Part != _nextPart || recs.Count != h.Count) { PartErrors++; _assembling = false; NeedsResync = true; return false; }
            _parts.AddRange(recs); _nextPart++;
            if (_nextPart < h.Parts) return false;
            _assembling = false;
            complete.AddRange(_parts); _parts.Clear();
            Live = true; NeedsResync = false; BaselineId = h.Id; BaselineSeq = h.EventSeq; NextSeq = h.EventSeq + 1; Baselines++;
            return true;
        }

        // After a baseline was applied: buffered events not contained in it, in order. A hole -> resync (events stay buffered).
        public void DrainAfterBaseline(List<NerEvent> ready)
        {
            ready.Clear();
            if (!Live || _buffer.Count == 0) return;
            _buffer.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            int k = 0;
            for (; k < _buffer.Count; k++)
            {
                var e = _buffer[k];
                if (e.Seq < NextSeq) { DroppedByBaseline++; continue; }
                if (e.Seq != NextSeq) break;
                ready.Add(e); NextSeq++; Events++;
            }
            _buffer.RemoveRange(0, k);
            if (_buffer.Count > 0) { Gaps++; Live = false; NeedsResync = true; }
        }

        public NerInboundResult OnEvent(NerEvent e, List<NerEvent> ready)
        {
            ready.Clear();
            if (e.Region != Region || e.Owner != Owner) return NerInboundResult.Ignored;
            if (!Live)
            {
                if (_buffer.Count >= MaxBuffered) { _buffer.Clear(); Overflows++; NeedsResync = true; return NerInboundResult.Overflow; }
                _buffer.Add(e); Buffered++; return NerInboundResult.Buffered;
            }
            if (e.Seq < NextSeq) { Duplicates++; return NerInboundResult.Duplicate; }
            if (e.Seq != NextSeq) { Gaps++; Live = false; NeedsResync = true; _buffer.Add(e); Buffered++; return NerInboundResult.Gap; }
            ready.Add(e); NextSeq++; Events++;
            return NerInboundResult.Ready;
        }

        public void RequestedResync() { NeedsResync = false; }
        public int BufferCount { get { return _buffer.Count; } }
        public void Reset() { Live = false; _assembling = false; _buffer.Clear(); _parts.Clear(); NeedsResync = false; }
    }

    // ------------------------------------------------------------------ owner side
    public sealed class NerOutbound
    {
        public uint Seq { get; private set; }          // last assigned event sequence (0 = none yet)
        uint _baseline;
        public uint NextEventSeq() { return ++Seq; }
        public uint NextBaselineId() { return ++_baseline; }
    }

    // Lives of the entities this PC simulates: +1 per (re)spawn of the same key, dynamic ids by serial.
    public sealed class NerLedger
    {
        readonly Dictionary<ulong, ushort> _life = new Dictionary<ulong, ushort>();
        uint _serial;
        public ushort Life(ulong key) { ushort l; return _life.TryGetValue(key, out l) ? l : (ushort)0; }
        public ushort Spawned(ulong key) { ushort l; _life.TryGetValue(key, out l); l = (ushort)(l == ushort.MaxValue ? 1 : l + 1); _life[key] = l; return l; }
        public void Adopt(ulong key, ushort life) { ushort l; if (!_life.TryGetValue(key, out l) || life > l) _life[key] = life; }
        public uint NewDynamicId(byte owner) { _serial = (_serial + 1) & 0xFFFFFFu; if (_serial == 0) _serial = 1; return NerKinds.DynamicId(owner, _serial); }
        public void Clear() { _life.Clear(); }
    }

    // ------------------------------------------------------------------ receiver book
    public sealed class NerEntry
    {
        public NerRecord Rec; public byte Owner; public uint Snap; public bool HasSnap; public double At;
    }

    public enum NerApply : byte { Applied, Unknown, StaleLife, WrongOwner, OldSnapshot }

    public sealed class NerBook
    {
        readonly Dictionary<ulong, NerEntry> _e = new Dictionary<ulong, NerEntry>();
        readonly List<ulong> _tmp = new List<ulong>(64);
        readonly HashSet<ulong> _seen = new HashSet<ulong>();
        public long Spawns, Despawns, StaleLives, WrongOwner, OldSnapshots, Unknown, StatesApplied;
        public int Count { get { return _e.Count; } }
        public bool TryGet(ulong key, out NerEntry e) { return _e.TryGetValue(key, out e); }
        public IEnumerable<KeyValuePair<ulong, NerEntry>> Entries { get { return _e; } }

        // Complete baseline of `owner`: its entities = exactly these records. removed: keys of `owner` absent from the baseline.
        public void ApplyBaseline(byte owner, List<NerRecord> recs, double now, List<ulong> removed, List<ulong> upserted, uint? snapshot = null)
        {
            removed.Clear(); upserted.Clear(); _seen.Clear();
            foreach (var r in recs) _seen.Add(r.Key);
            _tmp.Clear();
            foreach (var kv in _e) if (kv.Value.Owner == owner && !_seen.Contains(kv.Key)) _tmp.Add(kv.Key);
            foreach (var k in _tmp) { _e.Remove(k); removed.Add(k); Despawns++; }
            foreach (var r in recs)
            {
                NerEntry e;
                if (!_e.TryGetValue(r.Key, out e)) { e = new NerEntry(); _e[r.Key] = e; Spawns++; }
                // An unreliable sample can overtake its ordered baseline. Keep the newer pose and the baseline decision.
                var record = r;
                if (snapshot.HasValue && e.HasSnap && e.Owner == owner && e.Rec.State.Life == r.State.Life && SnapNewer(e.Snap, snapshot.Value))
                    record.State = e.Rec.State;
                else { e.HasSnap = snapshot.HasValue; e.Snap = snapshot.GetValueOrDefault(); }
                e.Rec = record; e.Owner = owner; e.At = now;
                upserted.Add(r.Key);
            }
        }

        public NerApply ApplySpawn(byte owner, NerRecord rec, double now)
        {
            NerEntry e;
            if (_e.TryGetValue(rec.Key, out e) && e.Owner == owner && LifeOlder(rec.State.Life, e.Rec.State.Life)) { StaleLives++; return NerApply.StaleLife; }
            if (e == null) { e = new NerEntry(); _e[rec.Key] = e; }
            e.Rec = rec; e.Owner = owner; e.HasSnap = false; e.At = now; Spawns++;
            return NerApply.Applied;
        }

        public NerApply ApplyDespawn(byte owner, ulong key, ushort life)
        {
            NerEntry e;
            if (!_e.TryGetValue(key, out e)) { Unknown++; return NerApply.Unknown; }
            if (e.Owner != owner) { WrongOwner++; return NerApply.WrongOwner; }
            if (LifeOlder(life, e.Rec.State.Life)) { StaleLives++; return NerApply.StaleLife; }
            _e.Remove(key); Despawns++;
            return NerApply.Applied;
        }

        // Newest snapshot per entity wins (parts of one snapshot never discard each other; a late part of an older one loses).
        public NerApply ApplyState(byte owner, NerState s, uint snap, double now, out NerEntry entry)
        {
            entry = null;
            NerEntry e;
            if (!_e.TryGetValue(s.Key, out e)) { Unknown++; return NerApply.Unknown; }
            if (e.Owner != owner) { WrongOwner++; return NerApply.WrongOwner; }
            if (s.Life != e.Rec.State.Life) { StaleLives++; return NerApply.StaleLife; }
            if (e.HasSnap && !SnapNewer(snap, e.Snap)) { OldSnapshots++; return NerApply.OldSnapshot; }
            e.Rec.State = s; e.Snap = snap; e.HasSnap = true; e.At = now; StatesApplied++; entry = e;
            return NerApply.Applied;
        }

        public bool UpdateRecord(ulong key, NerRecord rec) { NerEntry e; if (!_e.TryGetValue(key, out e)) return false; e.Rec = rec; return true; }
        public void RemoveOwner(byte owner, Func<NerKind, bool> scope, List<ulong> removed)
        {
            removed.Clear();
            foreach (var kv in _e) if (kv.Value.Owner == owner && (scope == null || scope(NerKinds.KindOf(kv.Key)))) removed.Add(kv.Key);
            foreach (var k in removed) _e.Remove(k);
        }
        public void Clear() { _e.Clear(); }

        public static bool LifeOlder(ushort a, ushort b) { return a != b && (ushort)(b - a) < 0x8000; }   // a older than b (wrap-safe)
        public static bool SnapNewer(uint a, uint b) { return a != b && (a - b) < 0x80000000u; }
    }

    // ------------------------------------------------------------------ interpolation
    // Maps the owner's clock to local time with the lowest observed transit (offset = recv - ownerTime, minimum over a
    // window; jitter only adds delay). Render time = local now - offset - Delay.
    public sealed class NerClock
    {
        public const double Delay = 0.12, WindowSeconds = 8.0;
        double _offset = double.NaN, _windowMin = double.MaxValue, _windowStart;
        public bool Valid { get { return !double.IsNaN(_offset); } }
        public double Offset { get { return _offset; } }
        public void Observe(double ownerTime, double localRecv)
        {
            double o = localRecv - ownerTime;
            if (double.IsNaN(_offset) || o < _offset) _offset = o;
            if (o < _windowMin) _windowMin = o;
            if (localRecv - _windowStart >= WindowSeconds)
            {
                // adopt the last window's minimum (follows a clock drift / route change upwards slowly, downwards at once)
                if (_windowMin != double.MaxValue) _offset = _windowMin;
                _windowMin = double.MaxValue; _windowStart = localRecv;
            }
        }
        public double RenderTime(double localNow) { return localNow - _offset - Delay; }
        public double RenderTime(double localNow, double delay) { return localNow - _offset - delay; }
        public void Reset() { _offset = double.NaN; _windowMin = double.MaxValue; _windowStart = 0; }
    }

    public sealed class NerInterp
    {
        public const int Capacity = 4;
        public const double MaxExtrapolate = 0.25, SnapDistance = 6.0;
        readonly double[] _t = new double[Capacity]; readonly float[] _x = new float[Capacity], _y = new float[Capacity], _z = new float[Capacity], _yaw = new float[Capacity];
        int _n;
        public int Count { get { return _n; } }
        public double Newest { get { return _n > 0 ? _t[_n - 1] : 0; } }

        // W11.1 (B6): per-entity interpolation delay adapted to the measured sample interval (0.38.0: fixed NerClock.Delay 0.12 s, so
        // a 4 Hz vehicle was extrapolated about half the time). Target = 1.25 x interval EMA + 0.03 s, clamped 0.10..0.35 s, moved
        // at most SlewPerSecond so the presented time never jumps. Gaps over MaxGap (heartbeats of a resting entity) are not counted.
        public const double MinDelay = 0.10, MaxDelay = 0.35, SlewPerSecond = 0.25, MaxGap = 0.6;
        public double Delay = NerClock.Delay, IntervalEma = double.NaN, LastRender = double.NegativeInfinity;
        // Measured presentation error: a sample for owner time t that arrives after this PC already presented t (the pose shown for t
        // was extrapolated) gives the distance between that pose and the owner's real pose at t. A sample that arrives in time is
        // presented exactly (OnTime).
        public int OnTime, Late; public double ErrSum, ErrMax, LastErr;
        public double TargetDelay { get { return double.IsNaN(IntervalEma) ? NerClock.Delay : Math.Max(MinDelay, Math.Min(MaxDelay, IntervalEma * 1.25 + 0.03)); } }
        public void Adapt(double dt)
        {
            double target = TargetDelay, step = SlewPerSecond * Math.Max(0.0, dt);
            Delay = Delay < target ? Math.Min(target, Delay + step) : Math.Max(target, Delay - step);
        }
        public void ResetStats() { OnTime = Late = 0; ErrSum = ErrMax = 0; }

        public void Add(double t, float x, float y, float z, float yawDeg)
        {
            if (_n > 0 && t > _t[_n - 1])
            {
                double gap = t - _t[_n - 1];
                if (gap <= MaxGap) IntervalEma = double.IsNaN(IntervalEma) ? gap : IntervalEma + (gap - IntervalEma) * 0.2;
                if (t <= LastRender && _n >= 2)
                {
                    float px, py, pz, pyaw; Peek(t, out px, out py, out pz, out pyaw);
                    double e = Math.Sqrt((px - x) * (px - x) + (py - y) * (py - y) + (pz - z) * (pz - z));
                    Late++; ErrSum += e; LastErr = e; if (e > ErrMax) ErrMax = e;
                }
                else OnTime++;
            }
            if (_n > 0 && t <= _t[_n - 1]) { if (t == _t[_n - 1]) { _x[_n - 1] = x; _y[_n - 1] = y; _z[_n - 1] = z; _yaw[_n - 1] = yawDeg; } return; }
            if (_n == Capacity) { for (int i = 1; i < Capacity; i++) { _t[i - 1] = _t[i]; _x[i - 1] = _x[i]; _y[i - 1] = _y[i]; _z[i - 1] = _z[i]; _yaw[i - 1] = _yaw[i]; } _n--; }
            _t[_n] = t; _x[_n] = x; _y[_n] = y; _z[_n] = z; _yaw[_n] = yawDeg; _n++;
        }

        // Pose at owner time t: interpolated between the bracketing samples, extrapolated at most MaxExtrapolate past the newest.
        public bool Sample(double t, out float x, out float y, out float z, out float yawDeg) { if (t > LastRender) LastRender = t; return Peek(t, out x, out y, out z, out yawDeg); }
        // Pose at owner time t without marking t as presented (self-test, error measurement).
        public bool Peek(double t, out float x, out float y, out float z, out float yawDeg)
        {
            x = y = z = yawDeg = 0f;
            if (_n == 0) return false;
            if (_n == 1 || t <= _t[0]) { int k = t <= _t[0] ? 0 : _n - 1; x = _x[k]; y = _y[k]; z = _z[k]; yawDeg = _yaw[k]; return true; }
            int hi = 1; while (hi < _n - 1 && _t[hi] < t) hi++;
            int lo = hi - 1;
            double span = _t[hi] - _t[lo];
            double a = span > 1e-6 ? (t - _t[lo]) / span : 1.0;
            if (a > 1.0) { double over = Math.Min(t - _t[hi], MaxExtrapolate); a = 1.0 + (span > 1e-6 ? over / span : 0.0); }
            x = (float)(_x[lo] + (_x[hi] - _x[lo]) * a); y = (float)(_y[lo] + (_y[hi] - _y[lo]) * a); z = (float)(_z[lo] + (_z[hi] - _z[lo]) * a);
            float d = DeltaAngle(_yaw[lo], _yaw[hi]); yawDeg = _yaw[lo] + d * (float)Math.Min(a, 1.0);
            return true;
        }

        public void Clear() { _n = 0; IntervalEma = double.NaN; LastRender = double.NegativeInfinity; Delay = NerClock.Delay; }
        public static float DeltaAngle(float a, float b) { float d = (b - a) % 360f; if (d > 180f) d -= 360f; if (d < -180f) d += 360f; return d; }
        public static ushort PackYaw(float deg) { float d = deg % 360f; if (d < 0) d += 360f; return (ushort)(d / 360f * 65535f + 0.5f); }
        public static float UnpackYaw(ushort y) { return y / 65535f * 360f; }
    }

    // ------------------------------------------------------------------ adaptive rate + change detection
    public static class NerRate
    {
        public const double Near = 0.1, Mid = 0.25, Far = 1.0, Heartbeat = 2.0;
        public const float NearDistance = 35f, MidDistance = 90f;
        public const float MoveEpsilon = 0.05f; public const int YawEpsilon = 300;   // 300/65535 = 1.6 deg

        public static double Interval(float distanceToOtherPlayer, bool important)
        {
            if (important || distanceToOtherPlayer < NearDistance) return Near;
            return distanceToOtherPlayer < MidDistance ? Mid : Far;
        }

        // W11.1 (R4): the distance tier alone sent a 25 m/s car 90 m away at 4 Hz (6 m between samples). The interval is also bounded
        // by MaxSpacing / speed (never below Near), and an entity closing on the other player that would reach the near zone within
        // ApproachSeconds is sent at the near rate (imminent encounters / collisions). Speed and closing speed come from the owner's
        // last two reads, so no adapter change is needed.
        public const float MaxSpacing = 2.5f, ApproachSeconds = 3f;
        public static double Interval(float distanceToOtherPlayer, bool important, float speed, float closingSpeed)
        {
            double i = Interval(distanceToOtherPlayer, important);
            if (i <= Near) return Near;
            if (closingSpeed > 0.5f && (distanceToOtherPlayer - NearDistance) / closingSpeed < ApproachSeconds) return Near;
            if (speed > 0.01f) i = Math.Min(i, Math.Max(Near, MaxSpacing / speed));
            return i;
        }

        public static bool Changed(NerState a, NerState b)
        {
            if (a.Flags != b.Flags || a.Clip != b.Clip || a.Peace != b.Peace || a.Aux != b.Aux || a.Engaged != b.Engaged || a.Life != b.Life) return true;
            float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            if (dx * dx + dy * dy + dz * dz > MoveEpsilon * MoveEpsilon) return true;
            int dyaw = Math.Abs(a.Yaw - b.Yaw); if (dyaw > 32768) dyaw = 65536 - dyaw;
            return dyaw > YawEpsilon;
        }

        // Important = must reach the other PC at the near rate whatever the distance (alerted, knocked out, ragdoll, engaged).
        public static bool Important(NerState s) { return s.Engaged != 0 || (s.Flags & (NerFlags.Alert | NerFlags.Knocked | NerFlags.Ragdoll)) != 0; }
    }

    // Stable 32-bit FNV-1a hash (clip names, prefab names, scene paths).
    public static class NerHash
    {
        public static uint Of(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            uint h = 2166136261;
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 16777619; }
            return h == 0 ? 1u : h;
        }
        public static uint Mix(uint h, int i) { unchecked { uint x = h ^ ((uint)i * 0x9E3779B1u); x ^= x >> 15; x *= 0x2C1B3C6Du; x ^= x >> 12; return x == 0 ? 1u : x; } }
    }
}
