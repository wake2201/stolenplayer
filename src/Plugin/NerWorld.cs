// W11 Native Entity Replication hub (design: internal W11 plan §3; wire / model: src/Shared/Ner*.cs).
// Replaces the 0.37.x NpcWorld / NpcAuthoritySync / NpcSync / TrafficSync / PoliceReplica / HitRouter / EntityDiag writers with
// ONE replication path for every NPC category on the ORIGINAL entities of both PCs.
//   Region lease (host): NerLeaseBook per region from the host-committed WOBJ membership (members not away) + each PC's
//     LifeBits (Paused / Down = frozen since, Busy or a stale snapshot = loading). The first present player keeps the region;
//     a pause shorter than 5 s never moves it; a transfer is revoke -> the holder stops simulating, sends its final complete
//     baseline and the release on the ordered entity channel -> grant to the next player with a new epoch (timeout 3 s).
//     Exactly one PC simulates a region's residents / dogs / pedestrians / traffic at any time; a starving receiver asks
//     for a baseline and never falls back to its own simulation.
//   Owner: streams the states of its local entities (adaptive 10 / 4 / 1 Hz by distance to the other player, near rate for
//     engaged / alert / knocked / ragdoll entities, heartbeat 2 s) as MTU-bounded unreliable parts with its own timestamp;
//     derives ordered reliable events from state transitions (knockout / wake / alert / engagement) and from adapters
//     (spawn / despawn / ragdoll / impulse); answers baseline requests with its complete record set; periodic baseline 15 s.
//   Observer: per owner NerInbound (baseline assembly, events buffered while loading, strict order, gap -> resync); the
//     records / states drive the observed natives through the adapter; pose = timestamped interpolation (120 ms delay).
//   Actions (observer -> owner): perception / hits on the other PC run the original method on the owner's native.
//   Consequences (owner -> engaged player's PC): original PlayerScript calls (police call, taze, spotted, detection) run on
//     the PC of the player the NPC reacts to.
// Self-test (every 30 s and F10): the real natives - bound, active state, renderers, colliders, gate, pose - not packets.
// Cost: lease host 15 registry reads / 0.25 s; owner one adapter Read per local entity at 10 Hz; observer one interpolation
// sample + transform write per observed entity per frame (LateUpdate).
using System;
using System.Collections.Generic;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal enum NerRole : byte { Free = 0, Owner = 1, Observer = 2 }

    internal sealed class NerWorld : IDisposable
    {
        internal static NerWorld Instance { get; private set; }
        public const double DiagSeconds = 30.0, TickSeconds = 0.1, LeaseSeconds = 0.25, ScanSeconds = 3.0, PeriodicBaselineSeconds = 15.0, AskSeconds = 2.0;

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players; readonly bool _host;
        readonly List<NerAdapter> _adapters = new List<NerAdapter>();
        readonly Dictionary<NerKind, NerAdapter> _byKind = new Dictionary<NerKind, NerAdapter>();
        MarkDiag _mark;
        // lease
        NerLease _retryRelease;
        double _retryReleaseAt;
        NerRelease _localRelease;
        WorldCensus.InteractionMap _scannedMap;
        bool _scanComplete;
        ushort _finalEpoch;
        double _finalAt;
        readonly HashSet<ulong> _handover = new HashSet<ulong>();
        // NPC regression diagnostics (log only): why a teammate's perception action did not reach the original AI here
        readonly long[] _actionDrops = new long[NerActionDrop.Count];
        long _actionsDelivered, _gatedNoSimulator, _handoverUnbound;
        readonly NerLeaseBook _book = new NerLeaseBook();
        readonly Dictionary<int, NerLease> _leases = new Dictionary<int, NerLease>();
        readonly NerPlayer[] _pl = new NerPlayer[8];
        readonly List<NerLease> _leaseTmp = new List<NerLease>(16);
        // entities of the local region
        readonly Dictionary<ulong, NerEntity> _ents = new Dictionary<ulong, NerEntity>();
        readonly List<NerEntity> _list = new List<NerEntity>(256);
        static readonly HashSet<int> _observedIds = new HashSet<int>();
        readonly NerBook _rx = new NerBook();
        readonly NerInbound[] _in = new NerInbound[8];
        readonly NerClock[] _clock = new NerClock[8];
        readonly double[] _lastAsk = new double[8];
        readonly Dictionary<int, NerOutbound> _out = new Dictionary<int, NerOutbound>();
        int _region = Regions.None; NerRole _role = NerRole.Free; byte _simOwner; ushort _leaseEpoch; bool _wasConnected;
        double _nextLease, _nextScan, _nextTick, _nextDiag, _nextBaseline, _nextAskCheck; uint _snap;
        static bool _replaying; internal static bool Replaying { get { return _replaying; } }
        // scratch
        readonly NetDataWriter _w = new NetDataWriter(), _ws = new NetDataWriter(), _scratch = new NetDataWriter();
        readonly List<int> _ends = new List<int>(16);
        readonly List<NerState> _states = new List<NerState>(256), _rxStates = new List<NerState>(64);
        readonly List<NerRecord> _recs = new List<NerRecord>(256), _rxRecs = new List<NerRecord>(64), _complete = new List<NerRecord>(256);
        readonly List<NerEvent> _ready = new List<NerEvent>(16);
        readonly List<ulong> _removed = new List<ulong>(32), _upserted = new List<ulong>(256), _drop = new List<ulong>(16);
        Func<NetDataWriter, bool> _sendState;
        // counters
        long _leaseChanges, _leaseMsgs, _baselinesSent, _baselinesRecv, _recordsDropped, _eventsSent, _eventsApplied, _statesSent, _statePartsSent, _stateBytes, _statesApplied,
            _stateRefused, _actionsSent, _actionsRecv, _consSent, _consRecv, _resyncAsked, _resyncServed, _malformed, _missingNative, _unmatched, _takeovers, _releases, _collisions, _refusedParts, _scansBeforeBind, _ratePromoted;
        readonly int[] _missingByKind = new int[16];
        string MissingKinds() { var sb = new System.Text.StringBuilder(); for (int i = 0; i < _missingByKind.Length; i++) if (_missingByKind[i] > 0) sb.Append(sb.Length > 0 ? ", " : "").Append((NerKind)i).Append(' ').Append(_missingByKind[i]); return sb.ToString(); }
        int _largest; double _lastTickMs;

        static double Now { get { return Time.realtimeSinceStartup; } }
        internal byte Me { get { return _world.LocalSlot; } }
        internal byte Other { get { return (byte)(_world.LocalSlot == 1 ? 2 : 1); } }
        internal int Region { get { return _region; } }
        internal NerRole Role { get { return _role; } }
        internal ushort LeaseEpoch { get { return _leaseEpoch; } }   // NPCVIS diagnostics
        internal bool Live { get { return _node.IsConnected && _world.Synced && _world.LocalSlot != 0; } }
        internal InstanceLog Log { get { return _log; } }
        internal WorldSync World { get { return _world; } }
        internal PlayerSync Players { get { return _players; } }

        public NerWorld(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players)
        {
            _node = node; _log = log; _world = world; _players = players; _host = node.Role == TS2MP.Shared.Role.Host;
            for (int i = 0; i < _pl.Length; i++) _pl[i] = new NerPlayer { FrozenSince = -1 };
            for (int i = 0; i < _clock.Length; i++) _clock[i] = new NerClock();
            Instance = this;
            Enc = new NerEncounters(this);   // W11.3 (G1): before the adapters (they subscribe to its events)
            try { _mark = new MarkDiag(log, world); } catch (Exception ex) { log.Error("MARK init failed", ex); _mark = null; }
            try { NerHits.Install(log); } catch (Exception ex) { log.Error("NER hit replay scope failed (a replayed ragdoll may repeat the hitter's police call here)", ex); }
            Add("residents", () => new NerResidents());
            Add("pedestrians", () => new NerPedestrians());
            Add("traffic", () => new NerTraffic());
            Add("police", () => new NerPolice());
            Add("creatures", () => new NerCreatures());
            NerCaptures.Install(_log);
            _node.MessageReceived += OnMessage;
            _log.Info("NER ready (protocol " + ProtocolInfo.ProtocolVersion + "): one replication system on the original entities - region lease (" + (_host ? "host decides" : "client follows") + ", first present player keeps it, freeze grace " + NerLeaseBook.FrozenGraceSeconds + " s, revoke / release / grant), complete baselines, ordered events, timestamped interpolation; adapters: " + AdapterNames());
        }

        // W11.4 (B1): construct -> attach -> initialize (AdapterLifecycle). A failure is logged with the full stack, rolled back
        // (Dispose unpatches what the adapter installed) and remembered: SELFTEST fails for an adapter that did not start.
        readonly List<string> _adapterFailures = new List<string>(2);
        void Add(string name, Func<NerAdapter> make)
        {
            var r = AdapterLifecycle.Start(make, a => a.Attach(this), a => a.Initialize(), a => a.Dispose());
            Started(name, r);
        }

        internal void AddAdapter(NerAdapter a)
        {
            if (a == null) return;
            Started(a.Name, AdapterLifecycle.Start(() => a, x => x.Attach(this), x => x.Initialize(), x => x.Dispose()));
        }

        void Started(string name, AdapterStart<NerAdapter> r)
        {
            if (!r.Ok)
            {
                string why = "NER adapter '" + name + "' failed at " + r.FailedAt + " and was rolled back";
                _adapterFailures.Add(why + (r.Error != null ? " (" + r.Error.GetType().Name + ": " + r.Error.Message + ")" : ""));
                if (r.Error != null) _log.Error(why, r.Error); else _log.Error(why);
                return;
            }
            _adapters.Add(r.Adapter);
            foreach (var k in r.Adapter.Kinds) _byKind[k] = r.Adapter;
            Readiness rd = null; try { rd = r.Adapter.Ready(); } catch (Exception ex) { _log.Error("NER adapter '" + name + "' readiness check failed", ex); }
            if (rd != null) { if (rd.Ready) _log.Info("NER adapter " + rd); else _log.Error("NER adapter " + rd); }
        }

        // SELFTEST: every adapter that failed to start and every required part that is not ready
        internal void ReadinessProblems(List<string> problems)
        {
            foreach (var f in _adapterFailures) problems.Add(f);
            foreach (var a in _adapters)
            {
                Readiness rd = null;
                try { rd = a.Ready(); } catch (Exception ex) { problems.Add("NER adapter " + a.Name + " readiness check failed: " + ex.Message); }
                if (rd != null) rd.Problems(problems);
            }
        }

        string AdapterNames() { var s = new List<string>(); foreach (var a in _adapters) s.Add(a.Name); return s.Count == 0 ? "none" : string.Join(", ", s.ToArray()); }
        internal T Adapter<T>() where T : NerAdapter { foreach (var a in _adapters) { var t = a as T; if (t != null) return t; } return null; }

        // ---- queries for other systems ----
        internal static bool IsObserved(object native) { var u = native as UnityEngine.Object; return (object)u != null && _observedIds.Count != 0 && _observedIds.Contains(u.GetInstanceID()); }
        internal bool LeaseKnown { get { NerLease l; return Live && _region != Regions.None && _leases.TryGetValue(_region, out l) && l.Phase != NerLeasePhase.None && l.Owner != 0; } }
        // 0.1.4 Jail attempt: this PC simulates the region under a lease, or has a complete baseline of the PC that does.
        internal bool RegionSynchronized(int region)
        {
            if (region != _region) return false;
            if (_role == NerRole.Owner) return true;
            return _role == NerRole.Observer && _simOwner != 0 && _in[_simOwner] != null && _in[_simOwner].Live && _in[_simOwner].Baselines > 0;
        }
        internal void LeaseTickNow() { if (_host) { double now = Now; _nextLease = now + LeaseSeconds; HostLeaseTick(now); } }
        internal bool SimulatesLocalRegion { get { return _role != NerRole.Observer; } }
        internal bool TryEntity(ulong key, out NerEntity e) { return _ents.TryGetValue(key, out e); }
        internal NerEntity EntityOf(Component c) { if (c == null) return null; int iid = c.GetInstanceID(); foreach (var e in _list) if (e.Iid == iid) return e; return null; }
        internal bool TeammateHere { get { return Live && _region != Regions.None && Present(_region, Other); } }

        bool Present(int region, byte slot)
        {
            var reg = _world.Registry; if (reg == null) return false;
            var re = reg.Get(StateScope.Region, region, ObjectStateRules.RegionKey);
            RegionObjectRecord rr; return re != null && RegionObjectRecord.TryParse(re.Value, out rr) && rr.Active && rr.IsPresent(slot);
        }

        // ---- per frame ----
        public void Update()
        {
            double now = Now;
            if (_mark != null) { try { _mark.Update(); } catch (Exception ex) { _log.Error("MARK update exception (diagnostics off)", ex); _mark = null; } }
            try { Enc.Update(now); } catch (Exception ex) { _log.Warn("ENCOUNTER update failed (" + ex.Message + ")"); }
            try { NerCaptures.Poll(this, now); } catch (Exception ex) { _log.Warn("NPC capture release failed (" + ex.Message + ")"); }
            try { WantedGate.Flush(this); } catch (Exception ex) { _log.Warn("WANTED alarm flush failed (" + ex.Message + ")"); }
            bool conn = _node.IsConnected;
            if (conn != _wasConnected)
            {
                _wasConnected = conn;
                if (conn) { if (_host) BroadcastAllLeases(); }
                else
                {
                    _leases.Clear(); _book.Clear(); _retryRelease = default(NerLease); _localRelease = default(NerRelease);
                    _finalEpoch = 0; _handover.Clear();
                    Array.Clear(_in, 0, _in.Length);
                    foreach (var clock in _clock) if (clock != null) clock.Reset();
                }
            }
            if (_host && now >= _nextLease) { _nextLease = now + LeaseSeconds; HostLeaseTick(now); }
            int region = _world.LocalRegion;
            if (region != _region) ChangeRegion(region, now);
            if (_region == Regions.None) return;
            if (now >= _nextScan) { _nextScan = now + ScanSeconds; Scan(now); }
            DropDead();
            if (_retryRelease.Owner != 0 && now >= _retryReleaseAt)
            {
                // Still revoked from this PC: retry. After this PC left the region the release goes out without a final baseline
                // (it simulates nothing there any more); QA4WORLD dropped it and the region kept waiting for this PC.
                NerLease pending; var retry = _retryRelease; _retryRelease = default(NerLease);
                if (Live && _leases.TryGetValue(retry.Region, out pending) && NerTransfer.Matches(pending, retry.Epoch, Me, true)) Release(pending);
            }
            UpdateRole(now);
            if (now >= _nextAskCheck) { _nextAskCheck = now + 0.5; AskIfNeeded(now); }
            if (now >= _nextTick) { _nextTick = now + TickSeconds; Tick(now); }
            foreach (var a in _adapters) a.Frame(now, Time.deltaTime);
            if (conn && now >= _nextDiag) { _nextDiag = now + DiagSeconds; LogDiag(); }
            else if (!conn) _nextDiag = now + 10.0;
        }

        public void LateUpdate()
        {
            if (_region == Regions.None) return;
            double now = Now; float dt = Time.deltaTime;
            foreach (var e in _list)
            {
                if (!e.Observed || !e.HasState || !e.Alive) continue;
                var c = _clock[e.Owner & 7];
                float x, y, z, yaw;
                if (!c.Valid || e.Ip.Count == 0) { e.A.Present(e, new Vector3(e.Rx.X, e.Rx.Y, e.Rx.Z), NerInterp.UnpackYaw(e.Rx.Yaw), dt); continue; }
                e.Ip.Adapt(dt);   // W11.1 (B6): per-entity delay from the measured sample interval
                if (!e.Ip.Sample(c.RenderTime(now, e.Ip.Delay), out x, out y, out z, out yaw)) continue;
                e.A.Present(e, new Vector3(x, y, z), yaw, dt);
            }
        }

        public void FixedUpdate() { foreach (var a in _adapters) a.FixedFrame(Time.fixedDeltaTime); }

        // ---- region / natives ----
        void ChangeRegion(int region, double now)
        {
            if (_role == NerRole.Owner && _node.IsConnected && TeammateHere)
                SendBaselineFor(_region, NerBaselineHeader.ReasonPeriodic, false);
            _scannedMap = null; _scanComplete = false;
            if (_region != Regions.None) _log.Info("NER leaving " + Regions.Name(_region) + " (" + _ents.Count + " entities, role " + _role + "): natives back to the original code, records dropped");
            foreach (var e in _list)
            {
                if (e.Observed) SetObserved(e, false);
                if (e.Remote && e.Alive) { try { e.A.Despawn(e); } catch { } }
            }
            foreach (var a in _adapters) a.LeaveRegion();
            _finalEpoch = 0; _handover.Clear();
            _ents.Clear(); _list.Clear(); _observedIds.Clear(); _rx.Clear(); _policeLeft = false;
            for (int i = 0; i < _in.Length; i++) { _in[i] = null; _clock[i].Reset(); _lastAsk[i] = 0; }
            _role = NerRole.Free; _simOwner = 0; _leaseEpoch = 0;
            _region = region; _nextScan = now; _nextBaseline = now + PeriodicBaselineSeconds;
        }

        void Scan(double now)
        {
            _scanComplete = true;
            _scannedMap = WorldCensus.Instance != null ? WorldCensus.Instance.Interactions(_region) : null;
            int before = _ents.Count;
            foreach (var a in _adapters) { try { a.Scan(_region, now); } catch (Exception ex) { _scanComplete = false; _log.Warn("NER " + a.Name + " scan failed: " + ex.Message); } }
            if (_ents.Count != before) _log.Info("NER " + Regions.Name(_region) + ": " + _ents.Count + " native entities (+" + (_ents.Count - before) + ") role " + _role + (_collisions > 0 ? ", " + _collisions + " id collision(s) skipped" : ""));
        }

        readonly HashSet<ulong> _collisionKeys = new HashSet<ulong>();
        static string NameOf(Component c) { if (c == null) return "(none)"; var t = c.transform; return (t.parent != null ? t.parent.name + "/" : "") + t.name + " #" + c.GetInstanceID(); }

        // Adapter scan: a native of this PC for `key`. Returns the entity (existing or new); null on an id collision.
        internal NerEntity Register(NerAdapter a, NerKind kind, uint id, Component native)
        {
            ulong key = NerKinds.Key(kind, id); NerEntity e;
            if (_ents.TryGetValue(key, out e))
            {
                if (e.Alive && !ReferenceEquals(e.Native, native))
                {
                    _collisions++;
                    // W11.1: name both natives once per key (0.38.0 only counted them, 3 per scan)
                    if (_collisionKeys.Add(key)) _log.Warn("NER id collision " + kind + " " + id.ToString("X8") + ": " + NameOf(e.Native) + " already holds it, " + NameOf(native) + " skipped (" + a.Name + ")");
                    return null;
                }
                if (e.Alive) return e;
                _observedIds.Remove(e.Iid);
                _ents.Remove(key); _list.Remove(e); // rebuild agent/animation/body bindings for a reloaded native
            }
            e = new NerEntity { Key = key, Kind = kind, A = a };
            Bind(e, native);
            _ents[key] = e; _list.Add(e);
            bool regional = NerKinds.Regional(kind);
            if (regional && _role == NerRole.Owner) e.Local = true;
            else if (regional && _role == NerRole.Observer)
            {
                SetObserved(e, true);
                NerEntry en; if (_rx.TryGet(key, out en)) ApplyRecord(e, en, true);
            }
            else if (!regional && !e.Remote) e.Local = true;   // dynamic entity spawned by this PC's original code
            return e;
        }

        void Bind(NerEntity e, Component native) { e.Native = native; e.T = native != null ? native.transform : null; e.Go = native != null ? native.gameObject : null; e.Iid = native != null ? native.GetInstanceID() : 0; }

        // Remote dynamic entity created by an adapter (police of the other PC).
        internal NerEntity RegisterRemote(NerAdapter a, NerKind kind, uint id, Component native, byte owner)
        {
            ulong key = NerKinds.Key(kind, id); NerEntity e;
            if (!_ents.TryGetValue(key, out e)) { e = new NerEntity { Key = key, Kind = kind, A = a }; _ents[key] = e; _list.Add(e); }
            Bind(e, native); e.Remote = true; e.Owner = owner; e.Local = false;
            SetObserved(e, true);
            return e;
        }


        internal void Unregister(NerEntity e)
        {
            if (e == null) return;
            if (e.Observed) SetObserved(e, false);
            _ents.Remove(e.Key); _list.Remove(e);
        }

        void DropDead()
        {
            _drop.Clear();
            foreach (var e in _list)
            {
                if (e.Alive) continue;
                if (e.Local && NerKinds.Police(e.Kind)) { Emit(e, NerEventKind.Despawn, 0, 0f, Vector3.zero); _drop.Add(e.Key); continue; }   // own pursuit entity destroyed by the original code
                if (e.Remote) _drop.Add(e.Key);
                else if (e.Iid != 0) { if (e.Iid != 0) _observedIds.Remove(e.Iid); e.Native = null; e.Go = null; e.T = null; e.Iid = 0; e.Observed = false; }   // scene reload: re-bound by the next scan
            }
            foreach (var k in _drop) { NerEntity e; if (_ents.TryGetValue(k, out e)) { _observedIds.Remove(e.Iid); _ents.Remove(k); _list.Remove(e); } }
        }

        internal void SetObserved(NerEntity e, bool observed)
        {
            if (e.Observed == observed || !e.Alive) { e.Observed = observed && e.Alive; return; }
            e.Observed = observed;
            if (observed) { _observedIds.Add(e.Iid); e.HasState = false; e.Snapped = false; e.Ip.Clear(); }
            else _observedIds.Remove(e.Iid);
            try { e.A.SetObserved(e, observed); } catch (Exception ex) { _log.Warn("NER " + e + " gate " + observed + " failed: " + ex.Message); }
        }

        // ---- role of this PC for the local region's regional entities ----
        void UpdateRole(double now)
        {
            NerRole want = NerRole.Free; byte owner = 0; ushort epoch = 0;
            NerLease l;
            if (Live && _leases.TryGetValue(_region, out l) && l.Phase != NerLeasePhase.None && l.Owner != 0)
            {
                epoch = l.Epoch;
                if (l.Holds(Me) || (_retryRelease.Region == _region && _retryRelease.Epoch == epoch && _retryRelease.Owner == Me && _role == NerRole.Owner)) want = NerRole.Owner;
                // A revocation keeps both PCs gated until a complete release.
                else { want = NerRole.Observer; owner = l.Owner == Me ? (byte)0 : l.Owner; }   // revoking from this PC: gated, waiting for the grant
            }
            // No lease for this region (nobody present yet, or the host has not committed this PC's membership): the natives stay
            // with the ORIGINAL code of this PC, as in QA3SEAT. QA4WORLD gated them here as observers of nobody - every NPC of the
            // region froze on this PC and refused its player's perception until a grant arrived (alpha client 02:36:28 / 02:37:16:
            // "OBSERVES the region (handover in progress); 110 native(s) gated" with lease None).
            if (want == NerRole.Owner && _finalEpoch != 0)
            {
                // Takeover from a final baseline: wait (bounded) only for natives of THIS PC that exist and still lack the final
                // state. A handed-over key without a native here never gets one; QA4WORLD waited for it forever and left the region
                // with no simulating PC.
                int waiting = 0, unbound = 0;
                foreach (var key in _handover)
                {
                    NerEntity entity;
                    if (!_ents.TryGetValue(key, out entity) || !entity.Alive) unbound++;
                    else if (!entity.HasState) waiting++;
                }
                if (!NerTransfer.HandoverReady(waiting, now - _finalAt)) want = NerRole.Observer;
                else
                {
                    if (unbound > 0 || waiting > 0)
                    {
                        _handoverUnbound += unbound;
                        _log.Info("NER " + Regions.Name(_region) + ": takeover of epoch " + epoch + " with " + unbound + " handed-over record(s) without a native here and " + waiting + " native(s) still without the final state after " + (now - _finalAt).ToString("0.0") + " s");
                    }
                    _finalEpoch = 0; _handover.Clear();
                }
            }
            if (Live && want == NerRole.Observer && owner == 0 && (_role != NerRole.Observer || _simOwner != 0)) _gatedNoSimulator++;
            if (want == _role && owner == _simOwner && epoch == _leaseEpoch) return;
            var was = _role; byte wasOwner = _simOwner;
            _role = want; _simOwner = owner; _leaseEpoch = epoch;
            if (want == NerRole.Owner && was != NerRole.Owner) BecomeOwner(now);
            else if (want == NerRole.Observer)
            {
                int gated = 0;
                foreach (var e in _list) { if (!NerKinds.Regional(e.Kind)) continue; e.Local = false; if (!e.Observed && e.Alive) { SetObserved(e, true); gated++; } }
                if (owner != 0 && (was != NerRole.Observer || wasOwner != owner)) Ask(owner, NerResync.ReasonJoin, now, true);
                if (was != NerRole.Observer) _log.Info("NER " + Regions.Name(_region) + ": this PC OBSERVES the region (" + (owner != 0 ? "P" + owner + " simulates, epoch " + epoch : "handover in progress") + "); " + gated + " native(s) gated, baseline requested");
                else if (wasOwner != owner) _log.Info("NER " + Regions.Name(_region) + ": simulator now " + (owner != 0 ? "P" + owner + " (epoch " + epoch + ")" : "handover in progress"));
            }
            else if (want == NerRole.Free && was != NerRole.Free)
            {
                int k = 0;
                foreach (var e in _list) { if (!NerKinds.Regional(e.Kind)) continue; e.Local = false; if (e.Observed) { TakeOverOne(e); SetObserved(e, false); k++; } }
                _log.Info("NER " + Regions.Name(_region) + ": no lease (" + (Live ? "nobody holds it" : "no session") + "): " + k + " native(s) back to the original code of this PC");
            }
        }

        void BecomeOwner(double now)
        {
            int took = 0, fresh = 0;
            foreach (var e in _list)
            {
                if (!NerKinds.Regional(e.Kind) || !e.Alive) continue;
                if (e.Observed) { if (TakeOverOne(e)) took++; else fresh++; SetObserved(e, false); }
                e.Local = true; e.Sent = false;
            }
            _rx.RemoveOwner(Other, k => NerKinds.Regional(k), _removed);
            _takeovers++;
            _log.Info("NER " + Regions.Name(_region) + ": this PC SIMULATES the region (epoch " + _leaseEpoch + "): " + took + " native(s) continue from the previous simulator's records (decision state, flags, engagement, pose), " + fresh + " without a record");
            if (TeammateHere && _nextScan > now && SendBaselineFor(_region, NerBaselineHeader.ReasonGrant, false)) _nextBaseline = now + PeriodicBaselineSeconds;
        }

        internal bool TryRecord(ulong key, out NerRecord rec) { NerEntry en; if (_rx.TryGet(key, out en)) { rec = en.Rec; return true; } rec = default(NerRecord); return false; }

        bool TakeOverOne(NerEntity e)
        {
            NerEntry en; if (!_rx.TryGet(e.Key, out en)) return false;
            try { e.A.TakeOver(e, en.Rec); return true; } catch (Exception ex) { _log.Warn("NER takeover of " + e + " failed: " + ex.Message); return false; }
        }

        // ---- host: lease book ----
        void HostLeaseTick(double now)
        {
            var reg = _world.Registry; if (reg == null || _world.Host == null) return;
            if (_world.Host.Objects.NpcOwner == null) _world.Host.Objects.NpcOwner = r => _book.Owner(r);   // WOBJ NPC relock / close proposals follow the lease
            byte me = Me; if (me == 0) return; byte other = Other;
            Player(me, true, (LifeBits)LifeSync.LocalBits, true, now);
            Player(other, _node.IsConnected, _players.RemoteLifeBits, _players.RemoteFresh, now);
            foreach (int region in NerRegions.Known)
            {
                var re = reg.Get(StateScope.Region, region, ObjectStateRules.RegionKey);
                RegionObjectRecord rr; byte present = 0;
                if (re != null && RegionObjectRecord.TryParse(re.Value, out rr) && rr.Active) present = (byte)(rr.Members & ~rr.Away);
                NerLease l;
                if (_book.TickConnected(region, present, _pl, now, out l)) HostCommit(l, "present " + Convert.ToString(present, 2));
                if (_localRelease.Slot != 0 && _localRelease.Region == region)
                {
                    if (_book.OnRelease(_localRelease, now, out l)) HostCommit(l, "released locally");
                    _localRelease = default(NerRelease);
                }
            }
        }

        void Player(byte slot, bool connected, LifeBits bits, bool fresh, double now)
        {
            if (slot == 0 || slot >= _pl.Length) return;
            var p = _pl[slot];
            p.Connected = connected;
            p.Loading = !fresh || (bits & LifeBits.Busy) != 0;
            bool frozen = (bits & (LifeBits.Paused | LifeBits.Down)) != 0;
            if (frozen) { if (p.FrozenSince < 0) p.FrozenSince = now; } else p.FrozenSince = -1;
            _pl[slot] = p;
        }

        void HostCommit(NerLease l, string why)
        {
            _leaseChanges++;
            _log.Info("NER_LEASE " + l + " (" + why + ")");
            if (_node.IsConnected) { _w.Reset(); l.Write(_w); _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
            ApplyLease(l);
        }

        void BroadcastAllLeases()
        {
            _book.All(_leaseTmp);
            foreach (var l in _leaseTmp) { _w.Reset(); l.Write(_w); _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
        }

        // Both PCs: the lease record changed (host: committed here; client: received). The holder that is revoked releases.
        void ApplyLease(NerLease l)
        {
            NerLease old; bool had = _leases.TryGetValue(l.Region, out old);
            if (!NerTransfer.Advance(old, l)) return;
            _leases[l.Region] = l;
            if (l.Region == _region && l.Phase == NerLeasePhase.None) { _finalEpoch = 0; _handover.Clear(); }
            if (l.Region == _region && old.Epoch != l.Epoch)
            {
                _in[Other] = null;
                _clock[Other].Reset();
                _nextBaseline = Now;
            }
            if (!_host) _log.Info("NER_LEASE " + l + " (from the host)");
            if (l.Phase == NerLeasePhase.Revoking && l.Owner == Me && had && old.Holds(Me)) Release(l);
        }

        void Release(NerLease l)
        {
            bool here = l.Region == _region;
            uint seq = Outbound(l.Region).Seq;
            if (here)
            {
                // Capture the original agent and body BEFORE gating changes them, on this same main-thread call.
                if (!SendBaselineFor(l.Region, NerBaselineHeader.ReasonRelease, true))
                {
                    _retryRelease = l; _retryReleaseAt = Now + 1;
                    return;
                }
                _retryRelease = default(NerLease);
                foreach (var e in _list) if (NerKinds.Regional(e.Kind) && e.Alive) { e.Local = false; if (!e.Observed) SetObserved(e, true); }
                _role = NerRole.Observer; _simOwner = 0; _leaseEpoch = l.Epoch;
            }
            _releases++;
            var rel = new NerRelease { Region = l.Region, Epoch = l.Epoch, Slot = Me, BaselineSeq = seq };
            _log.Info("NER " + Regions.Name(l.Region) + ": lease revoked for P" + l.Next + " - this PC stopped simulating" + (here ? ", final baseline sent" : "") + ", release (event seq " + seq + ")");
            if (_host) _localRelease = rel;
            else if (_node.IsConnected) { _w.Reset(); rel.Write(_w); _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
        }

        NerOutbound Outbound(int region) { NerOutbound o; if (!_out.TryGetValue(region, out o)) { o = new NerOutbound(); _out[region] = o; } return o; }

        // ---- owner: stream + derived events ----
        void Tick(double now)
        {
            if (!Live || !TeammateHere) return;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector3 mate; float my; bool hasMate = _players.TryGetRemotePose(out mate, out my);
            _states.Clear(); uint snap = _snap + 1;
            foreach (var e in _list)
            {
                if (!e.Local || !e.Alive) continue;
                NerState s;
                try { if (!e.A.Read(e, out s)) continue; } catch (Exception ex) { _log.Warn("NER read " + e + " failed: " + ex.Message); continue; }
                s.Life = e.Life;
                if (e.Sent) DeriveEvents(e, e.Last, s, snap);
                var pos = new Vector3(s.X, s.Y, s.Z);
                float d = hasMate ? Vector3.Distance(mate, pos) : 1000f;
                // W11.1 (R4): speed and closing speed from the previous tick's read
                float speed = 0f, closing = 0f; double rdt = now - e.ReadAt;
                if (e.ReadAt > 0 && rdt > 1e-3 && rdt < 1.0) { speed = (float)(Vector3.Distance(pos, e.ReadPos) / rdt); closing = (float)((e.ReadDist - d) / rdt); }
                e.ReadPos = pos; e.ReadAt = now; e.ReadDist = d;
                double interval = NerRate.Interval(d, NerRate.Important(s), speed, closing);
                if (interval < NerRate.Interval(d, NerRate.Important(s))) _ratePromoted++;
                bool due = !e.Sent || (now - e.SentAt >= interval && NerRate.Changed(e.Last, s)) || now - e.SentAt >= NerRate.Heartbeat;
                if (!due) continue;
                e.Last = s; e.Sent = true; e.SentAt = now; _states.Add(s);
            }
            if (_states.Count > 0)
            {
                _snap = snap;
                if (_sendState == null) _sendState = w => _node.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
                int largest = 0, refused = 0;
                int parts = NerStateCodec.Send(_ws, _scratch, _ends, _region, _leaseEpoch, Me, snap, (float)now, _states, _node.MaxSinglePacket(DeliveryMethod.Unreliable), _sendState, ref largest, ref refused);
                if (parts < 0) { _refusedParts++; foreach (var e in _list) e.Sent = false; }
                else { _statePartsSent += parts; _statesSent += _states.Count; _stateBytes += (long)parts * largest; if (largest > _largest) _largest = largest; _refusedParts += refused; if (refused > 0) foreach (var e in _list) e.Sent = false; }
            }
            if (now >= _nextBaseline) _nextBaseline = now + (SendBaselineFor(_region, NerBaselineHeader.ReasonPeriodic, false) ? PeriodicBaselineSeconds : 1.0);
            _lastTickMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        // Reliable events from state transitions of a local entity (the stream may lose them; these may not).
        void DeriveEvents(NerEntity e, NerState a, NerState b, uint snap)
        {
            float sf = snap - 1;   // states of this snapshot stay newer than the event
            bool ka = a.Has(NerFlags.Knocked), kb = b.Has(NerFlags.Knocked);
            if (ka != kb) Emit(e, kb ? NerEventKind.Knockout : NerEventKind.Wake, Pack(b), sf, new Vector3(b.X, b.Y, b.Z));
            if (!a.Has(NerFlags.Ragdoll) && b.Has(NerFlags.Ragdoll)) Emit(e, NerEventKind.Ragdoll, Pack(b), sf, new Vector3(b.X, b.Y, b.Z));
            if (!a.Has(NerFlags.Alert) && b.Has(NerFlags.Alert)) Emit(e, NerEventKind.Alert, Pack(b), sf, new Vector3(b.X, b.Y, b.Z));
            if (a.Engaged != b.Engaged) Emit(e, b.Engaged != 0 ? NerEventKind.Engage : NerEventKind.Release, Pack(b), sf, new Vector3(b.X, b.Y, b.Z));
        }

        static int Pack(NerState s) { return s.Flags | (s.Engaged << 16) | (s.Peace << 24); }

        internal void Emit(NerEntity e, NerEventKind kind, int arg, float f, Vector3 p) { Emit(e, kind, arg, f, p, default(NerRecord)); }

        internal void Emit(NerEntity e, NerEventKind kind, int arg, float f, Vector3 p, NerRecord rec)
        {
            if (!Live || _region == Regions.None) return;
            var o = Outbound(_region);
            uint seq = o.NextEventSeq();
            if (!TeammateHere) return;   // the teammate gets a complete baseline (incl. this) when it arrives
            var ev = new NerEvent { Region = _region, Owner = Me, Epoch = _leaseEpoch, Seq = seq, Kind = kind, Key = e.Key, Life = e.Life, Arg = arg, F = f, X = p.x, Y = p.y, Z = p.z, Record = rec };
            _w.Reset(); ev.Write(_w);
            if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity)) _eventsSent++;
        }

        internal NerRecord RecordOf(NerEntity e)
        {
            NerState s; if (!e.A.Read(e, out s)) s = e.Last;
            s.Life = e.Life;
            return new NerRecord { State = s, Variant = e.A.Variant(e), Decision = e.A.Decision(e) };
        }

        internal void SendBaseline(byte reason) { SendBaselineFor(_region, reason, false); }

        // Complete record set of THIS PC for `region` (regional entities only while it holds the lease, or in the final release
        // baseline; its own dynamic entities always). Parts of <= 40 records on the ordered entity channel.
        bool SendBaselineFor(int region, byte reason, bool includeRegional)
        {
            if (!_node.IsConnected || region != _region || _leaseEpoch == 0) return false;
            NerLease grant;
            if (!_leases.TryGetValue(region, out grant) || grant.Epoch != _leaseEpoch) return false;
            if (!includeRegional && (grant.Phase != NerLeasePhase.Granted || grant.Holds(Me) != (_role == NerRole.Owner))) return false;
            if (includeRegional || grant.Holds(Me))
            {
                var census = WorldCensus.Instance;
                if (census == null || census.Interactions(region) == null) return false;
                if (!_scanComplete || _scannedMap != census.Interactions(region)) Scan(Now);
                if (!_scanComplete) return false;
            }
            _recs.Clear();
            if (region == _region)
            {
                bool regional = includeRegional || _role == NerRole.Owner;
                foreach (var e in _list)
                {
                    if (!e.Alive || (e.Remote && !e.Local && !includeRegional)) continue;   // a pooled car taken over from the other PC is this PC's now
                    bool reg = NerKinds.Regional(e.Kind);
                    if (reg ? !regional : !e.Local) continue;
                    try
                    {
                        var rec = RecordOf(e);
                        if (rec.State.Key != e.Key) return false;
                        _recs.Add(rec);
                    }
                    catch (Exception ex) { _log.Warn("NER record of " + e + " failed: " + ex.Message); return false; }
                }
            }
            var o = Outbound(region); uint id = o.NextBaselineId();
            int parts = Math.Max(1, (_recs.Count + NerBaselineHeader.MaxRecords - 1) / NerBaselineHeader.MaxRecords);
            for (int p = 0; p < parts; p++)
            {
                int from = p * NerBaselineHeader.MaxRecords, n = Math.Min(NerBaselineHeader.MaxRecords, _recs.Count - from);
                var h = new NerBaselineHeader { Region = region, Owner = Me, Epoch = _leaseEpoch, Id = id, EventSeq = o.Seq, Snapshot = _snap, Part = (ushort)p, Parts = (ushort)parts, Count = (ushort)n, Reason = reason };
                _w.Reset(); h.Write(_w); for (int i = 0; i < n; i++) _recs[from + i].Write(_w);
                if (!_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity)) return false;
            }
            _baselinesSent++;
            if (reason != NerBaselineHeader.ReasonPeriodic || _baselinesSent <= 3) _log.Info("NER baseline " + id + " of " + Regions.Name(region) + " sent (" + ReasonName(reason) + "): " + _recs.Count + " record(s) in " + parts + " part(s), event seq " + o.Seq);
            return true;
        }

        static string ReasonName(byte r) { switch (r) { case 1: return "join"; case 2: return "request"; case 3: return "grant"; case 4: return "release"; case 5: return "periodic"; default: return "r" + r; } }

        // ---- observer: requests ----
        // QA2 client lines 2138/2155: removing only the prefabs left the departed
        // peer's pursuit records in the receive book. Leave regional records alone.
        bool _policeLeft;
        internal void PoliceLeft()
        {
            _rx.RemoveOwner(Other, NerKinds.Police, _removed);
            _policeLeft = true;
        }

        void AskIfNeeded(double now)
        {
            if (!Live || !TeammateHere) return;
            byte o = Other; var inb = _in[o];
            if (_policeLeft) { _policeLeft = false; Ask(o, NerResync.ReasonJoin, now, true); return; }
            if (inb == null || !inb.Live || inb.NeedsResync) Ask(o, inb == null || !inb.Live ? NerResync.ReasonJoin : NerResync.ReasonGap, now, false);
        }

        // force: a role / owner change or a detected gap asks at once (0.25 s guard); otherwise at most every AskSeconds.
        void Ask(byte owner, byte reason, double now, bool force)
        {
            if (owner == 0 || owner >= _lastAsk.Length || owner == Me || !_node.IsConnected) return;
            if (now - _lastAsk[owner] < (force ? 0.25 : AskSeconds)) return;
            _lastAsk[owner] = now; _resyncAsked++;
            if (_in[owner] != null) _in[owner].RequestedResync();
            _w.Reset(); new NerResync { Region = _region, Owner = owner, Requester = Me, Reason = reason }.Write(_w);
            _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity);
            if (_resyncAsked <= 10 || _resyncAsked % 50 == 0) _log.Info("NER baseline requested from P" + owner + " (" + Regions.Name(_region) + ", reason " + reason + ", #" + _resyncAsked + ")");
        }

        // ---- network ----
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type < (byte)MsgType.NerLease || type > (byte)MsgType.NpcAlarm) return;
            try
            {
                switch ((MsgType)type)
                {
                    case MsgType.Encounter: { EncounterState s; if (!EncounterCodec.TryRead(r, out s)) { _malformed++; return; } Enc.OnMessage(s); return; }
                    case MsgType.NpcAlarm: { NpcAlarm a; if (!NpcAlarm.TryRead(r, out a, _alarmStars)) { _malformed++; return; } WantedGate.OnAlarm(this, a); return; }
                    case MsgType.NerLease: { NerLease l; if (!NerLease.TryRead(r, out l)) { _malformed++; return; } _leaseMsgs++; if (!_host) ApplyLease(l); return; }
                    case MsgType.NerRelease: { NerRelease x; if (!NerRelease.TryRead(r, out x)) { _malformed++; return; } NerLease g; if (_host && x.Slot == Other && (x.Region != _region || _finalEpoch == x.Epoch || !Present(x.Region, x.Slot)) && _book.OnRelease(x, Now, out g)) HostCommit(g, "released by P" + x.Slot); return; }
                    case MsgType.NerResync: { NerResync x; if (!NerResync.TryRead(r, out x)) { _malformed++; return; } OnResync(x); return; }
                    case MsgType.NerBaseline: OnBaseline(r); return;
                    case MsgType.NerEvent: { NerEvent e; if (!NerEvent.TryRead(r, out e)) { _malformed++; return; } OnEvent(e); return; }
                    case MsgType.NerState: OnStates(r); return;
                    case MsgType.NerAction: { NerAction a; if (!NerAction.TryRead(r, out a)) { _malformed++; return; } OnAction(a); return; }
                    case MsgType.NerConsequence: { NerConsequence c; if (!NerConsequence.TryRead(r, out c)) { _malformed++; return; } OnConsequence(c); return; }
                }
            }
            catch (Exception ex) { _malformed++; _log.Warn("NER message " + (MsgType)type + " failed: " + ex.Message); }
        }

        void OnResync(NerResync x)
        {
            if (x.Owner != Me) return;
            _resyncServed++;
            if (_resyncServed <= 10 || _resyncServed % 50 == 0) _log.Info("NER baseline request of P" + x.Requester + " for " + Regions.Name(x.Region) + " (reason " + x.Reason + ", #" + _resyncServed + ")");
            if (x.Region == _region) SendBaseline(NerBaselineHeader.ReasonRequest);
            // A request for an unloaded region cannot author an empty baseline.
        }

        NerInbound Inbound(byte owner)
        {
            if (owner == 0 || owner >= _in.Length || owner == Me) return null;
            var i = _in[owner]; if (i == null || i.Region != _region) { i = new NerInbound(_region, owner); _in[owner] = i; }
            return i;
        }

        void OnBaseline(NetPacketReader r)
        {
            NerBaselineHeader h; if (!NerBaselineHeader.TryRead(r, out h)) { _malformed++; return; }
            _rxRecs.Clear();
            for (int i = 0; i < h.Count; i++) { NerRecord rec; if (!NerRecord.TryRead(r, out rec)) { _malformed++; return; } _rxRecs.Add(rec); }
            NerLease current;
            bool final = h.Reason == NerBaselineHeader.ReasonRelease;
            if (h.Region != _region || h.Owner != Other || !_leases.TryGetValue(_region, out current) || current.Epoch != h.Epoch ||
                (final ? !NerTransfer.Matches(current, h.Epoch, h.Owner, true) : current.Phase != NerLeasePhase.Granted)) return;
            UpdateRole(Now);
            var inb = Inbound(h.Owner); if (inb == null) return;
            if (!inb.OnBaselinePart(h, _rxRecs, _complete)) return;
            _baselinesRecv++;
            // regional records only from the lease holder (or the revoked holder's final baseline: the takeover input)
            NerLease l; bool holder = _leases.TryGetValue(_region, out l) && l.Holds(h.Owner);
            bool accept = holder || final;
            if (accept)
            {
                int regional = 0;
                foreach (var rec in _complete) if (NerKinds.Regional(rec.State.Kind)) regional++;
                if (regional == 0)
                    foreach (var native in _list) if (native.Alive && NerKinds.Regional(native.Kind) && !native.Remote)
                    { _in[h.Owner] = null; Ask(h.Owner, NerResync.ReasonGap, Now, false); return; }
                if (final)
                {
                    _finalEpoch = h.Epoch; _finalAt = Now; _handover.Clear();
                    foreach (var rec in _complete) if (NerKinds.Regional(rec.State.Kind)) _handover.Add(rec.State.Key);
                }
            }
            int dropped = 0;
            if (!accept || _role == NerRole.Owner)
                for (int i = _complete.Count - 1; i >= 0; i--) if (NerKinds.Regional(_complete[i].State.Kind)) { _complete.RemoveAt(i); dropped++; }
            _recordsDropped += dropped;
            double now = Now;
            if (!TeammateHere)
                for (int i = _complete.Count - 1; i >= 0; i--)
                    if (NerKinds.Police(_complete[i].State.Kind)) { _complete.RemoveAt(i); _policeLeft = true; }
            _rx.ApplyBaseline(h.Owner, _complete, now, _removed, _upserted, h.Snapshot);
            // W11.1 (B5): the first baseline can arrive before this PC scanned the region (0.38.0: 107 records, 0 bound); scan first so
            // the records bind to the natives now instead of on the next scan.
            foreach (var k in _upserted) if (!_ents.ContainsKey(k) || !_ents[k].Alive) { _nextScan = now + ScanSeconds; Scan(now); _scansBeforeBind++; break; }
            foreach (var k in _removed) { NerEntity e; if (_ents.TryGetValue(k, out e)) Forget(e); }
            int bound = 0, missing = 0;
            Array.Clear(_missingByKind, 0, _missingByKind.Length);
            foreach (var k in _upserted)
            {
                NerEntry en; if (!_rx.TryGet(k, out en)) continue;
                NerEntity e = Ensure(k, en, h.Owner);
                if (e == null || !e.Alive) { missing++; _missingByKind[(int)NerKinds.KindOf(k) & 15]++; continue; }
                ApplyRecord(e, en, true); bound++;
            }
            _missingNative = missing;
            inb.DrainAfterBaseline(_ready);
            foreach (var ev in _ready) ApplyEvent(ev);
            if (h.Reason != NerBaselineHeader.ReasonPeriodic || _baselinesRecv <= 3 || missing > 0)
                _log.Info("NER baseline " + h.Id + " of P" + h.Owner + " (" + ReasonName(h.Reason) + ", " + Regions.Name(h.Region) + ") applied: " + _complete.Count + " record(s), " + bound + " bound to native(s), " + missing + " without a native here, "
                    + (missing > 0 ? "(" + MissingKinds() + "), " : "") + _removed.Count + " removed, " + _ready.Count + " buffered event(s) after it" + (dropped > 0 ? ", " + dropped + " regional record(s) ignored (" + (_role == NerRole.Owner ? "this PC simulates the region" : "sender holds no lease") + ")" : ""));
        }

        // The native for a record: a registered scene native, or a remote dynamic entity created by the adapter.
        NerEntity Ensure(ulong key, NerEntry en, byte owner)
        {
            NerEntity e;
            if (_ents.TryGetValue(key, out e)) { if (!e.Local) e.Owner = owner; return e.Local ? null : e; }
            NerAdapter a; if (!_byKind.TryGetValue(NerKinds.KindOf(key), out a)) return null;
            // scene natives (residents, pedestrians, route fleet cars) are bound by the next scan (Spawn returns null); dynamic ones
            // (pooled traffic, police) are created here from this PC's own original objects
            try { e = a.Spawn(en.Rec, owner); } catch (Exception ex) { _log.Warn("NER spawn of " + NerKinds.Name(key) + " failed: " + ex.Message); e = null; }
            return e;
        }

        void Forget(NerEntity e)
        {
            if (e.Remote) { try { e.A.Despawn(e); } catch { } Unregister(e); return; }
            e.HasState = false; e.Ip.Clear();   // a scene native the owner no longer lists stays gated where it is
        }

        void ApplyRecord(NerEntity e, NerEntry en, bool first)
        {
            if (!e.Observed || !e.Alive) return;
            e.Owner = en.Owner; e.Rx = en.Rec.State; e.HasState = true; e.RxAt = Now;
            if (first) e.Ip.Clear();
            try { e.A.Apply(e, en.Rec.State, en.Rec.Decision, first); e.Snapped = true; } catch (Exception ex) { _log.Warn("NER apply " + e + " failed: " + ex.Message); }
        }

        void OnEvent(NerEvent ev)
        {
            NerLease lease;
            if (ev.Region != _region || ev.Owner != Other || !_leases.TryGetValue(_region, out lease) || ev.Epoch != lease.Epoch ||
                (NerKinds.Regional(NerKinds.KindOf(ev.Key)) && !lease.Holds(ev.Owner))) return;
            var inb = Inbound(ev.Owner); if (inb == null) return;
            var res = inb.OnEvent(ev, _ready);
            if (res == NerInboundResult.Gap || res == NerInboundResult.Overflow) Ask(ev.Owner, NerResync.ReasonGap, Now, true);
            foreach (var x in _ready) ApplyEvent(x);
        }

        void ApplyEvent(NerEvent ev)
        {
            _eventsApplied++;
            NerEntity e; NerEntry en;
            switch (ev.Kind)
            {
                case NerEventKind.Spawn:
                    if (NerKinds.Police(ev.Record.State.Kind) && !TeammateHere) { _policeLeft = true; return; }
                    if (_role == NerRole.Owner && NerKinds.Regional(NerKinds.KindOf(ev.Key))) return;
                    if (_rx.ApplySpawn(ev.Owner, ev.Record, Now) != NerApply.Applied || !_rx.TryGet(ev.Key, out en)) return;
                    e = Ensure(ev.Key, en, ev.Owner); if (e != null && e.Alive) ApplyRecord(e, en, true);
                    return;
                case NerEventKind.Despawn:
                    if (_rx.ApplyDespawn(ev.Owner, ev.Key, ev.Life) == NerApply.Applied && _ents.TryGetValue(ev.Key, out e)) Forget(e);
                    return;
                case NerEventKind.Knockout: case NerEventKind.Wake: case NerEventKind.Alert: case NerEventKind.Engage: case NerEventKind.Release: case NerEventKind.Ragdoll:
                    if (!_rx.TryGet(ev.Key, out en) || en.Owner != ev.Owner || en.Rec.State.Life != ev.Life) break;
                    var rec = en.Rec; rec.State.Flags = (ushort)(ev.Arg & 0xFFFF); rec.State.Engaged = (byte)((ev.Arg >> 16) & 0xFF); rec.State.Peace = (byte)((ev.Arg >> 24) & 0xFF);
                    rec.State.X = ev.X; rec.State.Y = ev.Y; rec.State.Z = ev.Z;
                    _rx.UpdateRecord(ev.Key, rec);
                    uint snap = (uint)ev.F; if (!en.HasSnap || NerBook.SnapNewer(snap, en.Snap)) { en.Snap = snap; en.HasSnap = true; }
                    if (_ents.TryGetValue(ev.Key, out e) && e.Observed && e.Alive) { e.Rx = rec.State; e.HasState = true; try { e.A.Apply(e, rec.State, rec.Decision, false); } catch (Exception ex) { _log.Warn("NER event " + ev + " failed: " + ex.Message); } }
                    break;
            }
            if (_ents.TryGetValue(ev.Key, out e) && e.Alive) { try { e.A.OnEvent(e, ev); } catch (Exception ex) { _log.Warn("NER event " + ev + " on " + e + " failed: " + ex.Message); } }
        }

        void OnStates(NetPacketReader r)
        {
            SnapshotHeader h; float t;
            if (!NerStateCodec.TryReadHeader(r, out h, out t)) { _malformed++; return; }
            NerLease lease;
            if (h.Region != _region || h.Sender != Other || !_leases.TryGetValue(_region, out lease) || h.Generation != lease.Epoch || lease.Phase != NerLeasePhase.Granted) return;
            _rxStates.Clear();
            for (int i = 0; i < h.Count; i++) { NerState s; if (!NerState.TryRead(r, out s)) { _malformed++; return; } _rxStates.Add(s); }
            var inb = _in[h.Sender & 7]; if (inb == null || !inb.Live) return;   // a baseline first (states of unknown entities are worthless)
            double now = Now; var clock = _clock[h.Sender & 7];
            clock.Observe(t, now);
            foreach (var s in _rxStates)
            {
                NerEntry en;
                if (NerKinds.Regional(s.Kind) && !lease.Holds(h.Sender)) continue;
                var res = _rx.ApplyState(h.Sender, s, h.Snapshot, now, out en);
                if (res != NerApply.Applied) { _stateRefused++; continue; }
                _statesApplied++;
                NerEntity e; if (!_ents.TryGetValue(s.Key, out e) || !e.Observed || !e.Alive) continue;
                bool changed = e.Rx.Flags != s.Flags || e.Rx.Peace != s.Peace || e.Rx.Clip != s.Clip || e.Rx.Aux != s.Aux || e.Rx.Engaged != s.Engaged || !e.HasState;
                e.Rx = s; e.RxAt = now; e.HasState = true;
                e.Ip.Add(t, s.X, s.Y, s.Z, NerInterp.UnpackYaw(s.Yaw));
                if (changed) { try { e.A.Apply(e, s, en.Rec.Decision, false); } catch (Exception ex) { _log.Warn("NER state " + e + " failed: " + ex.Message); } }
            }
        }

        // ---- actions / consequences ----
        internal void SendAction(NerEntity e, NerActionKind kind, int arg, float f, Vector3 p, byte flags)
        {
            if (!Live || e == null) return;
            var a = new NerAction { Region = _region, Sender = Me, Kind = kind, Key = e.Key, Life = e.Rx.Life, Arg = arg, F = f, X = p.x, Y = p.y, Z = p.z, Flags = flags, Attempt = JailSync.Stamp(_region) };
            _w.Reset(); a.Write(_w);
            if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity)) _actionsSent++;
        }

        void OnAction(NerAction a)
        {
            _actionsRecv++;
            NerEntity e; _ents.TryGetValue(a.Key, out e);
            byte drop = NerActionDrop.Classify(a.Region == _region, a.Sender == Me, e != null, e != null && e.Alive, e != null && e.Local, a.Life == 0 || (e != null && a.Life == e.Life));
            if (drop == NerActionDrop.None && !JailAttemptRules.SameAttempt(a.Attempt, JailSync.Stamp(_region))) drop = NerActionDrop.EndedAttempt;
            if (drop != NerActionDrop.None) { ActionDropped(a, drop); return; }   // not simulated here (any more): the new owner decides
            _actionsDelivered++;
            _replaying = true;
            try { e.A.OnAction(e, a); }
            catch (Exception ex) { _log.Warn("NER action " + a.Kind + " on " + e + " failed: " + ex.Message); }
            finally { _replaying = false; }
        }

        // NPC diagnostics: the first drops of every reason, then every 100th, with this PC's role and lease (log only).
        void ActionDropped(NerAction a, byte reason)
        {
            long n = ++_actionDrops[reason];
            if (n > 5 && n % 100 != 0) return;
            NerLease l; string lease = _leases.TryGetValue(_region, out l) ? l.ToString() : "no lease";
            _log.Info("NPCDIAG action " + a.Kind + " of P" + a.Sender + " on " + NerKinds.Name(a.Key) + " not run: " + NerActionDrop.Name(reason) + " (#" + n + "; this PC " + _role + " in " + Regions.Name(_region) + ", action region " + Regions.Name(a.Region) + ", " + lease + ")");
        }

        // W11.3 (G1): stamped with the target's encounter as this PC knows it now (life 0 = use the current one); an NPC alarm passes
        // the life its encounter was opened in, so a decision about an ended encounter is refused by the target.
        internal void SendConsequence(ulong key, NerConsequenceKind kind, byte target, int arg, ushort life = 0)
        {
            if (!Live || target == 0 || target == Me) return;
            var t = Enc.Of(target);
            _w.Reset(); new NerConsequence { Region = _region, Key = key, Kind = kind, Target = target, Arg = arg, Life = life != 0 ? life : t.Life, Pursuit = t.Pursuit, Attempt = JailSync.Stamp(_region) }.Write(_w);
            if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity)) _consSent++;
        }

        internal bool Connected { get { return _node.IsConnected; } }
        internal bool SendReliable(Action<NetDataWriter> write) { _scratch.Reset(); write(_scratch); return _node.TrySend(_scratch, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
        internal NerEncounters Enc { get; private set; }
        long _consRejected; string _consRejectedWhy = "-";
        readonly List<NpcAlarmStars> _alarmStars = new List<NpcAlarmStars>(8);
        static bool _applyingCons; internal static bool ApplyingConsequence { get { return _applyingCons; } }

        void OnConsequence(NerConsequence c)
        {
            _consRecv++;
            if (c.Target != Me) return;
            if (!JailAttemptRules.SameAttempt(c.Attempt, JailSync.Stamp(_region)))
            {
                _consRejected++; _consRejectedWhy = c.Kind + " of an ended jail attempt";
                if (_consRejected <= 20 || _consRejected % 25 == 0) _log.Info("WANTED consequence " + c.Kind + " of " + NerKinds.Name(c.Key) + " rejected: jail attempt " + c.Attempt + ", this scene plays attempt " + JailSync.Stamp(_region));
                return;
            }
            NerAdapter a; if (!_byKind.TryGetValue(NerKinds.KindOf(c.Key), out a)) return;
            // W11.3 (G1): validated against this PC's own encounter BEFORE the original player method runs (0.38.2 ran every one)
            var v = EncounterRules.Accept(NerKinds.KindOf(c.Key), c.Kind, c.Life, c.Pursuit, Enc.Own, DeathSync.LocalDown);   // QA3: civilian consequences remain life-bound, remote police effects are refused
            if (v != ConsequenceVerdict.Accept)
            {
                _consRejected++; _consRejectedWhy = c.Kind + " " + v;
                if (_consRejected <= 20 || _consRejected % 25 == 0)
                    _log.Info("WANTED consequence " + c.Kind + "(" + c.Arg + ") of " + NerKinds.Name(c.Key) + " for P" + Me + " rejected: " + v + " (stamp life " + c.Life + " pursuit " + c.Pursuit + ", own " + Enc.Own + "; " + _consRejected + " rejected so far)");
                return;
            }
            _replaying = true; _applyingCons = true;
            try { a.OnConsequence(c); }
            catch (Exception ex) { _log.Warn("NER consequence " + c.Kind + " failed: " + ex.Message); }
            finally { _replaying = false; _applyingCons = false; }
        }

        // Runs an original method on behalf of the other PC (actions / replays): player-side gates may check Replaying.
        internal void Replay(Action a) { bool was = _replaying; _replaying = true; try { a(); } finally { _replaying = was; } }

        // ---- diagnostics / self-test ----
        void LogDiag()
        {
            try
            {
                _log.Info("SYNC_DIAG " + Stats);
                _log.Info("SYNC_DIAG NER " + Enc.Stats + " | consequences rejected " + _consRejected + " (" + _consRejectedWhy + ")");
                foreach (var a in _adapters) _log.Info("SYNC_DIAG NER " + a.Name + " " + a.Stats);
                if (_mark != null) _log.Info("SYNC_DIAG " + _mark.Stats);
                SelfTest("periodic");
                _log.Info("SYNC_DIAG NER precision " + Precision(true));
            }
            catch (Exception ex) { _log.Warn("SYNC_DIAG failed (" + ex.Message + ")"); }
        }

        // W11.1 (R4): measured presentation precision of the observed entities since the last call (vehicles = traffic / police cars /
        // helicopter, walkers = the rest): samples presented in time, samples that arrived after their time was shown (extrapolated)
        // with the mean / max distance between the shown and the owner's real pose, and the mean interpolation delay. The delay plus
        // the one-way transit is the presentation delay behind the owner (transit is not measurable here: the clocks are independent).
        internal string Precision(bool reset)
        {
            var sb = new System.Text.StringBuilder(160);
            for (int g = 0; g < 2; g++)
            {
                int n = 0, on = 0, late = 0; double err = 0, max = 0, delay = 0;
                foreach (var e in _list)
                {
                    if (!e.Observed || !e.HasState || !e.Alive || IsVehicle(e.Kind) != (g == 0)) continue;
                    n++; on += e.Ip.OnTime; late += e.Ip.Late; err += e.Ip.ErrSum; if (e.Ip.ErrMax > max) max = e.Ip.ErrMax; delay += e.Ip.Delay;
                    if (reset) e.Ip.ResetStats();
                }
                sb.Append(g == 0 ? "vehicles " : " | walkers ").Append(n).Append(" samples onTime ").Append(on).Append(" late ").Append(late)
                  .Append(" err mean ").Append((late > 0 ? err / late : 0).ToString("0.00")).Append(" max ").Append(max.ToString("0.00")).Append(" m")
                  .Append(" delay ").Append(n > 0 ? (delay / n * 1000).ToString("0") : "-").Append(" ms");
            }
            sb.Append(" | rate promoted ").Append(_ratePromoted);
            return sb.ToString();
        }
        static bool IsVehicle(NerKind k) { return k == NerKind.TrafficCar || k == NerKind.PoliceCar || k == NerKind.Helicopter; }

        public string Stats
        {
            get
            {
                int local = 0, observed = 0, withState = 0, remote = 0;
                foreach (var e in _list) { if (e.Local) local++; if (e.Observed) { observed++; if (e.HasState) withState++; } if (e.Remote) remote++; }
                NerLease l; string lease = _leases.TryGetValue(_region, out l) ? l.ToString() : "no lease";
                var ib = _in[Other & 7];
                return "NER region " + Regions.Name(_region) + " " + lease + " role " + _role + (_simOwner != 0 ? " (P" + _simOwner + " simulates)" : "") + " entities " + _ents.Count + " local " + local + " observed " + observed + " withState " + withState + " remote " + remote
                    + " | lease changes " + _leaseChanges + " msgs " + _leaseMsgs + " takeovers " + _takeovers + " releases " + _releases + (_host ? " book grants " + _book.Grants + " revokes " + _book.Revokes + " released " + _book.Releases + " timeouts " + _book.Timeouts + " departures " + _book.Departures : "")
                    + " | baselines sent " + _baselinesSent + " recv " + _baselinesRecv + " regionalIgnored " + _recordsDropped + " missingNative " + _missingNative + " scansBeforeBind " + _scansBeforeBind + " | events sent " + _eventsSent + " applied " + _eventsApplied
                    + (ib != null ? " inbound live " + ib.Live + " buffered " + ib.Buffered + " dup " + ib.Duplicates + " gaps " + ib.Gaps + " overflows " + ib.Overflows + " droppedByBaseline " + ib.DroppedByBaseline : " inbound none")
                    + " | states sent " + _statesSent + " parts " + _statePartsSent + " (~" + (_stateBytes / 1024) + " KB, largest " + _largest + " B, refused " + _refusedParts + ") applied " + _statesApplied + " refused " + _stateRefused + " (stale life " + _rx.StaleLives + ", old snapshot " + _rx.OldSnapshots + ", wrong owner " + _rx.WrongOwner + ")"
                    + " | actions sent " + _actionsSent + " recv " + _actionsRecv + " delivered " + _actionsDelivered + " dropped " + NerActionDrop.Summary(_actionDrops) + " gatedNoSimulator " + _gatedNoSimulator + " handoverUnbound " + _handoverUnbound + " consequences sent " + _consSent + " recv " + _consRecv + " resync asked " + _resyncAsked + " served " + _resyncServed + " malformed " + _malformed + " collisions " + _collisions + " tick " + _lastTickMs.ToString("0.00") + " ms";
            }
        }

        // In-game self-test on the REAL natives of the local region (not on packets).
        //   Observer: every booked record has a bound native; it is gated; its active state matches the record; an active one has
        //     an enabled renderer and a collider; its pose is within 3 m of the owner's newest state.
        //   Owner: every regional native is simulated here (ungated) and streamed within the heartbeat.
        //   Both: no native is local and observed at once; adapter-specific checks (Check).
        internal bool SelfTest(string trigger)
        {
            var problems = new List<string>(8); int checkedN = 0, records = 0, bound = 0;
            var interactions = InteractSync.Instance;
            var issue = interactions == null ? "interactions not installed" : interactions.ReadinessProblem();
            if (issue != null) problems.Add(issue);
            ReadinessProblems(problems);   // W11.4 (B1): 0.38.3 passed SELFTEST with police replication OFF
            double now = Now;
            foreach (var e in _list)
            {
                if (!e.Alive) continue;
                checkedN++;
                if (e.Local && e.Observed) problems.Add(e + " local AND observed");
                if (_role == NerRole.Owner && NerKinds.Regional(e.Kind) && !e.Local) problems.Add(e + " not simulated although this PC holds the lease");
                if (e.Local && TeammateHere && e.Sent && now - e.SentAt > NerRate.Heartbeat * 2.5) problems.Add(e + " not streamed for " + (now - e.SentAt).ToString("0.0") + " s");
                if (e.Observed && e.HasState)
                {
                    bool active = e.Rx.Has(NerFlags.Active);
                    if (e.Go.activeInHierarchy != active && e.Go.activeSelf != active) problems.Add(e + " active " + e.Go.activeInHierarchy + " but record " + active);
                    if (active && e.Go.activeInHierarchy)
                    {
                        if (!AnyRenderer(e.Go) && e.A.ExpectVisible(e)) problems.Add(e + " has no enabled renderer (invisible)");
                        if (e.Kind != NerKind.Helicopter && e.Go.GetComponentInChildren<Collider>() == null)   // 0.1.11: the original Eurocopter prefab has none
                            problems.Add(e + " has no collider (not interactive)");
                        // W11.1 (B6): compared at the SAME owner time. 0.38.0 measured against the newest state while the native is
                        // presented one interpolation delay + transit behind it (a 25 m/s car: about 3.5 m by design). Now: the native vs
                        // the stream at the time it presents (a gap = something else moves it: navigation, physics), and the measured
                        // error of the last extrapolated sample (the pose shown vs the owner's real pose at that time).
                        float x, y, z, yaw;
                        if (now - e.RxAt < 1.0 && e.Ip.Count > 0 && !double.IsInfinity(e.Ip.LastRender) && e.Ip.Peek(e.Ip.LastRender, out x, out y, out z, out yaw))
                        {
                            float d = Vector3.Distance(e.T.position, new Vector3(x, y, z));
                            if (d > 2f) problems.Add(e + " " + d.ToString("0.0") + " m from the owner's pose at the presented time");
                        }
                        if (e.Ip.Late > 0 && e.Ip.LastErr > 3.0) problems.Add(e + " extrapolation error " + e.Ip.LastErr.ToString("0.0") + " m (late sample)");
                    }
                }
                try { e.A.Check(e, problems); } catch (Exception ex) { problems.Add(e + " check failed: " + ex.Message); }
            }
            int unmatched = 0;
            foreach (var kv in _rx.Entries)
            {
                records++;
                NerEntity e; if (_ents.TryGetValue(kv.Key, out e) && e.Alive) bound++;
                else problems.Add(NerKinds.Name(kv.Key) + " of P" + kv.Value.Owner + " has no native here (missing)");
            }
            if (_role == NerRole.Observer && _simOwner != 0 && _in[_simOwner] != null && _in[_simOwner].Live)
                foreach (var e in _list) if (e.Alive && NerKinds.Regional(e.Kind) && !e.HasState) unmatched++;
            _unmatched = unmatched;
            if (unmatched > 0) problems.Add(unmatched + " regional native(s) here are in no record of the simulator (identity mismatch)");
            bool pass = problems.Count == 0;
            string head = "SELFTEST " + (pass ? "PASS " : "FAIL ") + trigger + " | NER " + Regions.Name(_region) + " role " + _role + " natives " + checkedN + " records " + records + " bound " + bound;
            if (pass) _log.Info(head);
            else
            {
                var shown = problems.Count > 12 ? problems.GetRange(0, 12) : problems;
                _log.Warn(head + " | " + problems.Count + " problem(s) by kind: " + Summary(problems) + " | first: " + string.Join("; ", shown.ToArray()) + (problems.Count > 12 ? "; ..." : ""));
            }
            return pass;
        }

        // W11.1: every problem counted by kind (text without the entity name), so a log line shows all of them, not the first 12.
        static string Summary(List<string> problems)
        {
            var by = new Dictionary<string, int>();
            foreach (var p in problems)
            {
                string k = p; int q = p.IndexOf("' ", StringComparison.Ordinal);
                if (q >= 0) k = p.Substring(q + 2); else { int sp = p.IndexOf(' '); if (sp > 0 && p.IndexOf(':') < sp) k = p.Substring(sp + 1); }
                int dig = 0; while (dig < k.Length && (char.IsDigit(k[dig]) || k[dig] == ',' || k[dig] == '.')) dig++;
                if (dig > 0) k = "N" + k.Substring(dig);
                int n; by.TryGetValue(k, out n); by[k] = n + 1;
            }
            var parts = new List<string>(by.Count); foreach (var kv in by) parts.Add(kv.Value + "x " + kv.Key);
            return string.Join("; ", parts.ToArray());
        }

        static bool AnyRenderer(GameObject g)
        {
            foreach (var r in g.GetComponentsInChildren<Renderer>()) if (r.enabled) return true;
            return false;
        }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            _node.MessageReceived -= OnMessage;
            foreach (var e in _list) { try { if (e.Observed) SetObserved(e, false); if (e.Remote && e.Alive) e.A.Despawn(e); } catch { } }
            _ents.Clear(); _list.Clear(); _observedIds.Clear();
            foreach (var a in _adapters) { try { a.Dispose(); } catch { } }
            _adapters.Clear(); _byKind.Clear();
            NerHits.Uninstall(); NerCaptures.Uninstall();
            if (_host && _world.Host != null) _world.Host.Objects.NpcOwner = null;
        }
    }
}
