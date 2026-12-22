// W4.2B: shared doors, locks (lockpicking) and windows of a supported region on the host-owned region-object registry
// (W4.2C Phase B: Madison Street, Hillville and the hideout; furniture leaves - drawers, cupboards, fridges, file / glass
// cabinets, containers - are original Door components and share the door path unchanged, only car doors stay local). Design, authority and lifetime rules: src/Shared/RegionState.cs; investigation: internal system notes; the
// replica side lives in src/Plugin/WorldObjectBridge.cs (no gameplay side effects). Supersedes the Phase A WorldDoorSync.
//
// Per region visit (scene instance = Unity scene handle):
//   1. 0.5 s after the region scene loaded (every Door/Lockpick/LockedWindow Start ran: SaveRot, randomlyOpen roll) the
//      local lock/window states are read once and "objScene" is reported (host: in place).
//   2. The region record "wrgn" names the epoch, the initializer and the owner. The initializer sends its scene's canonical
//      initial state ("objInit" chunks: every supported object not in its default state). Everybody reconciles silently
//      to the committed states (absent = default: closed / locked / intact) once the epoch is initialized - this aligns
//      the per-instance randomlyOpen doors without a 100-object limit.
//   3. Afterwards only committed changes are applied (animated, original audio), in the order locks -> windows -> doors.
// Local changes are captured from the original code paths:
//   - doors: PlayerScript.assignDoor watch (≤ 4, quick + slow use), Door.OpenDestroyed postfix (crowbar break-in),
//     Door.ResetLock (player relock; NPC relock only on the region's simulation owner, suppressed on the other instance).
//   - locks: Lockpick.StartLockpicking / PlayerScript.BreakinCrowbar prefixes = host RESERVATION before the original
//     minigame starts (refused -> the press does nothing); Lockpick.DoorUnlock / DoorUnlockKey / BreakPadlock postfixes =
//     the result; the minigame end (PlayerScript.isLockpicking falls) without a result releases the reservation.
//   - windows: LockedWindow.BeginCut prefix (reservation), UnlockWindow / UnlockWindowNoAlarm / BrokeWindow prefix+postfix
//     (the window id is read in the prefix, before the original destroys the LockedWindow component).
//   - breakables (W2A, original DestroyObject: House 102 plywood / plank stages, breakable furniture, toilets): prefix on
//     DestroyObject.Destroy_Thing (only caller PlayerScript.CrowbarHit IL_068c). The original is irreversible (colliders
//     destroyed, fragments released), so it never runs before the host committed it: the host commits in the prefix and
//     lets the original run in the same call; Player 2 proposes and the swing does nothing until the host accepted, then
//     the original runs on Player 2 (actor effects: fragments, sound, NPC alert around Player 2). Every other instance
//     applies the replica (WorldObjectBridge.Shatter: no NPC alert, no mission completion). A committed object refuses
//     further original calls (replica instead); already-proposed objects ignore further swings (no double proposal).
//   - parcel lockers (W2B): ParcelCode.OpenLocker postfix (only caller ParcelMinigame.PressNumberButton IL_016c, after the
//     original code check) = local change; replica WorldObjectBridge.OpenLocker. The codes themselves: ParcelSync ("parcels").
//   - Player 2 (client): story locks and mission windows (census metadata, fail closed) are blocked in the prefixes, so
//     no private story/mission progression can start; Player 1 keeps the original behaviour.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TS2MP.Plugin
{
    internal sealed class WorldObjectSync : IDisposable
    {
        public static WorldObjectSync Instance;
        static Harmony _h; static bool _patched; static bool _bypass; static int _npcDepth; static int _insideDepth;
        static MethodInfo _startLockpicking, _breakin, _beginCut, _destroyThing;

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        readonly WorldObjectBridge _b; bool _ok;
        Func<object, object> _gmPs, _psAssign; Func<object, bool> _gmLoaded, _psLockpicking;
        static readonly ObjectKind[] Kinds = { ObjectKind.Lockpick, ObjectKind.LockedWindow, ObjectKind.Breakable, ObjectKind.ParcelLocker, ObjectKind.Door, ObjectKind.SecurityCamera };   // apply order (W2A: a broken barrier before the doors behind it)
        static readonly string[][] PageKeys = BuildKeys();

        enum Phase { Idle, Reported, Initializing, Ready }
        Phase _phase = Phase.Idle;
        int _region = Regions.None, _serial, _statesSerial; double _regionAt, _reportAt, _nextSerialCheck, _retryAt = -1;
        RegionObjectRecord _rec; bool _recOk; uint _recRev = uint.MaxValue, _seenHead = uint.MaxValue; ushort _reconciledEpoch;
        uint _reportPid; bool _initSent; uint _txn;

        // committed state per kind, kept from the registry pages (only changed pages are parsed, W4.2C Phase B)
        readonly ObjectPageCache[] _com = { new ObjectPageCache(), new ObjectPageCache(), new ObjectPageCache(), new ObjectPageCache(), new ObjectPageCache(), new ObjectPageCache() };
        readonly Func<int, StateEntry>[] _pageOf = new Func<int, StateEntry>[Kinds.Length];
        readonly List<uint>[] _changedKinds = new List<uint>[Kinds.Length];
        // local tracked states (this scene instance): locks and window glass are not reliably readable from tags
        readonly Dictionary<uint, byte> _lockLocal = new Dictionary<uint, byte>(), _glassLocal = new Dictionary<uint, byte>();
        readonly Dictionary<uint, Component> _sashOf = new Dictionary<uint, Component>();   // window hash -> sash Door
        readonly HashSet<long> _dirty = new HashSet<long>();                                // refused local changes: re-apply committed
        readonly HashSet<long> _logged = new HashSet<long>();

        sealed class Watch { public Component Door; public bool Open, Broken, Slow; public double Since; }
        readonly List<Watch> _watch = new List<Watch>(4);
        sealed class Pending { public ObjectKind Kind; public uint Hash; public ObjectOp Op; }
        readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>();   // client proposal id -> object
        readonly Dictionary<long, ushort> _expect = new Dictionary<long, ushort>();      // object -> version after our in-flight change(s)
        struct Queued { public ObjectKind Kind; public uint Hash; public byte State; public ObjectOp Op; }
        readonly List<Queued> _queue = new List<Queued>();
        sealed class Res { public ObjectKind Kind; public uint Hash; public Component Comp; public Action Resume; public uint Pid; public bool Held, Started, Committed; public double At; }
        readonly Dictionary<long, Res> _res = new Dictionary<long, Res>();

        long _local, _proposed, _committed, _refused, _applied, _silent, _skipLocked, _skipBusy, _unidentified, _diverged, _npcSuppressed, _storyBlocked, _gateRefused, _initEntries;
        long _localOnly, _slowApplied, _fastFinishes, _fastFinishSent; double _nextStats; long _statsSig = -1;
        long _furnitureLocal, _furnitureApplied, _inactiveSnaps; int _furnitureInScene;
        long _breakLocal, _breakApplied, _lockerLocal, _lockerApplied;
        Func<object, object> _gmStorage;   // W2B GameManager.ParcelStorag (MainScene)
        readonly Dictionary<uint, Component> _breakWait = new Dictionary<uint, Component>();   // W2A: client proposal id -> DestroyObject to break on acceptance
        readonly Dictionary<uint, Component> _camWait = new Dictionary<uint, Component>();     // W6B: client proposal id -> SecurityCamera to disable on acceptance
        long _camLocal, _camApplied, _camLate;
        static MethodInfo _camDisableM;
        public static bool InCameraDisable;   // W6B.1: set around every original permanent camera disable (StorySync log context)

        static long Key(ObjectKind k, uint h) { return ((long)(byte)k << 32) | h; }
        static int KI(ObjectKind k) { return k == ObjectKind.Lockpick ? 0 : k == ObjectKind.LockedWindow ? 1 : k == ObjectKind.Breakable ? 2 : k == ObjectKind.ParcelLocker ? 3 : k == ObjectKind.SecurityCamera ? 5 : 4; }   // = index in Kinds
        static string[][] BuildKeys()
        {
            var r = new string[Kinds.Length][];
            for (int i = 0; i < Kinds.Length; i++) { r[i] = new string[ObjectStateRules.MaxPages]; for (int p = 0; p < ObjectStateRules.MaxPages; p++) r[i][p] = ObjectStateRules.RegistryKey(Kinds[i], p); }
            return r;
        }

        public WorldObjectSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            _b = new WorldObjectBridge(log);
            for (int i = 0; i < Kinds.Length; i++) { int ki = i; _pageOf[i] = p => _world.Registry.Get(StateScope.Region, _region, PageKeys[ki][p]); }
            var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript");
            _gmPs = Fast.Getter<object>(gm, "PS"); _gmLoaded = Fast.Getter<bool>(gm, "loadedMap"); _psAssign = Fast.Getter<object>(ps, "assignDoor"); _gmStorage = Fast.Getter<object>(gm, "ParcelStorag"); _psLockpicking = Fast.Getter<bool>(ps, "isLockpicking");
            _ok = _b.Ok && _gmPs != null && _gmLoaded != null && _psAssign != null && _psLockpicking != null && WorldCensus.Instance != null;
            if (!_ok) { _log.Error("WOBJ original members or census missing: shared doors / locks / windows disabled"); return; }
            if (!Patch(ps)) { _ok = false; return; }
            var census = WorldCensus.Instance;
            if (_host)
            {
                world.Host.ObjectCatalog = census.ObjectKnown;
                world.Host.Objects.Restricted = census.ObjectRestricted; world.Host.Objects.JailCell = census.JailCellObject;
                census.ObjectsCensused += OnCensused;
            }
            else world.ProposalResultHook7 = OnResult;
            Instance = this;
            // Developer test hook (Local Test only, never used by players): TS2MP_DEV_WOBJ=1 in the CLIENT process drives one
            // door use, one lock unlock, one window unlock and one reservation round trip through the original methods once
            // the region is ready (keyboard interaction cannot be automated). Read once and cleared.
            if (!_host && Environment.GetEnvironmentVariable("TS2MP_DEV_WOBJ") == "1") { _dev = 1; try { Environment.SetEnvironmentVariable("TS2MP_DEV_WOBJ", null); } catch { } _log.Info("DEV_WOBJ test hook armed"); }
            census.CensusLoadedScenes();   // the host pressed F8 inside a region: census that already-loaded scene (objects only)
            _log.Info("WOBJ ready (" + (_host ? "host: commits its own changes, decides Player 2's" : "client: proposes its changes") + "; doors, furniture, locks and windows in " + ObjectStateRules.SharedRegionNames + "; NPC door swings stay local)");
        }

        bool Patch(Type ps)
        {
            if (_patched) return true;
            try
            {
                _h = new Harmony("com.ts2mp.multiplayer.worldobjects");
                var me = typeof(WorldObjectSync);
                Func<string, HarmonyMethod> hm = n => new HarmonyMethod(AccessTools.Method(me, n));
                var d = _b.DoorT; var lp = _b.LockpickT; var lw = _b.WindowT; var ai = AccessTools.TypeByName("AI");
                _startLockpicking = AccessTools.Method(lp, "StartLockpicking"); _breakin = AccessTools.Method(ps, "BreakinCrowbar"); _beginCut = AccessTools.Method(lw, "BeginCut");
                var targets = new object[][]
                {
                    new object[] { AccessTools.Method(d, "OpenDestroyed"), null, "DoorBrokenPost", null },
                    new object[] { AccessTools.Method(d, "ResetLock"), "ResetLockPre", "ResetLockPost", null },
                    new object[] { AccessTools.Method(ai, "OnTriggerEnter"), "NpcPre", null, "NpcFinal" },
                    new object[] { _startLockpicking, "StartPickPre", null, null },
                    new object[] { _breakin, "BreakinPre", null, null },
                    new object[] { AccessTools.Method(lp, "DoorUnlock"), "UnlockPre", "UnlockPost", null },
                    new object[] { AccessTools.Method(lp, "DoorUnlockKey"), "KeyPre", "KeyPost", null },
                    new object[] { AccessTools.Method(lp, "BreakPadlock"), "PadlockPre", "PadlockPost", null },
                    new object[] { _beginCut, "BeginCutPre", null, null },
                    new object[] { AccessTools.Method(lw, "UnlockWindowNoAlarm"), "InsidePre", null, "InsideFinal" },
                    new object[] { AccessTools.Method(lw, "UnlockWindow"), "GlassPre", "UnlockWindowPost", null },
                    new object[] { AccessTools.Method(lw, "BrokeWindow"), "BrokePre", "BrokePost", null },
                };
                foreach (var t in targets) if (t[0] == null) { _log.Error("WOBJ original method missing (index " + Array.IndexOf(targets, t) + "): shared doors / locks / windows disabled"); return false; }
                foreach (var t in targets)
                    _h.Patch((MethodBase)t[0], prefix: t[1] != null ? hm((string)t[1]) : null, postfix: t[2] != null ? hm((string)t[2]) : null, finalizer: t[3] != null ? hm((string)t[3]) : null);
                // W2A: breakables are optional (doors / locks / windows keep working without them)
                _destroyThing = _b.BreakOk ? AccessTools.Method(_b.BreakT, "Destroy_Thing") : null;
                if (_destroyThing != null) _h.Patch(_destroyThing, prefix: hm("DestroyPre"));
                else _log.Error("WOBJ DestroyObject.Destroy_Thing not found: breakables stay local");
                // W6B: permanent camera disables (optional): DisableCamera(float) prefix + OnEnable postfix (culled interiors)
                _camDisableM = _b.CamOk ? AccessTools.Method(_b.CamT, "DisableCamera", new[] { typeof(float) }) : null;
                var camEnable = _b.CamOk ? AccessTools.Method(_b.CamT, "OnEnable") : null;
                if (_camDisableM != null && camEnable != null) { _h.Patch(_camDisableM, prefix: hm("CamDisablePre"), finalizer: hm("CamDisableFinal")); _h.Patch(camEnable, postfix: hm("CamEnablePost")); }
                else _log.Error("WOBJ SecurityCamera.DisableCamera / OnEnable not found: camera disables stay local");
                // W2B: parcel lockers (optional as well)
                var openLocker = _b.LockerOk ? AccessTools.Method(AccessTools.TypeByName("ParcelCode"), "OpenLocker") : null;
                if (openLocker != null) _h.Patch(openLocker, postfix: hm("LockerOpenedPost"));
                else _log.Error("WOBJ ParcelCode.OpenLocker not found: parcel lockers stay local");
                _patched = true;
                _log.Info("WOBJ hooks: SecurityCamera.DisableCamera/OnEnable (W6B), DestroyObject.Destroy_Thing (W2A), ParcelCode.OpenLocker (W2B), Door.OpenDestroyed/ResetLock, AI.OnTriggerEnter (NPC context), Lockpick.StartLockpicking/DoorUnlock/DoorUnlockKey/BreakPadlock, PlayerScript.BreakinCrowbar, LockedWindow.BeginCut/UnlockWindow/UnlockWindowNoAlarm/BrokeWindow");
                return true;
            }
            catch (Exception ex) { _log.Error("WOBJ Harmony patching failed: shared doors / locks / windows disabled", ex); try { if (_h != null) _h.UnpatchSelf(); } catch { } return false; }
        }

        static double Now { get { return Time.realtimeSinceStartup; } }
        bool Sharing { get { return _ok && _serial != 0 && ObjectStateRules.SupportedNamespace(_region) && Online; } }
        bool Online { get { return _host || (_node.IsConnected && _world.Synced); } }

        // ================================================================ per frame
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region) EnterRegion(region, now);
            if (region == Regions.None || !ObjectStateRules.SupportedNamespace(region)) return;   // no work elsewhere
            if (_b.SlowCount > 0) _b.SlowTick();   // W4.2B.1: replica hold-E swings (<= 8 speed writes)
            if (now >= _nextStats) { _nextStats = now + 30.0; LogStatsIfChanged(); }
            var gm = _world.GameManagerObject; var census = WorldCensus.Instance;
            if (gm == null || census == null || !_gmLoaded(gm) || !Online) return;
            if (now >= _nextSerialCheck)
            {
                _nextSerialCheck = now + 1.0;
                int serial = SceneSerial(region);
                if (serial != _serial)
                {
                    _serial = serial; _phase = Phase.Idle; _regionAt = now; ClearTransient();
                    _lockLocal.Clear(); _glassLocal.Clear(); _sashOf.Clear(); _logged.Clear(); _statesSerial = -1;   // a new scene instance: tracked states start over
                    _log.Info("WOBJ " + Regions.Name(region) + " scene instance " + serial);
                }
            }
            if (census.Objects(region) == null) return;
            if (_world.Registry.HeadRev != _seenHead) { _seenHead = _world.Registry.HeadRev; ReadRecord(); }
            switch (_phase)
            {
                case Phase.Idle:
                    if (now - _regionAt < 0.5) return;   // every Start of the region ran (Door.Start SaveRot + randomlyOpen roll)
                    if (_statesSerial != _serial) ReadLocalStates(census);
                    Report(now);
                    break;
                case Phase.Reported:
                case Phase.Initializing:
                    if (!_recOk || !_rec.Active || !_rec.IsPresent(_world.LocalSlot)) { if (now - _reportAt > 2.0) Report(now); break; }
                    if (_rec.Initialized) { BecomeReady(census, now); break; }
                    if (_rec.InitBy == _world.LocalSlot && !_initSent) SendInit(census, now);
                    else if (_rec.InitBy != _world.LocalSlot) _initSent = false;
                    break;
                case Phase.Ready:
                    if (!_recOk || !_rec.Active || !_rec.IsPresent(_world.LocalSlot) || _rec.Epoch != _reconciledEpoch || !_rec.Initialized)
                    {
                        _log.Info("WOBJ region record changed (" + (_recOk ? _rec.ToString() : "none") + "): re-reporting the scene");
                        _phase = Phase.Idle; _regionAt = now - 1; ClearTransient(); break;
                    }
                    if (_world.Registry.HeadRev != _appliedHead || _dirty.Count > 0 || (_retryAt > 0 && now >= _retryAt)) { _retryAt = -1; Reconcile(census, false); }
                    Detect(gm, census, now);
                    if (_cellAgain) CloseCell(census, PlayerSync.RemoteFeet, 0);
                    if (_queue.Count > 0) FlushQueue(now);
                    if (_res.Count > 0) ReservationFrame(gm, now);
                    if (_dev > 0) DevStep(census, now);
                    break;
            }
        }

        uint _appliedHead = uint.MaxValue;
        readonly HashSet<uint> _initPids = new HashSet<uint>();

        void EnterRegion(int region, double now)
        {
            _region = region; _regionAt = now; _phase = Phase.Idle; _nextSerialCheck = 0;
            ClearTransient();
            if (region == Regions.None || !ObjectStateRules.SupportedNamespace(region)) { _serial = 0; }
        }

        // W4.2B.1: WOBJ_STATS was never written to the log; now every 30 s while in a shared region, only when a counter moved.
        void LogStatsIfChanged()
        {
            long sig = _local + _proposed * 3 + _committed * 7 + _refused * 11 + _applied * 13 + _silent * 17 + _skipLocked * 19 + _skipBusy * 23 + _unidentified * 29
                + _diverged * 31 + _localOnly * 37 + _fastFinishes * 41 + _fastFinishSent * 43 + _storyBlocked * 47 + _gateRefused * 53 + _furnitureLocal * 59 + _furnitureApplied * 61 + _inactiveSnaps * 67 + _breakLocal * 71 + _breakApplied * 73 + _lockerLocal * 79 + _lockerApplied * 83;
            if (sig == _statsSig) return;
            _statsSig = sig;
            _log.Info(Stats);
        }

        void ClearTransient()
        {
            _b.ClearSlow();
            _watch.Clear(); _expect.Clear(); _pending.Clear(); _breakWait.Clear(); _camWait.Clear(); _queue.Clear(); _dirty.Clear(); _initPids.Clear(); _initSent = false; _recOk = false; _recRev = uint.MaxValue; _appliedHead = uint.MaxValue; _seenHead = uint.MaxValue;
            foreach (var c in _com) c.Clear();
            _res.Clear();
        }

        static int SceneSerial(int region)
        {
            var name = Regions.ExpectedScene(region);
            if (name == null) return 0;
            var s = SceneManager.GetSceneByName(name);
            return s.IsValid() && s.isLoaded ? s.handle : 0;
        }

        void ReadRecord()
        {
            var e = _world.Registry.Get(StateScope.Region, _region, ObjectStateRules.RegionKey);
            uint rev = e != null ? e.Rev : 0;
            if (rev == _recRev) return;
            _recRev = rev;
            _recOk = e != null && RegionObjectRecord.TryParse(e.Value, out _rec);
        }

        // Lock / window states readable from this scene instance (fresh load: all default; late census: was_locked / padlock).
        void ReadLocalStates(WorldCensus census)
        {
            _statesSerial = _serial; _furnitureInScene = 0;
            foreach (var r in census.Objects(_region))
            {
                if ((object)r.Comp == null || r.Comp == null) continue;
                if (r.Kind == ObjectKind.Lockpick) { byte s = _b.ReadLockState(r.Comp); if (s != 0 && !_lockLocal.ContainsKey(r.Id.Hash)) _lockLocal[r.Id.Hash] = s; }
                else if (r.Kind == ObjectKind.Door)
                {
                    WorldObjectId w;
                    if (census.TryWindowOfDoor(r.Comp, out w)) _sashOf[w.Hash] = r.Comp;
                    else if (DoorTypes.IsFurniture(_b.TypeOf(r.Comp))) _furnitureInScene++;
                }
            }
        }

        void Report(double now)
        {
            var census = WorldCensus.Instance; uint digest; int count;
            census.TryDigest(_region, out digest, out count);
            if (census.IsLate(_region)) digest = 0;   // not a pristine scene: no scene metadata to compare
            var rep = new ObjectSceneReport { Ns = _region, Serial = _serial, Digest = digest, Count = (ushort)Math.Min(count, ushort.MaxValue) };
            _reportAt = now; _phase = Phase.Reported; _initSent = false;
            if (_host)
            {
                string why; var code = _world.Host.ObjectScene(_world.LocalSlot, rep, now, out why);
                _world.FlushOutbox();
                _log.Info("WOBJ host scene " + Regions.Name(_region) + " serial " + _serial + " objects " + count + " -> " + code + (why != null ? " (" + why + ")" : ""));
                ReadRecord();
                return;
            }
            _reportPid = _world.SendProposal(new StateEntry { Scope = StateScope.Player, ScopeArg = _world.LocalSlot, Key = WorldKeys.ObjectScene, Value = rep.ToBytes() });
            _log.Info("WOBJ scene report #" + _reportPid + " " + Regions.Name(_region) + " serial " + _serial + " objects " + count + " digest " + digest.ToString("X8"));
        }

        // ================================================================ initialization
        void SendInit(WorldCensus census, double now)
        {
            _initSent = true;
            var all = new List<ObjectInitEntry>();
            foreach (var r in census.Objects(_region))
            {
                if ((object)r.Comp == null || r.Comp == null) continue;
                byte s = LocalState(r.Kind, r.Id.Hash, r.Comp, census);
                if (s != 0) all.Add(new ObjectInitEntry { Kind = (byte)r.Kind, Hash = r.Id.Hash, State = s });
            }
            _initEntries += all.Count;
            var chunks = ObjectInitChunk.Split(_region, _rec.Epoch, all);
            if (chunks == null) { _log.Warn("WOBJ initial state too large (" + all.Count + " objects): the region stays local"); return; }
            int doors = 0, locks = 0, windows = 0, broken = 0, lockers = 0;
            foreach (var e in all) { if (e.Kind == (byte)ObjectKind.Door) doors++; else if (e.Kind == (byte)ObjectKind.Lockpick) locks++; else if (e.Kind == (byte)ObjectKind.Breakable) broken++; else if (e.Kind == (byte)ObjectKind.ParcelLocker) lockers++; else windows++; }
            _log.Info("WOBJ initializer of " + Regions.Name(_region) + " epoch " + _rec.Epoch + ": " + all.Count + " non-default object(s) (doors " + doors + ", locks " + locks + ", windows " + windows + ", broken objects " + broken + ", open parcel lockers " + lockers + ") in " + chunks.Count + " chunk(s)");
            foreach (var c in chunks)
            {
                if (_host) { string why; var code = _world.Host.ObjectInit(_world.LocalSlot, c, now, out why); _log.Info("WOBJ host init " + (c.Index + 1) + "/" + c.Count + " -> " + code + (why != null ? " (" + why + ")" : "")); }
                else _initPids.Add(_world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.ObjectInit, Value = c.ToBytes() }));
            }
            if (_host) { _world.FlushOutbox(); ReadRecord(); }
            _phase = Phase.Initializing;
        }

        // Current local state of one shared object in the registry encoding.
        byte LocalState(ObjectKind k, uint hash, Component c, WorldCensus census)
        {
            byte s;
            switch (k)
            {
                case ObjectKind.Door:
                    WorldObjectId w;
                    if (census.TryWindowOfDoor(c, out w) || !_b.SharedDoor(c)) return 0;   // sashes are part of the window id
                    return _b.DoorBits(c);
                case ObjectKind.Lockpick: return _lockLocal.TryGetValue(hash, out s) ? s : (byte)0;
                case ObjectKind.Breakable: return _b.BreakOk && _b.Destroyed(c) ? ObjectStateRules.BreakDestroyed : ObjectStateRules.BreakIntact;
                case ObjectKind.ParcelLocker: return _b.LockerOk && _b.LockerOpened(c) ? ObjectStateRules.LockerOpen : ObjectStateRules.LockerClosed;
                case ObjectKind.SecurityCamera: return _b.CamOk && _b.CamDisabled(c) ? ObjectStateRules.CamDisabled : ObjectStateRules.CamActive;
                case ObjectKind.LockedWindow:
                    byte glass = _glassLocal.TryGetValue(hash, out s) ? s : (byte)0;
                    if (glass == 0) return 0;
                    Component sash; return _sashOf.TryGetValue(hash, out sash) && sash != null ? WorldDoorRules.WithSash(glass, _b.DoorBits(sash)) : glass;
            }
            return 0;
        }

        // W9.1 (WP14.1/14.5): an arrest (original SelectJail, DeathSync.JailPostfix) loads a fresh Jail scene with the player
        // cell closed and locked. Normally the jail region epoch is new as well (nobody else inside -> registry cleared, the
        // original reload). If the teammate is still in the jail and the shared cell stands open, the arrival re-imprisons:
        // closed door + locked lock are committed like the original Door close / Lockpick relock (CheckTransition allows both)
        // BEFORE this PC reconciles, so the arrested player is never released by the teammate's earlier escape. Nobody is moved.
        internal static double JailArrestAt = -1;
        void Reimprison(WorldCensus census, double now)
        {
            if (_region != 93 || JailArrestAt < 0 || now - JailArrestAt > 180) return;
            // W9.2 (WP7): a teammate still inside the shared cell keeps their escape progress (JailRules).
            Bounds cell; bool haveCell = DeathSync.CellBounds(out cell);
            var feet = PlayerSync.RemoteFeet;
            bool inside = haveCell && JailRules.InsideCell(feet, new Vec3(cell.min.x, cell.min.y, cell.min.z), new Vec3(cell.max.x, cell.max.y, cell.max.z), 0.3f);
            double age = PlayerSync.RemoteFeetAt < 0 ? -1 : now - PlayerSync.RemoteFeetAt;
            var verdict = JailRules.Decide(true, now - JailArrestAt, _node.IsConnected, RegionDirectory.RegionOf(_world.Registry, _world.RemoteSlot), age, inside);
            JailArrestAt = -1;
            _cellVerdict = verdict; _cellTries = 0;
            CloseCell(census, feet, age);
        }

        // 0.1.3: also called again when the host answered Stale / Busy (the teammate changed the cell in the same moment).
        ReimprisonVerdict _cellVerdict = ReimprisonVerdict.NotArrest; int _cellTries; bool _cellAgain;
        void CloseCell(WorldCensus census, Vec3 feet, double age)
        {
            _cellAgain = false; _cellTries++;
            for (int ki = 0; ki < Kinds.Length; ki++) if (Kinds[ki] == ObjectKind.Door || Kinds[ki] == ObjectKind.Lockpick) RefreshKind(ki);   // a new scene starts with an empty page cache
            int n = 0;
            foreach (var c in census.JailCellObjects)
            {
                if (c == null) continue;
                var kind = c.GetType().Name == "Door" ? ObjectKind.Door : ObjectKind.Lockpick;
                WorldObjectId id; if (!census.TryObjectId(c, kind, out id) || id.Namespace != _region) continue;
                byte next; if (JailRules.CellTarget(_cellVerdict, kind, Committed(kind, id.Hash), out next)) { Propose(kind, id.Hash, next, ObjectOp.Arrest); n++; }
            }
            bool mate = _cellVerdict == ReimprisonVerdict.TeammateInCell; if (mate) _reimprisonSkips++; else _reimprisons++;
            _log.Info("WOBJ Jail arrival by arrest (epoch " + _rec.Epoch + ", try " + _cellTries + "): " + (n == 0 ? "player cell already closed" + (mate ? "" : " and locked") + " in the shared state" : n + " cell object(s) closed / repaired / relocked")
                + (mate ? "; teammate is inside the shared cell (position " + feet.X.ToString("F1") + "/" + feet.Z.ToString("F1") + ", " + age.ToString("F1") + " s old) -> its lock state is kept, their escape progress is not reset" : ""));
        }
        void CellResult(ProposalCode code) { if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged && _cellTries < JailRules.MaxCellTries) _cellAgain = true; }
        long _reimprisons, _reimprisonSkips;

        void BecomeReady(WorldCensus census, double now)
        {
            _phase = Phase.Ready; _reconciledEpoch = _rec.Epoch;
            Reimprison(census, now);
            Reconcile(census, true);
            _log.Info("WOBJ " + Regions.Name(_region) + " ready: epoch " + _rec.Epoch + ", " + _rec + "; furniture leaves in the scene " + _furnitureInScene + "; committed doors " + _com[KI(ObjectKind.Door)].Count + ", locks " + _com[0].Count + ", windows " + _com[1].Count + ", broken objects " + _com[KI(ObjectKind.Breakable)].Count + ", open parcel lockers " + _com[KI(ObjectKind.ParcelLocker)].Count + ", disabled cameras " + _com[KI(ObjectKind.SecurityCamera)].Count);
        }

        // ================================================================ committed -> local
        // Hashes of one kind whose committed state changed since the last refresh (removed = back to the default state);
        // null = no page of the kind changed. Only the changed pages are parsed (ObjectPageCache).
        List<uint> RefreshKind(int ki) { return _com[ki].Refresh(_pageOf[ki]); }

        byte Committed(ObjectKind k, uint hash) { ObjectState s; return _com[KI(k)].TryGet(hash, out s) ? s.State : (byte)0; }
        ushort CommittedVer(ObjectKind k, uint hash) { ObjectState s; return _com[KI(k)].TryGet(hash, out s) ? s.Ver : (ushort)0; }

        void Reconcile(WorldCensus census, bool full)
        {
            _appliedHead = _world.Registry.HeadRev;
            int applied = 0;
            var changed = _changedKinds;
            for (int ki = 0; ki < Kinds.Length; ki++) changed[ki] = RefreshKind(ki);
            if (full)
            {
                // every shared object of the scene: committed state, absent = default (closed / locked / intact)
                foreach (var kind in Kinds)
                    foreach (var r in census.Objects(_region))
                    {
                        if (r.Kind != kind) continue;
                        if (kind == ObjectKind.LockedWindow) { applied += ApplyWindow(r.Id.Hash, r.Comp, true) ? 1 : 0; continue; }   // component may be gone: the sash still applies
                        if ((object)r.Comp != null && r.Comp != null) applied += Apply(kind, r.Id.Hash, r.Comp, true, census) ? 1 : 0;
                    }
                _dirty.Clear();
            }
            else
            {
                for (int ki = 0; ki < Kinds.Length; ki++)
                {
                    var kind = Kinds[ki]; var list = changed[ki];
                    if (list != null) foreach (var h in list) applied += ApplyById(kind, h, census) ? 1 : 0;
                    if (_dirty.Count > 0) foreach (var key in new List<long>(_dirty)) if ((ObjectKind)(byte)(key >> 32) == kind) { _dirty.Remove(key); applied += ApplyById(kind, (uint)key, census) ? 1 : 0; }
                }
            }
            if (applied > 0) _log.Info("WOBJ " + (full ? "region ready" : "update") + ": " + applied + " object(s) of " + Regions.Name(_region) + " set to the committed state" + (full ? " (silently)" : ""));
        }

        bool ApplyById(ObjectKind kind, uint hash, WorldCensus census)
        {
            Component c = null;
            if (kind == ObjectKind.LockedWindow)
            {
                Component lw; Component sash;
                bool alive = census.TryResolve(new WorldObjectId(_region, hash), out lw) && lw != null;
                if (alive) c = lw; else if (_sashOf.TryGetValue(hash, out sash) && sash != null) c = sash;
                if (c == null) return false;
                return ApplyWindow(hash, alive ? lw : null, false);
            }
            if (!census.TryResolve(new WorldObjectId(_region, hash), out c) || c == null) return false;
            return Apply(kind, hash, c, false, census);
        }

        bool Apply(ObjectKind kind, uint hash, Component c, bool silent, WorldCensus census)
        {
            byte want = Committed(kind, hash);
            long key = Key(kind, hash);
            bool pending = PendingFor(key);
            switch (kind)
            {
                case ObjectKind.Lockpick:
                {
                    byte local; _lockLocal.TryGetValue(hash, out local);
                    Res res; bool busy = _res.TryGetValue(key, out res) && res.Held && res.Started;
                    var a = WorldLockRules.Decide(want, local, pending, busy);
                    if (a == LockApply.Unlock) { _b.Unlock(c, want, silent); _lockLocal[hash] = want; Count(silent); return true; }
                    if (a == LockApply.Relock) { _b.Relock(c); _lockLocal.Remove(hash); Count(silent); return true; }
                    if (a == LockApply.SkipBusy || a == LockApply.SkipPending) { _skipBusy++; _retryAt = Now + 0.5; _dirty.Add(key); }
                    else if (a == LockApply.Diverged) Diverged(key, "lock " + Hex(hash) + " committed " + want + " but its padlock already fell here");
                    return false;
                }
                case ObjectKind.LockedWindow:
                    return ApplyWindow(hash, c, silent);
                case ObjectKind.Breakable:
                {
                    if (!_b.BreakOk) return false;
                    var a = WorldBreakRules.Decide(want, _b.Destroyed(c), pending);
                    if (a == BreakApply.Shatter) { _b.Shatter(c, silent); _breakApplied++; Count(silent); return true; }
                    if (a == BreakApply.SkipPending) { _skipBusy++; _retryAt = Now + 0.25; _dirty.Add(key); }
                    else if (a == BreakApply.Diverged) Diverged(key, "breakable " + Hex(hash) + " '" + c.name + "' is destroyed here but intact in the committed state");
                    return false;
                }
                case ObjectKind.SecurityCamera:
                {
                    if (!_b.CamOk) return false;
                    var a = WorldBreakRules.Decide(want, _b.CamDisabled(c), pending);   // same one-shot semantics as a breakable
                    if (a == BreakApply.Shatter)
                    {
                        if (!_b.CamReady(c)) { _camLate++; return false; }   // culled interior: applied by the OnEnable postfix
                        _b.CamDisable(c); _camApplied++; Count(silent);
                        _log.Info("WOBJ camera " + Hex(hash) + " '" + c.name + "' disabled from the shared state (original DisablePermamently" + (_host ? "; host story step checked by the original" : "") + ")");
                        return true;
                    }
                    if (a == BreakApply.SkipPending) { _skipBusy++; _retryAt = Now + 0.25; _dirty.Add(key); }
                    else if (a == BreakApply.Diverged) Diverged(key, "camera " + Hex(hash) + " '" + c.name + "' is disabled here but active in the committed state");
                    return false;
                }
                case ObjectKind.ParcelLocker:
                {
                    if (!_b.LockerOk) return false;
                    bool open = _b.LockerOpened(c);
                    if (want == ObjectStateRules.LockerOpen && !open)
                    {
                        var gm = _world.GameManagerObject;
                        _b.OpenLocker(c, gm != null && _gmStorage != null ? _gmStorage(gm) : null, silent); _lockerApplied++; Count(silent); return true;
                    }
                    if (want != ObjectStateRules.LockerOpen && open && !pending) Diverged(key, "parcel locker " + Hex(hash) + " '" + c.name + "' is open here but closed in the committed state");
                    return false;
                }
                case ObjectKind.Door:
                {
                    WorldObjectId w;
                    if (census.TryWindowOfDoor(c, out w) || !_b.SharedDoor(c)) return false;   // sash: via its window; car doors: vdoor
                    return ApplyDoorBits(key, c, want, silent, pending);
                }
            }
            return false;
        }

        bool ApplyWindow(uint hash, Component lw, bool silent)
        {
            byte want = Committed(ObjectKind.LockedWindow, hash);
            long key = Key(ObjectKind.LockedWindow, hash);
            bool pending = PendingFor(key);
            byte local; _glassLocal.TryGetValue(hash, out local);
            Res res; bool busy = _res.TryGetValue(key, out res) && res.Held && res.Started;
            bool alive = (object)lw != null && lw != null;
            bool did = false;
            var a = WorldWindowRules.Decide(want, local, alive, pending, busy);
            if (a == WindowApply.Glass) { byte g = (byte)(want & ObjectStateRules.GlassMask); _b.Glass(lw, g, silent); _glassLocal[hash] = g; Count(silent); did = true; }
            else if (a == WindowApply.SkipBusy || a == WindowApply.SkipPending) { _skipBusy++; _retryAt = Now + 0.5; _dirty.Add(key); return false; }
            else if (a == WindowApply.Diverged) Diverged(key, "window " + Hex(hash) + " committed glass " + (want & 3) + " but this instance has glass " + local + (alive ? "" : " (component gone)"));
            Component sash;
            if ((want & ObjectStateRules.GlassMask) != 0 && _sashOf.TryGetValue(hash, out sash) && sash != null)
                did |= ApplyDoorBits(key, sash, WorldDoorRules.SashAsDoor(want), silent, pending);
            return did;
        }

        bool ApplyDoorBits(long key, Component door, byte bits, bool silent, bool pending)
        {
            var assigned = AssignedDoor();
            // 0.1.3: the teammate was arrested again; the original scene reload gives an intact cell door (brokeHinge is only a flag)
            if (_region == JailRules.JailRegion && (bits & ObjectStateRules.DoorBroken) == 0 && _b.DoorBroken(door) && !pending && WorldCensus.Instance != null && WorldCensus.Instance.JailCellObjects.Contains(door)) _b.Repair(door);
            // W4.2C Phase B: an inactive leaf (e.g. below a disabled renovation / swap object) never runs Door.Update, so an
            // animated swing would leave Door.opening set forever (every later apply = SkipBusy retry). Snap it instead.
            if (!silent && !door.gameObject.activeInHierarchy) { silent = true; _inactiveSnaps++; }
            if (!silent && !pending && WorldDoorRules.FastFinish(bits, _b.DoorOpen(door), _b.DoorBroken(door), _b.IsSlowReplica(door)))
            { _b.FinishFast(door); _fastFinishes++; Count(false); return true; }
            var a = WorldDoorRules.Decide(bits, _b.DoorOpen(door), _b.DoorBroken(door), _b.DoorMoving(door), ReferenceEquals(door, assigned), WorldObjectBridge.DoorUsable(door), pending);
            switch (a)
            {
                case DoorApply.Swing:
                    bool open = (bits & ObjectStateRules.DoorOpen) != 0, slow = (bits & ObjectStateRules.DoorSlow) != 0;
                    if (silent) _b.Snap(door, open); else { _b.Swing(door, open, slow); if (slow) _slowApplied++; }
                    if (DoorTypes.IsFurniture(_b.TypeOf(door))) _furnitureApplied++;
                    SyncWatch(door); Count(silent); return true;
                case DoorApply.Break:
                    _b.Break(door, silent); SyncWatch(door); Count(silent); return true;
                case DoorApply.SkipBusy: case DoorApply.SkipPending:
                    _skipBusy++; _retryAt = Now + 0.25; _dirty.Add(key); return false;
                case DoorApply.SkipLocked:
                    _skipLocked++; if (_logged.Add(key)) _log.Info("WOBJ " + Hex((uint)key) + " committed open but locked here (tag " + door.tag + "): waits for its lock state"); _dirty.Add(key); _retryAt = Now + 1.0; return false;
                case DoorApply.Diverged:
                    Diverged(key, "door " + Hex((uint)key) + " has a broken hinge here but not in the committed state"); return false;
            }
            return false;
        }

        void Count(bool silent) { if (silent) _silent++; else _applied++; }
        void Diverged(long key, string what) { _diverged++; if (_logged.Add(key)) _log.Warn("WOBJ diverged: " + what + " (original cannot revert it in this scene instance)"); }
        static string Hex(uint h) { return h.ToString("X8"); }
        bool PendingFor(long key) { foreach (var p in _pending.Values) if (Key(p.Kind, p.Hash) == key && (p.Op == ObjectOp.Set || p.Op == ObjectOp.NpcSet || p.Op == ObjectOp.Arrest)) return true; return false; }

        Component AssignedDoor()
        {
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null;
            return ps != null ? _psAssign(ps) as Component : null;
        }

        void SyncWatch(Component door) { foreach (var w in _watch) if (ReferenceEquals(w.Door, door)) { w.Open = _b.DoorOpen(door); w.Broken = _b.DoorBroken(door); } }

        // ================================================================ local changes
        void Detect(UnityEngine.Object gm, WorldCensus census, double now)
        {
            var assigned = AssignedDoor();
            if ((object)assigned != null && assigned != null && FindWatch(assigned) < 0 && _watch.Count < 4)
                _watch.Add(new Watch { Door = assigned, Open = _b.DoorOpen(assigned), Broken = _b.DoorBroken(assigned), Since = now });
            for (int i = _watch.Count - 1; i >= 0; i--)
            {
                var w = _watch[i];
                if (w.Door == null) { _watch.RemoveAt(i); continue; }
                bool open = _b.DoorOpen(w.Door), broken = _b.DoorBroken(w.Door);
                if (open != w.Open || broken != w.Broken)
                {
                    bool slow = _b.DoorSlow(w.Door);
                    w.Open = open; w.Broken = broken; w.Since = now; w.Slow = slow && !broken;
                    byte bits = (byte)((open ? ObjectStateRules.DoorOpen : 0) | (slow ? ObjectStateRules.DoorSlow : 0) | (broken ? ObjectStateRules.DoorBroken : 0));
                    LocalDoor(w.Door, bits, ObjectOp.Set, census);
                }
                else if (w.Slow && !_b.DoorMoving(w.Door)) w.Slow = false;   // the slow swing ended (Resett)
                else if (w.Slow && !_b.DoorSlow(w.Door))
                {
                    // W4.2B.1: original Door.SlowFailed while still slow (E released / ray left the door): openingSlowly
                    // falls, the swing continues at 150 x speedMultiplier. One extra transition (slow mark dropped) lets
                    // the replica finish its swing at the same moment.
                    w.Slow = false; w.Since = now; _fastFinishSent++;
                    LocalDoor(w.Door, (byte)(open ? ObjectStateRules.DoorOpen : 0), ObjectOp.Set, census);
                }
                else if (!ReferenceEquals(w.Door, assigned) && !_b.DoorMoving(w.Door) && now - w.Since > 0.3) _watch.RemoveAt(i);
            }
        }

        int FindWatch(Component door) { for (int i = 0; i < _watch.Count; i++) if (ReferenceEquals(_watch[i].Door, door)) return i; return -1; }

        void LocalDoor(Component door, byte bits, ObjectOp op, WorldCensus census)
        {
            WorldObjectId id;
            if (census.TryWindowOfDoor(door, out id) && id.Namespace == _region)
            {
                byte glass; _glassLocal.TryGetValue(id.Hash, out glass);
                if (glass == 0) return;   // a locked window's sash cannot move in the original
                LocalChange(ObjectKind.LockedWindow, id.Hash, WorldDoorRules.WithSash(glass, bits), op);
                return;
            }
            var type = _b.TypeOf(door);
            if (!DoorTypes.Shared(type))
            {
                // W4.2B.1: was a silent return - the user's crowbar / hold-E doors left no trace in the log.
                _localOnly++;
                if (_logged.Add(0x7D00000000L | (uint)door.GetInstanceID())) _log.Info("WOBJ door '" + door.name + "' (" + type + ") stays local: car doors use the vehicle door sync");
                return;
            }
            if (!census.TryDoorId(door, out id) || id.Namespace != _region) { Unidentified(door); return; }
            if (DoorTypes.IsFurniture(type)) _furnitureLocal++;
            LocalChange(ObjectKind.Door, id.Hash, bits, op);
        }

        void Unidentified(Component c)
        {
            _unidentified++;
            if (_logged.Add(0x7F00000000L | (uint)c.GetInstanceID())) _log.Info("WOBJ '" + c.name + "' has no unambiguous census id: stays local");
        }

        ProposalCode _lastHostCode;   // result of the host's last own transaction (W2A: the breakable prefix decides on it)

        ushort BaseVersion(long key, ObjectKind k, uint hash) { ushort v; return _expect.TryGetValue(key, out v) ? v : CommittedVer(k, hash); }

        void LocalChange(ObjectKind kind, uint hash, byte state, ObjectOp op)
        {
            _local++;
            if (_phase != Phase.Ready) { if (_queue.Count < 64) _queue.Add(new Queued { Kind = kind, Hash = hash, State = state, Op = op }); return; }
            Propose(kind, hash, state, op);
        }

        void FlushQueue(double now)
        {
            var q = new List<Queued>(_queue); _queue.Clear();
            foreach (var x in q) Propose(x.Kind, x.Hash, x.State, x.Op);
        }

        uint Propose(ObjectKind kind, uint hash, byte state, ObjectOp op)
        {
            long key = Key(kind, hash);
            var req = new ObjectTxnRequest { Txn = ++_txn, Op = op, Kind = (byte)kind, Ns = _region, Hash = hash, State = state, BaseVer = BaseVersion(key, kind, hash), Epoch = _rec.Epoch };
            if (_host)
            {
                string why; double now = Now;
                var code = _world.Host.ObjectTransaction(_world.LocalSlot, req, now, out why);
                _world.FlushOutbox();
                _lastHostCode = code;
                if (code == ProposalCode.Accepted) _committed++; else _refused++;
                if (op == ObjectOp.Arrest) CellResult(code);
                _log.Info("WOBJ host " + req + " -> " + code + (why != null ? " (" + why + ")" : ""));
                if (op == ObjectOp.Set || op == ObjectOp.NpcSet) { if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) { _dirty.Add(key); _retryAt = now + 0.1; } }
                HostResult(key, op, code);
                return 0;
            }
            if (!Online) { _log.Info("WOBJ " + req + " not proposed (offline): stays local until the next reconcile"); return 0; }
            uint pid = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.ObjectTxn, Value = req.ToBytes() });
            _pending[pid] = new Pending { Kind = kind, Hash = hash, Op = op };
            if (op == ObjectOp.Set || op == ObjectOp.NpcSet || op == ObjectOp.Arrest) _expect[key] = (ushort)(req.BaseVer == ushort.MaxValue ? 1 : req.BaseVer + 1);
            _proposed++;
            _log.Info("WOBJ proposed #" + pid + " " + req);
            return pid;
        }

        bool OnResult(uint pid, ProposalCode code)
        {
            if (pid == _reportPid) { _log.Info("WOBJ scene report #" + pid + " -> " + code); if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) _reportAt = Now; return true; }
            if (_initPids.Remove(pid))
            {
                _log.Info("WOBJ init chunk #" + pid + " -> " + code);
                if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) { _initSent = false; _initPids.Clear(); if (_phase == Phase.Initializing) _phase = Phase.Reported; }
                return true;
            }
            Pending p;
            if (!_pending.TryGetValue(pid, out p)) return false;
            _pending.Remove(pid);
            Component breakObj; bool breakWait = _breakWait.TryGetValue(pid, out breakObj);
            if (breakWait) _breakWait.Remove(pid);
            Component camObj; bool camWait = _camWait.TryGetValue(pid, out camObj);
            if (camWait) _camWait.Remove(pid);
            long key = Key(p.Kind, p.Hash);
            bool stillPending = false; foreach (var v in _pending.Values) if (Key(v.Kind, v.Hash) == key) { stillPending = true; break; }
            if (p.Op == ObjectOp.Reserve) { ReserveResult(key, pid, code); return true; }
            if (p.Op == ObjectOp.Release) return true;
            if (p.Op == ObjectOp.Arrest) CellResult(code);
            if (code == ProposalCode.Accepted) { _committed++; if (!stillPending) _expect.Remove(key); }
            else
            {
                _refused++; _expect.Remove(key);
                _log.Info("WOBJ proposal #" + pid + " " + p.Kind + " " + Hex(p.Hash) + " -> " + code + (code == ProposalCode.Unchanged ? "" : ": the committed state is restored"));
                _dirty.Add(key); _retryAt = Now + 0.1;
            }
            Res r; if (_res.TryGetValue(key, out r) && r.Committed) _res.Remove(key);
            if (breakWait && code == ProposalCode.Accepted) ResumeBreak(breakObj, key);
            if (camWait && code == ProposalCode.Accepted) ResumeCamera(camObj, key);
            return true;
        }

        void HostResult(long key, ObjectOp op, ProposalCode code)
        {
            Res r;
            if ((op == ObjectOp.Set) && _res.TryGetValue(key, out r) && r.Committed) _res.Remove(key);
        }

        // ================================================================ reservations (lockpicking / glass cutting / crowbar)
        // Returns true when the original may run now.
        bool Gate(ObjectKind kind, Component c, Action resume, string what)
        {
            if (_bypass) return true;
            if (!Sharing || _b.Practice(kind, c)) return true;   // 0.1.3: practice objects are never reserved
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !census.TryObjectId(c, kind, out id) || id.Namespace != _region) { Unidentified(c); return true; }   // not shared: vanilla, local only
            if (_phase != Phase.Ready) { _gateRefused++; _log.Info("WOBJ " + what + " " + Hex(id.Hash) + " refused: region still initializing"); return false; }
            long key = Key(kind, id.Hash);
            if (Committed(kind, id.Hash) != 0) { _gateRefused++; _dirty.Add(key); _log.Info("WOBJ " + what + " " + Hex(id.Hash) + " refused: already " + Committed(kind, id.Hash) + " in the shared state"); return false; }
            Res r;
            if (_res.TryGetValue(key, out r)) { if (r.Held && !r.Committed) { r.At = Now; r.Started = false; return true; } return false; }
            r = new Res { Kind = kind, Hash = id.Hash, Comp = c, Resume = resume, At = Now };
            _res[key] = r;
            if (_host)
            {
                string why; var code = _world.Host.ObjectTransaction(_world.LocalSlot, new ObjectTxnRequest { Txn = ++_txn, Op = ObjectOp.Reserve, Kind = (byte)kind, Ns = _region, Hash = id.Hash, BaseVer = CommittedVer(kind, id.Hash), Epoch = _rec.Epoch }, Now, out why);
                _log.Info("WOBJ host reserve " + what + " " + Hex(id.Hash) + " -> " + code + (why != null ? " (" + why + ")" : ""));
                if (code == ProposalCode.Accepted) { r.Held = true; return true; }
                _res.Remove(key); _gateRefused++; return false;
            }
            r.Pid = Propose(kind, id.Hash, 0, ObjectOp.Reserve);
            if (r.Pid == 0) { _res.Remove(key); return false; }
            return false;   // the original runs when the host grants the reservation (ReserveResult)
        }

        void ReserveResult(long key, uint pid, ProposalCode code)
        {
            Res r;
            if (!_res.TryGetValue(key, out r) || r.Pid != pid) return;
            if (code != ProposalCode.Accepted) { _res.Remove(key); _gateRefused++; _log.Info("WOBJ reservation " + r.Kind + " " + Hex(r.Hash) + " -> " + code + ": the interaction does nothing"); return; }
            r.Held = true; r.At = Now;
            // the player may have moved on during the round trip: only resume a still-valid original interaction
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) as Component : null;
            bool near = ps != null && r.Comp != null && (ps.transform.position - r.Comp.transform.position).sqrMagnitude < 4.0f * 4.0f;
            bool busy = DeathSync.LocalDown || (ps != null && _psLockpicking(ps));
            if (!near || busy || _phase != Phase.Ready) { _log.Info("WOBJ reservation " + Hex(r.Hash) + " granted but the interaction is no longer valid (" + (!near ? "moved away" : busy ? "already in a minigame" : "region changed") + "): released"); Release(key, r); return; }
            _log.Info("WOBJ reservation " + r.Kind + " " + Hex(r.Hash) + " granted: original interaction starts");
            _bypass = true;
            try { r.Resume(); }
            catch (Exception ex) { _log.Error("WOBJ resuming the original interaction failed", ex); Release(key, r); }
            finally { _bypass = false; }
        }

        internal bool RegionReady(int region) { return _region == region && _phase == Phase.Ready && _recOk && _rec.Active && _rec.Epoch == _reconciledEpoch; }
        internal void InterruptLocalReservations()
        {
            foreach (var pair in new List<KeyValuePair<long, Res>>(_res))
            {
                if (pair.Value.Committed) continue;
                // Reliable proposals are ordered. A release following an unanswered reserve also cancels a late grant.
                pair.Value.Held = true;
                Release(pair.Key, pair.Value);
            }
        }

        void Release(long key, Res r)
        {
            _res.Remove(key);
            if (!r.Held || r.Committed) return;
            if (_host) { string why; _world.Host.ObjectTransaction(_world.LocalSlot, new ObjectTxnRequest { Txn = ++_txn, Op = ObjectOp.Release, Kind = (byte)r.Kind, Ns = _region, Hash = r.Hash, Epoch = _rec.Epoch }, Now, out why); }
            else if (Online) Propose(r.Kind, r.Hash, 0, ObjectOp.Release);
        }

        void ReservationFrame(UnityEngine.Object gm, double now)
        {
            var ps = _gmPs(gm);
            bool picking = ps != null && _psLockpicking(ps);
            foreach (var kv in new List<KeyValuePair<long, Res>>(_res))
            {
                var r = kv.Value;
                if (!r.Held) { if (now - r.At > 5.0) { _res.Remove(kv.Key); _log.Info("WOBJ reservation " + Hex(r.Hash) + " unanswered: dropped"); } continue; }
                if (r.Committed) { if (now - r.At > 5.0) _res.Remove(kv.Key); continue; }
                if (picking) { r.Started = true; continue; }
                if (r.Started) { _log.Info("WOBJ " + r.Kind + " " + Hex(r.Hash) + ": interaction ended without a result (failed / cancelled): reservation released"); Release(kv.Key, r); }
                else if (now - r.At > 2.0) { _log.Info("WOBJ " + r.Kind + " " + Hex(r.Hash) + ": original interaction did not start: reservation released"); Release(kv.Key, r); }
            }
        }

        // ================================================================ hook entry points (instance side)
        void OnLock(Component lp, byte state)
        {
            var census = WorldCensus.Instance; WorldObjectId id;
            if (!Sharing || census == null || _b.Practice(ObjectKind.Lockpick, lp)) return;
            if (!census.TryObjectId(lp, ObjectKind.Lockpick, out id) || id.Namespace != _region) { Unidentified(lp); return; }
            byte cur; _lockLocal.TryGetValue(id.Hash, out cur);
            if (ObjectStateRules.SamePhysical(ObjectKind.Lockpick, cur, state) && state != ObjectStateRules.LockLocked) return;   // repeated callback (auto lockpick per door)
            if (state == ObjectStateRules.LockLocked && cur == ObjectStateRules.LockLocked) return;
            if (state == 0) _lockLocal.Remove(id.Hash); else _lockLocal[id.Hash] = state;
            Res r; if (_res.TryGetValue(Key(ObjectKind.Lockpick, id.Hash), out r)) { r.Committed = true; r.At = Now; }
            LocalChange(ObjectKind.Lockpick, id.Hash, state, ObjectOp.Set);
        }

        void OnGlass(WorldObjectId id, byte glass)
        {
            if (!Sharing || id.Namespace != _region) return;
            byte cur; _glassLocal.TryGetValue(id.Hash, out cur);
            if (cur != 0) return;
            _glassLocal[id.Hash] = glass;
            Res r; if (_res.TryGetValue(Key(ObjectKind.LockedWindow, id.Hash), out r)) { r.Committed = true; r.At = Now; }
            byte state = glass; Component sash;
            if (_sashOf.TryGetValue(id.Hash, out sash) && sash != null) state = WorldDoorRules.WithSash(glass, _b.DoorBits(sash));
            LocalChange(ObjectKind.LockedWindow, id.Hash, state, ObjectOp.Set);
        }

        void OnDoorBroken(Component door)
        {
            if (!Sharing) return;
            SyncWatch(door);
            LocalDoor(door, (byte)(ObjectStateRules.DoorOpen | ObjectStateRules.DoorBroken), ObjectOp.Set, WorldCensus.Instance);
        }

        // W11.4: the ready shared region (census digest accepted, epoch initialized) for the interactables (InteractSync)
        internal bool TryReadyRegion(out int region, out ushort epoch, out byte owner)
        {
            region = _region; epoch = 0; owner = 0;
            if (_phase != Phase.Ready || !_recOk) return false;
            epoch = _rec.Epoch; owner = _rec.Owner; return true;
        }

        // W9.3.2: the region's simulation owner from the ready region record (security-camera sweep, CameraSweepSync)
        internal bool TryRegionOwner(int region, out byte owner)
        {
            owner = 0;
            if (_phase != Phase.Ready || !_recOk || _region != region) return false;
            owner = _rec.Owner; return true;
        }

        // true = let the original ResetLock run
        bool AllowReset(Component door)
        {
            if (!Sharing || _npcDepth == 0) return true;
            if (_phase != Phase.Ready || !_recOk) return true;
            var nw = NerWorld.Instance;   // W11: the region lease holder (the PC that simulates the NPCs) relocks; WOBJ owner without a lease
            if (nw != null && nw.LeaseKnown ? nw.SimulatesLocalRegion : _rec.Owner == _world.LocalSlot) return true;
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !(census.TryDoorId(door, out id) || census.TryWindowOfDoor(door, out id))) return true;
            _npcSuppressed++;
            if (_logged.Add(Key(ObjectKind.Door, id.Hash) | 0x100000000000L)) _log.Info("WOBJ NPC relock of " + Hex(id.Hash) + " suppressed here: P" + _rec.Owner + " simulates this region's NPC transitions");
            return false;
        }

        void OnReset(Component door, bool wasOpen)
        {
            if (!Sharing) return;
            var census = WorldCensus.Instance;
            var op = _npcDepth > 0 ? ObjectOp.NpcSet : ObjectOp.Set;
            var lp = door.GetComponent(_b.LockpickT);
            if (lp != null) OnLockReset(lp, op);
            if (wasOpen) { SyncWatch(door); LocalDoor(door, 0, op, census); }
        }

        void OnLockReset(Component lp, ObjectOp op)
        {
            var census = WorldCensus.Instance; WorldObjectId id;
            if (!census.TryObjectId(lp, ObjectKind.Lockpick, out id) || id.Namespace != _region) return;
            byte cur; _lockLocal.TryGetValue(id.Hash, out cur);
            if (cur == 0) return;
            _lockLocal.Remove(id.Hash);
            LocalChange(ObjectKind.Lockpick, id.Hash, 0, op);
        }

        // ================================================================ breakables (W2A)
        // true = let the original Destroy_Thing run now. An object that is already destroyed here is let through (the
        // original's own one-shot guard returns at once).
        bool AllowBreak(Component o)
        {
            if (_bypass || !Sharing || !_b.BreakOk || _b.Destroyed(o)) return true;
            if (StoryBlocked(ObjectKind.Breakable, o, "breakable")) return false;   // Player 2: mission-completing object
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !census.TryObjectId(o, ObjectKind.Breakable, out id) || id.Namespace != _region) { Unidentified(o); return true; }   // not shared: vanilla, local only
            long key = Key(ObjectKind.Breakable, id.Hash);
            bool waiting = false; foreach (var w in _breakWait.Values) if (ReferenceEquals(w, o)) { waiting = true; break; }
            var g = WorldBreakRules.Gate(_host, _phase == Phase.Ready, Committed(ObjectKind.Breakable, id.Hash) != 0, waiting || PendingFor(key));
            switch (g)
            {
                case BreakGate.Refuse:
                    _gateRefused++;
                    _log.Info("WOBJ breakable " + Hex(id.Hash) + " '" + o.name + "' swing ignored: " + (_phase != Phase.Ready ? "region still initializing" : "already waiting for the host"));
                    return false;
                case BreakGate.ApplyCommitted:
                    _gateRefused++; _dirty.Add(key); _retryAt = Now;
                    _log.Info("WOBJ breakable " + Hex(id.Hash) + " '" + o.name + "' already destroyed in the shared state: replica applied instead");
                    return false;
                case BreakGate.CommitThenRun:
                    _local++; _breakLocal++;
                    _lastHostCode = ProposalCode.Invalid;
                    Propose(ObjectKind.Breakable, id.Hash, ObjectStateRules.BreakDestroyed, ObjectOp.Set);
                    if (_lastHostCode == ProposalCode.Unchanged) { _dirty.Add(key); _retryAt = Now; }   // Player 2 won the race: replica, not the original
                    return _lastHostCode == ProposalCode.Accepted;   // refused: the object stays intact (the swing only hit it)
                default:
                    _local++; _breakLocal++;
                    uint pid = Propose(ObjectKind.Breakable, id.Hash, ObjectStateRules.BreakDestroyed, ObjectOp.Set);
                    if (pid != 0) _breakWait[pid] = o;
                    return false;   // ResumeBreak runs the original once the host accepted
            }
        }

        // Player 2: the host committed our destruction -> the original Destroy_Thing runs now (actor effects on this PC).
        void ResumeBreak(Component o, long key)
        {
            if ((object)o == null || o == null || _b.Destroyed(o)) return;   // scene gone / replica already applied
            if (_phase != Phase.Ready || !Sharing) { _dirty.Add(key); _retryAt = Now; return; }   // the reconcile shows it
            _log.Info("WOBJ breakable " + Hex((uint)key) + " '" + o.name + "' accepted: original destruction runs");
            _bypass = true;
            try { _destroyThing.Invoke(o, null); }
            catch (Exception ex) { _log.Error("WOBJ original Destroy_Thing failed", ex); }
            finally { _bypass = false; }
            if (!_b.Destroyed(o)) { _dirty.Add(key); _retryAt = Now; }
        }

        // ---- parcel lockers (W2B): the original opening already happened (code check passed) -> committed state
        void OnLockerOpened(object parcelCode)
        {
            if (!Sharing || !_b.LockerOk) return;
            var t = _b.CodeLocker(parcelCode); var l = t != null ? t.GetComponent(_b.LockerT) : null;
            if (l == null) return;
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !census.TryObjectId(l, ObjectKind.ParcelLocker, out id) || id.Namespace != _region) { Unidentified(l); return; }
            if (Committed(ObjectKind.ParcelLocker, id.Hash) == ObjectStateRules.LockerOpen) return;   // already shared open
            _lockerLocal++;
            _log.Info("WOBJ parcel locker " + Hex(id.Hash) + " '" + l.name + "' opened with its code here");
            LocalChange(ObjectKind.ParcelLocker, id.Hash, ObjectStateRules.LockerOpen, ObjectOp.Set);
        }
        static void LockerOpenedPost(object __instance) { var i = Instance; if (i == null || WorldObjectBridge.Applying) return; try { i.OnLockerOpened(__instance); } catch (Exception ex) { i._log.Error("WOBJ hook OpenLocker", ex); } }

        // ================================================================ security cameras (W6B)
        // Original permanent disable (SecurityCamera.DisableCamera(999): drone camera module PlayerScript IL ~5814, security
        // panel, CheckCameras). Same gate as a breakable: host = commit then the original runs (its onDisableAdvanceStory
        // checks the host's live story step); Player 2 = propose, the original runs on acceptance (its AdvanceStory is a no-op
        // on Player 2: StorySync); the host applies the committed state with the original method -> story advances there once.
        bool AllowCamera(Component o)
        {
            if (_bypass || !_b.CamOk || _b.CamDisabled(o)) return true;
            if (!Sharing) { if (_logged.Add(0x7E00000000L | (uint)o.GetInstanceID())) _log.Info("WOBJ camera '" + o.name + "' disabled locally only: region " + Regions.Name(_region) + " not shared right now (offline / unsupported region / census pending)"); return true; }
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !census.TryObjectId(o, ObjectKind.SecurityCamera, out id) || id.Namespace != _region) { Unidentified(o); return true; }   // not shared: vanilla, local only
            long key = Key(ObjectKind.SecurityCamera, id.Hash);
            bool waiting = false; foreach (var w in _camWait.Values) if (ReferenceEquals(w, o)) { waiting = true; break; }
            var g = WorldBreakRules.Gate(_host, _phase == Phase.Ready, Committed(ObjectKind.SecurityCamera, id.Hash) != 0, waiting || PendingFor(key));
            switch (g)
            {
                case BreakGate.Refuse:
                    _gateRefused++;
                    _log.Info("WOBJ camera " + Hex(id.Hash) + " '" + o.name + "' disable ignored: " + (_phase != Phase.Ready ? "region still initializing" : "already waiting for the host"));
                    return false;
                case BreakGate.ApplyCommitted:
                    _gateRefused++; _dirty.Add(key); _retryAt = Now;
                    _log.Info("WOBJ camera " + Hex(id.Hash) + " '" + o.name + "' already disabled in the shared state: replica applied instead");
                    return false;
                case BreakGate.CommitThenRun:
                    _local++; _camLocal++;
                    _lastHostCode = ProposalCode.Invalid;
                    Propose(ObjectKind.SecurityCamera, id.Hash, ObjectStateRules.CamDisabled, ObjectOp.Set);
                    if (_lastHostCode == ProposalCode.Unchanged) { _dirty.Add(key); _retryAt = Now; }
                    if (_lastHostCode == ProposalCode.Accepted) _log.Info("WOBJ camera " + Hex(id.Hash) + " '" + o.name + "' disabled by the host (committed; original runs)");
                    return _lastHostCode == ProposalCode.Accepted;
                default:
                    _local++; _camLocal++;
                    uint pid = Propose(ObjectKind.SecurityCamera, id.Hash, ObjectStateRules.CamDisabled, ObjectOp.Set);
                    if (pid != 0) _camWait[pid] = o;
                    _log.Info("WOBJ camera " + Hex(id.Hash) + " '" + o.name + "' disable proposed #" + pid + " (original runs once the host accepted)");
                    return false;
            }
        }

        void ResumeCamera(Component o, long key)
        {
            if ((object)o == null || o == null || _b.CamDisabled(o)) return;
            if (_phase != Phase.Ready || !Sharing) { _dirty.Add(key); _retryAt = Now; return; }
            _log.Info("WOBJ camera " + Hex((uint)key) + " '" + o.name + "' accepted: original DisablePermamently runs");
            _bypass = true;
            try { _camDisableM.Invoke(o, new object[] { 999f }); }
            catch (Exception ex) { _log.Error("WOBJ original DisableCamera failed", ex); }
            finally { _bypass = false; }
            if (!_b.CamDisabled(o)) { _dirty.Add(key); _retryAt = Now; }
        }

        // A camera that becomes active (culled interior entered) gets the committed state now.
        void OnCameraEnabled(Component o)
        {
            if (!Sharing || _phase != Phase.Ready || _b.CamDisabled(o)) return;
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !census.TryObjectId(o, ObjectKind.SecurityCamera, out id) || id.Namespace != _region) return;
            if (Committed(ObjectKind.SecurityCamera, id.Hash) == ObjectStateRules.CamDisabled) { _dirty.Add(Key(ObjectKind.SecurityCamera, id.Hash)); _retryAt = Now; }
        }

        static bool CamDisablePre(object __instance, float disableTime)
        {
            var i = Instance; if (i == null || disableTime != 999f) return true;   // temporary disables stay local
            if (WorldObjectBridge.Applying) { InCameraDisable = true; return true; }
            try { bool run = i.AllowCamera((Component)__instance); InCameraDisable = run; return run; }
            catch (Exception ex) { i._log.Error("WOBJ hook DisableCamera", ex); return i._host; }   // Player 2 fails closed (no unconfirmed story trigger)
        }
        static void CamDisableFinal() { InCameraDisable = false; }
        static void CamEnablePost(object __instance)
        {
            var i = Instance; if (i == null) return;
            try { i.OnCameraEnabled((Component)__instance); } catch (Exception ex) { i._log.Error("WOBJ hook SecurityCamera.OnEnable", ex); }
        }

        static bool DestroyPre(object __instance)
        {
            var i = Instance; if (i == null || WorldObjectBridge.Applying) return true;
            try { return i.AllowBreak((Component)__instance); }
            catch (Exception ex) { i._log.Error("WOBJ hook Destroy_Thing", ex); return i._host; }   // Player 2 fails closed: never an unauthorized irreversible break
        }

        // Player 2 never starts story/mission progression through these objects (fail closed).
        bool StoryBlocked(ObjectKind kind, Component c, string what)
        {
            if (_host || !_ok) return false;
            if (!_b.StoryCritical(kind, c) || _b.Practice(kind, c)) return false;
            if (MissionSync.Active && _b.MissionObject(kind, c)) return false;   // W9.3.3: mission windows / breakables count through the shared mission step
            _storyBlocked++;
            if (_logged.Add(0x7E00000000L | (uint)c.GetInstanceID())) _log.Info("WOBJ " + what + " '" + c.name + "' is a story object: Player 2 cannot use it (story lock / tutorial, or shared missions unavailable)");
            return true;
        }

        // ================================================================ Harmony hooks (static)
        static void DoorBrokenPost(object __instance) { var i = Instance; if (i == null || WorldObjectBridge.Applying) return; try { i.OnDoorBroken((Component)__instance); } catch (Exception ex) { i._log.Error("WOBJ hook OpenDestroyed", ex); } }
        // __state: 0 = ran (door was closed), 1 = ran (door was open), 2 = original skipped (Harmony still runs the postfix)
        static bool ResetLockPre(object __instance, ref int __state)
        {
            __state = 0; var i = Instance;
            if (i == null || WorldObjectBridge.Applying) return true;
            try { __state = i._b.DoorOpen((Component)__instance) ? 1 : 0; if (i.AllowReset((Component)__instance)) return true; __state = 2; return false; }
            catch (Exception ex) { i._log.Error("WOBJ hook ResetLock", ex); return true; }
        }
        static void ResetLockPost(object __instance, int __state) { var i = Instance; if (i == null || __state == 2 || WorldObjectBridge.Applying) return; try { i.OnReset((Component)__instance, __state == 1); } catch (Exception ex) { i._log.Error("WOBJ hook ResetLock", ex); } }
        static void NpcPre() { _npcDepth++; }
        static void NpcFinal() { if (_npcDepth > 0) _npcDepth--; }

        static bool StartPickPre(object __instance)
        {
            var i = Instance; if (i == null) return true;
            var lp = (Component)__instance;
            if (i.StoryBlocked(ObjectKind.Lockpick, lp, "lock")) return false;
            return i.Gate(ObjectKind.Lockpick, lp, () => _startLockpicking.Invoke(lp, null), "lockpicking");
        }
        static bool BreakinPre(object __instance, GameObject __0, RaycastHit __1)
        {
            var i = Instance; if (i == null || __0 == null) return true;
            var ps = __instance; var go = __0; var hit = __1;
            var lp = go.GetComponent(i._b.LockpickT); var lw = go.GetComponent(i._b.WindowT);
            Action resume = () => _breakin.Invoke(ps, new object[] { go, hit });
            if (lp != null) { if (i.StoryBlocked(ObjectKind.Lockpick, lp, "crowbar on lock")) return false; return i.Gate(ObjectKind.Lockpick, lp, resume, "crowbar break-in"); }
            if (lw != null) { if (i.StoryBlocked(ObjectKind.LockedWindow, lw, "crowbar on window")) return false; return i.Gate(ObjectKind.LockedWindow, lw, resume, "crowbar break-in"); }
            return true;
        }
        // __state = the original ran (a skipped original still runs the postfix)
        static bool UnlockPre(object __instance, ref bool __state) { var i = Instance; __state = i == null || !i.StoryBlocked(ObjectKind.Lockpick, (Component)__instance, "unlock"); return __state; }
        static void UnlockPost(object __instance, bool __state) { var i = Instance; if (i == null || !__state || WorldObjectBridge.Applying) return; try { i.OnLock((Component)__instance, ObjectStateRules.LockUnlocked); } catch (Exception ex) { i._log.Error("WOBJ hook DoorUnlock", ex); } }
        static bool KeyPre(object __instance, ref bool __state) { var i = Instance; __state = i == null || !i.StoryBlocked(ObjectKind.Lockpick, (Component)__instance, "key unlock"); return __state; }
        static void KeyPost(object __instance, bool __state) { var i = Instance; if (i == null || !__state || WorldObjectBridge.Applying) return; try { i.OnLock((Component)__instance, ObjectStateRules.LockKey); } catch (Exception ex) { i._log.Error("WOBJ hook DoorUnlockKey", ex); } }
        static bool PadlockPre(object __instance, ref bool __state) { var i = Instance; __state = i == null || !i.StoryBlocked(ObjectKind.Lockpick, (Component)__instance, "padlock"); return __state; }
        static void PadlockPost(object __instance, bool __state) { var i = Instance; if (i == null || !__state || WorldObjectBridge.Applying) return; try { i.OnLock((Component)__instance, ObjectStateRules.LockPadlock); } catch (Exception ex) { i._log.Error("WOBJ hook BreakPadlock", ex); } }
        static bool BeginCutPre(object __instance)
        {
            var i = Instance; if (i == null) return true;
            var lw = (Component)__instance;
            if (i.StoryBlocked(ObjectKind.LockedWindow, lw, "window")) return false;
            return i.Gate(ObjectKind.LockedWindow, lw, () => _beginCut.Invoke(lw, null), "glass cutting");
        }
        static bool InsidePre(object __instance) { var i = Instance; if (i != null && i.StoryBlocked(ObjectKind.LockedWindow, (Component)__instance, "window")) return false; _insideDepth++; return true; }
        static void InsideFinal() { if (_insideDepth > 0) _insideDepth--; }
        // id read before the original destroys the LockedWindow component (Destroy is deferred to the end of the frame anyway)
        static bool GlassPre(object __instance, ref long __state)
        {
            __state = 0; var i = Instance; if (i == null) return true;
            var lw = (Component)__instance;
            if (i.StoryBlocked(ObjectKind.LockedWindow, lw, "window")) return false;
            if (i._b.Practice(ObjectKind.LockedWindow, lw)) return true;
            WorldObjectId id; var c = WorldCensus.Instance;
            if (c != null && c.TryObjectId(lw, ObjectKind.LockedWindow, out id)) __state = ((long)id.Namespace << 32) | id.Hash;
            else if (i.Sharing) i.Unidentified(lw);
            return true;
        }
        static void UnlockWindowPost(long __state) { var i = Instance; if (i == null || __state == 0 || WorldObjectBridge.Applying) return; try { i.OnGlass(new WorldObjectId((int)(__state >> 32), (uint)__state), _insideDepth > 0 ? ObjectStateRules.GlassInside : ObjectStateRules.GlassCut); } catch (Exception ex) { i._log.Error("WOBJ hook UnlockWindow", ex); } }
        static Func<object, bool> _brokeGlassGet, _lwTutGet;
        static bool BrokePre(object __instance, ref long __state)
        {
            __state = 0; var i = Instance; if (i == null) return true;
            var lw = (Component)__instance;
            if (i.StoryBlocked(ObjectKind.LockedWindow, lw, "window")) return false;
            if (_brokeGlassGet == null) { _brokeGlassGet = Fast.Getter<bool>(i._b.WindowT, "brokeGlass"); _lwTutGet = Fast.Getter<bool>(i._b.WindowT, "isTutorial"); }
            if (_brokeGlassGet(lw) || _lwTutGet(lw)) return true;   // the original returns early
            WorldObjectId id; var c = WorldCensus.Instance;
            if (c != null && c.TryObjectId(lw, ObjectKind.LockedWindow, out id)) __state = ((long)id.Namespace << 32) | id.Hash;
            else if (i.Sharing) i.Unidentified(lw);
            return true;
        }
        static void BrokePost(long __state) { var i = Instance; if (i == null || __state == 0 || WorldObjectBridge.Applying) return; try { i.OnGlass(new WorldObjectId((int)(__state >> 32), (uint)__state), ObjectStateRules.GlassBroken); } catch (Exception ex) { i._log.Error("WOBJ hook BrokeWindow", ex); } }

        // ================================================================ developer test hook (TS2MP_DEV_WOBJ)
        int _dev; double _devAt; Component _devDoor;
        void DevStep(WorldCensus census, double now)
        {
            if (now < _devAt) return;
            _devAt = now + 1.5;
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) as Component : null;
            if (ps == null) return;
            Vector3 me = ps.transform.position;
            try
            {
                switch (_dev)
                {
                    case 1:   // nearest ordinary closed, unlocked door: assign it like PlayerScript.Update does (watch picks it up)
                        _devDoor = Nearest(census, ObjectKind.Door, me, c => _b.SharedDoor(c) && !_b.DoorOpen(c) && WorldObjectBridge.DoorUsable(c) && !census.TryWindowOfDoor(c, out _devId));
                        if (_devDoor == null) { _log.Info("DEV_WOBJ no door found"); _dev = 3; break; }
                        AccessTools.Field(ps.GetType(), "assignDoor").SetValue(ps, _devDoor); _log.Info("DEV_WOBJ door '" + _devDoor.name + "' assigned"); _dev = 2; _devAt = now + 0.2; break;
                    case 2:   // the original quick use (Door.Use)
                        AccessTools.Method(_b.DoorT, "Use").Invoke(_devDoor, null); _log.Info("DEV_WOBJ Door.Use -> isOpen=" + _b.DoorOpen(_devDoor)); _dev = 3; break;
                    case 3:   // a non-story lock: the original success path (Lockpick.DoorUnlock, as the companion path calls it)
                        AccessTools.Field(ps.GetType(), "assignDoor").SetValue(ps, null);
                        var lp = Nearest(census, ObjectKind.Lockpick, me, c => !_b.StoryCritical(ObjectKind.Lockpick, c) && Committed(ObjectKind.Lockpick, IdOf(census, c, ObjectKind.Lockpick)) == 0 && !LocalUnlocked(census, c));
                        if (lp != null) { _log.Info("DEV_WOBJ Lockpick.DoorUnlock on '" + lp.name + "'"); AccessTools.Method(_b.LockpickT, "DoorUnlock").Invoke(lp, null); } else _log.Info("DEV_WOBJ no lock found");
                        _dev = 4; break;
                    case 4:   // a non-mission window: the original unlock from inside (UnlockWindowNoAlarm: no alarm, no mission)
                        var lw = Nearest(census, ObjectKind.LockedWindow, me, c => !_b.StoryCritical(ObjectKind.LockedWindow, c));
                        if (lw != null) { _log.Info("DEV_WOBJ LockedWindow.UnlockWindowNoAlarm on '" + lw.name + "'"); AccessTools.Method(_b.WindowT, "UnlockWindowNoAlarm").Invoke(lw, null); } else _log.Info("DEV_WOBJ no window found");
                        _dev = 5; break;
                    case 5:   // reservation round trip through the real gate (the resume does not open a minigame UI)
                        var lp2 = Nearest(census, ObjectKind.Lockpick, me, c => !_b.StoryCritical(ObjectKind.Lockpick, c) && Committed(ObjectKind.Lockpick, IdOf(census, c, ObjectKind.Lockpick)) == 0 && !LocalUnlocked(census, c));
                        if (lp2 != null) { bool now0 = Gate(ObjectKind.Lockpick, lp2, () => _log.Info("DEV_WOBJ reservation granted: resume called (no minigame started)"), "dev reservation"); _log.Info("DEV_WOBJ gate on '" + lp2.name + "' -> " + (now0 ? "run now" : "waiting for the host")); }
                        _dev = 0; _log.Info("DEV_WOBJ done; " + Stats); break;
                }
            }
            catch (Exception ex) { _log.Error("DEV_WOBJ step " + _dev + " failed", ex); _dev = 0; }
        }
        WorldObjectId _devId;
        uint IdOf(WorldCensus census, Component c, ObjectKind k) { WorldObjectId id; return census.TryObjectId(c, k, out id) ? id.Hash : 0; }
        bool LocalUnlocked(WorldCensus census, Component c) { byte s; return _lockLocal.TryGetValue(IdOf(census, c, ObjectKind.Lockpick), out s) && s != 0; }
        Component Nearest(WorldCensus census, ObjectKind k, Vector3 me, Func<Component, bool> ok)
        {
            Component best = null; float bd = float.MaxValue;
            foreach (var r in census.Objects(_region))
            {
                if (r.Kind != k || (object)r.Comp == null || r.Comp == null || !r.Comp.gameObject.activeInHierarchy || !((Behaviour)r.Comp).isActiveAndEnabled || !ok(r.Comp)) continue;   // only objects a player can reach (Start ran)
                float d = (r.Comp.transform.position - me).sqrMagnitude;
                if (d < bd) { bd = d; best = r.Comp; }
            }
            return best;
        }

        // ================================================================ host census of a region
        void OnCensused(int ns, bool late)
        {
            if (!_host || late || !ObjectStateRules.SupportedNamespace(ns)) return;
            uint d; int n; WorldCensus.Instance.TryDigest(ns, out d, out n);
            int removed = _world.Host.Objects.PruneUnknown(ns, d, _world.Host.Reg, _world.Host.Outbox);
            _world.FlushOutbox();
            if (removed > 0) _log.Warn("WOBJ host census of " + IdentityNamespace.Name(ns) + ": " + removed + " unverified state(s) of unknown ids removed");
        }

        public string Stats
        {
            get
            {
                return "WOBJ_STATS phase=" + _phase + " local=" + _local + " proposed=" + _proposed + " committed=" + _committed + " refused=" + _refused + " applied=" + _applied + " restoredSilently=" + _silent
                    + " skippedLocked=" + _skipLocked + " skippedBusy=" + _skipBusy + " unidentified=" + _unidentified + " diverged=" + _diverged + " npcRelockSuppressed=" + _npcSuppressed
                    + " storyBlocked=" + _storyBlocked + " gateRefused=" + _gateRefused + " initEntries=" + _initEntries + " localOnlyDoors=" + _localOnly + " furniture local/applied=" + _furnitureLocal + "/" + _furnitureApplied + " inactiveSnaps=" + _inactiveSnaps + " breakables local/applied/waiting=" + _breakLocal + "/" + _breakApplied + "/" + _breakWait.Count + " lockers local/applied=" + _lockerLocal + "/" + _lockerApplied + " cameras local/applied/waiting/late=" + _camLocal + "/" + _camApplied + "/" + _camWait.Count + "/" + _camLate + " pagesParsed=" + (_com[0].PagesParsed + _com[1].PagesParsed + _com[2].PagesParsed + _com[3].PagesParsed + _com[4].PagesParsed + _com[5].PagesParsed) + " slowReplicas=" + _slowApplied + " fastFinish sent/applied=" + _fastFinishSent + "/" + _fastFinishes + (_host && _world.Host != null ? " | book " + _world.Host.Objects.Stats : "");
            }
        }

        public void Dispose()
        {
            if (Instance == this) Instance = null;   // hooks become no-ops: vanilla behaviour after the session
            if (!_ok) return;
            var census = WorldCensus.Instance;
            if (_host && _world.Host != null)
            {
                if (census != null) census.ObjectsCensused -= OnCensused;
                _world.Host.ObjectCatalog = null; _world.Host.Objects.Restricted = null; _world.Host.Objects.JailCell = null;
            }
            if (!_host && _world.ProposalResultHook7 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook7 = null;
        }
    }
}
