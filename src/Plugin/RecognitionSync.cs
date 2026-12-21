// W11.5 stage 5 (0.1.2): one shared location police alert for the original wanted-poster mechanic (rules + evidence:
// src/Shared/Recognition.cs). The pedestrian side (one recognizePlayer slot per player) lives in NerPedestrians.
//  - host: its original Location_Manager.SetAlert / RemoveAlert keep writing "madison" / "hillville"; WorldKeyMirror mirrors
//    those keys (families 7 / 8) to Player 2's sandbox. Player 2's calls arrive as "w115alert" and run the SAME original method on
//    the host's own GameManager.location_scripts[i] (exactly once per call: LocAlertBook nonce).
//  - client: its original call runs locally (its own posters / recognized react at once, as in single player) and is proposed;
//    the mirrored host value then replaces the local one.
//  - both: a shared alert that ends while this PC's player is in that location takes the recognition away (the original
//    RemoveOnePoster does that for its own player); a rising alert shows at the next Location_Check.OnEnable, as in the original.
// Recognition itself stays the original per-player flag PlayerScript.recognized (ski mask, posters of the current location).
using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class RecognitionSync : IDisposable
    {
        public static RecognitionSync Instance;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; bool _ok;
        Func<object, object> _gmPs, _gmLocs; Func<object, int> _gmLoc; Func<object, string> _lmKey;
        Action<object, bool> _psSetRecognized; Func<object, bool> _psRecognized;
        MethodInfo _setAlert, _removeAlert; Func<string, int> _get;
        readonly int[] _seen = { int.MinValue, int.MinValue };
        uint _nonce; bool _applying;
        readonly System.Collections.Generic.Dictionary<uint, LocAlertRequest> _sent = new System.Collections.Generic.Dictionary<uint, LocAlertRequest>();
        double _nextPoll;
        long _proposed, _accepted, _refused, _hostApplied, _cleared;

        public bool Ready { get { return _ok; } }

        public RecognitionSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var lm = AccessTools.TypeByName("Location_Manager"); var sp = AccessTools.TypeByName("SPrefs");
                if (gm == null || ps == null || lm == null || sp == null) throw new Exception("GameManager / PlayerScript / Location_Manager / SPrefs missing");
                _gmPs = Fast.Getter<object>(gm, "PS"); _gmLocs = Fast.Getter<object>(gm, "location_scripts"); _gmLoc = Fast.Getter<int>(gm, "current_location");
                _lmKey = Fast.Getter<string>(lm, "location_string");
                _psRecognized = Fast.Getter<bool>(ps, "recognized"); _psSetRecognized = Fast.Setter<bool>(ps, "recognized");
                _setAlert = AccessTools.Method(lm, "SetAlert", Type.EmptyTypes); _removeAlert = AccessTools.Method(lm, "RemoveAlert", Type.EmptyTypes);
                var gi = AccessTools.Method(sp, "GetInt", new[] { typeof(string) });
                if (gi != null) _get = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (_gmPs == null || _gmLocs == null || _gmLoc == null || _lmKey == null || _psRecognized == null || _psSetRecognized == null || _setAlert == null || _removeAlert == null || _get == null)
                    throw new Exception("original recognition members incomplete");
                _h = new Harmony("com.ts2mp.multiplayer.w115recognition");
                if (_host)
                {
                    if (world.Host == null) throw new Exception("no host book");
                    world.Host.LocAlertHook = HostApply;
                }
                else
                {
                    _h.Patch(_setAlert, postfix: new HarmonyMethod(typeof(RecognitionSync), "ClientSetPost"));
                    _h.Patch(_removeAlert, postfix: new HarmonyMethod(typeof(RecognitionSync), "ClientRemovePost"));
                    world.ProposalResultHook20 = OnResult;
                    // monotonic across reconnects / restarts (the host keeps the last applied nonce): seconds since 2024 x 8
                    _nonce = (uint)Math.Max(1.0, (DateTime.UtcNow - new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds * 8.0);
                }
                _ok = true; Instance = this;
                _log.Info("RECOGNITION shared location alert ready (" + (_host ? "host: original Location_Manager decides, \"madison\" / \"hillville\" mirrored" : "client: its original SetAlert / RemoveAlert run on the host too") + "; per-player pedestrian recognition slots)");
            }
            catch (Exception ex) { _log.Error("RECOGNITION init failed (location alerts stay per PC as in 0.1.1)", ex); _ok = false; }
        }

        object Gm() { return _world.GameManagerObject; }
        object Location(int i)
        {
            var gm = Gm(); var l = gm != null ? _gmLocs(gm) as IList : null;
            return l != null && i >= 0 && i < l.Count ? l[i] : null;
        }
        int IndexOf(object lm)
        {
            var gm = Gm(); var l = gm != null ? _gmLocs(gm) as IList : null;
            if (l == null) return -1;
            for (int i = 0; i < l.Count && i < RecognitionRules.LocationKeys.Length; i++) if (ReferenceEquals(l[i], lm)) return i;
            return RecognitionRules.IndexOf(lm != null ? _lmKey(lm) : null);
        }

        // ---------------------------------------------------------------- client: its original call -> host
        static void ClientSetPost(object __instance) { var s = Instance; if (s != null) s.Propose(__instance, RecognitionRules.OpSet); }
        static void ClientRemovePost(object __instance) { var s = Instance; if (s != null) s.Propose(__instance, RecognitionRules.OpRemove); }
        void Propose(object lm, byte op)
        {
            if (!_ok || _host || _applying || !_node.IsConnected || !_world.Synced) return;
            int i = IndexOf(lm); if (i < 0) return;
            var r = new LocAlertRequest { Location = (byte)i, Op = op, Nonce = ++_nonce };
            uint id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.LocAlert, Value = r.Encode() });
            if (_sent.Count > 32) _sent.Clear();
            _sent[id] = r; _proposed++;
            _log.Info("RECOGNITION Player-2 original " + r + " (local alert now " + _get(RecognitionRules.LocationKeys[i]) + ") -> host (proposal " + id + ")");
        }
        bool OnResult(uint id, ProposalCode code)
        {
            LocAlertRequest r; if (!_sent.TryGetValue(id, out r)) return false;
            _sent.Remove(id);
            if (code == ProposalCode.Accepted || code == ProposalCode.Unchanged) _accepted++; else _refused++;
            _log.Info("RECOGNITION " + r + " -> " + code + (code == ProposalCode.Accepted ? " (the host's original ran; its value is mirrored back)" : code == ProposalCode.Unchanged ? " (already applied)" : " (the mirrored host value replaces the local one)"));
            return true;
        }

        // ---------------------------------------------------------------- host: the same original method on its own Location_Manager
        ProposalCode HostApply(byte slot, LocAlertRequest r)
        {
            var lm = Location(r.Location);
            if (lm == null) { _log.Warn("RECOGNITION " + r + " by P" + slot + " refused: no Location_Manager " + r.Location + " on the host"); return ProposalCode.Busy; }
            string key = RecognitionRules.LocationKeys[r.Location];
            int before = _get(key);
            try { _applying = true; (r.Op == RecognitionRules.OpSet ? _setAlert : _removeAlert).Invoke(lm, null); }
            catch (Exception ex) { _log.Error("RECOGNITION host original " + r + " failed", ex); return ProposalCode.Busy; }
            finally { _applying = false; }
            int after = _get(key); _hostApplied++;
            if (WorldKeyMirror.Instance != null) WorldKeyMirror.Instance.HostKeyChanged(key);
            _log.Info("RECOGNITION host ran the original " + r + " for P" + slot + ": " + key + " " + before + " -> " + after + (RecognitionRules.Alerted(after) ? " (posters / recognition active)" : ""));
            return ProposalCode.Accepted;
        }

        // ---------------------------------------------------------------- both: a shared alert that ended
        public void Update()
        {
            if (!_ok) return;
            double now = Time.realtimeSinceStartup; if (now < _nextPoll) return;
            _nextPoll = now + 0.5;
            var gm = Gm(); if (gm == null) return;
            for (int i = 0; i < RecognitionRules.LocationKeys.Length; i++)
            {
                int v; try { v = _get(RecognitionRules.LocationKeys[i]); } catch { continue; }
                int prev = _seen[i]; _seen[i] = v;
                if (prev == int.MinValue || !RecognitionRules.ClearsRecognition(prev, v)) continue;
                var ps = _gmPs(gm);
                if (ps == null || _gmLoc(gm) != i || !_psRecognized(ps)) continue;
                _psSetRecognized(ps, false); _cleared++;
                _log.Info("RECOGNITION shared alert of " + RecognitionRules.LocationKeys[i] + " ended (" + prev + " -> " + v + "): this player is no longer recognized (original RemoveOnePoster rule)");
            }
        }

        public string Stats
        {
            get
            {
                var a = NerPedestrians.Arm;
                return "RECOGNITION_STATS " + (_host ? "hostApplied " + _hostApplied + " replays " + (_world.Host != null ? _world.Host.LocAlerts.Replays : 0) : "proposed " + _proposed + " accepted " + _accepted + " refused " + _refused)
                    + " cleared " + _cleared + " alerts " + RecognitionRules.LocationKeys[0] + "=" + _seen[0] + " " + RecognitionRules.LocationKeys[1] + "=" + _seen[1]
                    + " | pedestrian slots " + a.Count + " rolls " + a.Rolls + " swaps " + a.Swaps;
            }
        }

        public void Dispose()
        {
            try { if (_h != null) _h.UnpatchSelf(); } catch { }
            if (_world.Host != null && _host) _world.Host.LocAlertHook = null;
            if (!_host) _world.ProposalResultHook20 = null;
            if (Instance == this) Instance = null;
        }
    }
}
