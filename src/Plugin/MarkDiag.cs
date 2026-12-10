// W10 phase 2: resident discovery / marking diagnostics (the 0.36.6 report "residents can no longer be discovered or marked"
// had no reproducible cause offline: no AI.DiscoverHabit ran in that session). Only when the local player presses the
// ORIGINAL "mark_npc" action (Rewired, the same button PlayerScript.Update reads at IL_3fc7), this evaluates the original
// gates of that branch (PlayerScript.Update IL_3dbe..IL_3fee) in the original order and logs ONE line: which gate failed, or
// that the original discovery ran (KnowledgeSync counts the AI.DiscoverHabit postfix). Nothing is changed: marking, spotting,
// planning and their UI stay the original per-player code. Rate limit: one line per 2 s, counters in MARK_STATS.
// Cost: one Rewired GetButtonDown per frame while a player exists; the gate check (one Physics.Raycast) only on a press.
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class MarkDiag
    {
        readonly InstanceLog _log; readonly WorldSync _world;
        Func<object, object> _gmPs, _psRewired, _psDrone, _psPmb, _psEnterWin, _psRadial, _psPrompts, _psPick, _gmStory, _smScript, _psCam;
        Func<object, bool> _droneOn, _psCall, _psKeyfob, _psMarking, _pickOn, _blockHabit, _aiAsleep;
        Func<object, float> _psNotice; Func<object, LayerMask> _psMask; Func<object, bool> _radialActive;
        Func<object, string, bool> _buttonDown; Type _aiT;
        bool _ok; double _nextLog; long _presses, _discovered, _blocked; string _lastGate;
        int _pendingFrame = -1; long _discBefore; string _pendingWhat;

        public MarkDiag(InstanceLog log, WorldSync world)
        {
            _log = log; _world = world;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); _aiT = AccessTools.TypeByName("AI");
                var rp = AccessTools.TypeByName("Rewired.Player"); var dm = AccessTools.TypeByName("DroneManager"); var pk = AccessTools.TypeByName("Pickpocket_Manager");
                var sm = AccessTools.TypeByName("StoryManager"); var ss = AccessTools.TypeByName("StoryScript"); var rm = AccessTools.TypeByName("UltimateRadialMenu");
                _gmPs = Fast.Getter<object>(gm, "PS"); _psRewired = Fast.Getter<object>(ps, "rewiredPlayer"); _buttonDown = Fast.Func<string, bool>(rp, "GetButtonDown");
                _psDrone = Fast.Getter<object>(ps, "droneManager"); _droneOn = Fast.Getter<bool>(dm, "activated"); _psPmb = Fast.Getter<object>(ps, "PMB");
                _psCall = Fast.Getter<bool>(ps, "callIncoming"); _psKeyfob = Fast.Getter<bool>(ps, "isKeyfob"); _psEnterWin = Fast.Getter<object>(ps, "EnterWindowInfo");
                _psRadial = Fast.Getter<object>(ps, "radial_menu"); _radialActive = Fast.Prop<bool>(rm, "RadialMenuActive"); _psPrompts = Fast.Getter<object>(ps, "alphaInteractPrompts");
                _psCam = Fast.Getter<object>(ps, "cam"); _psNotice = Fast.Getter<float>(ps, "noticeDist"); _psMask = Fast.Getter<LayerMask>(ps, "SpotNPCMaskActual");
                _psPick = Fast.Getter<object>(ps, "pickpocket_Manager"); _pickOn = Fast.Getter<bool>(pk, "isOn"); _psMarking = Fast.Getter<bool>(ps, "markingSkill");
                _gmStory = Fast.Getter<object>(gm, "story_manager"); _smScript = Fast.Getter<object>(sm, "currentStoryScript"); _blockHabit = Fast.Getter<bool>(ss, "block_habit_learning");
                _aiAsleep = Fast.Getter<bool>(_aiT, "feel_asleep");
                _ok = _gmPs != null && _psRewired != null && _buttonDown != null && _psCam != null && _psNotice != null && _psMask != null && _psMarking != null;
                _log.Info(_ok ? "MARK diagnostics ready (original mark_npc gates logged on a press; marking / planning stay the original per-player code)" : "MARK diagnostics unavailable (original fields not found)");
            }
            catch (Exception ex) { _ok = false; _log.Warn("MARK diagnostics init failed (" + ex.Message + ")"); }
        }

        public void Update()
        {
            if (!_ok) return;
            var gm = _world.GameManagerObject; if (gm == null) return;
            var ps = _gmPs(gm); if (ps == null || !(ps is UnityEngine.Object) || !(UnityEngine.Object)ps) return;
            // W10.1 (0.37.0 QA: markingSkill=false on both PCs was only visible at a refused press): the original gate state
            // (PlayerScript.markingSkill, set by Inventory.CheckSkills from the learned "marking_skill") logged at every change.
            bool mk = _psMarking(ps);
            if (_marking != (mk ? 1 : 0)) { _marking = mk ? 1 : 0; _log.Info("MARK marking skill " + (mk ? "LEARNED: NPC marking (Mark NPC prompt) available on this PC" : "not learned on this PC (original Skill_Manager \"marking_skill\"; buy it on the skill page - shared with the other player)")); }
            if (_pendingFrame >= 0 && Time.frameCount > _pendingFrame)
            {
                bool ran = KnowledgeSync.DiscoverCalls > _discBefore;
                if (ran) _discovered++; else _blocked++;
                Report(ran ? "original AI.DiscoverHabit ran (" + _pendingWhat + ")" : "pressed but no discovery: " + _pendingWhat);
                _pendingFrame = -1;
            }
            var rw = _psRewired(ps); if (rw == null) return;
            bool down; try { down = _buttonDown(rw, "mark_npc"); } catch { return; }
            if (!down) return;
            _presses++;
            _discBefore = KnowledgeSync.DiscoverCalls;
            _pendingWhat = Gates(gm, ps);
            _pendingFrame = Time.frameCount;
        }

        void Report(string what)
        {
            _lastGate = what;
            double now = Time.realtimeSinceStartup;
            if (now < _nextLog) return;
            _nextLog = now + 2.0;
            _log.Info("MARK " + what);
        }

        // The original gates in IL order; the first failing one is named.
        string Gates(object gm, object ps)
        {
            try
            {
                var drone = _psDrone(ps); if (drone != null && _droneOn != null && _droneOn(drone)) return "gate: drone active (IL_3dc4, drone ray branch)";
                var pmb = _psPmb(ps) as Behaviour; if (pmb != null && !pmb.enabled) return "gate: PlayerMotorBehavior disabled (IL_3dd4)";
                if (_psCall != null && _psCall(ps)) return "gate: phone call incoming (IL_3ddf)";
                if (_psKeyfob != null && _psKeyfob(ps)) return "gate: keyfob in hand (IL_3de7)";
                var win = _psEnterWin(ps) as GameObject; if (win != null && win.activeInHierarchy) return "gate: EnterWindowInfo shown (IL_3def)";
                var rad = _psRadial(ps); if (rad != null && _radialActive != null && _radialActive(rad)) return "gate: radial menu open (IL_3dfc)";
                if (Time.timeScale <= 0f) return "gate: timeScale 0 (IL_3e08)";
                var cg = _psPrompts(ps) as CanvasGroup; if (cg != null && cg.alpha >= 0.2f) return "gate: interaction prompt visible, alpha " + cg.alpha.ToString("0.00") + " >= 0.2 (IL_3e1a)";
                var cam = _psCam(ps) as Transform; if (cam == null) return "gate: no player camera";
                RaycastHit hit;
                if (!Physics.Raycast(cam.position, cam.TransformDirection(Vector3.forward), out hit, _psNotice(ps), _psMask(ps))) return "gate: ray hit nothing within " + _psNotice(ps).ToString("0") + " m (SpotNPCMaskActual)";
                var t = hit.transform;
                var pick = _psPick(ps); if (pick != null && _pickOn != null && _pickOn(pick)) return "gate: pickpocketing active (IL_3ed9)";
                if (!t.CompareTag("NPC")) return "gate: ray hit '" + t.name + "' tag " + t.tag + " layer " + t.gameObject.layer + " (not an NPC) at " + hit.distance.ToString("0.0") + " m";
                var ai = t.GetComponent(_aiT); if (ai == null) return "gate: NPC '" + t.name + "' has no AI component";
                if (!_psMarking(ps)) return "gate: marking skill not learned (PlayerScript.markingSkill false, Inventory.CheckSkills)";
                var sm = _gmStory != null ? _gmStory(gm) : null; var sc = sm != null && _smScript != null ? _smScript(sm) : null;
                if (sc != null && _blockHabit != null && _blockHabit(sc)) return "gate: story script blocks habit learning (block_habit_learning)";
                if (_aiAsleep != null && _aiAsleep(ai)) return "gate: resident '" + t.name + "' knocked out (feel_asleep)";
                return "resident '" + t.name + "' at " + hit.distance.ToString("0.0") + " m, all gates open";
            }
            catch (Exception ex) { return "gate check failed (" + ex.Message + ")"; }
        }

        int _marking = -1;
        public string Stats { get { return "MARK_STATS markingSkill " + (_marking == 1) + " presses " + _presses + " discovered " + _discovered + " blocked " + _blocked + (_lastGate != null ? " last '" + _lastGate + "'" : ""); } }
    }
}
