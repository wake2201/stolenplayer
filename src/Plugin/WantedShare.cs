// W11.1 unified police pursuits, Unity side (rules: src/Shared/VehiclePursuit.cs UnifiedPursuit, src/Shared/Wanted.cs).
//   Every PC reports its PERSONAL level in the player snapshot (life byte bits 5-6) and keeps its OWN original pursuit and units.
//   Every 0.25 s while both players occupy one car (committed seats; driver / holder irrelevant): a PC below the occupants'
//   effective level (highest personal level) is raised once when that level rises - original Activate_Chase (0 -> n),
//   AddNewStar (n -> n + 1 below 2), forced Activate_Chase above - so the car is chased by both PCs' units (original budget x
//   occupants). Original decrements (CopCar.DriveAway -> One_Police_Less) are never re-raised (0.38.0: endless waves, HUD 1 <-> 2);
//   no unit is destroyed (0.38.0: Suppress -> RemoveEntities). Separation (debounced): personal 0 -> NerPolice.LeaveWithoutCredit
//   (original End_Chase, credit hooks skipped, units leave by themselves); personal below the stars -> NerPolice.SendCarsAway (the
//   extra cars' original DriveAway). Helicopter: one per shared car (original spawnedHeli gate). HUD: each PC's own original UI.
//   2 s cooldown after every action (the snapshot needs a round trip). The W10.4 PursuitTracker remains only as a test control.
using System;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class WantedShare : IDisposable
    {
        internal static bool Applying;   // W11.3: WANTED diagnostics attribute the original writers it invokes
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
        bool _mateDown;
        readonly UnifiedPursuit _uni = new UnifiedPursuit();   // W11.1 (src/Shared/VehiclePursuit.cs); PursuitTracker (W10.4) retired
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
            LocalStars = (byte)_uni.Personal;   // W11.1: always the PERSONAL level (0.38.0: the vehicle level on the holder)
            double now = Now;
            if (now < _next) return;
            _next = now + 0.25;
            Hud(pm, _psChase(ps), 0);   // W11.1: both PCs run their own original pursuit and UI; a 0.38.0 passenger HUD is hidden
            HeliGate(pm);
            if (now < _cooldown || DeathSync.LocalDown) return;
            byte theirs; bool down; ushort car;
            bool fresh = _players.TryGetRemoteWanted(out theirs, out down);
            bool same = _vehicles.SharesCarWithTeammate(out car);   // committed seats (the holder / driver does not matter any more)
            bool chasing = _psChase(ps);
            var arr = _pmStars(pm) as Array; int max = arr != null ? arr.Length : WantedRules.WireMax;
            _checks++;
            int level; bool wasMerged = _uni.Merged;
            // W11.2 (D5): the other occupant arrested / collapsed while merged: the survivor keeps the vehicle level as its own
            if (fresh && down && !_mateDown && _uni.TeammateArrested(chasing, cur, max))
                _log.Info("WANTED P" + _world.LocalSlot + " teammate arrested / down in the shared car: vehicle level kept as personal " + _uni.Personal + " (no Leave / Shed at the split; units stay)");
            _mateDown = fresh && down;
            var a = _uni.Step(same, chasing, cur, theirs, fresh, down, max, out level);
            LocalStars = (byte)_uni.Personal;
            if (_uni.Merged != wasMerged) _log.Info("WANTED P" + _world.LocalSlot + (_uni.Merged ? " shares car " + car + " with the teammate: unified pursuit (own units kept, personal " + _uni.Personal + ", teammate " + theirs + ", stars here " + cur + ")" : " left the shared car: personal " + _uni.Personal + ", stars here " + cur));
            if (a == UnifiedAction.None) return;
            _cooldown = now + 2.0;
            var police = NerPolice.Instance;
            string how = null;
            Applying = true; WantedGate.Reason = "shared vehicle level " + level + " (" + a + ")";
            try {
            switch (a)
            {
                case UnifiedAction.Activate: _activate.Invoke(pm, new object[] { level, null, false }); how = "pursuit of the shared car opened at " + level + " (original Activate_Chase, original budget)"; break;
                case UnifiedAction.AddStar: _addStar.Invoke(pm, null); how = "raised to " + level + " (original AddNewStar: one more car)"; break;
                case UnifiedAction.Force: _activate.Invoke(pm, new object[] { level, null, true }); how = "raised to " + level + " (original forced Activate_Chase: SpawnDelayPolice fills the missing cars)"; break;
                case UnifiedAction.Leave:
                    how = police != null && police.LeaveWithoutCredit("left the shared car with no personal stars") ? "borrowed pursuit ended without credit (units leave by the original path)" : "leave refused (arrest pending / police hooks missing)";
                    break;
                case UnifiedAction.Shed:
                    int sent = police != null ? police.SendCarsAway(level) : 0;
                    how = sent + " of " + level + " extra car(s) sent away (original CopCar.DriveAway -> One_Police_Less), back to personal " + _uni.Personal;
                    break;
            }
            } finally { Applying = false; WantedGate.Reason = null; }
            _raised++;
            _log.Info("WANTED P" + _world.LocalSlot + " " + a + ": " + how + " (stars " + cur + " -> " + (_psChase(ps) ? _pmCur(pm) : 0) + ", personal " + _uni.Personal + ", teammate reports " + theirs + ", effective " + _uni.Effective + ")");
        }

        // W11.1 helicopter budget: one per shared car (UnifiedPursuit.HeliGate on the original Police_Manager.spawnedHeli gate).
        bool _heliGated; long _heliGates;
        void HeliGate(object pm)
        {
            var police = NerPolice.Instance; if (police == null) return;
            var v = UnifiedPursuit.HeliGate(_uni.Merged, police.OwnHelicopterAlive, police.TeammateHelicopterAlive, _heliGated);
            if (v == null) return;
            bool cur = police.HeliFlag(pm);
            if (v.Value && !cur) { police.SetHeliFlag(pm, true); _heliGated = true; _heliGates++; _log.Info("WANTED P" + _world.LocalSlot + " helicopter budget: the teammate's helicopter covers the shared car (original spawnedHeli gate held)"); }
            else if (!v.Value && _heliGated) { if (cur) police.SetHeliFlag(pm, false); _heliGated = false; _log.Info("WANTED P" + _world.LocalSlot + " helicopter gate released"); }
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
            int want = 0;   // W11.1: no passenger HUD substitute (each PC shows its own original pursuit)
            ok = _hudShown == want || _ownChaseLast;   // an own original pursuit owns the HUD (suppressed within 0.25 s)
            return "wanted merged " + _uni.Merged + " personal " + _uni.Personal + " effective " + _uni.Effective + " applied " + _uni.Applied + " hudShown " + _hudShown + " hudChecks ok/bad " + _hudChecksOk + "/" + _hudChecksBad;
        }

        public string Stats { get { return "WANTED_STATS checks " + _checks + " actions " + _raised + " reported " + LocalStars + " personal " + _uni.Personal + " merged " + _uni.Merged + " effective " + _uni.Effective + " applied " + _uni.Applied + " raises " + _uni.Raises + " leaves " + _uni.Leaves + " sheds " + _uni.Sheds + " ownGains " + _uni.OwnGains + " heliGates " + _heliGates + " hud shown " + _hudShown + " hides " + _hudHides; } }

        public void Dispose() { if (ReferenceEquals(Instance, this)) Instance = null; LocalStars = 0; _uni.Reset(); }
    }
}
