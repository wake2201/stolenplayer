// W11.2 (T1 + T2, phase 4) multi-player perception for the NER kinds whose original AI binds ONE PlayerScript and perceives
// through SensorToolkit callbacks: pedestrians (SidewalkAI.IsSeen / IsNotSeen: RaySensor `sensor`), officers
// (PolicemanAI.Player_Is_Seen / Player_Lost: RaySensor `sensor`, Player_In_Hear_Range / Player_Out_Hear_Range: Sensor_Range
// `rangeSensor`), police cars (CopCar.PlayerIsSeen / PlayerLost). These sensors pulse by themselves (no Sensor.Pulse call in
// SidewalkAI / CopCar; PolicemanAI pulses only trackerSensor IL_03d0 and sensorChase IL_05f4) and detect only THAT PC's player.
//   Observing PC (copy of the other PC's NPC, decision code gated): a callback of the copy's sensor = this PC's player perceived ->
//     NerAction (Seen / Lost / InHear / OutHear + this PC's perception flags) to the simulating PC. 0.38.1 refused it silently.
//   Simulating PC: every stimulus of either player is recorded (NerTargets); the original callback runs for the selected target -
//     own sensor callbacks while this PC's player is the target, the other PC's actions in the remote context (NerContext:
//     `player` = avatar, PS.transform -> avatar, PlayerScript inputs from the snapshot / flags, player-side calls ->
//     consequences). Update runs in the remote context while the target is the other player. A callback of this PC's own sensor
//     fired INSIDE a remote context (manual pulses of Update: sensorChase / trackerSensor) is about this PC's player, not the
//     target: refused (the target's own PC reports its sight). Police: a pursued / illegal player ranks above an innocent one
//     (SeenIllegal class), so units of either pursuit keep chasing the pursued players.
using System;
using System.Collections.Generic;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NerActors
    {
        internal sealed class Binding
        {
            public string Name;
            public Func<object, GameObject> GetPlayer; public Action<object, GameObject> SetPlayer;   // optional (SidewalkAI has none)
            public Func<object, bool> Busy;
            public Action<object> Seen, Lost, InHear, OutHear;
            public string[] SeenNames, LostNames, InHearNames, OutHearNames;
            public bool Police;
            public Func<bool> OwnBlocked;   // this PC's player is no target (police: its arrest is pending)
        }

        sealed class Eng { public NerEntity E; public readonly NerTargets T = new NerTargets(); public readonly byte[] Perc = new byte[NerTargets.Slots]; }

        readonly NerWorld W; readonly Binding B;
        readonly Dictionary<int, Eng> _eng = new Dictionary<int, Eng>();
        readonly Dictionary<long, double> _sentAt = new Dictionary<long, double>();
        readonly List<int> _drop = new List<int>(4);
        static bool _applying;
        double _nextPoll, _playersAt = -1; bool _mateOk, _ownOk, _matePursued, _ownPursued; Vector3 _matePos, _ownPos;
        long _forwarded, _recorded, _applied, _ownRefused, _ctxRefused, _switches, _engaged, _released, _ctxRuns, _ctxFailed, _retriggers;
        public const double PollSeconds = 0.1, RepeatSeconds = 0.25;

        internal NerActors(NerWorld w, Binding b) { W = w; B = b; }

        static double Now { get { return Time.realtimeSinceStartup; } }

        internal NerActionKind? KindOf(string method)
        {
            if (Has(B.SeenNames, method)) return NerActionKind.Seen; if (Has(B.LostNames, method)) return NerActionKind.Lost;
            if (Has(B.InHearNames, method)) return NerActionKind.InHear; if (Has(B.OutHearNames, method)) return NerActionKind.OutHear;
            return null;
        }
        static bool Has(string[] a, string m) { if (a == null) return false; foreach (var s in a) if (s == m) return true; return false; }

        // ---- observing PC: the copy perceived this PC's player ----
        internal void Forward(NerEntity e, string method)
        {
            var k = KindOf(method); if (k == null || e == null || !e.HasState || !W.Live) return;
            double now = Now; long key = ((long)e.Iid << 8) | (byte)k.Value; double at;
            if (_sentAt.TryGetValue(key, out at) && now - at < RepeatSeconds) return;   // sensor repeats
            if (_sentAt.Count > 512) _sentAt.Clear(); _sentAt[key] = now;
            var ps = NerContext.LocalPs(W) as Component; var p = ps != null ? ps.transform.position : Vector3.zero;
            W.SendAction(e, k.Value, 0, 0f, p, NerContext.LocalFlags(W)); _forwarded++;
        }

        // ---- simulating PC: a callback of THIS PC's own sensor ----
        internal bool OwnCallback(NerEntity e, string method)
        {
            if (_applying || e == null || !W.Live) return true;
            var k = KindOf(method);
            if (NerContext.Depth > 0 && NerContext.Actor != W.Me) { _ctxRefused++; return false; }   // pulsed inside the remote context: about this PC's player
            if (k == null) return true;
            double now = Now; Eng g;
            if (!_eng.TryGetValue(e.Iid, out g))
            {
                if (k.Value != NerActionKind.Seen && k.Value != NerActionKind.InHear) return true;
                g = new Eng { E = e }; _eng[e.Iid] = g;
            }
            byte me = W.Me;
            Record(g, me, k.Value, NerContext.LocalFlags(W), now);
            byte prev = g.T.Target, sel = Select(g, now);
            if (sel != prev) Switched(g, prev, sel, "own sensor " + k.Value, false);
            if (sel == me || sel == 0) return true;
            _ownRefused++;
            return false;
        }

        // ---- simulating PC: the other PC's perception ----
        internal void OnAction(NerEntity e, NerAction a)
        {
            double now = Now; Eng g;
            if (!_eng.TryGetValue(e.Iid, out g))
            {
                if (a.Kind != NerActionKind.Seen && a.Kind != NerActionKind.InHear) return;
                g = new Eng { E = e }; _eng[e.Iid] = g;
            }
            Record(g, a.Sender, a.Kind, a.Flags, now);
            byte prev = g.T.Target, sel = Select(g, now);
            if (sel != a.Sender) { _recorded++; if (sel != prev) Switched(g, prev, sel, "P" + a.Sender + " " + a.Kind, true); return; }
            if (sel != prev) Switched(g, prev, sel, "P" + a.Sender + " " + a.Kind + " on that player's PC", false);
            Run(g, a.Sender, CallOf(a.Kind));
        }

        Action<object> CallOf(NerActionKind k)
        {
            switch (k) { case NerActionKind.Seen: return B.Seen; case NerActionKind.Lost: return B.Lost; case NerActionKind.InHear: return B.InHear; case NerActionKind.OutHear: return B.OutHear; }
            return null;
        }

        void Run(Eng g, byte p, Action<object> call)
        {
            if (call == null) return;
            bool ctx = p != W.Me;
            if (ctx && !NerContext.Enter(W, g.E, p, g.Perc[p], B.GetPlayer, B.SetPlayer)) { _ctxFailed++; return; }
            _applying = true;
            try { call(g.E.Native); _applied++; }
            catch (Exception ex) { W.Log.Warn("NPCACTOR " + B.Name + " callback for P" + p + " failed (" + ex.Message + ")"); }
            finally { _applying = false; if (ctx) NerContext.Exit(W); }
        }

        void Record(Eng g, byte p, NerActionKind k, byte flags, double now)
        {
            bool illegal = NerPerception.Has(flags, NerPerception.Illegal) || (B.Police && Pursued(p));
            switch (k)
            {
                case NerActionKind.Seen: g.T.Seen(p, illegal, now); g.Perc[p] = flags; break;
                case NerActionKind.Lost: g.T.Lost(p, now); break;
                case NerActionKind.InHear: g.T.InHear(p); g.Perc[p] = flags; break;
                case NerActionKind.OutHear: g.T.OutHear(p); break;
            }
        }

        bool Pursued(byte p) { Players(false); return p == W.Me ? _ownPursued : _matePursued; }

        void Players(bool force)
        {
            double now = Now;
            if (!force && now - _playersAt <= PollSeconds && now >= _playersAt) return;
            _playersAt = now;
            var ps = NerContext.LocalPs(W) as Component;
            bool blocked = false; if (B.OwnBlocked != null) { try { blocked = B.OwnBlocked(); } catch { } }
            _ownOk = ps != null && !DeathSync.LocalDown && !blocked; if (ps != null) _ownPos = ps.transform.position; _ownPursued = NerContext.LocalPursued(W);
            var tv = W.Players.Teammate(); var av = W.Players.AvatarTransform;
            _mateOk = tv.Connected && tv.HasData && !tv.Down && av != null && W.TeammateHere; if (_mateOk) _matePos = av.position; _matePursued = tv.Pursued;
        }

        byte Select(Eng g, double now)
        {
            Players(false);
            var pos = g.E.T.position; byte me = W.Me, other = W.Other;
            g.T.SetAvailable(me, _ownOk); if (_ownOk) g.T.SetDistance(me, Vector3.Distance(pos, _ownPos));
            if (other != me) { g.T.SetAvailable(other, _mateOk); if (_mateOk) g.T.SetDistance(other, Vector3.Distance(pos, _matePos)); }
            bool busy = false; if (B.Busy != null) { try { busy = B.Busy(g.E.Native); } catch { } }
            return g.T.Select(now, busy);
        }

        void Switched(Eng g, byte prev, byte sel, string why, bool retrigger)
        {
            double now = Now; byte me = W.Me;
            if (prev != 0 && prev != me && !g.T.Available(prev)) { g.T.Forget(prev); if (B.Lost != null && W.Players.AvatarTransform != null) Run(g, prev, B.Lost); }
            if (prev != 0 && sel != 0) _switches++; else if (prev == 0) _engaged++;
            if (prev != me || sel != me)
                W.Log.Info("NPCACTOR " + B.Name + " '" + g.E.Native.name + "' target " + (prev == 0 ? "-" : "P" + prev) + " -> " + (sel == 0 ? "-" : "P" + sel) + " (" + why + "; threat "
                    + (prev == 0 ? "-" : g.T.Threat(prev, now).ToString()) + " / " + (sel == 0 ? "-" : g.T.Threat(sel, now).ToString()) + ")");
            if (retrigger && sel != 0)
            {
                var call = g.T.InSight(sel) ? B.Seen : (g.T.Threat(sel, now) == NerThreat.InHear ? B.InHear : null);
                if (call != null) { Run(g, sel, call); _retriggers++; }
            }
        }

        // ---- simulating PC: Update in the target's context ----
        internal bool UpdateEnter(NerEntity e)
        {
            if (_eng.Count == 0 || e == null || NerContext.Depth > 0) return false;
            Eng g; if (!_eng.TryGetValue(e.Iid, out g)) return false;
            byte t = g.T.Target; if (t == 0 || t == W.Me) return false;
            if (!NerContext.Enter(W, e, t, g.Perc[t], B.GetPlayer, B.SetPlayer)) { _ctxFailed++; return false; }
            _ctxRuns++; return true;
        }
        internal void UpdateExit() { NerContext.Exit(W); }

        internal byte Target(NerEntity e) { Eng g; return e != null && _eng.TryGetValue(e.Iid, out g) ? g.T.Target : (byte)0; }

        internal void Poll(double now)
        {
            if (_eng.Count == 0 || now < _nextPoll) return;
            _nextPoll = now + PollSeconds;
            Players(true);
            _drop.Clear();
            foreach (var kv in _eng)
            {
                var g = kv.Value;
                if (g.E == null || !g.E.Alive || !g.E.Local || g.E.Native == null) { _drop.Add(kv.Key); continue; }
                byte prev = g.T.Target, sel = Select(g, now);
                if (sel != prev) Switched(g, prev, sel, prev != 0 && !g.T.Available(prev) ? "P" + prev + " gone / down / left the region" : "threat expired or higher threat", true);
                if (sel == 0 && !g.T.Any(now)) { _drop.Add(kv.Key); _released++; }
            }
            foreach (var k in _drop) _eng.Remove(k);
        }

        internal void Forget(NerEntity e) { if (e != null) _eng.Remove(e.Iid); }

        internal void Clear() { _eng.Clear(); _sentAt.Clear(); }

        internal string Stats
        {
            get
            {
                return "targets " + _eng.Count + " (engaged " + _engaged + " / switches " + _switches + " / released " + _released + ") forwarded " + _forwarded + " applied " + _applied + " recordedOnly " + _recorded
                    + " reapplied " + _retriggers + " ownSensorRecordedOnly " + _ownRefused + " ownSensorInRemoteContext " + _ctxRefused + " ctxRuns " + _ctxRuns + " ctxFailed " + _ctxFailed;
            }
        }
    }
}
