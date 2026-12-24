// 0.1.3 - the original "hellneighbour" page of the computer follows the SHARED level and the SHARED mission keys on both PCs.
//
// Original (1.27c IL): Mission_UI_Object.OnEnable switches its own row off (gameObject.SetActive(false)) when currentLvl <
// required_level (IL_0119..IL_01ee) or the key is 2 (IL_01be..IL_01ed), and nothing ever switches it on again: only a new MainScene
// brings it back. Alone that is invisible, because a level is earned outside the hideout and travel reloads MainScene. With shared XP
// the level arrives while the page was already open: job 103 (level 3) stayed hidden on Player 2, the host still saw and accepted it.
//
// Here: once per second the wanted row state (hidden / offer / accepted) is compared with the row; a difference sets the row's own
// active flag or runs its original OnEnable. No list, no text and no mission is created; rows that are off in the scene stay off.
// Tutorial_PC (story6) locks the page buttons until its own steps are done. When the other player finishes story6 first the original
// has no unlock for this PC: the original Check / OnEnable (which end the tutorial outside story6) run and the buttons are released.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using TS2MP.Shared;

namespace TS2MP.Plugin
{
    internal sealed class MissionBoard
    {
        sealed class Row { public Component C; public string Pref; public int Level; }
        readonly List<Row> _rows = new List<Row>(64);
        readonly InstanceLog _log; readonly Func<string, int> _getInt;
        readonly Type _uiT, _tutT; readonly Func<object, object> _res, _resList, _button, _prompt; readonly Func<object, int> _job, _required, _lvl;
        readonly Func<object, string> _pref; readonly Func<object, bool> _accepted; readonly Action<object, bool> _setAccepted; readonly MethodInfo _enable;
        readonly Func<object, object> _tutStory, _tutScript, _tutText, _tutButtons; readonly Func<object, string> _tutKey; readonly Func<object, bool> _tutLeave;
        readonly MethodInfo _tutCheck, _tutEnable, _tutStop; readonly PropertyInfo _interactable;
        Component _tut; bool _bound; int _shown, _hidden, _refreshed;
        public readonly bool Ok;

        public MissionBoard(InstanceLog log, Func<string, int> getInt)
        {
            _log = log; _getInt = getInt;
            _uiT = AccessTools.TypeByName("Mission_UI_Object"); _tutT = AccessTools.TypeByName("Tutorial_PC");
            var res = AccessTools.TypeByName("SelectResidence"); var mis = AccessTools.TypeByName("Mission_Inventory"); var ps = AccessTools.TypeByName("PlayerScript");
            _res = Fast.Getter<object>(_uiT, "Residence_Script"); _job = Fast.Getter<int>(_uiT, "Job_Int"); _button = Fast.Getter<object>(_uiT, "accept_button"); _prompt = Fast.Getter<object>(_uiT, "accepted_prompt");
            _accepted = Fast.Getter<bool>(_uiT, "job_accepted"); _setAccepted = Fast.Setter<bool>(_uiT, "job_accepted"); _enable = _uiT != null ? AccessTools.Method(_uiT, "OnEnable") : null;
            _resList = Fast.Getter<object>(res, "residence_missions"); _pref = Fast.Getter<string>(mis, "mission_prefs"); _required = Fast.Getter<int>(mis, "required_level"); _lvl = Fast.Getter<int>(ps, "currentLvl");
            Ok = _res != null && _job != null && _button != null && _prompt != null && _accepted != null && _setAccepted != null && _enable != null && _resList != null && _pref != null && _required != null && _lvl != null && _getInt != null;
            if (!Ok) _log.Warn("MISSION board: original page members not found - a job hidden before a shared level-up returns with the next scene load");
            var sm = AccessTools.TypeByName("StoryManager"); var ss = AccessTools.TypeByName("StoryScript"); var btn = AccessTools.TypeByName("UnityEngine.UI.Selectable");
            _tutStory = Fast.Getter<object>(_tutT, "story_manager"); _tutScript = Fast.Getter<object>(sm, "currentStoryScript"); _tutKey = Fast.Getter<string>(ss, "story_description");
            _tutText = Fast.Getter<object>(_tutT, "tutorialTextObj"); _tutButtons = Fast.Getter<object>(_tutT, "allButtonsWebsites"); _tutLeave = Fast.Getter<bool>(_tutT, "leave");
            _tutCheck = _tutT != null ? AccessTools.Method(_tutT, "Check") : null; _tutEnable = _tutT != null ? AccessTools.Method(_tutT, "OnEnable") : null; _tutStop = _tutT != null ? AccessTools.Method(_tutT, "OnDisable") : null;
            _interactable = btn != null ? btn.GetProperty("interactable") : null;
            if (_tutStory == null || _tutScript == null || _tutKey == null || _tutText == null || _tutButtons == null || _tutLeave == null || _tutCheck == null || _tutEnable == null || _tutStop == null || _interactable == null) _tutT = null;
        }

