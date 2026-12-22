// 0.1.4: cooperative Jail attempt, Unity side (rules, record and defect: src/Shared/JailAttempt.cs).
// Caught inside the Jail (DeathSync, first GotCaught of the episode): this PC asks the host to end the attempt. When the host commits
// the reset, every named participant runs the ORIGINAL GameManager.SelectJail once (DeathSync.JailRestart): the original scene load
// recreates guards, routes, alarms, doors, locks, the crowbar and the associate's cell. Then the PC reports "ready" once its new scene
// is reconciled (WOBJ), its NPC role is synchronized (NER) and the cell placement is done; until the teammate is ready too the game
// waits at timeScale 0 (as the original pause / caught screen; network and loading keep running), bounded by JailAttemptRules.HoldMax.
// No answer from the host: the original caught screen stays in charge. Nobody outside the Jail is moved.
// Cost: one registry read per registry revision, three field compares per frame; no scene search, no allocation per frame.
using System;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class JailSync : IDisposable
    {
        internal static JailSync Instance;
        static bool _holding;
        internal static bool Holding { get { return _holding; } }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly DeathSync _death; readonly bool _host;
        JailAttemptRecord _rec = JailAttemptRecord.First; uint _head = uint.MaxValue, _regEpoch; bool _known;
        ushort _done, _askedFor, _scene = 1;                      // reset already run here / attempt of the scene loaded here
        UnityEngine.Object _oldGm, _gm; bool _reloading, _sentReady; double _begunAt = -1, _nextReady, _readyAt = -1, _askedAt = -1, _caughtAt = -1, _readySince = -1;
        long _asked, _resets, _holds, _unanswered; double _lastSync, _maxSync;

        public JailSync(SessionNode node, InstanceLog log, WorldSync world, DeathSync death)
        {
            _node = node; _log = log; _world = world; _death = death; _host = node.Role == Role.Host;
            if (_host && _world.Host != null) _world.Host.JailResetHook = OnHostReset;
            Instance = this;
            _log.Info("JAIL cooperative attempts ready (" + (_host ? "host decides" : "via the host") + "): a player caught inside restarts the attempt for everybody inside");
        }

        static double Now { get { return Time.realtimeSinceStartup; } }
        byte Me { get { return _world.LocalSlot; } }

        // Attempt number of the scene this PC plays (0 outside the Jail): stamp of NPC actions and consequences.
        internal static ushort Stamp(int region) { var i = Instance; return i != null && region == JailRules.JailRegion ? i._scene : (ushort)0; }
        // The host has been asked, or the reset is running: the caught screen's other choices wait.
        internal static bool Pending { get { var i = Instance; return i != null && (i._askedAt >= 0 || i._reloading); } }

        void OnHostReset(JailAttemptRecord r)
        {
            _log.Info("JAIL reset committed: " + r + "; region epoch, interactables, associate and live loot of the Jail cleared (campaign, money, inventories, vehicles untouched)");
            var ner = NerWorld.Instance; if (ner != null) ner.LeaseTickNow();   // the NPC lease ends with the region epoch, before any new scene reports
        }

        // DeathSync: first GotCaught of an episode, region = where it happened.
        internal static void Caught(int region)
        {
            var i = Instance; if (i == null || region != JailRules.JailRegion || !i._node.IsConnected || !i._world.Synced) return;   // alone: the original screen and scene load reset everything
            i.Refresh();
            i._caughtAt = Now; i._asked++;
            i._askedAt = Now; i._askedFor = i._scene;
            if (i._host)
            {
                string why; var code = i._world.Host.JailCaught(i.Me, i._scene, Now, out why); i._world.FlushOutbox(); i._head = uint.MaxValue;
                i._log.Info("JAIL P1 caught inside the Jail in attempt " + i._scene + " -> " + code + " (" + why + ")");
                if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) i._askedAt = -1;
                return;
            }
            i._world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.JailCaught, Value = JailAttemptRules.Wire(i._scene) });
            i._log.Info("JAIL P2 caught inside the Jail in attempt " + i._scene + ": reset requested from the host");
        }

        void Refresh()
        {
            var reg = _world.Registry; if (reg == null || !_world.Synced) return;
            if (reg.Epoch != _regEpoch) { _regEpoch = reg.Epoch; _known = false; _head = uint.MaxValue; }
            if (reg.HeadRev == _head) return;
            _head = reg.HeadRev;
            var e = reg.Get(StateScope.Region, JailRules.JailRegion, WorldKeys.JailAttempt); JailAttemptRecord r;
            if (e == null || !JailAttemptRecord.TryParse(e.Value, out r)) r = JailAttemptRecord.First;
            if (!_known) { _known = true; if (!(r.Phase == JailPhase.Resetting && r.Has(Me))) _done = r.Attempt; }   // joined / rejoined: only a reset that names this player runs here
            if (r.Attempt != _rec.Attempt || r.Phase != _rec.Phase || r.Ready != _rec.Ready) _log.Info("JAIL " + r);
            _rec = r;
        }

        public void Update()
        {
            Refresh();
            double now = Now; var gm = _world.GameManagerObject;
            if (!_node.IsConnected && !_host) { if (_reloading || _holding || _askedAt >= 0) Finish("connection lost"); return; }
            if (JailAttemptRules.MustReload(_rec, _done, Me)) Begin(gm, now);
            else if (!_reloading && gm != null && _world.LocalRegion == JailRules.JailRegion) { _scene = _rec.Attempt; if (_rec.Phase == JailPhase.Active) _done = _rec.Attempt; }
            if (_askedAt >= 0 && !_reloading && now - _askedAt > JailAttemptRules.AnswerSeconds)
            {
                _askedAt = -1; _unanswered++;
                if (_death.EpisodeOpen && _scene != _askedFor && _rec.Phase == JailPhase.Active) { Caught(_world.LocalRegion); return; }   // refused as stale: the attempt number has arrived meanwhile
                _log.Warn("JAIL reset request not answered within " + JailAttemptRules.AnswerSeconds + " s: the original caught screen decides");
            }
            if (!_reloading) { if (_holding) Release("no reset is running"); return; }
            Follow(gm, now);
        }

        void Begin(UnityEngine.Object gm, double now)
        {
            if (gm == null || _world.LocalRegion == Regions.None) { if (_begunAt < 0) _begunAt = now; if (now - _begunAt > JailAttemptRules.HoldMax) { _done = _rec.Attempt; _begunAt = -1; } return; }
            if (_death.EpisodeOpen && _caughtAt >= 0 && now - _caughtAt < JailAttemptRules.ScreenSeconds) return;   // the original caught screen is seen first
            _done = _rec.Attempt; _begunAt = now; _askedAt = -1; _caughtAt = -1;
            if (_world.LocalRegion != JailRules.JailRegion) { _begunAt = -1; _log.Info("JAIL " + _rec + ": this player is in " + Regions.Name(_world.LocalRegion) + ", nothing to reset here"); return; }
            string why;
            if (!_death.JailRestart(gm, _rec.By == Me, out why)) { _begunAt = -1; _log.Info("JAIL " + _rec + ": no scene load here (" + why + ")"); return; }
            _oldGm = gm; _reloading = true; _sentReady = false; _readyAt = -1; _readySince = -1; _nextReady = 0; _resets++;
            _log.Info("JAIL " + _rec + ": original Jail scene load started (" + why + ")");
        }

        void Follow(UnityEngine.Object gm, double now)
        {
            if (_rec.Attempt != _done) { Finish("a newer attempt was committed"); return; }
            if (gm == null || ReferenceEquals(gm, _oldGm)) { if (now - _begunAt > JailAttemptRules.ReadyTimeout) Finish("the scene did not load"); return; }
            if (!ReferenceEquals(gm, _gm)) { _gm = gm; _scene = _rec.Attempt; }
            int region = _world.LocalRegion;
            if (region == Regions.None) return;
            if (region != JailRules.JailRegion) { Finish("this player is in " + Regions.Name(region)); return; }
            if (!_sentReady)
            {
                if (_rec.Phase == JailPhase.Active) { Finish("the host stopped waiting"); return; }
                if (!LocalReady()) { _readySince = -1; return; }
                if (_readySince < 0) { _readySince = now; return; }
                if (now - _readySince < 0.25 || now < _nextReady) return;   // stable, then once per second until the record shows it
                _nextReady = now + 1.0;
                if (_rec.IsReady(Me)) { _sentReady = true; _readyAt = now; _lastSync = now - _begunAt; if (_lastSync > _maxSync) _maxSync = _lastSync; _log.Info("JAIL attempt " + _rec.Attempt + " ready here after " + _lastSync.ToString("0.0") + " s"); }
                else if (_host)
                {
                    string why; var code = _world.Host.JailReady(Me, _rec.Attempt, out why); _world.FlushOutbox(); _head = uint.MaxValue; _nextReady = 0;
                    if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) { _nextReady = now + 1.0; _log.Info("JAIL ready -> " + code + " (" + why + ")"); }
                }
                else { _nextReady = now + 0.5; _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.JailReady, Value = JailAttemptRules.Wire(_rec.Attempt) }); }
                return;
            }
            if (!JailAttemptRules.Hold(_rec, Me, now - _readyAt)) { Finish(_rec.Phase == JailPhase.Active ? "everybody is ready" : "waited " + JailAttemptRules.HoldMax + " s"); return; }
            if (!_holding)
            {
                if (Time.timeScale <= 0f) return;   // paused by the player: that pause is not ours
                _holding = true; _holds++; _log.Info("JAIL waiting for the teammate's scene (game paused as in the original menu, network continues)");
            }
            Time.timeScale = 0f;
        }

        bool LocalReady()
        {
            if (_death.JailPlacementOpen || DeathSync.LocalDown) return false;
            var o = WorldObjectSync.Instance; if (o != null && !o.RegionReady(JailRules.JailRegion)) return false;
            var n = NerWorld.Instance; return n == null || n.RegionSynchronized(JailRules.JailRegion);
        }

        void Release(string why)
        {
            _holding = false;
            if ((MenuPause.Active || !_death.PauseMenuOpen) && !DeathSync.LocalDown) Time.timeScale = 1f;   // 0.1.8: an open menu pauses nothing in a session
            _log.Info("JAIL wait ended: " + why);
        }
        void Finish(string why)
        {
            if (_holding) Release(why);
            _log.Info("JAIL attempt " + _rec.Attempt + " runs (" + why + ")");
            _reloading = false; _oldGm = null; _begunAt = -1; _askedAt = -1;
        }

        public string Stats { get { return "JAIL_STATS " + _rec + " scene attempt " + _scene + " asked " + _asked + " resets " + _resets + " holds " + _holds + " unanswered " + _unanswered + " sync last/max " + _lastSync.ToString("0.0") + "/" + _maxSync.ToString("0.0") + " s" + (_host && _world.Host != null ? " | host resets " + _world.Host.JailResets + " stale " + _world.Host.JailStale + " timeouts " + _world.Host.JailTimeouts : ""); } }

        public void Dispose()
        {
            if (_holding) Release("session ended");
            if (_host && _world.Host != null) _world.Host.JailResetHook = null;
            if (ReferenceEquals(Instance, this)) Instance = null;
        }
    }
}
