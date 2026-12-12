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
        readonly PoliceCallGate _calls = new PoliceCallGate();   // W10.6 (R3)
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
                InstallCopGuard(ps);
                _inst = this;
            }
            catch (Exception ex) { _log.Error("PURSUIT guard init failed (original police calls unfiltered)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        bool Engaged(object ai) { return PursuitRules.Engaged(_esc(ai), _calling(ai), _sees(ai), _check(ai)); }

        // ---- W9.1 (WP8): stale officers of the ended pursuit ----
        // 0.34.0 log: episodes #11..#16 were caught with 0 stars and chase False by the SAME officer each time (respawn log "1
        // policemen back to their car (1 released from the taser pose)"). SendBackToCar (AllBoolsFalse, destination
        // goBackToCarPos, backToCar = true) is the original return, but the officer keeps its sensors: Player_Is_Seen ->
        // sees_player -> Update chases again -> IL_1139 PS.GetTazed(transform, 0). In single player that officer never
        // meets the player again (GotCaught reloads the scene). The officers of the ended pursuit are marked STALE: their
        // sight / hearing / alert callbacks on the LOCAL player do nothing and their taser call is refused, until the
        // original return path removes them (Update IL_0c8d..IL_0cdc: within 3 m of the car -> List.Remove, Destroy,
        // CopCar.DriveAway). New pursuits spawn new officers (Police_Manager) that are not marked: no immunity.
        // W10: the officers / cars / helicopter of the caught player's incident are removed AT the arrest (PoliceIncidents);
        // the W9.3.3 timed retirement (6 s out of sight / 30 s) is gone. Only officers that are NOT part of the incident (present
        // before it opened) can still be stale here; they are never despawned by the mod.
        readonly Dictionary<int, UnityEngine.Object> _stale = new Dictionary<int, UnityEngine.Object>(8);
        Type _copT; Func<object, bool> _copBack; Action<object, bool> _copSetSees; Action<object> _copSendBack;
        double _staleAt; long _staleMarked, _staleBlocked, _staleTaseRefused, _staleGone, _staleResent, _chaseCleared;
        Func<object, bool> _copSeesChase, _copTry; Action<object, bool> _copSetSeesChase, _copSetTry;

        void InstallCopGuard(Type ps)
        {
            _copT = AccessTools.TypeByName("PolicemanAI");
            if (_copT == null) { _log.Warn("PURSUIT stale-officer guard: PolicemanAI not found (old officers can still re-engage)"); return; }
            _copBack = Fast.Getter<bool>(_copT, "backToCar"); _copSetSees = Fast.Setter<bool>(_copT, "sees_player");
            _copSeesChase = Fast.Getter<bool>(_copT, "seesPlayerChase"); _copSetSeesChase = Fast.Setter<bool>(_copT, "seesPlayerChase");
            _copTry = Fast.Getter<bool>(_copT, "tryShooting"); _copSetTry = Fast.Setter<bool>(_copT, "tryShooting");
            var upd = AccessTools.Method(_copT, "Update", Type.EmptyTypes);
            if (upd != null && _copSetSeesChase != null && _copSetTry != null) _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "StaleUpdatePrefix")));
            else _log.Warn("PURSUIT PolicemanAI.Update / seesPlayerChase / tryShooting not found: stale officers keep their own chase state");
            var sb = AccessTools.Method(_copT, "SendBackToCar", Type.EmptyTypes);
            if (sb != null) _copSendBack = o => sb.Invoke(o, null);
            var pre = new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "CopSensePrefix"));
            int n = 0;
            foreach (var m in new[] { "Player_Is_Seen", "Player_Is_SeenChase", "WasAlerted", "Player_In_Hear_Range" })
            {
                var mi = AccessTools.Method(_copT, m, Type.EmptyTypes); if (mi != null) { _h.Patch(mi, pre); n++; }
            }
            var seen = AccessTools.Method(_copT, "SeenPlayer", new[] { typeof(int) }); if (seen != null) { _h.Patch(seen, pre); n++; }
            var taze = AccessTools.Method(ps, "GetTazed", new[] { typeof(Transform), typeof(int) });
            if (taze != null) { _h.Patch(taze, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "TazePrefix"))); n++; }
            _log.Info("PURSUIT stale-officer guard installed (" + n + "/6 hooks: PolicemanAI sight / hearing / alert, PlayerScript.GetTazed)");
        }

        // DeathSync.EndPersonalPursuit: the officers it just sent back to their car (original SendBackToCar).
        internal void MarkStaleCops(IEnumerable<object> cops)
        {
            if (_copT == null || cops == null) return;
            int n = 0;
            foreach (var c in cops)
            {
                var u = c as UnityEngine.Object; if (u == null || !u) continue;
                if (!_stale.ContainsKey(u.GetInstanceID())) { _stale[u.GetInstanceID()] = u; n++; }
                try { if (_copSetSees != null) _copSetSees(c, false); } catch { }
            }
            if (n == 0) return;
            _staleAt = Now; _staleMarked += n;
            _log.Info("PURSUIT " + n + " officer(s) of the ended pursuit marked stale (" + _stale.Count + " total): no sight / taser on the respawned player until the original return-to-car removes them");
        }

        static bool CopSensePrefix(object __instance)
        {
            var g = _inst; var u = __instance as UnityEngine.Object;
            if (g == null || u == null || g._stale.Count == 0 || !g._stale.ContainsKey(u.GetInstanceID())) return true;
            try { if (g._copSetSees != null) g._copSetSees(__instance, false); } catch { }
            g._staleBlocked++;
            return false;
        }

        // W9.3.3: the taser branch (Update IL_100b..IL_1139) writes the player's taze fields BEFORE GetTazed - a stale officer must
        // never enter it: its chase sight and shooting state are cleared before every original Update (dictionary check only).
        static void StaleUpdatePrefix(object __instance)
        {
            var g = _inst; if (g == null || g._stale.Count == 0) return;
            var u = __instance as UnityEngine.Object; if (u == null || !g._stale.ContainsKey(u.GetInstanceID())) return;
            if (g._copSeesChase(__instance) || g._copTry(__instance)) { g._copSetSeesChase(__instance, false); g._copSetTry(__instance, false); g._chaseCleared++; }
        }

        static bool TazePrefix(Transform __0)
        {
            var g = _inst; if (g == null || g._stale.Count == 0 || __0 == null) return true;
            var cop = g._copT != null ? __0.GetComponent(g._copT) : null;
            if (cop == null || !g._stale.ContainsKey(cop.GetInstanceID())) return true;
            g._staleTaseRefused++;
            g._log.Info("PURSUIT taser of stale officer '" + __0.name + "' (ended pursuit) on the respawned player refused; officer sent back to its car again");
            try { if (g._copSendBack != null) g._copSendBack(cop); } catch { }
            return false;
        }

        void PollStale()
        {
            if (_stale.Count == 0) return;
            _drop.Clear();
            foreach (var kv in _stale)
            {
                var o = kv.Value;
                if (o == null || !o || !((Behaviour)o).isActiveAndEnabled) { _drop.Add(kv.Key); continue; }
                // something original (Police_Manager re-alert) cleared the return: send it back again (original SendBackToCar)
                try { if (_copBack != null && !_copBack(o) && _copSendBack != null) { _copSendBack(o); _staleResent++; } } catch { }
            }
            foreach (var k in _drop) { _stale.Remove(k); _staleGone++; }
            if (_stale.Count == 0) _log.Info("PURSUIT all stale officers gone (original return-to-car / despawn) " + (Now - _staleAt).ToString("0") + " s after the respawn");
        }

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
            // W10.5: inside a replay of the other PC's action (NerWorld.Replaying) the call is skipped there; 0.37.4 still logged "original StartPoliceChase"
            // here on the replaying PC (client log 20:19:21), which read as a second pursuit.
            if (NerWorld.Replaying) return true;
            var u = __1 as UnityEngine.Object;
            // W10.6 (R3): the same NPC calls at most once per 2 s (original surprise cool-down; 0.37.5: 85 calls of 'NPC_Dog 2').
            // A call this PC routes to the teammate (NerResidents: NPC engaged with the teammate) is not a local call: not gated here.
            if (u != null && !NerResidents.RoutesCall(__1) && !g._calls.Accept(u.GetInstanceID(), __0, Now))
            {
                long d = g._calls.Duplicates;
                if (d <= 3 || d % 25 == 0) g._log.Info("PURSUIT repeated police call by '" + u.name + "' (" + __0 + " star(s)) within " + PoliceCallGate.MinSeconds + " s skipped (one call per NPC per 2 s like the original surprise cool-down; " + d + " skipped so far)");
                return false;
            }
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
            if (_h == null || (_marked.Count == 0 && _stale.Count == 0) || Now < _nextPoll) return;
            _nextPoll = Now + 1.0;
            PollStale();
            if (_marked.Count == 0) return;
            if (Now - _armedAt >= PursuitRules.StaleSeconds) { _marked.Clear(); return; }
            _drop.Clear();
            foreach (var kv in _marked)
            {
                var o = kv.Value;
                try { if (o == null || !o || !Engaged(o)) _drop.Add(kv.Key); } catch { _drop.Add(kv.Key); }
            }
            foreach (var k in _drop) { _marked.Remove(k); _calmed++; }
        }

        public string Stats { get { return "PURSUIT_STATS calls " + _calls.Accepted + " repeatedSkipped " + _calls.Duplicates + " armed " + _armed + " marked " + _marked.Count + " refused " + _refused + " calmed " + _calmed + " staleCops " + _stale.Count + " marked " + _staleMarked + " blocked " + _staleBlocked + " taseRefused " + _staleTaseRefused + " gone " + _staleGone + " resent " + _staleResent + " chaseCleared " + _chaseCleared; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            _marked.Clear(); _stale.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
