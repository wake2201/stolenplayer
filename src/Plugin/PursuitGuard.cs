// W9 (WP8): no police return after a respawn from callbacks of the encounter that ended with the death (rule and IL:
// src/Shared/Lives.cs PursuitRules). Session only, local player only (the teammate's pursuit runs on the teammate's PC).
//   Arm (DeathSync.Restore, respawn in place): every AI of the scene engaged at that moment (Escape_Home / calling_cops /
//     sees_player / checkItOut) is marked. A marked AI still running to its escape point gets calledCops = true: on arrival
//     the original then skips the call (IL_3174 brtrue) and, without a pursuit, sends it home with calledCops reset (IL_31b4..
//     IL_31e5) - the original return path, nothing invented.
//   PlayerScript.StartPoliceChase(int, AI) prefix: a call from a marked AI within PursuitRules.StaleSeconds is skipped (logged);
//     an AI is unmarked when it is seen calm once (1 s poll) - a later sighting by it is a new, legitimate pursuit.
//   No End_Chase / escape credit / autosave is produced: a refused call simply never starts a chase.
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class PursuitGuard : IDisposable
    {
        static PursuitGuard _inst;
        readonly InstanceLog _log; Harmony _h; Type _aiT;
        Func<object, bool> _esc, _calling, _sees, _check, _called; Action<object, bool> _setCalled;
        readonly Dictionary<int, UnityEngine.Object> _marked = new Dictionary<int, UnityEngine.Object>(16);
        readonly List<int> _drop = new List<int>(8);
        double _armedAt = -1, _nextPoll; long _refused, _armed, _calmed;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _h != null; } }

        public PursuitGuard(InstanceLog log)
        {
            _log = log;
            try
            {
                var ps = AccessTools.TypeByName("PlayerScript"); _aiT = AccessTools.TypeByName("AI");
                var start = ps != null && _aiT != null ? AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), _aiT }) : null;
                _esc = Fast.Getter<bool>(_aiT, "Escape_Home"); _calling = Fast.Getter<bool>(_aiT, "calling_cops"); _sees = Fast.Getter<bool>(_aiT, "sees_player");
                _check = Fast.Getter<bool>(_aiT, "checkItOut"); _called = Fast.Getter<bool>(_aiT, "calledCops"); _setCalled = Fast.Setter<bool>(_aiT, "calledCops");
                if (start == null || _esc == null || _calling == null || _sees == null || _check == null || _called == null || _setCalled == null)
                { _log.Warn("PURSUIT guard API incomplete: stale police calls after a respawn are not filtered"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.pursuit");
                _h.Patch(start, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "StartPrefix")));
                _inst = this;
            }
            catch (Exception ex) { _log.Error("PURSUIT guard init failed (original police calls unfiltered)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        bool Engaged(object ai) { return PursuitRules.Engaged(_esc(ai), _calling(ai), _sees(ai), _check(ai)); }

        // DeathSync: right after the respawn restored the player (isPoliceChase already false).
        internal void Arm()
        {
            if (_h == null) return;
            _marked.Clear(); int escaping = 0;
            try
            {
                foreach (var o in UnityEngine.Object.FindObjectsOfType(_aiT))
                {
                    var c = o as Behaviour; if (c == null || !c.isActiveAndEnabled || !Engaged(o)) continue;
                    _marked[o.GetInstanceID()] = o;
                    if (_esc(o) && !_called(o)) { _setCalled(o, true); escaping++; }
                }
            }
            catch (Exception ex) { _log.Warn("PURSUIT guard arm incomplete (" + ex.Message + ")"); }
            _armedAt = Now; _nextPoll = Now + 1.0; _armed++;
            if (_marked.Count > 0) _log.Info("PURSUIT " + _marked.Count + " NPC(s) engaged in the ended encounter marked (" + escaping + " still escaping: original call skipped on arrival, they return home); their calls are stale for " + PursuitRules.StaleSeconds + " s or until calm");
        }

        static bool StartPrefix(int __0, object __1)
        {
            var g = _inst; if (g == null) return true;
            var u = __1 as UnityEngine.Object;
            bool marked = u != null && g._marked.ContainsKey(u.GetInstanceID());
            double age = Now - g._armedAt;
            if (!marked || !PursuitRules.Refuse(true, age))
            {
                // diagnostics for QA (an event, not per frame): who starts / extends a pursuit
                g._log.Info("PURSUIT police call by " + (u != null ? "'" + u.name + "'" : "a non-NPC caller") + " (" + __0 + " star(s))" + (g._armedAt >= 0 ? ", " + age.ToString("0") + " s after the last respawn" : "") + ": original StartPoliceChase");
                return true;
            }
            g._refused++;
            g._log.Info("PURSUIT stale police call by '" + u.name + "' " + age.ToString("0") + " s after the respawn skipped (callback of the ended encounter; no chase, no escape credit, no autosave)");
            return false;
        }

        public void Update()
        {
            if (_h == null || _marked.Count == 0 || Now < _nextPoll) return;
            _nextPoll = Now + 1.0;
            if (Now - _armedAt >= PursuitRules.StaleSeconds) { _marked.Clear(); return; }
            _drop.Clear();
            foreach (var kv in _marked)
            {
                var o = kv.Value;
                try { if (o == null || !o || !Engaged(o)) _drop.Add(kv.Key); } catch { _drop.Add(kv.Key); }
            }
            foreach (var k in _drop) { _marked.Remove(k); _calmed++; }
        }

        public string Stats { get { return "PURSUIT_STATS armed " + _armed + " marked " + _marked.Count + " refused " + _refused + " calmed " + _calmed; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            _marked.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
