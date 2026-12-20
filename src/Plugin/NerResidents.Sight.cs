// NPCVIS (0.1.0-alpha.5, protocol 70): native visual perception parity of both players for residents (original AI).
// Investigation (1.27c IL, docs/milestones/NPCVIS_EXECUTION_PLAN.md, logs 20261220-183525 host / -183603 client):
//   The sight sensor AI.ray_sensor (SensorToolkit RaySensor) is pulsed at AI.Update IL_01a3..IL_0201 and only sees along the direction
//   its LookAt component AI.ray_look_at turns it. AI.Update aims it every frame for the LOCAL player (IL_0fe3..IL_1391): playerAbove /
//   playerBelow once per second (IL_101d..IL_10c1), then ray_look_at.ToLook = PS.transform + enabled while the player is inside
//   +-angleToPlayer1 of the NPC's forward and not above (IL_11c7..IL_1301; associateClose: PS.codenameAI, IL_1306..IL_138c).
//   1. An observing PC skips AI.Update (observed transpiler) but pulses the ray itself (NerPerception.PulseRay). alpha.4 never aimed
//      it: the client log shows 1880 ray pulses and 0 forwarded Seen (refreshSight 0), the host saw P2 only as InHear. Residents
//      walked to Player 2's heard position and stood there (no sight contact), the police call came from the slower hearing path.
//      -> ObserverSight runs the original aim rule for THIS PC's player on the observed AI (same fields, same LookAt component).
//   2. playerAbove / playerBelow (Player_Is_Seen gates IL_0047..IL_0055) were never computed on the observer and were shared on the
//      simulator: Player 2's Player_Is_Seen ran with whatever player was measured last. -> the observer computes its player's values
//      (original rule) and sends them with the Seen (NerAction.Arg, NerSight); the simulator keeps them per player (Eng.Vert) and
//      swaps them with the remote context like the possession gates; the original recomputation inside a context is kept per player.
//   3. Inside the remote context AI.Update aims the simulating PC's ray at the remote avatar (IL_12da, redirected by the PS transform
//      transpiler). That sensor only ever reports THIS PC's player, so while Player 2 was the target Player 1 left the ray. ->
//      after a context run the simulator re-aims its own ray with the original rule for its own player (AimOwn).
// No angle, distance, timer or reaction is invented: the original fields of the NPC and the original rule on the PC of each player.
using System;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerResidents
    {
        Func<object, object> _rayLook, _psCodename; Func<object, int> _fovHalf; Func<object, bool> _assocClose, _working;
        Func<object, Transform> _lookGet; Action<object, Transform> _lookSet;
        bool _sightOk; bool _savAbove, _savBelow, _vertSwapped; object _vertNpc; Eng _vertEng; byte _vertActor;
        long _aimOn, _aimOff, _aimTargets, _vertWrites, _ownReaims, _seenVert, _ctxVertKnown, _ctxVertMeasured;

        void InstallSight(Type ai, Type ps)
        {
            var f = AccessTools.Field(ai, "ray_look_at"); var look = f != null ? f.FieldType : null;
            _rayLook = Fast.Getter<object>(ai, "ray_look_at");
            _lookGet = look != null ? Fast.Getter<Transform>(look, "ToLook") : null; _lookSet = look != null ? Fast.Setter<Transform>(look, "ToLook") : null;
            _fovHalf = Fast.Getter<int>(ai, "angleToPlayer1"); _assocClose = Fast.Getter<bool>(ai, "associateClose"); _working = Fast.Getter<bool>(ai, "isWorking");
            _psCodename = Fast.Getter<object>(ps, "codenameAI");
            _sightOk = _parityOk && look != null && typeof(Behaviour).IsAssignableFrom(look) && _rayLook != null && _lookGet != null && _lookSet != null
                && _fovHalf != null && _assocClose != null && _working != null && _psCodename != null && _lodOff != null;
        }

        string SightFeatures { get { return _sightOk ? "on" : "off"; } }
        string SightStats
        {
            get
            {
                return " | sight " + SightFeatures + " aimOn " + _aimOn + " aimOff " + _aimOff + " aimTargets " + _aimTargets + " vertWrites " + _vertWrites + " ownReaims " + _ownReaims
                    + " seenVert " + _seenVert + " ctxVert known " + _ctxVertKnown + " measured " + _ctxVertMeasured + " | timeline " + NpcVis.Stats;
            }
        }

        // The original aim IL_11c7..IL_138c for one PlayerScript (the native player of this PC): written on change only.
        void Aim(object o, Transform npc, Component ps)
        {
            var look = _rayLook(o) as Behaviour; if (look == null) return;
            Transform target; Vector3 at;
            if (!_assocClose(o)) { var pl = _aiPlayer(o); if (pl == null) return; at = pl.transform.position; target = ps.transform; }   // IL_11d2 AI.player, IL_12d5 PS.transform
            else { var cn = _psCodename(ps) as Component; if (cn == null) return; target = cn.transform; at = target.position; }         // IL_1306..IL_1372
            bool on = NerSight.Aim(Vector3.Angle(at - npc.position, npc.forward), _fovHalf(o), _aboveGet(o));
            if (on && !ReferenceEquals(_lookGet(look), target)) { _lookSet(look, target); _aimTargets++; }
            if (look.enabled != on) { look.enabled = on; if (on) _aimOn++; else _aimOff++; }
        }

        // Observer: AI.Update IL_0001..IL_0008 (isWorking), IL_0fda..IL_0fe2 (disabledOnDistance = this PC's LOD, Visibility),
        // IL_101d..IL_10c1 (above / below of this PC's player), then the aim. Present() calls it after the original ray pulse.
        void ObserverSight(NerEntity e, X x, object o, float dt)
        {
            if (!_sightOk) return;
            var ps = _psObj as Component; if (ps == null) return;
            try
            {
                if (!_working(o) || _lodOff(o)) return;
                var npc = e.T;
                if (NerSight.AboveDue(ref x.AboveT, dt))
                {
                    float ny = npc.position.y, mb = _minBelow(o), py = ps.transform.position.y;
                    bool a = NerParity.Above(py, ny, mb), b = NerParity.Below(py, ny, mb);
                    if (a != _aboveGet(o) || b != _belowGet(o)) { _aboveSet(o, a); _belowSet(o, b); _vertWrites++; }
                }
                Aim(o, npc, ps);
            }
            catch (Exception ex) { if (_pulseFailed++ < 3) W.Log.Warn("NPCVIS observer sight aim failed on '" + ((Component)o).name + "': " + ex.Message); }
        }

        // Simulator, after AI.Update ran in the remote context: this PC's own ray serves this PC's player only - the original aim for it.
        void AimOwn(object ai)
        {
            if (!_sightOk || NerContext.Depth > 0) return;
            var ps = _psObj as Component; var c = ai as Component; if (ps == null || c == null) return;
            try { if (!_working(ai) || _lodOff(ai)) return; Aim(ai, c.transform, ps); _ownReaims++; } catch { }
        }

        // Per-player playerAbove / playerBelow with the remote context (Player_Is_Seen IL_0047..IL_0055, hearing block, IL_12c7).
        void SwapVert(object npc, Eng e, byte actor, Transform avatar)
        {
            _vertSwapped = false; if (!_sightOk || npc == null || e == null || actor == 0 || actor >= NerTargets.Slots) return;
            try
            {
                _savAbove = _aboveGet(npc); _savBelow = _belowGet(npc);
                int v = e.Vert[actor];
                if (!NerSight.Known(v) && avatar != null)
                {   // nothing reported yet: the original rule on the avatar position this PC shows
                    float ny = ((Component)npc).transform.position.y, mb = _minBelow(npc), py = avatar.position.y;
                    v = NerSight.VertArg(NerParity.Above(py, ny, mb), NerParity.Below(py, ny, mb)); _ctxVertMeasured++;
                }
                else if (NerSight.Known(v)) _ctxVertKnown++;
                _aboveSet(npc, NerSight.Above(v)); _belowSet(npc, NerSight.Below(v));
                _vertNpc = npc; _vertEng = e; _vertActor = actor; _vertSwapped = true;
            }
            catch { }
        }

        void RestoreVert()
        {
            if (!_vertSwapped) return; _vertSwapped = false;
            var npc = _vertNpc; var e = _vertEng; byte actor = _vertActor; _vertNpc = null; _vertEng = null; _vertActor = 0;
            try
            {
                if (e != null && actor > 0 && actor < NerTargets.Slots) e.Vert[actor] = (byte)NerSight.VertArg(_aboveGet(npc), _belowGet(npc));   // an original recomputation inside the context
                _aboveSet(npc, _savAbove); _belowSet(npc, _savBelow);
            }
            catch { }
        }

        // Observer: the original vertical gates of this PC's player for a forwarded Seen.
        int SeenArg(object ai) { if (!_sightOk) return 0; try { return NerSight.VertArg(_aboveGet(ai), _belowGet(ai)); } catch { return 0; } }
    }

    // NPCVIS timestamped reaction timeline (log only, bounded by NerTimeline): stable NPC key, player, life, region authority.
    internal static class NpcVis
    {
        static readonly NerTimeline T = new NerTimeline();
        static ulong _lastCall; static string _lastName; static double _lastCallAt = -100;
        static double Now { get { return Time.realtimeSinceStartup; } }

        internal static string Stats { get { return "lines " + T.Lines + " suppressed " + T.Suppressed; } }
        internal static void Reset() { T.Clear(); }

        internal static void Mark(ulong key, string name, byte player, ushort life, NerVisStage stage, string detail)
        {
            if (key == 0 || player == 0) return;
            double now = Now, since;
            if (!T.Mark(key, player, life, stage, now, out since)) return;
            var w = NerWorld.Instance;
            string auth = w == null ? "no NER" : Regions.Name(w.Region) + " " + w.Role + " epoch " + w.LeaseEpoch + " (this PC P" + w.Me + ")";
            if (w == null) return;
            w.Log.Info("NPCVIS t=" + now.ToString("0.00") + " " + stage + " '" + name + "' " + NerKinds.KindOf(key) + ":" + NerKinds.IdOf(key).ToString("X8") + " P" + player + " life " + life
                + " | " + auth + " | +" + since.ToString("0.00") + " s after the first contact" + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }

        // a call executed / received for this PC's player: the pursuit that opens next belongs to it
        internal static void Call(ulong key, string name, byte player, ushort life, NerVisStage stage, string detail)
        {
            Mark(key, name, player, life, stage, detail);
            var w = NerWorld.Instance; if (w != null && player == w.Me) { _lastCall = key; _lastName = name; _lastCallAt = Now; }
        }

        internal static void Pursuit(byte player, ushort life, string detail)
        {
            if (_lastCall == 0 || Now - _lastCallAt > 15.0) return;
            Mark(_lastCall, _lastName, player, life, NerVisStage.Pursuit, detail);
            _lastCall = 0;
        }
    }
}
