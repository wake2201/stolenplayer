// W9.1 (WP13) / W10.4 shared vehicle pursuit, Unity side (rules: src/Shared/VehiclePursuit.cs PursuitTracker, src/Shared/Wanted.cs).
//   Every PC reports a level in the player snapshot (life byte bits 5-6): its PERSONAL level (own original pursuit:
//   Police_Manager.current_stars while PlayerScript.isPoliceChase), or - on the holder of a merged pursuit - the vehicle level.
//   Every 0.25 s, when both players occupy one car (committed driver + passenger, same region):
//     holder PC (simulates the car; the original CarController.OnCollisionEnter ramming / tasing runs only there) runs ONE
//       original pursuit at max(personal levels): not chasing -> Police_Manager.Activate_Chase(stars, null, false), chasing ->
//       AddNewStar (below 2) / Activate_Chase(force) above;
//     other PC never raises; its own running pursuit is ended without escape credit (PoliceIncidents.EndWithoutCredit:
//       officers / cars / helicopter removed at once, original End_Chase with StoryManager.CheckPoliceEscaped and achievements
//       skipped); its personal level is kept and reported.
//   0.37.3 raised the passenger too (two Police_Managers chasing one car: duplicate police, duplicate collisions).
//   Separation: an innocent holder's borrowed pursuit ends without credit; a holder above its personal level restarts at it;
//   the other player resumes its own pursuit at its personal level. A vehicle escape (holder report > 0 -> 0, not caught)
//   clears the passenger's personal level. 2 s cooldown after every action (the snapshot needs a round trip).
using System;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class WantedShare : IDisposable
    {
        internal static WantedShare Instance { get; private set; }
        internal static byte LocalStars;   // read by PlayerSync for every snapshot
        readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players; readonly VehicleSync _vehicles;
        Func<object, object> _gmPS, _psPM, _pmStars; Func<object, bool> _psChase; Func<object, int> _pmCur;
        MethodInfo _activate, _addStar;
        double _next, _cooldown; long _raised, _checks;
        // W10.5 passenger HUD: the original Police_Manager UI objects (PoliceChaseUI / copsMinimap animations, stars_parent,
        // StarsPolice images) showing the holder's vehicle level on the PC that does not simulate the merged pursuit.
        Func<object, object> _pmChaseUi, _pmCopsMini, _pmStarsParent; MethodInfo _locText; Type _textT; PropertyInfo _textProp;
        bool _ownChaseLast; int _hudShown; long _hudShows, _hudUpdates, _hudHides, _hudChecksOk, _hudChecksBad; string _hudLastBad;
        readonly PursuitTracker _track = new PursuitTracker();   // W10.4 (src/Shared/VehiclePursuit.cs)
        public bool Ready { get; private set; }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public WantedShare(InstanceLog log, WorldSync world, PlayerSync players, VehicleSync vehicles)
        {
            _log = log; _world = world; _players = players; _vehicles = vehicles; Instance = this;
            var gmT = AccessTools.TypeByName("GameManager"); var psT = AccessTools.TypeByName("PlayerScript"); var pmT = AccessTools.TypeByName("Police_Manager"); var aiT = AccessTools.TypeByName("AI");
            _gmPS = Fast.Getter<object>(gmT, "PS"); _psPM = Fast.Getter<object>(psT, "PoliceManager"); _psChase = Fast.Getter<bool>(psT, "isPoliceChase");
            _pmCur = Fast.Getter<int>(pmT, "current_stars"); _pmStars = Fast.Getter<object>(pmT, "StarsPolice");
            _activate = pmT != null && aiT != null ? AccessTools.Method(pmT, "Activate_Chase", new[] { typeof(int), aiT, typeof(bool) }) : null;
            _addStar = pmT != null ? AccessTools.Method(pmT, "AddNewStar", Type.EmptyTypes) : null;
            _pmChaseUi = Fast.Getter<object>(pmT, "PoliceChaseUI"); _pmCopsMini = Fast.Getter<object>(pmT, "copsMinimap"); _pmStarsParent = Fast.Getter<object>(pmT, "stars_parent");
            _textT = AccessTools.TypeByName("UnityEngine.UI.Text"); _textProp = _textT != null ? _textT.GetProperty("text") : null;
            var loc = AccessTools.TypeByName("GleyLocalization.Manager"); _locText = loc != null ? AccessTools.Method(loc, "GetText", new[] { typeof(string) }) : null;
            Ready = _players != null && _vehicles != null && _gmPS != null && _psPM != null && _psChase != null && _pmCur != null && _pmStars != null && _activate != null && _addStar != null;
            if (Ready && (_pmChaseUi == null || _pmCopsMini == null || _pmStarsParent == null)) _log.Warn("WANTED original star UI members (PoliceChaseUI / copsMinimap / stars_parent) not found: the passenger HUD cannot show the vehicle level");
            _log.Info(Ready ? "WANTED shared vehicle wanted level ready: same car -> highest level of the occupants (original Activate_Chase / AddNewStar)"
                            : "WANTED original police API incomplete: wanted levels stay individual");
        }

        public void Update()
        {
            if (!Ready) return;
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; var pm = ps != null ? _psPM(ps) : null;
            if (pm == null || (object)pm == null || !(pm as UnityEngine.Object)) { LocalStars = 0; _hudShown = 0; return; }
            int cur = _psChase(ps) ? _pmCur(pm) : 0;
            LocalStars = (byte)(_track.Merged ? _track.Report : Mathf.Clamp(cur, 0, WantedRules.WireMax));   // personal level, or the vehicle level on the holder of a merged pursuit
            double now = Now;
            if (now < _next) return;
            _next = now + 0.25;
            Hud(pm, _psChase(ps), !DeathSync.LocalDown && _track.Merged && !_track.Holder ? _track.Display : 0);
            if (now < _cooldown || DeathSync.LocalDown) return;
            byte theirs; bool down; ushort car;
            bool fresh = _players.TryGetRemoteWanted(out theirs, out down);
            bool same = _vehicles.SharesCarWithTeammate(out car);   // committed seats; a stale snapshot only holds the merge (tracker)
            byte holder = same ? _vehicles.HolderOf(car) : (byte)0;
            bool chasing = _psChase(ps);
            var arr = _pmStars(pm) as Array; int max = arr != null ? arr.Length : WantedRules.WireMax;
            _checks++;
            int level; bool wasMerged = _track.Merged;
            var a = _track.Step(same && holder != 0, holder == _world.LocalSlot, chasing, cur, theirs, fresh, down, max, out level);
            LocalStars = (byte)_track.Report;
            if (_track.Merged != wasMerged) _log.Info("WANTED P" + _world.LocalSlot + (_track.Merged ? " merged vehicle pursuit in car " + car + " (holder P" + holder + (holder == _world.LocalSlot ? " = this PC simulates it" : ", this PC suppresses its own") + "), personal " + _track.Personal + ", teammate " + theirs : " left the merged vehicle pursuit, personal " + _track.Personal));
            if (a == PursuitAction.None) return;
            _cooldown = now + 2.0;
            var police = PoliceIncidents.Instance;
            string how = null;
            switch (a)
            {
                case PursuitAction.Raise: how = Raise(pm, ps, level); break;
                case PursuitAction.Resume: _activate.Invoke(pm, new object[] { level, null, false }); how = "own pursuit resumed at personal " + level + " (original Activate_Chase)"; break;
                case PursuitAction.Suppress:
                case PursuitAction.EndBorrowed:
                case PursuitAction.Restart:
                    bool ended = police != null && police.EndWithoutCredit(a == PursuitAction.Suppress ? "merged vehicle pursuit (holder simulates it)" : a == PursuitAction.EndBorrowed ? "borrowed vehicle pursuit ended (innocent holder left the shared car)" : "vehicle pursuit back to personal " + level);
                    if (!ended) { how = a + " refused (arrest pending / police hooks missing)"; break; }
                    if (a == PursuitAction.Restart && level > 0) _activate.Invoke(pm, new object[] { level, null, false });
                    how = a == PursuitAction.Suppress ? "own pursuit ended without credit (holder simulates the vehicle pursuit)" : a == PursuitAction.EndBorrowed ? "borrowed pursuit ended without credit (no personal stars)" : "pursuit restarted at personal " + level;
                    break;
            }
            _raised++;
            _log.Info("WANTED P" + _world.LocalSlot + " " + a + ": " + how + " (stars " + cur + " -> " + (_psChase(ps) ? _pmCur(pm) : 0) + ", personal " + _track.Personal + ", teammate reports " + theirs + ")");
        }

        string Raise(object pm, object ps, int target)
        {
            if (!_psChase(ps)) { _activate.Invoke(pm, new object[] { target, null, false }); return "vehicle pursuit at " + target + " (original Activate_Chase)"; }
            int guard = 0;
            while (_pmCur(pm) < target && _pmCur(pm) < 2 && guard++ < 3) _addStar.Invoke(pm, null);
            if (_pmCur(pm) < target) { _activate.Invoke(pm, new object[] { target, null, true }); return "vehicle pursuit raised to " + target + " (original AddNewStar + forced Activate_Chase)"; }
            return "vehicle pursuit raised to " + target + " (original AddNewStar)";
        }

        // W10.5 passenger HUD (rules: WantedHudRules). Presentation only, the same original calls the original makes:
        //   Show   = Activate_Chase IL_0076..IL_00cd (text "Policewascalled", Play "Police_Chase_UI", copsMinimap "minimap_cop")
        //            + SpawnPoliceSimple IL_002f..IL_0070 (stars_parent active, StarsPolice[i].enabled = i < level)
        //   Update = AddNewStar IL_0018..IL_0052 (stars loop)
        //   Hide   = End_Chase IL_002d..IL_004d (Play "Police_Chase_UI2", copsMinimap "minimap_cop_off")
        // Never touched: PlayerScript.isPoliceChase, Police_Manager.current_stars, spawning, music (game state of the holder).
        void Hud(object pm, bool ownChase, int target)
        {
            _ownChaseLast = ownChase;
            if (_pmChaseUi == null || _pmStarsParent == null) return;
            var act = WantedHudRules.Plan(_hudShown, target, ownChase);
            try
            {
                switch (act)
                {
                    case HudAction.Show:
                        var ui = _pmChaseUi(pm) as Animation;
                        if (ui != null)
                        {
                            var txt = _textT != null ? ui.GetComponentInChildren(_textT) : null;   // Activate_Chase IL_007c GetComponentInChildren<Text>
                            if (txt != null && _locText != null && _textProp != null) _textProp.SetValue(txt, _locText.Invoke(null, new object[] { "Policewascalled" }) as string, null);
                            ui.Play("Police_Chase_UI");
                        }
                        var mini = _pmCopsMini != null ? _pmCopsMini(pm) as Animation : null; if (mini != null) mini.Play("minimap_cop");
                        var sp = _pmStarsParent(pm) as GameObject; if (sp != null) sp.SetActive(true);
                        Stars(pm, target); _hudShown = target; _hudShows++;
                        _log.Info("WANTED P" + _world.LocalSlot + " HUD shows the vehicle level " + target + " of the merged pursuit (holder simulates it; original Police_Chase_UI / StarsPolice)");
                        break;
                    case HudAction.Update:
                        Stars(pm, target); _hudShown = target; _hudUpdates++;
                        _log.Info("WANTED P" + _world.LocalSlot + " HUD vehicle level -> " + target);
                        break;
                    case HudAction.Hide:
                        var ui2 = _pmChaseUi(pm) as Animation; if (ui2 != null) ui2.Play("Police_Chase_UI2");
                        var mini2 = _pmCopsMini != null ? _pmCopsMini(pm) as Animation : null; if (mini2 != null) mini2.Play("minimap_cop_off");
                        _hudShown = 0; _hudHides++;
                        _log.Info("WANTED P" + _world.LocalSlot + " HUD vehicle level hidden (original Police_Chase_UI2)");
                        break;
                    case HudAction.Release:
                        _hudShown = 0;   // this PC's own original pursuit drew its UI (Activate_Chase): nothing to undo
                        break;
                }
            }
            catch (Exception ex) { _log.Warn("WANTED HUD " + act + " failed: " + ex.Message); _hudShown = 0; }
            if (_hudShown > 0) HudCheck(pm);
        }

        void Stars(object pm, int level)
        {
            var arr = _pmStars(pm) as Array; if (arr == null) return;
            for (int i = 0; i < arr.Length; i++) { var img = arr.GetValue(i) as Behaviour; if (img != null) img.enabled = i < level; }
        }

        // In-game check of the actual HUD objects (not the packet): stars_parent active and exactly 'shown' star images enabled.
        void HudCheck(object pm)
        {
            var arr = _pmStars(pm) as Array; var sp = _pmStarsParent(pm) as GameObject;
            int on = 0; if (arr != null) for (int i = 0; i < arr.Length; i++) { var img = arr.GetValue(i) as Behaviour; if (img != null && img.enabled) on++; }
            bool ok = sp != null && sp.activeInHierarchy && on == Math.Min(_hudShown, arr != null ? arr.Length : 0);
            if (ok) { _hudChecksOk++; return; }
            _hudChecksBad++;
            string bad = "starsParent " + (sp != null && sp.activeInHierarchy) + " enabled " + on + " expected " + _hudShown;
            if (bad != _hudLastBad) { _hudLastBad = bad; _log.Warn("WANTED HUD check FAILED: " + bad + " (re-applying the stars)"); }
            Stars(pm, _hudShown);
        }

        // F10 / SELFTEST: the passenger HUD matches the vehicle level this PC must show
        internal string SelfTest(out bool ok)
        {
            int want = _track.Merged && !_track.Holder ? _track.Display : 0;
            ok = _hudShown == want || _ownChaseLast;   // an own original pursuit owns the HUD (suppressed within 0.25 s)
            return "wanted merged " + _track.Merged + " holder " + _track.Holder + " display " + _track.Display + " hudShown " + _hudShown + " hudChecks ok/bad " + _hudChecksOk + "/" + _hudChecksBad;
        }

        public string Stats { get { return "WANTED_STATS checks " + _checks + " actions " + _raised + " reported " + LocalStars + " personal " + _track.Personal + " merged " + _track.Merged + " holder " + _track.Holder + " display " + _track.Display + " hud shown " + _hudShown + " shows " + _hudShows + " updates " + _hudUpdates + " hides " + _hudHides + " checks ok/bad " + _hudChecksOk + "/" + _hudChecksBad; } }

        public void Dispose() { if (ReferenceEquals(Instance, this)) Instance = null; LocalStars = 0; _track.Reset(); }
    }
}
