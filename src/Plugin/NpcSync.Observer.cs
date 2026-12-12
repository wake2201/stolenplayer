// W10.6: original AI.Update code the OBSERVER PC must run itself for its observed residents (execution plan R4 / R5a / R6).
// The observer executes only the presentation block IL_257c..IL_278c of AI.Update (NpcSync.UpdateTranspiler); three original
// pieces it needs sit in the skipped decision block:
//   R4 perception of THIS PC's player: the sensors are pulsed by AI.Update itself (RaySensor.SensorUpdateMode = Manual, Start
//      IL_01d4): hearing RangeSensor.Pulse every 0.25 s while isOnPossesionRange (IL_0091..IL_00c8), sight RaySensor.Pulse every
//      0.05 s while distance(AI, player) < PlayerScript.detectDistance (IL_01a3..IL_0201). Without the pulses the sensors never
//      call Player_Is_Seen / Player_In_Hear_Range (0.37.5: "events sent 2", "actors engaged 0" for a whole session). The pulse
//      fires the ORIGINAL sensor; its callbacks are refused by ObservedSkip and forwarded to the authority (MsgType 26) with this
//      PC's gate inputs (ActorRules.PackPerception).
//   R5a alert indicator: icon "!" / "?" (IL_000b..IL_008b, every 1 s: GameManager.exclamationIcon while Escape_Home ||
//      peace < 100 || HeardSomething || sees_player, else exclamationQuestion) and the colour (IL_205a..IL_2188: peace < 240 ->
//      sprite enabled while spotted && !outOfHouseAndDisabled, sprite + minimap colour Color32(204, peace + 15, 0, rgbA_color);
//      else sprite off, minimap Color32(255, 255, 255, rgbA_color)) - computed here from the streamed state. HeardSomething is
//      written together with checkItOut by every writer (HeardSoundAction IL_00e9 / IL_00f0, Update IL_34c1 / IL_34c8,
//      AllBoolsFalse) and the stream carries CheckItOut.
//   R6 knockdown: CrossFade(gasCollapseAnim) and the clip frozen at normalizedTime 0.8 (speed 0; speed 1 below) while
//      feel_asleep (IL_2f18..IL_2f8f). The observer cross-faded the clip at its default speed: it played through / wrapped and
//      the NPC stood up and fell again.
// Cost: per observed resident per frame two float timers and one distance; a sensor pulse only near this PC's player; the
// indicator is written only when its inputs change.
using System;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NpcSync
    {
        Func<object, object> _aiHearSensor, _aiRaySensor, _aiExcl, _aiMini, _psGm, _gmExIcon, _gmExQuestion; Func<object, string> _aiCollapse;
        Func<object, bool> _aiPoss, _aiPossRange, _aiSpotted, _psInvis; Func<object, float> _psDetect, _aiRgbA;
        Action<object, bool> _aiSetPoss, _aiSetPossRange, _psSetInvis; FieldInfo _miniColor; Action<object> _pulse;
        bool _obsOk, _exclOk;
        long _pulsesHear, _pulsesRay, _pulseFailed, _exclWrites, _knockFrozen;

        int InstallObserver(Type ai, Type ps)
        {
            var gm = AccessTools.TypeByName("GameManager"); var mini = AccessTools.TypeByName("bl_MiniMapItem");
            var sensor = AccessTools.TypeByName("SensorToolkit.Sensor");
            _aiHearSensor = Fast.Getter<object>(ai, "hearingSensor"); _aiRaySensor = Fast.Getter<object>(ai, "ray_sensor");
            _aiPoss = Fast.Getter<bool>(ai, "isOnPossesion"); _aiPossRange = Fast.Getter<bool>(ai, "isOnPossesionRange");
            _aiSetPoss = Fast.Setter<bool>(ai, "isOnPossesion"); _aiSetPossRange = Fast.Setter<bool>(ai, "isOnPossesionRange");
            _psDetect = Fast.Getter<float>(ps, "detectDistance"); _psInvis = Fast.Getter<bool>(ps, "isInvisible"); _psSetInvis = Fast.Setter<bool>(ps, "isInvisible");
            _pulse = sensor != null ? Fast.Call0(sensor, "Pulse") : null;   // virtual: RaySensor / RangeSensor override
            _obsOk = _aiHearSensor != null && _aiRaySensor != null && _aiPoss != null && _aiPossRange != null && _aiSetPoss != null && _aiSetPossRange != null
                && _psDetect != null && _psInvis != null && _psSetInvis != null && _pulse != null;
            if (!_obsOk) _log.Warn("NPCSYNC observer perception API incomplete (sensors / possession / detectDistance / Sensor.Pulse): observed NPCs do not perceive this PC's player");
            _aiExcl = Fast.Getter<object>(ai, "exclamation_sprite"); _aiMini = Fast.Getter<object>(ai, "minimapItem"); _aiSpotted = Fast.Getter<bool>(ai, "spotted");
            _aiRgbA = Fast.Getter<float>(ai, "rgbA_color"); _aiCollapse = Fast.Getter<string>(ai, "gasCollapseAnim");
            _psGm = Fast.Getter<object>(ps, "GM"); _gmExIcon = Fast.Getter<object>(gm, "exclamationIcon"); _gmExQuestion = Fast.Getter<object>(gm, "exclamationQuestion");
            _miniColor = mini != null ? AccessTools.Field(mini, "IconColor") : null;
            _exclOk = _aiExcl != null && _aiMini != null && _aiSpotted != null && _aiRgbA != null && _psGm != null && _gmExIcon != null && _gmExQuestion != null && _miniColor != null;
            if (!_exclOk) _log.Warn("NPCSYNC original alert indicator members incomplete: observed NPCs keep their last exclamation sprite");
            if (_aiCollapse == null) _log.Warn("NPCSYNC AI.gasCollapseAnim not found: knocked-out observed NPCs may replay their collapse");
            return (_obsOk ? 1 : 0) + (_exclOk ? 1 : 0);
        }

        // Gate inputs of the original Player_Is_Seen on THIS PC for a forwarded perception event (R4).
        float LocalPerception(object ai)
        {
            if (!_obsOk) return 0f;
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null;
            try { return ActorRules.PackPerception(_aiPoss(ai), _aiPossRange(ai), ps != null && _psInvis(ps)); } catch { return 0f; }
        }

        // ---- per frame on the observer (after the stream pose) ----
        void ObserverFrame(float dt)
        {
            Vector3 me = Vector3.zero; float detect = 0f; bool pulse = false; object gmObj = null;
            if (_obsOk)
            {
                var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) as Component : null;
                if (ps != null) { me = ps.transform.position; detect = _psDetect(ps); pulse = !DeathSync.LocalDown; gmObj = _psGm(ps); }
            }
            foreach (var n in _npcs)
            {
                if (!n.Observed || n.Ped || n.Ai == null) continue;
                var o = n.Ai;
                if (pulse)
                {
                    try
                    {
                        if (ActorRules.PulseRay(Vector3.Distance(n.T.position, me), detect, ref n.RayT, dt)) { var s = _aiRaySensor(o); if (s != null) { _pulse(s); _pulsesRay++; } }
                        if (ActorRules.PulseHearing(_aiPossRange(o), ref n.HearT, dt)) { var s = _aiHearSensor(o); if (s != null) { _pulse(s); _pulsesHear++; } }
                    }
                    catch (Exception ex) { if (_pulseFailed++ < 3) _log.Warn("NPCSYNC observer sensor pulse failed on '" + o.name + "': " + ex.Message); }
                }
                if (n.HasTarget) { Knockdown(n); if (_exclOk && gmObj != null) Indicator(n, gmObj); }
            }
        }

        // R6: original IL_2f40..IL_2f8f on the observer's own clip state.
        void Knockdown(N n)
        {
            if (_aiCollapse == null || n.Anim == null || !n.Rx.Has(NpcState.Asleep)) return;
            if (n.Collapse == null) { try { n.Collapse = _aiCollapse(n.Ai) ?? ""; } catch { n.Collapse = ""; } }
            if (n.Collapse.Length == 0) return;
            var st = n.Anim[n.Collapse]; if (st == null || !st.enabled) return;
            float sp = NpcPresentationRules.CollapseSpeed(st.normalizedTime);
            if (st.speed != sp) { st.speed = sp; if (sp == 0f) _knockFrozen++; }
        }

        // R5a: original icon + colour from the streamed state (written only on change).
        void Indicator(N n, object gm)
        {
            var o = n.Ai; bool spotted;
            try { spotted = _aiSpotted(o); } catch { return; }
            bool outDis = n.HasBeh && n.Beh.Has(NpcBehaviour.OutDisabled);
            int key = NpcPresentationRules.IndicatorKey(n.Rx.Peace, n.Rx.Flags, spotted, outDis);
            if (key == n.IndicatorKey) return;
            n.IndicatorKey = key;
            var sr = _aiExcl(o) as SpriteRenderer; var mini = _aiMini(o);
            byte a = (byte)_aiRgbA(o);
            var ind = NpcPresentationRules.Indicator(n.Rx.Peace, n.Rx.Has(NpcState.EscapeHome), n.Rx.Has(NpcState.SeesPlayer), n.Rx.Has(NpcState.CheckItOut), spotted, outDis);
            if (sr != null)
            {
                var icon = (ind.Alert ? _gmExIcon(gm) : _gmExQuestion(gm)) as Sprite; if (icon != null && sr.sprite != icon) sr.sprite = icon;
                sr.enabled = ind.SpriteOn;
                if (ind.Colored) sr.color = new Color32(204, ind.Green, 0, a);
            }
            if (mini != null) _miniColor.SetValue(mini, (Color)(ind.Colored ? new Color32(204, ind.Green, 0, a) : new Color32(255, 255, 255, a)));
            _exclWrites++;
        }

        string ObserverStats { get { return "observer pulses ray " + _pulsesRay + " hear " + _pulsesHear + " failed " + _pulseFailed + " indicatorWrites " + _exclWrites + " knockdownFrozen " + _knockFrozen; } }
    }
}