        public void SceneChanged() { _rows.Clear(); _tut = null; _bound = false; }

        // Once per MainScene, together with the mission catalogue (the computer canvas is still closed).
        void Bind()
        {
            _bound = true; long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var o in Resources.FindObjectsOfTypeAll(_uiT))
            {
                var c = o as Component; if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeSelf) continue;   // off in the scene = never offered by the original
                var r = _res(c); var list = r != null ? _resList(r) as IList : null; int j = _job(c);
                if (list == null || j < 0 || j >= list.Count || list[j] == null) continue;
                _rows.Add(new Row { C = c, Pref = _pref(list[j]), Level = _required(list[j]) });
            }
            if (_tutT != null) foreach (var o in Resources.FindObjectsOfTypeAll(_tutT)) { var c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { _tut = c; break; } }
            _log.Info("MISSION board: " + _rows.Count + " original job row(s) follow the shared level and mission keys, read in " + ((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("0.0") + " ms");
        }

        // 1 Hz, only with the mission catalogue loaded. ps = the local PlayerScript.
        public void Tick(object ps)
        {
            if (!Ok || ps == null) return;
            if (!_bound) Bind();
            int level = _lvl(ps);
            foreach (var r in _rows)
            {
                if (r.C == null) continue;
                var go = r.C.gameObject; var want = MissionBoardRules.Want(level, r.Level, _getInt(r.Pref)); bool acc = _accepted(r.C);
                if (!MissionBoardRules.Differs(want, go.activeSelf, acc)) continue;
                if (want == MissionRow.Hidden) { go.SetActive(false); _hidden++; continue; }
                if (want == MissionRow.Offer && acc) { _setAccepted(r.C, false); var p = _prompt(r.C) as GameObject; if (p != null) p.SetActive(false); }   // a refused accept: the original has no way back
                bool was = go.activeSelf;
                if (!was) { go.SetActive(true); _shown++; _log.Info("MISSION board: job " + r.Pref + " offered again (level " + level + ", required " + r.Level + ")"); }   // OnEnable runs now, or when the page opens
                else if (go.activeInHierarchy) { _enable.Invoke(r.C, null); _refreshed++; }
                else if (want == MissionRow.Accepted) { _setAccepted(r.C, true); _refreshed++; }   // closed page: Tutorial_PC reads the flag; OnEnable shows it on opening
            }
            Tutorial();
        }

        void Tutorial()
        {
            if (_tut == null) return;
            var text = _tutText(_tut) as GameObject; if (text == null || !text.activeSelf || _tutLeave(_tut)) return;
            var sm = _tutStory(_tut); var script = sm != null ? _tutScript(sm) : null; string key = script != null ? _tutKey(script) : null;
            if (string.IsNullOrEmpty(key) || key == "story6") return;
            _tutCheck.Invoke(_tut, null);      // outside story6: IL_0000..IL_0044 hide the tutorial, then return
            var l = _tutButtons(_tut) as IEnumerable; if (l != null) foreach (var b in l) if (b != null) _interactable.SetValue(b, true, null);   // IL_0269..IL_0281 (its own last step)
            _tutStop.Invoke(_tut, null); _tutEnable.Invoke(_tut, null);   // voice off, working = 0, computer back in place
            _log.Info("MISSION board: computer tutorial ended here (the other player finished story6): page buttons released");
        }

        internal string Stats { get { return "board rows=" + _rows.Count + " shown=" + _shown + " hidden=" + _hidden + " refreshed=" + _refreshed; } }
    }
}
