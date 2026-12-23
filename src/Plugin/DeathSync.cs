// W6C.1 + W7: multiplayer-safe death / arrest (rules + verified IL: src/Shared/Death.cs and src/Shared/Respawn.cs headers).
// W9 death menu (session only; W7.2 menu without the personal rollback): the original police button set for every reason
//   except the bank heist, three actions on the original buttons / fonts: Continue (LOAD CHECKPOINT button, game key
//   DeathMenuRules.LoadSaveKey) = Respawn in place; Home (Quit To Menu -> LoadMenu intercepted, key "hideout") = original
//   SelectHideout (no heart refill); Go to Jail = original SelectJail, per player. GameManager.LoadCheckpoint is never called.
//   The death itself is charged exactly once at episode begin (LifeSync.OnLocalDeath: heart / bank percentage, host ledger);
//   no XP / skill / inventory / money is restored on death.
//   - GotCaught prefix/postfix: DEATH / CAUGHT diagnostics; the pre-caught presentation state the original changes is
//     remembered (timeScale, MainCanvas / StoryObject alpha, AudioListener volume, cursor lock); while a session is active
//     the caught screen's "Load checkpoint" buttons show the game's own "Continue" key (= Respawn).
//   - LoadCheckpoint prefix: caught screen -> W7 Respawn IN PLACE (no scene load, no save, no checkpoint reload): a validated
//     position near the teammate (alive, same scene, not in a moving car) or at the player's own most recent safe checkpoint
//     of this region / the original regional spawn; then the original caught state is undone (bridge below) and the player is
//     placed with the established arrival placement (VehicleSync.Place). Fallback only when no in-scene position validates:
//     the W6C.1 original SelectHideout transition (saves the live state first). Pause-menu "Load save?" -> refused.
//   - LoadProfile prefix: pause-menu save-slot load refused during the session (before its File.Copy).
//   - SelectJail prefix/postfix: the original jail transition (saves first) runs unchanged; one choice per caught screen.
//   - Update: life state for the snapshot (LocalDown), safe checkpoints of the local player (original CheckIfCanSave, grounded,
//     on foot; every 0.5 s realtime), episode completion / timeout, deferred placement after leaving a car seat.
// Bridge (mirrors, in reverse, exactly what the verified original paths set; nothing else is touched):
//   GotCaught IL_000c caught=true -> false; IL_00b2 timeScale 0 -> remembered value; IL_00bd CaughtObject on -> off (as
//   SelectJail IL_0001 / LoadCheckpoint); IL_00c9 / IL_00d9 MainCanvas / StoryObject alpha 0 -> remembered; IL_00e9 / IL_00fa
//   PMB / PCB disabled -> enabled; IL_010b cursorLock false -> remembered; IL_0116 AudioListener 0.4 -> remembered;
//   GetTazed IL_0057..IL_00a8 tazed_timer / caughtUp / hideHands / canAttack / enemyT / lookAtEnemy -> scene-start values;
//   TPP_Camera_Controller.Update (while lookAtEnemy): standard_cam_script off, camCaught (JCGCameraControl) on the officer, whose
//   OnEnable detaches the camera from "TPP Holder" -> camera back under its holder, camCaught off, standard script on (0.1.9);
//   health -> the original PlayerScript.Heal(); carried heavy object -> the original GetTazed drop (DropHeavy, HeavySync
//   commits the rest pose); personal pursuit -> PS.isPoliceChase = false FIRST (so End_Chase returns at its IL_000b guard:
//   no escape achievement / story escape check / autosave), Police_Manager.policeOnScene / detection_on off, the original
//   chase-UI-off animations, then the original call-off of CodenameAI.CallOffPolice (PolicemanAI.SendBackToCar, else
//   CopCar.DriveAway). CodenameAI.SendOff (associate) and DisablePhoneCamera are not undone (the original scene reload does
//   not restore them either).
// Installed only while a multiplayer session runs (built with the session systems), so single-player is the original.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class DeathSync : IDisposable
    {
        static DeathSync _inst;
        Component _interruptedCar, _leavingSpot;
        Func<object, bool> _psLaptop, _spotReady;
        Func<object, object> _spot, _currentCar;
        Action<object> _pdaOff, _puzzleOff, _hand, _unhide, _exitSpot, _lockOff, _cutOff, _autoOff;
        static bool _localDown;
        // W7: caught screen open / taze or gas collapse in progress on THIS instance (sent in every player snapshot).
        internal static bool LocalDown { get { return _localDown; } }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        readonly PlayerSync _players; readonly VehicleSync _vehicles;
        Harmony _h; bool _ok;
        static Func<object, bool> _gmCaught, _gmDisableSound; static Func<object, object> _gmCaughtObj, _gmPS; static Func<object, string> _gmMap;
        static Func<object, object> _gmTpp, _tppStandard, _tppCaught, _tppHolder; static Action<object, GameObject> _jcgSetTarget;
        static Func<object, bool> _psInVehicle, _psCarrying; static MethodInfo _selectHideout, _getText; static Func<string, int> _prefInt;
        // W7 bridge accessors (resolved once; a missing one disables only the in-place respawn, never the W6C.1 protection)
        Action<object, bool> _gmSetCaught, _psSetCaughtUp, _psSetHideHands, _psSetLookAtEnemy, _psSetCanAttack, _psSetCursorLock, _psSetChase, _psSetFollowed, _psSetCarrying;
        Action<object, float> _psSetTazed; Action<object, Transform> _psSetEnemy, _psSetCarryItem;
        // W9 status effects that the frozen caught screen (timeScale 0) would carry into the respawn (Update IL_0fd2..IL_10b4 /
        // dither IL in PlayerScript.Update): pepper spray (wasSprayed / sprayOffTimer / PMB.canRun / coughSource) and gas.
        Func<object, bool> _psSprayed, _psCarryingFlag; Action<object, bool> _psSetSprayed, _pmbSetCanRun; Action<object, float> _psSetSprayTimer, _psSetGas; Func<object, object> _psCough; Func<object, float> _psGas;
        Func<object, bool> _psCaughtUp, _psCursorLock, _psChase, _psHiding, _psInJail, _psCanSave, _psLockpicking, _psHacking;
        Func<object, object> _gmMainCanvas, _gmStoryObj, _psPMB, _psPCB, _psPolice, _psCarryItem, _psCC;
        Action<object> _psHeal, _copBack, _carAway, _pickDrop;
        Func<object, object> _pmCops, _pmCars, _pmChaseUI, _pmMinimap; Action<object, bool> _pmSetOnScene, _pmSetDetection;
        Type _pickT; bool _w7;
        // W7.2 stale pursuit / taser / camera repair (optional: a missing one only skips that repair, logged once at init)
        Func<object, bool> _copShot; Action<object, bool> _copSetShot, _copSetSees, _copSetSeesChase; Func<object, object> _copTaser, _copAgent;
        Func<object, int> _pmStars; Action<object, int> _pmSetStars; Func<object, object> _pmStarIcons, _pmChasedUI, _pmNormalUI; Action<object, bool> _pmSetLeaving;
        Action<object, bool> _psSetSeen, _psSetTazedAnim, _psSetDelayCam, _psSetCanInteract, _pcbSetAllowRot, _pmbSetCanMove, _ccSetGettingOut;
        Func<object, bool> _pcbAllowRot, _pmbCanMove, _psCanInteract, _psDelayCam, _ccGettingOut, _ccSitting;
        Type _ccT; bool _sanityPending; double _sanityAt;
        // CopCar instances dismissed by a respawn: their later DriveAway must not decrement a NEW chase's stars
        static readonly HashSet<int> _dismissedCars = new HashSet<int>();
        static bool _inDismissedDriveAway; static long _starSkips;

        readonly DeathEpisode _ep = new DeathEpisode();
        UnityEngine.Object _epGm; int _epLoc = -1; bool _dupBegin, _jailReturn;
        readonly Dictionary<Component, string> _relabelled = new Dictionary<Component, string>(4);   // label -> original text (restored at session end)
        readonly Dictionary<Component, string> _ourText = new Dictionary<Component, string>(4);      // label -> text this mod set (kept over Gley Refresh)
        int _locHooks, _locKept;

        static void LocRefreshPostfix(Component __instance)
        {
            var d = _inst; if (d == null || d._ourText.Count == 0 || __instance == null) return;
            try
            {
                foreach (var c in __instance.GetComponents<Component>())
                {
                    string want;
                    if (c == null || !d._ourText.TryGetValue(c, out want)) continue;
                    var p = c.GetType().GetProperty("text");
                    if (p != null && !string.Equals(p.GetValue(c, null) as string, want)) { p.SetValue(c, want, null); d._locKept++; d._log.Info("DEATH_SCREEN " + d.Slot + " label '" + want + "' kept over the original localization refresh (first activation Start)"); }
                }
            }
            catch { }
        }
        // W7.2 death menu: original button sets (GotCaught IL_0175..IL_01b5) and the personal rollback in flight (Player 2)
        static Func<object, object> _gmNormalSet, _gmPoliceSet, _gmReloadPolice;

        long _homes; PursuitGuard _guard;
        long _deaths, _respawns, _inPlace, _fallbacks, _jails, _refusedLoads, _failures, _dupClicks, _cpTests, _retries;
        const double ChoiceTimeout = 60;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        // W7 pre-caught presentation state (GotCaught prefix of the open episode)
        float _preTimeScale = 1f, _preMain = 1f, _preStory = 1f, _preVolume = 1f; bool _preCursor = true, _haveCaughtPre;
        // W7 safe checkpoints of the local player in the current scene (GameManager instance = scene identity)
        readonly CheckpointRing _ring = new CheckpointRing();
        double _nextCp; int _ringScene;
        readonly List<Vec3> _cps = new List<Vec3>(CheckpointRing.Capacity), _cand = new List<Vec3>(32), _police = new List<Vec3>(16), _spawns = new List<Vec3>(8);
        readonly List<RespawnAnchor> _anchors = new List<RespawnAnchor>(20);
        // W7 deferred placement after leaving a car seat (the original exit finishes over ~0.6 s)
        bool _placePending; Vector3 _placeFeet; double _placeAt; string _placeWhat;

        public DeathSync(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players, VehicleSync vehicles)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host; _players = players; _vehicles = vehicles;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var sp = AccessTools.TypeByName("SPrefs");
                var loc = AccessTools.TypeByName("GleyLocalization.Manager");
                var caught = gm != null ? AccessTools.Method(gm, "GotCaught", new[] { typeof(int) }) : null;
                var loadCp = gm != null ? AccessTools.Method(gm, "LoadCheckpoint", Type.EmptyTypes) : null;
                var loadProfile = gm != null ? AccessTools.Method(gm, "LoadProfile", new[] { typeof(int) }) : null;
                var jail = gm != null ? AccessTools.Method(gm, "SelectJail", Type.EmptyTypes) : null;
                var menu = gm != null ? AccessTools.Method(gm, "LoadMenu", Type.EmptyTypes) : null;
                _selectHideout = gm != null ? AccessTools.Method(gm, "SelectHideout", Type.EmptyTypes) : null;
                _getText = loc != null ? AccessTools.Method(loc, "GetText", new[] { typeof(string) }) : null;
                _gmCaught = Fast.Getter<bool>(gm, "caught"); _gmDisableSound = Fast.Getter<bool>(gm, "disablesound");
                _gmCaughtObj = Fast.Getter<object>(gm, "CaughtObject"); _gmPS = Fast.Getter<object>(gm, "PS"); _gmMap = Fast.Getter<string>(gm, "loaded_map_name");
                _gmNormalSet = Fast.Getter<object>(gm, "normalCaughtButtons"); _gmPoliceSet = Fast.Getter<object>(gm, "policeCaughtButtons"); _gmReloadPolice = Fast.Getter<object>(gm, "buttonReloadSavePolice");
                _psInVehicle = Fast.Getter<bool>(ps, "is_in_vehicle"); _psCarrying = Fast.Getter<bool>(ps, "isCarrying");
                var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null;
                if (gi != null) _prefInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (caught == null || loadCp == null || loadProfile == null || jail == null || menu == null || _selectHideout == null || _gmCaught == null
                    || _gmDisableSound == null || _gmCaughtObj == null || _gmPS == null || _gmMap == null || _prefInt == null)
                {
                    _log.Error("DEATH game API incomplete: multiplayer respawn NOT installed - the original caught screen would reload the checkpoint");
                    return;
                }
                _w7 = ResolveBridge(gm, ps);
                _h = new Harmony("com.ts2mp.multiplayer.death");
                _h.Patch(caught, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "CaughtPrefix")), new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "CaughtPostfix")));
                _h.Patch(loadCp, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "LoadCheckpointPrefix")));
                _h.Patch(loadProfile, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "LoadProfilePrefix")));
                _h.Patch(jail, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "JailPrefix")), new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "JailPostfix")));
                _h.Patch(menu, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "MenuPrefix")));
                var copCar = AccessTools.TypeByName("CopCar"); var polMgr = AccessTools.TypeByName("Police_Manager");
                var driveAway = copCar != null ? AccessTools.Method(copCar, "DriveAway", Type.EmptyTypes) : null;
                var oneLess = polMgr != null ? AccessTools.Method(polMgr, "One_Police_Less", Type.EmptyTypes) : null;
                if (_w7 && driveAway != null && oneLess != null && _pmStars != null)
                {
                    _h.Patch(driveAway, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "DriveAwayPrefix")), new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "DriveAwayPostfix")));
                    _h.Patch(oneLess, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "OnePoliceLessPrefix")));
                }
                // W9.1 (WP10): UnityUILocalizationComponent.Start / OnEnable -> Refresh (IL_0000..IL_0029: Text.text = GetText(wordID)).
                // Start runs on the first frame AFTER the caught screen's first activation, i.e. after CaughtPostfix relabelled the
                // button -> the first death showed the original "load save" text again, later deaths kept "Continue" (Start runs once).
                // Postfix on Refresh of both Gley UI components: a label this episode relabelled keeps the relabelled text.
                foreach (var n in new[] { "GleyLocalization.UnityUILocalizationComponent", "GleyLocalization.UnityUILocalizationComponent2" })
                {
                    var lt = AccessTools.TypeByName(n); var rf = lt != null ? AccessTools.Method(lt, "Refresh", Type.EmptyTypes) : null;
                    if (rf != null) { _h.Patch(rf, null, new HarmonyMethod(AccessTools.Method(typeof(DeathSync), "LocRefreshPostfix"))); _locHooks++; }
                }
                _guard = new PursuitGuard(_log); if (!_guard.Ready) { _guard.Dispose(); _guard = null; }
                _dismissedCars.Clear(); _starSkips = 0;
                _ok = true; _inst = this;
                _log.Info("DEATH multiplayer death / arrest ready (" + (_host ? "host" : "client") + "): caught screen Load checkpoint -> Respawn "
                    + (_w7 ? "IN PLACE (teammate / own regional checkpoint / regional spawn; hideout transition only as fallback)" : "via the original SelectHideout (W7 in-place bridge unavailable)")
                    + ", Go to Jail original, checkpoint / slot loads refused during the session" + (_getText == null ? "; button label key unavailable (label unchanged)" : ""));
            }
            catch (Exception ex) { _log.Error("DEATH init failed: multiplayer respawn NOT installed", ex); _ok = false; if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        static Func<object, bool> BoolCall(Type t, string name)
        {
            var m = t != null ? AccessTools.Method(t, name, Type.EmptyTypes) : null;
            if (m == null || m.ReturnType != typeof(bool)) return null;
            var p = Expression.Parameter(typeof(object), "o");
            return Expression.Lambda<Func<object, bool>>(Expression.Call(Expression.Convert(p, t), m), p).Compile();
        }

        bool ResolveBridge(Type gm, Type ps)
        {
            var pm = AccessTools.TypeByName("Police_Manager"); var cop = AccessTools.TypeByName("PolicemanAI"); var car = AccessTools.TypeByName("CopCar");
            _pickT = AccessTools.TypeByName("Pickupable");
            _gmSetCaught = Fast.Setter<bool>(gm, "caught"); _gmMainCanvas = Fast.Getter<object>(gm, "MainCanvas"); _gmStoryObj = Fast.Getter<object>(gm, "StoryObject");
            _psCaughtUp = Fast.Getter<bool>(ps, "caughtUp"); _psSetCaughtUp = Fast.Setter<bool>(ps, "caughtUp"); _psSetTazed = Fast.Setter<float>(ps, "tazed_timer");
            var tpp = AccessTools.TypeByName("TPP_Camera_Controller"); _gmTpp = Fast.Getter<object>(gm, "tppScript");
            _tppStandard = Fast.Getter<object>(tpp, "standard_cam_script"); _tppCaught = Fast.Getter<object>(tpp, "camCaught"); _tppHolder = Fast.Getter<object>(tpp, "objActivate");
            _jcgSetTarget = Fast.Setter<GameObject>(AccessTools.TypeByName("JCGCameraControl"), "Target");
            if (_gmTpp == null || _tppStandard == null || _tppCaught == null || _tppHolder == null || _jcgSetTarget == null) _log.Error("RESPAWN car camera members missing: the caught camera is not undone after an arrest");
            _psSetHideHands = Fast.Setter<bool>(ps, "hideHands"); _psSetLookAtEnemy = Fast.Setter<bool>(ps, "lookAtEnemy"); _psSetCanAttack = Fast.Setter<bool>(ps, "canAttack");
            _psSetEnemy = Fast.Setter<Transform>(ps, "enemyT"); _psCursorLock = Fast.Getter<bool>(ps, "cursorLock"); _psSetCursorLock = Fast.Setter<bool>(ps, "cursorLock");
            _psChase = Fast.Getter<bool>(ps, "isPoliceChase"); _psSetChase = Fast.Setter<bool>(ps, "isPoliceChase"); _psSetFollowed = Fast.Setter<bool>(ps, "isActivelyFollowedByCops");
            _psHiding = Fast.Getter<bool>(ps, "isHiding"); _psInJail = Fast.Getter<bool>(ps, "isInJail"); _psCanSave = BoolCall(ps, "CheckIfCanSave");
            var spot = AccessTools.TypeByName("HidingSpot");
            _spot = Fast.Getter<object>(ps, "hiding_spot_script"); _spotReady = Fast.Getter<bool>(spot, "canUse");
            _exitSpot = Fast.Call0(spot, "Unhide"); _unhide = Fast.Call0(ps, "UnhidePlayer");
            _currentCar = Fast.Getter<object>(ps, "current_vehicle");
            _psLaptop = Fast.Getter<bool>(ps, "isHackingLaptop"); _hand = Fast.Call0(ps, "SelectHand");
            _pdaOff = Fast.Call0(ps, "PDADisable"); _puzzleOff = Fast.Call0(ps, "HackingPuzzleDisable");
            _lockOff = Fast.Call0(ps, "LockpickDisable"); _autoOff = Fast.Call0(ps, "AutoPickDisable"); _cutOff = Fast.Call0(ps, "CutDisable");
            _psLockpicking = Fast.Getter<bool>(ps, "isLockpicking"); _psHacking = Fast.Getter<bool>(ps, "isHacking");
            _psPMB = Fast.Getter<object>(ps, "PMB"); _psPCB = Fast.Getter<object>(ps, "PCB"); _psPolice = Fast.Getter<object>(ps, "PoliceManager"); _psCC = Fast.Getter<object>(ps, "CC");
            _psCarryItem = Fast.Getter<object>(ps, "CarryItem"); _psSetCarryItem = Fast.Setter<Transform>(ps, "CarryItem"); _psSetCarrying = Fast.Setter<bool>(ps, "isCarrying");
            _psHeal = Fast.Call0(ps, "Heal");
            _psSprayed = Fast.Getter<bool>(ps, "wasSprayed"); _psSetSprayed = Fast.Setter<bool>(ps, "wasSprayed"); _psSetSprayTimer = Fast.Setter<float>(ps, "sprayOffTimer");
            _psCough = Fast.Getter<object>(ps, "coughSource"); _psGas = Fast.Getter<float>(ps, "inhaled_gas"); _psSetGas = Fast.Setter<float>(ps, "inhaled_gas"); _psCarryingFlag = Fast.Getter<bool>(ps, "isCarrying");
            var pmbT = AccessTools.TypeByName("PlayerMotorBehavior"); _pmbSetCanRun = pmbT != null ? Fast.Setter<bool>(pmbT, "canRun") : null;
            _pickDrop = _pickT != null ? Fast.Call0(_pickT, "DropHeavy") : null;
            _copBack = cop != null ? Fast.Call0(cop, "SendBackToCar") : null; _carAway = car != null ? Fast.Call0(car, "DriveAway") : null;
            _pmCops = Fast.Getter<object>(pm, "spawned_policemen"); _pmCars = Fast.Getter<object>(pm, "spawned_cars");
            _pmChaseUI = Fast.Getter<object>(pm, "PoliceChaseUI"); _pmMinimap = Fast.Getter<object>(pm, "copsMinimap");
            _pmSetOnScene = Fast.Setter<bool>(pm, "policeOnScene"); _pmSetDetection = Fast.Setter<bool>(pm, "detection_on");
            var missing = new List<string>();
            if (_gmSetCaught == null) missing.Add("GameManager.caught"); if (_gmMainCanvas == null || _gmStoryObj == null) missing.Add("MainCanvas/StoryObject");
            if (_psCaughtUp == null || _psSetCaughtUp == null || _psSetTazed == null || _psSetHideHands == null || _psSetLookAtEnemy == null || _psSetCanAttack == null || _psSetEnemy == null) missing.Add("PlayerScript taze state");
            if (_psCursorLock == null || _psSetCursorLock == null) missing.Add("cursorLock");
            if (_psChase == null || _psSetChase == null || _psSetFollowed == null || _psPolice == null) missing.Add("pursuit flags");
            if (_psPMB == null || _psPCB == null || _psCC == null) missing.Add("PMB/PCB/CC");
            if (_psHeal == null) missing.Add("PlayerScript.Heal"); if (_psCanSave == null) missing.Add("PlayerScript.CheckIfCanSave");
            if (_psCarryItem == null || _psSetCarryItem == null || _psSetCarrying == null || _pickDrop == null) missing.Add("heavy drop");
            if (_copBack == null || _carAway == null || _pmCops == null || _pmCars == null || _pmChaseUI == null || _pmMinimap == null || _pmSetOnScene == null || _pmSetDetection == null) missing.Add("police call-off");
            if (_psHiding == null || _psInJail == null) missing.Add("hiding/jail flags");
            if (_players == null || _vehicles == null) missing.Add("player/vehicle sync");
            ResolveRepair(ps, pm, cop);
            if (missing.Count == 0) return true;
            _log.Error("DEATH W7 in-place respawn unavailable (missing: " + string.Join(", ", missing.ToArray()) + "); Respawn uses the W6C.1 hideout transition");
            return false;
        }

        // W7.2 (0.32.1 two-PC test: a permanent wanted star, repeated tasering, broken car free look / car entry after respawn).
        // Verified IL (1.27c):
        //   PolicemanAI.Update IL_1056..IL_1158 taser: shot = true, taserObject on, PS.isSeenByNPC = true, PS.PCB off,
        //     playTazedAnim = true, GetTazed. IL_01e5..IL_0252: while `shot` the cop stays in the shoot pose (agent off) and
        //     returns early - AllBoolsFalse / SendBackToCar never clear `shot`, so the call-off never reached that cop, its car never
        //     drove away and its star (current_stars) stayed for the rest of the scene.
        //   CopCar.DriveAway -> spawnedCopsAmount--, Police_Manager.One_Police_Less -> current_stars--, star icons from
        //     current_stars; at 0 End_Chase (returns at its isPoliceChase guard once our pursuit end ran).
        //   Police_Manager.Update IL_0039..IL_00bc rebuilds StarsPolice from current_stars while onePolicemanLeaving; IL_0119..IL_018e
        //     toggles chasedUI / normalUI only while isPoliceChase (so a chase ended by us left chasedUI on).
        //   End_Chase IL_006f..IL_008e destroys every "PoliceAreaUI" object (the original's own cleanup at the end of a chase).
        //   PlayerCameraBehavior.HandleMouseLook returns while !allowRotation; writers that turn it off and back on later:
        //     PlayerScript.DelayCam (+ Update IL_0eaf..IL_0eee after 0.15 s), Update IL_44c1 / IL_4502, CrowbarBreakin
        //     IL_005d / IL_023b, Whiplist. CarController.ExitCar d__137 ends with gettingOut = false, PMB.canMove = true,
        //     PCB.allowRotation = true (IL_024d..IL_029d). A taze / death interrupting one of these sequences leaves the "off" value;
        //     the original only recovers by reloading the scene, which a respawn in place does not do.
        void ResolveRepair(Type ps, Type pm, Type cop)
        {
            var pcb = AccessTools.TypeByName("PlayerCameraBehavior"); var pmb = AccessTools.TypeByName("PlayerMotorBehavior"); _ccT = AccessTools.TypeByName("CarController");
            _copShot = Fast.Getter<bool>(cop, "shot"); _copSetShot = Fast.Setter<bool>(cop, "shot"); _copSetSees = Fast.Setter<bool>(cop, "sees_player");
            _copSetSeesChase = Fast.Setter<bool>(cop, "seesPlayerChase"); _copTaser = Fast.Getter<object>(cop, "taserObject"); _copAgent = Fast.Getter<object>(cop, "agent");
            _pmStars = Fast.Getter<int>(pm, "current_stars"); _pmSetStars = Fast.Setter<int>(pm, "current_stars"); _pmStarIcons = Fast.Getter<object>(pm, "StarsPolice");
            _pmChasedUI = Fast.Getter<object>(pm, "chasedUI"); _pmNormalUI = Fast.Getter<object>(pm, "normalUI"); _pmSetLeaving = Fast.Setter<bool>(pm, "onePolicemanLeaving");
            _psSetSeen = Fast.Setter<bool>(ps, "isSeenByNPC"); _psSetTazedAnim = Fast.Setter<bool>(ps, "playTazedAnim");
            _psSetDelayCam = Fast.Setter<bool>(ps, "delayCameraMovement"); _psDelayCam = Fast.Getter<bool>(ps, "delayCameraMovement");
            _psSetCanInteract = Fast.Setter<bool>(ps, "canInteract"); _psCanInteract = Fast.Getter<bool>(ps, "canInteract");
            _pcbSetAllowRot = Fast.Setter<bool>(pcb, "allowRotation"); _pcbAllowRot = Fast.Getter<bool>(pcb, "allowRotation");
            _pmbSetCanMove = Fast.Setter<bool>(pmb, "canMove"); _pmbCanMove = Fast.Getter<bool>(pmb, "canMove");
            _ccSetGettingOut = Fast.Setter<bool>(_ccT, "gettingOut"); _ccGettingOut = Fast.Getter<bool>(_ccT, "gettingOut"); _ccSitting = Fast.Getter<bool>(_ccT, "is_sitting_inside");
            var miss = new List<string>();
            if (_copShot == null || _copSetShot == null || _copSetSees == null || _copSetSeesChase == null || _copTaser == null || _copAgent == null) miss.Add("PolicemanAI taser state");
            if (_pmStars == null || _pmSetStars == null || _pmStarIcons == null || _pmChasedUI == null || _pmNormalUI == null || _pmSetLeaving == null) miss.Add("wanted stars / chase UI");
            if (_psSetSeen == null || _psSetTazedAnim == null || _psSetDelayCam == null || _psDelayCam == null || _psSetCanInteract == null || _psCanInteract == null) miss.Add("PlayerScript seen / taze / camera flags");
            if (_pcbSetAllowRot == null || _pcbAllowRot == null || _pmbSetCanMove == null || _pmbCanMove == null) miss.Add("PCB.allowRotation / PMB.canMove");
            if (_ccSetGettingOut == null || _ccGettingOut == null || _ccSitting == null) miss.Add("CarController.gettingOut");
            if (miss.Count > 0) _log.Warn("DEATH W7.2 respawn repair partly unavailable (missing: " + string.Join(", ", miss.ToArray()) + "); those items are left as the original set them");
        }

        // Harmony (installed with the death patches): a CopCar that a respawn dismissed must not count down the stars of a
        // chase that started afterwards; and no star count may go below zero (One_Police_Less would index StarsPolice[-2]).
        static void DriveAwayPrefix(object __instance)
        {
            var c = __instance as UnityEngine.Object;
            _inDismissedDriveAway = c != null && _dismissedCars.Remove(c.GetInstanceID());
        }

        static void DriveAwayPostfix() { _inDismissedDriveAway = false; }

        static bool OnePoliceLessPrefix(object __instance)
        {
            var d = _inst; if (d == null || d._pmStars == null) return true;
            try
            {
                if (!_inDismissedDriveAway && d._pmStars(__instance) > 0) return true;
                _starSkips++;
                return false;   // dismissed car leaving (its star was already cleared by the respawn) or the count is already 0
            }
            catch { return true; }
        }

        string Slot { get { return "P" + _world.LocalSlot; } }

        int Pref(string k) { try { return _prefInt(k); } catch { return -1; } }

        // Authoritative world / story revision + heavy / cargo identity (event-driven, one line per transition).
        string Diag()
        {
            var sb = new System.Text.StringBuilder(160);
            sb.Append("region ").Append(Regions.Name(_world.LocalRegion)).Append(" story ").Append(StorySync.Instance != null ? StorySync.Instance.CommittedText : "n/a")
              .Append(" localStory ").Append(Pref("Story")).Append(" worldRev ").Append(_world.Registry != null ? _world.Registry.HeadRev.ToString() : "-")
              .Append(" epoch ").Append(_world.Registry != null ? _world.Registry.Epoch.ToString("X8") : "-");
            if (HeavySync.Instance != null) sb.Append(" | ").Append(HeavySync.Instance.IdentityText);
            if (HeavyCargoSync.Instance != null) sb.Append(" | ").Append(HeavyCargoSync.Instance.IdentityText);
            return sb.ToString();
        }

        // ---- GotCaught ----
        static void CaughtPrefix(object __instance, int __0)
        {
            var d = _inst; if (d == null) return;
            try { d.OnCaughtBegin(__instance, __0); } catch (Exception ex) { d._log.Error("DEATH GotCaught diagnostics failed", ex); }
        }

        void OnCaughtBegin(object gm, int reason)
        {
            bool already = _gmCaught(gm);
            if (_ep.Open && !ReferenceEquals(_epGm, gm)) { _ep.Complete(); _relabelled.Clear(); _ourText.Clear(); }   // previous scene's episode (not yet seen by Update)
            if (!_ep.Begin(reason, already))
            {
                // The original calls GotCaught every frame while a bleeding / tazed player stays down behind the open screen
                // (0.32.1 log: one line per frame). Logged once per episode plus a summary line every 600 calls.
                _dupBegin = true;
                if (DeathRules.LogDuplicate(_ep.Duplicates))
                    _log.Info("DEATH repeated GotCaught(" + reason + ") ignored by the original (episode #" + _ep.Id + " already open, " + _ep.Duplicates + " duplicate(s))");
                return;
            }
            _dupBegin = false;
            _epGm = gm as UnityEngine.Object; _epLoc = _world.LocalRegion; _deaths++; _localDown = true;
            LifeSync.OnLocalDeath(reason, _epLoc);   // W9: one penalty transaction per episode (never on caught-screen choice / respawn)
            // W10: the caught player's pursuit incident ends NOW (officers / cars / helicopter / pending spawns of that incident)
            var pol = NerPolice.Instance; if (pol != null) { try { pol.OnCaught(reason, !DeathRules.IsDeath(reason)); } catch (Exception ex) { _log.Warn("POLICE arrest cleanup failed (" + ex.Message + "): the respawn ends the pursuit") ; } }
            var nw = NerWorld.Instance; if (nw != null) { try { nw.Enc.LifeEnded(DeathRules.Kind(reason) + " GotCaught(" + reason + ") episode #" + _ep.Id); } catch (Exception ex) { _log.Warn("ENCOUNTER life end failed (" + ex.Message + ")"); } }   // W11.3 (G1): after the pursuit ended with its own generation
            var ps = _gmPS(gm);
            RememberPresentation(gm, ps);
            TravelHooks.LastLoadReason = "caught (GotCaught " + reason + ")";
            _log.Info(DeathRules.Kind(reason) + " " + Slot + " GotCaught(" + reason + ") '" + DeathRules.ReasonKey(reason) + "' episode #" + _ep.Id
                + " inVehicle=" + (ps != null && _psInVehicle != null && _psInVehicle(ps)) + " carrying=" + (ps != null && _psCarrying != null && _psCarrying(ps))
                + " teammate=" + (_players != null ? RespawnRules.Teammate(_players.Teammate()).ToString() : "-") + " checkpoints=" + _ring.Count
                + " | before: " + Diag());
            JailSync.Caught(_epLoc);   // 0.1.4: caught inside the Jail ends the attempt for everybody inside (host decides)
        }

        void RememberPresentation(object gm, object ps)
        {
            _haveCaughtPre = false;
            if (!_w7) return;
            try
            {
                _preTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
                var mc = _gmMainCanvas(gm) as CanvasGroup; var so = _gmStoryObj(gm) as CanvasGroup;
                _preMain = mc != null ? mc.alpha : 1f; _preStory = so != null ? so.alpha : 1f;
                _preVolume = AudioListener.volume; _preCursor = ps == null || _psCursorLock(ps);
                _haveCaughtPre = true;
            }
            catch (Exception ex) { _log.Warn("DEATH pre-caught state not recorded (" + ex.Message + "): respawn restores the defaults"); }
        }

        static void CaughtPostfix(object __instance, int __0)
        {
            var d = _inst; if (d == null) return;
            try { d.OnCaughtShown(__instance, __0); } catch (Exception ex) { d._log.Error("DEATH caught screen setup failed (original labels kept)", ex); }
        }

        void OnCaughtShown(object gm, int reason)
        {
            if (_dupBegin) return;   // duplicate call: the screen was set up by the episode's first GotCaught
            var co = _gmCaughtObj(gm) as GameObject;
            if (co == null || !co.activeInHierarchy)
            {
                // hardcore: SelectJail / SelectHideout ran inside GotCaught (both save the live state first)
                _log.Info("DEATH_SCREEN " + Slot + " not shown (original hardcore transition inside GotCaught, saves the live state first)");
                return;
            }
            var interact = InteractSync.Instance;
            if (interact != null) interact.Interrupted();
            var objects = WorldObjectSync.Instance;
            if (objects != null) objects.InterruptLocalReservations();
            // W7.2: exactly three actions on the ORIGINAL buttons (original fonts / layout): Load Save (LOAD CHECKPOINT button),
            // Home (Quit To Menu button -> GameManager.LoadMenu, intercepted in MenuPrefix) and Go to Jail. The original police
            // set (GotCaught IL_0175..IL_019b) is shown for every reason except the bank heist; hardcore keeps its hidden Load.
            string map = _gmMap(gm); bool hardcore = IsHardcore(gm), police = false;
            if (DeathMenuRules.UsePoliceSet(map) && _gmPoliceSet != null && _gmNormalSet != null)
            {
                var ns = _gmNormalSet(gm) as GameObject; var pset = _gmPoliceSet(gm) as GameObject;
                if (ns != null && pset != null)
                {
                    ns.SetActive(false); pset.SetActive(true); police = true;
                    var rl = _gmReloadPolice != null ? _gmReloadPolice(gm) as GameObject : null;
                    if (rl != null) rl.SetActive(DeathMenuRules.LoadSaveOffered(hardcore));
                }
            }
            int nl = RelabelNamed(co, "LOAD CHECKPOINT", DeathMenuRules.LoadSaveKey);
            int nh = RelabelQuit(co, DeathMenuRules.HomeKey);
            _log.Info("DEATH_SCREEN " + Slot + " shown (" + DeathRules.ReasonKey(reason) + "): options " + (police ? (DeathMenuRules.LoadSaveOffered(hardcore) ? "Load Save, " : "") + "Home, Go to Jail" : "Load Save, Home (bank heist: original set without jail)")
                + " [" + nl + " load / " + nh + " home label(s) set from the game's own keys '" + DeathMenuRules.LoadSaveKey + "' / '" + DeathMenuRules.HomeKey + "']; game paused locally (original timeScale 0), network continues");
            if (nh == 0) _log.Warn("DEATH_SCREEN " + Slot + ": Quit To Menu label not found (button still leads Home)");
        }

        string Loc(string key)
        {
            if (_getText == null) return null;
            try { return _getText.Invoke(null, new object[] { key }) as string; } catch { return null; }
        }

        int RelabelNamed(GameObject caughtObj, string name, string key)
        {
            string text = Loc(key);
            if (string.IsNullOrEmpty(text)) return 0;
            int n = 0;
            foreach (var t in caughtObj.GetComponentsInChildren<Transform>(true))
                if (t.name == name) n += SetTexts(t, text, null, true);
            return n;
        }

        // the quit button: its Text shows the localized "QuitToMenu" (or its object is named Quit...); only those labels change
        int RelabelQuit(GameObject caughtObj, string key)
        {
            string text = Loc(key), quit = Loc("QuitToMenu");
            if (string.IsNullOrEmpty(text)) return 0;
            int n = 0;
            foreach (var t in caughtObj.GetComponentsInChildren<Transform>(true))
            {
                bool named = t.name.IndexOf("quit", StringComparison.OrdinalIgnoreCase) >= 0;
                n += SetTexts(t, text, named ? null : quit, named);   // a named button: its child label too
            }
            return n;
        }

        // sets the UI Text components on t (and below it when recurse); with match only those whose current text equals match
        int SetTexts(Transform t, string text, string match, bool recurse)
        {
            int n = 0;
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null || c.GetType().FullName != "UnityEngine.UI.Text") continue;
                var p = c.GetType().GetProperty("text");
                if (p == null) continue;
                string cur = p.GetValue(c, null) as string;
                if (match != null && !string.Equals((cur ?? "").Trim(), match.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (cur == text) { n++; continue; }
                if (!_relabelled.ContainsKey(c)) _relabelled[c] = cur;
                _ourText[c] = text;
                p.SetValue(c, text, null); n++;
            }
            if (recurse)
                for (int i = 0; i < t.childCount; i++) n += SetTexts(t.GetChild(i), text, match, true);
            return n;
        }

        // ---- checkpoint loads ----
        // GameManager.LoadProfile(slot): File.Copy of the slot over saveData.thief, then LoadCheckpoint (IL_0057..IL_009f).
        // Refused before the copy: the session's save file is never replaced by another slot.
        static bool LoadProfilePrefix(int __0)
        {
            var d = _inst; if (d == null) return true;
            try
            {
                if (DeathRules.Decide(true, LoadSource.SaveSlot) != LoadDecision.Refuse) return true;
                d._refusedLoads++;
                d._log.Info("CHECKPOINT_LOAD " + d.Slot + " " + DeathRules.SourceName(LoadSource.SaveSlot) + " slot " + __0 + " refused during the multiplayer session (no file copied, no reload); allowed again after the session ends");
            }
            catch { }
            return false;
        }

        static bool LoadCheckpointPrefix(object __instance)
        {
            var d = _inst; if (d == null) return true;
            try { return d.OnLoadCheckpoint(__instance); }
            catch (Exception ex) { d._log.Error("CHECKPOINT_LOAD handler failed: load refused during the session (fail closed)", ex); return false; }
        }

        bool OnLoadCheckpoint(object gm)
        {
            var co = _gmCaughtObj(gm) as GameObject;
            // callers (verified): caught-screen buttons, PAUSE MENU/Load save?/Yes, LoadProfile (refused in its own prefix)
            LoadSource src = _gmCaught(gm) && co != null && co.activeInHierarchy ? LoadSource.CaughtScreen : LoadSource.PauseMenu;
            var dec = DeathRules.Decide(true, src);
            if (dec == LoadDecision.Refuse)
            {
                _refusedLoads++;
                _log.Info("CHECKPOINT_LOAD " + Slot + " " + DeathRules.SourceName(src) + " refused during the multiplayer session (it would reload the older disk save and roll back the shared world); allowed again after the session ends");
                return false;
            }
            if (!_ep.TryChoose(DeathChoice.Respawn, Now)) { _dupClicks++; _log.Info("DEATH_SCREEN " + Slot + " repeated choice ignored (episode #" + _ep.Id + " already chose " + _ep.Choice + ")"); return false; }
            _log.Info("DEATH_SCREEN " + Slot + " choice Load Save (episode #" + _ep.Id + "); CHECKPOINT_LOAD " + DeathRules.SourceName(src) + " replaced: GameManager.LoadCheckpoint NOT called; respawn in place (W9: no personal rollback; the death was charged once at episode begin)");
            Respawn(gm);
            return false;
        }

        void Respawn(object gm)
        {
            var co = _gmCaughtObj(gm) as GameObject;
            string why = null;
            if (DeathRules.ContinueReturnsToCell(_world.LocalRegion))
            {
                _log.Info("RESPAWN " + Slot + " episode #" + _ep.Id + ": caught inside the jail -> original SelectJail (back to the cell, live state saved first) | before: " + Diag());
                bool ok = false;
                try { _jailReturn = true; TravelHooks.LastLoadReason = "caught inside the jail (episode #" + _ep.Id + ")"; AccessTools.Method(gm.GetType(), "SelectJail", Type.EmptyTypes).Invoke(gm, null); ok = _gmDisableSound(gm); }
                catch (Exception ex) { _log.Error("RESPAWN jail return threw", ex); }
                finally { _jailReturn = false; }
                if (ok) { _respawns++; return; }
                _failures++; _ep.Failed();
                if (co != null && !co.activeSelf) co.SetActive(true);
                _log.Warn("RESPAWN failure " + Slot + ": the original jail transition did not start; caught screen stays open");
                return;
            }
            if (_w7)
            {
                try { if (RespawnInPlace(gm, co, out why)) return; }
                catch (Exception ex) { why = "exception " + ex.GetType().Name + ": " + ex.Message; _log.Error("RESPAWN in-place failed", ex); }
            }
            else why = "in-place bridge unavailable";
            int region = _world.LocalRegion;
            if (!RespawnRules.HideoutFallbackAllowed(region))
            {
                // W7.1: never a cross-region move. The caught screen stays open: Continue again (the teammate may have moved,
                // police may have left), Go to Jail or Quit to menu - all original paths.
                _failures++; _retries++; _ep.Failed();
                if (co != null && !co.activeSelf) co.SetActive(true);
                _log.Warn("RESPAWN failure " + Slot + ": " + why + " -> NOT moved to another region (" + Regions.Name(region) + " kept); caught screen stays open: retry Load Save, Home or Go to Jail | " + Diag());
                return;
            }
            // Fallback (W6C.1), only inside the hideout itself: the original hideout transition saves the live state first.
            _fallbacks++;
            _log.Warn("RESPAWN fallback " + Slot + ": " + why + " -> original SelectHideout transition (live state saved first, hideout spawn) | before: " + Diag());
            bool started = false;
            try
            {
                if (co != null) co.SetActive(false);   // as SelectJail IL_0001-0007 / LoadCheckpoint IL_001c-0023
                TravelHooks.LastLoadReason = "multiplayer respawn fallback (episode #" + _ep.Id + ")";
                _selectHideout.Invoke(gm, null);
                started = _gmDisableSound(gm);       // LoadWait sets disablesound before its first yield
            }
            catch (Exception ex) { _log.Error("RESPAWN SelectHideout threw", ex); }
            if (started) { _respawns++; return; }
            _failures++; _ep.Failed();
            if (co != null) co.SetActive(true);
            _log.Warn("RESPAWN failure " + Slot + ": the original hideout transition did not start (travel hook refused / exception); caught screen shown again, choose again");
            return;
        }

        // ---- W7 in-place respawn ----
        bool RespawnInPlace(object gm, GameObject caughtObj, out string why)
        {
            why = null;
            var ps = _gmPS(gm); var psc = ps as Component;
            if (psc == null) { why = "no local PlayerScript"; return false; }
            if (_placePending) { why = "a placement is already pending"; return false; }
            var t0 = Stopwatch.GetTimestamp();
            var here = psc.transform.position;
            var mate = _players.Teammate();
            var mateState = RespawnRules.Teammate(mate);
            _vehicles.RegionSpawnPoints(here, _spawns);
            _ring.NewestFirst(_ringScene, _cps);
            Vector3 carPos; string carWhat;
            bool hasCar = _vehicles.RespawnVehicle(ps as UnityEngine.Object, here, out carPos, out carWhat);
            RespawnRules.Anchors(hasCar, new Vec3(carPos.x, carPos.y, carPos.z), mate, _cps, _spawns, _ring.HasSceneStart, _ring.SceneStart, _anchors);
            CollectPolice(ps);
            Vector3 feet = Vector3.zero; RespawnAnchor used = default(RespawnAnchor); int tested = 0; bool found = false, policeRelaxed = false;
            for (int pass = 0; pass < 2 && !found; pass++)
            {
                if (pass == 1) { if (_police.Count == 0) break; policeRelaxed = true; }
                foreach (var a in _anchors)
                {
                    RespawnRules.Candidates(a, _world.LocalSlot, _cand);
                    var anchor = new Vector3(a.Pos.X, a.Pos.Y, a.Pos.Z);
                    for (int i = 0; i < _cand.Count && tested < RespawnRules.MaxCandidates; i++)
                    {
                        tested++;
                        if (!_vehicles.RespawnSpot(new Vector3(_cand[i].X, _cand[i].Y, _cand[i].Z), anchor, pass == 0 ? _police : null, RespawnRules.PoliceClearance, out feet)) continue;
                        used = a; found = true; break;
                    }
                    if (found || tested >= RespawnRules.MaxCandidates) break;
                }
            }
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (!found)
            {
                why = "no validated position in " + Regions.Name(_world.LocalRegion) + " (" + _anchors.Count + " anchor(s), " + tested + " candidate(s), teammate " + mateState + ", " + ms.ToString("0.00") + " ms)";
                return false;
            }
            _log.Info("RESPAWN begin " + Slot + " episode #" + _ep.Id + ": in place, " + used.Kind + " (own car " + (hasCar ? carWhat : "none") + ", teammate " + mateState + ", " + _cps.Count + " own checkpoint(s), "
                + _police.Count + " police" + (policeRelaxed ? ", police clearance relaxed" : "") + ") -> " + Fmt(feet) + ", " + Vector3.Distance(here, feet).ToString("0.0") + " m from the capture point; "
                + tested + " candidate(s) in " + ms.ToString("0.00") + " ms | before: " + Diag());
            Restore(gm, ps, caughtObj);
            if (_guard != null) _guard.Arm();   // W9: stale police callbacks of the ended encounter
            _interruptedCar = _psInVehicle(ps) ? _currentCar(ps) as Component : null;
            string seat = _vehicles.ReleaseSeatForRespawn(ps as UnityEngine.Object);
            if (_leavingSpot != null) seat = "original HidingSpot.Unhide";
            if (seat != null)
            {
                // the original exit (ExitRunningCar) places the player beside the car over ~0.6 s: place after it finished
                _placePending = true; _placeFeet = feet; _placeAt = Now + 1.0; _placeWhat = used.Kind + " after " + seat;
                _log.Info("RESPAWN " + Slot + ": " + seat + "; placement deferred 1.0 s");
            }
            else Place(feet, used.Kind.ToString());
            _sanityPending = true; _sanityAt = Now + (seat != null ? 2.0 : 1.5);
            _respawns++; _inPlace++;
            _ep.Complete(); _epGm = null; _relabelled.Clear(); _ourText.Clear(); _localDown = false;
            var polR = NerPolice.Instance; if (polR != null) polR.OnRespawned();   // W10: the arrest is over, new pursuits are legitimate
            return true;
        }

        void CollectPolice(object ps)
        {
            _police.Clear();
            try
            {
                var pm = _psPolice(ps);
                if (pm == null) return;
                AddPositions(_pmCops(pm) as IList); AddPositions(_pmCars(pm) as IList);
            }
            catch { }
        }

        void AddPositions(IList list)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count && _police.Count < 16; i++)
            {
                var c = list[i] as Component;
                if (c == null || !c.gameObject.activeInHierarchy) continue;
                var p = c.transform.position; _police.Add(new Vec3(p.x, p.y, p.z));
            }
        }

        // One-shot discovery only on an interrupted minigame. Require the exact local PlayerScript and
        // the controller's own live flag before calling its original cancel path.
        static Component ActiveController(object ps, string name, string flag)
        {
            var type = AccessTools.TypeByName(name);
            var player = AccessTools.Field(type, "PS"); var active = AccessTools.Field(type, flag);
            if (player == null || active == null) return null;
            foreach (Component c in UnityEngine.Object.FindObjectsOfType(type))
                if (ReferenceEquals(player.GetValue(c), ps) && (bool)active.GetValue(c)) return c;
            return null;
        }

        static bool ActiveUI(object ps, string field)
        {
            var go = AccessTools.Field(ps.GetType(), field).GetValue(ps) as GameObject;
            return go != null && go.activeSelf;
        }

        void CloseLocalInteraction(object ps)
        {
            _leavingSpot = null;
            if (_psHiding(ps))
            {
                var spot = _spot(ps) as MonoBehaviour;
                if (spot != null && spot.isActiveAndEnabled)
                {
                    // GetInn and UnhideIE write the same player transform. Only this occupied spot is interrupted.
                    spot.StopAllCoroutines();
                    _exitSpot(spot); _leavingSpot = spot;
                }
                else _unhide(ps);
            }
            if (_psHacking(ps)) _pdaOff(ps);
            if (_psLockpicking(ps)) CloseMinigame(ps);
            if (_psLaptop(ps)) _hand(ps); // ActivateWep clears isHackingLaptop and stows the original model
        }

        void CloseMinigame(object ps)
        {
            var interact = InteractSync.Instance;
            if (interact != null && interact.ClosePanelRig()) return;
            if (UnityEngine.SceneManagement.SceneManager.GetSceneByName("HackingPuzzle").isLoaded)
            { _puzzleOff(ps); return; }
            Component rig;
            if (ActiveUI(ps, "SafeControls") && (rig = ActiveController(ps, "SafeMaster", "isEnabled")) != null)
            { Fast.Call0(rig.GetType(), "StopCracking")(rig); return; }
            if (ActiveUI(ps, "MedLockInfo"))
            {
                rig = ActiveController(ps, "MediumLockMaster", "isOn") ?? ActiveController(ps, "MediumLockBMaster", "isOn");
                if (rig != null) Fast.Call0(rig.GetType(), "StopLock")(rig);
                else Fast.Call0(ps.GetType(), "MedLockDisable")(ps);
                return;
            }
            if (ActiveUI(ps, "LockpickingInfo"))
            {
                var type = AccessTools.TypeByName("MadGoatLockpickSystem.MadGoatLockpickMaster");
                foreach (Component master in UnityEngine.Object.FindObjectsOfType(type))
                {
                    if (!ReferenceEquals(AccessTools.Field(type, "PS").GetValue(master), ps)) continue;
                    var camera = AccessTools.Field(type, "lockpickRenderCamera").GetValue(master) as Camera;
                    if (camera == null || !camera.gameObject.activeSelf) continue;
                    if (!(bool)AccessTools.Field(type, "isQuitting").GetValue(master)) Fast.Call0(type, "Cancel")(master);
                    return;
                }
                _lockOff(ps);
                return;
            }
            if (ActiveUI(ps, "WindowCutInfo2")) { _cutOff(ps); return; }
            if (ActiveUI(ps, "CarAlarmMinigame")) { Fast.Call0(ps.GetType(), "CarAlarmDisable")(ps); return; }
            if (ActiveUI(ps, "parcelMinigameObj"))
            {
                var go = (GameObject)AccessTools.Field(ps.GetType(), "parcelMinigameObj").GetValue(ps);
                rig = go.GetComponent(AccessTools.TypeByName("ParcelMinigame"));
                if (rig != null) { Fast.Call0(rig.GetType(), "QuitMinigame")(rig); return; }
            }
            rig = ActiveController(ps, "Voltage_Minigame", "canQuit");
            if (rig != null) { Fast.Call0(rig.GetType(), "CloseMinigame")(rig); return; }
            rig = ActiveController(ps, "DrillingCarDoor", "isDrilling");
            if (rig != null) { Fast.Call0(rig.GetType(), "QuitDrill")(rig); return; }
            rig = ActiveController(ps, "CableMinigame", "isOn");
            if (rig != null) { Fast.Call0(rig.GetType(), "QuitIt")(rig); return; }
            rig = ActiveController(ps, "AutoLockpick_Manager", "isOn");
            if (rig != null)
            {
                // AutoLockpick_Manager.Update 0066..007f has no separate cancel method.
                AccessTools.Field(rig.GetType(), "isOn").SetValue(rig, false);
                ((GameObject)AccessTools.Field(rig.GetType(), "to_activate").GetValue(rig)).SetActive(false);
                _autoOff(ps); return;
            }
            _log.Warn("RESPAWN unidentified active minigame, no generic flag reset");
        }

        // Undo exactly what GotCaught / GetTazed / CollapseFromGas set (see the file header), then the personal pursuit.
        void Restore(object gm, object ps, GameObject caughtObj)
        {
            _gmSetCaught(gm, false);
            Time.timeScale = _haveCaughtPre ? _preTimeScale : 1f;
            if (caughtObj != null) caughtObj.SetActive(false);
            var mc = _gmMainCanvas(gm) as CanvasGroup; if (mc != null) mc.alpha = _haveCaughtPre ? _preMain : 1f;
            var so = _gmStoryObj(gm) as CanvasGroup; if (so != null) so.alpha = _haveCaughtPre ? _preStory : 1f;
            AudioListener.volume = _haveCaughtPre ? _preVolume : 1f;
            bool interrupted = _psLockpicking(ps) || _psHacking(ps) || _psHiding(ps);
            try { CloseLocalInteraction(ps); }
            catch (Exception ex) { _log.Error("RESPAWN original interaction teardown incomplete", ex); }
            _psSetCursorLock(ps, interrupted || !_haveCaughtPre || _preCursor);
            // taze / gas state (GetTazed IL_0057..IL_00a8)
            _psSetTazed(ps, 0f); _psSetCaughtUp(ps, false); _psSetHideHands(ps, false); _psSetCanAttack(ps, true); _psSetEnemy(ps, null); _psSetLookAtEnemy(ps, false);
            string camera = RestoreCarCamera(gm);
            // controls (GotCaught IL_00e9 / IL_00fa; PlayerScript.Update re-disables them only while caughtUp)
            var pmb = _psPMB(ps) as Behaviour; if (pmb != null) pmb.enabled = true;
            var pcb = _psPCB(ps) as Behaviour; if (pcb != null) pcb.enabled = true;
            _psHeal(ps);   // original full heal (bleeding off, blood fill 1)
            string status = ClearStatus(ps);
            string carried = DropCarried(ps);
            string chase = EndPersonalPursuit(ps);
            string flags = RepairPlayerFlags(ps);
            string open = (_psLockpicking(ps) ? " lockpicking" : "") + (_psHacking(ps) ? " hacking" : "") + (_psHiding(ps) ? " hiding" : "");
            _log.Info("RESPAWN " + Slot + " state restored: caught / caughtUp cleared, timeScale " + Time.timeScale.ToString("0.##") + ", HUD alpha " + (mc != null ? mc.alpha.ToString("0.##") : "-")
                + ", controls on, healed" + (status != null ? ", " + status : "") + (carried != null ? ", " + carried : "") + (chase != null ? ", " + chase : "") + (flags != null ? ", " + flags : "") + (camera != null ? ", " + camera : "") + (open.Length > 0 ? "; still open:" + open : ""));
        }

        // W9 (WP7): the caught screen pauses the game (timeScale 0), so the original 30 s pepper-spray timer (PlayerScript.Update
        // IL_1023..IL_1040, scaled deltaTime) never ran out and the respawned player stayed blurred / unable to run. The
        // respawn ends the effect exactly the way the original expiry does (IL_1040..IL_10b4: wasSprayed false, canRun back
        // unless carrying); the original else-branch then shrinks BlurHole.Size and disables it itself (no abrupt cut). Gas:
        // inhaled_gas 0 (as the original respirator path IL_18c0) -> Update IL_194f..IL_198e fades and disables dither_effect. Bleeding / taser: Heal() and the taze bridge above.
        // Alcohol (drunkLevel) is a self-applied saved state (SaveGame IL_01fa) and stays as the original keeps it.
        string ClearStatus(object ps)
        {
            string r = null;
            try
            {
                if (_psSprayed != null && _psSetSprayed != null && _psSprayed(ps))
                {
                    _psSetSprayed(ps, false); if (_psSetSprayTimer != null) _psSetSprayTimer(ps, 0f);
                    var pmb = _psPMB(ps); if (pmb != null && _pmbSetCanRun != null) _pmbSetCanRun(pmb, _psCarryingFlag == null || !_psCarryingFlag(ps));
                    var cough = _psCough != null ? _psCough(ps) as AudioSource : null; if (cough != null && cough.isPlaying) cough.Stop();
                    r = "pepper spray ended (original expiry path)";
                }
                if (_psGas != null && _psSetGas != null && _psGas(ps) > 0f) { float g = _psGas(ps); _psSetGas(ps, 0f); r = (r != null ? r + ", " : "") + "inhaled gas " + g.ToString("0.#") + " -> 0"; }
                string snap = SnapScreenEffects(ps);
                if (snap != null) r = (r != null ? r + ", " : "") + snap;
            }
            catch (Exception ex) { _log.Warn("RESPAWN status cleanup incomplete (" + ex.Message + ")"); }
            return r;
        }

        // W9.1 (WP9): the original end of both effects is a FADE (Update IL_106a..IL_10af: BlurHole.Size -= 4/s down to 1,
        // then enabled=false; IL_194f..IL_198e: DitherOffset.Distance.x -= 3/s down to 2, then enabled=false). From the
        // 15 cap (IL_0fff) that is ~3.5 s of blur after the respawn. The respawn jumps straight to the original END state
        // of each fade (same field values, same disabled component) so the first playable frame is clean; a new spray
        // re-enables the filter through the original IL_0fdc path. Only these two player-camera filters are touched.
        string SnapScreenEffects(object ps)
        {
            string r = null;
            var blur = SnapFilter(ps, "blurHole", "Size", 1f, false);
            if (blur != null) r = "spray blur " + blur;
            var dith = SnapFilter(ps, "dither_effect", "Distance", 2f, true);
            if (dith != null) r = (r != null ? r + ", " : "") + "gas dither " + dith;
            return r;
        }

        static string SnapFilter(object ps, string field, string member, float end, bool vectorX)
        {
            var fi = ps.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var b = fi != null ? fi.GetValue(ps) as Behaviour : null;
            if (b == null || !b.enabled) return null;
            var mf = b.GetType().GetField(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            string was = "?";
            if (mf != null)
            {
                if (vectorX) { var v = (Vector2)mf.GetValue(b); was = v.x.ToString("0.#"); if (v.x > end) { v.x = end; mf.SetValue(b, v); } }
                else { float f = (float)mf.GetValue(b); was = f.ToString("0.#"); if (f > end) mf.SetValue(b, end); }
            }
            b.enabled = false;
            return was + " -> off (original fade end state)";
        }

        // The original arrest path drops a carried heavy object where the player was taken (GetTazed IL_000b..IL_0051, without
        // the push); a death by bleeding / gas while carrying does the same here, so the object stays tracked (HeavySync's
        // DropHeavy postfix commits it) and recoverable at the capture point - never teleported, hidden or destroyed.
        string DropCarried(object ps)
        {
            if (!_psCarrying(ps)) return null;
            var t = _psCarryItem(ps) as Transform;
            _psSetCarrying(ps, false);
            var p = t != null ? t.GetComponent(_pickT) : null;
            if (p != null) _pickDrop(p);
            _psSetCarryItem(ps, null);
            return "carried object dropped at the capture point (original DropHeavy)" + (t != null ? " '" + t.name + "'" : "");
        }

        string EndPersonalPursuit(object ps)
        {
            var pm = _psPolice(ps);
            bool chase = _psChase(ps);
            IList cops = pm != null ? _pmCops(pm) as IList : null, cars = pm != null ? _pmCars(pm) as IList : null;
            int nCops = cops != null ? cops.Count : 0, nCars = cars != null ? cars.Count : 0;
            if (!chase && nCops == 0 && nCars == 0 && (pm == null || _pmStars == null || _pmStars(pm) <= 0)) return null;
            _psSetChase(ps, false);   // FIRST: End_Chase (via One_Police_Less) now returns at its guard
            _psSetFollowed(ps, false);
            if (pm != null)
            {
                _pmSetOnScene(pm, false); _pmSetDetection(pm, false);
                var ui = _pmChaseUI(pm) as Animation; if (ui != null && chase) ui.Play("Police_Chase_UI2");
                var mm = _pmMinimap(pm) as Animation; if (mm != null && chase) mm.Play("minimap_cop_off");
            }
            int back = 0, away = 0, unfrozen = 0;
            string stars = ClearWanted(pm, cars);
            if (nCops > 0)
            {
                var snap = Snapshot(cops);
                if (_guard != null) _guard.MarkStaleCops(snap);   // W9.1: no sight / taser on the respawned player any more
                foreach (var c in snap)
                {
                    try
                    {
                        if (c == null || !((Component)c).gameObject.activeInHierarchy) continue;
                        if (EndTaser(c)) unfrozen++;
                        _copBack(c); back++;
                    }
                    catch { }
                }
            }
            else if (nCars > 0) { foreach (var c in Snapshot(cars)) { try { if (c != null && ((Component)c).gameObject.activeInHierarchy) { _carAway(c); away++; } } catch { } } }
            return "personal pursuit ended without escape credit (chase " + chase + ", " + back + " policemen back to their car"
                + (unfrozen > 0 ? " (" + unfrozen + " released from the taser pose)" : "") + ", " + away + " police car(s) driving away" + (stars != null ? "; " + stars : "") + ")";
        }

        // A cop frozen in the taser pose (shot) ignores SendBackToCar: undo exactly what its taser branch set on the cop.
        bool EndTaser(object cop)
        {
            if (_copShot == null || !_copShot(cop)) { if (_copSetSees != null) { _copSetSees(cop, false); _copSetSeesChase(cop, false); } return false; }
            _copSetShot(cop, false); _copSetSees(cop, false); _copSetSeesChase(cop, false);
            var taser = _copTaser(cop) as GameObject; if (taser != null) taser.SetActive(false);
            var agent = _copAgent(cop) as Behaviour; if (agent != null) agent.enabled = true;
            return true;
        }

        // Wanted level of this instance back to "no chase": stars 0 and hidden, chase HUD back to normal, the original's own
        // end-of-chase PoliceAreaUI cleanup. The dismissed cars are remembered so their later DriveAway does not count down a new
        // chase (OnePoliceLessPrefix). No escape side effects (End_Chase is never called).
        string ClearWanted(object pm, IList cars)
        {
            if (pm == null || _pmStars == null || _pmSetStars == null) return null;
            int was = _pmStars(pm);
            if (cars != null) foreach (var c in cars) { var o = c as UnityEngine.Object; if (o != null) _dismissedCars.Add(o.GetInstanceID()); }
            _pmSetStars(pm, 0); _pmSetLeaving(pm, false);
            var icons = _pmStarIcons(pm) as Array;
            if (icons != null) foreach (var i in icons) { var b = i as Behaviour; if (b != null) b.enabled = false; }
            var chased = _pmChasedUI(pm) as GameObject; if (chased != null) chased.SetActive(false);
            var normal = _pmNormalUI(pm) as GameObject; if (normal != null) normal.SetActive(true);
            int areas = 0;
            try { foreach (var g in GameObject.FindGameObjectsWithTag("PoliceAreaUI")) { UnityEngine.Object.Destroy(g); areas++; } } catch { }
            return "wanted stars " + was + " -> 0" + (areas > 0 ? ", " + areas + " police area marker(s) removed" : "") + (_dismissedCars.Count > 0 ? ", " + _dismissedCars.Count + " dismissed car(s)" : "");
        }

        // Player-side flags a taze / interrupted original sequence leaves behind (scene-start values; see ResolveRepair).
        // 0.1.9: the original ends an arrest by loading a scene, so nothing in it ever takes the caught camera back. Left on, it re-aims the
        // shared TPP camera at the officer every frame before RHC_HovercraftCamera.LateUpdate (which accumulates the mouse look in that same
        // rotation), so the next car could not be looked around in; and the detached camera stayed on after leaving the car. Once per respawn,
        // after lookAtEnemy is cleared (TPP_Camera_Controller.Update would switch it on again). Drivers and passengers use the same camera.
        string RestoreCarCamera(object gm)
        {
            if (_gmTpp == null || _tppStandard == null || _tppCaught == null || _tppHolder == null || _jcgSetTarget == null) return null;
            try
            {
                var ctl = _gmTpp(gm) as Component; if (ctl == null) return null;
                var caught = _tppCaught(ctl) as Behaviour; var standard = _tppStandard(ctl) as Behaviour; var holder = _tppHolder(ctl) as GameObject;
                if (caught == null || standard == null || holder == null) return null;
                bool was = caught.enabled, detached = caught.transform.parent != holder.transform;
                if (!was && !detached && standard.enabled) return null;
                caught.enabled = false; _jcgSetTarget(caught, null);
                if (detached) caught.transform.SetParent(holder.transform, true);
                standard.enabled = true;
                return "car camera restored (caught camera " + (was ? "off" : "was off") + (detached ? ", back under " + holder.name : "") + ")";
            }
            catch (Exception ex) { _log.Error("RESPAWN car camera not restored", ex); return null; }
        }

        string RepairPlayerFlags(object ps)
        {
            var sb = new System.Text.StringBuilder();
            if (_psSetSeen != null) { _psSetSeen(ps, false); _psSetTazedAnim(ps, false); }
            if (_psDelayCam != null && _psDelayCam(ps)) { _psSetDelayCam(ps, false); sb.Append(" delayCameraMovement"); }
            var pcb = _psPCB(ps); if (pcb != null && _pcbAllowRot != null && !_pcbAllowRot(pcb)) { _pcbSetAllowRot(pcb, true); sb.Append(" PCB.allowRotation"); }
            var pmb = _psPMB(ps); if (pmb != null && _pmbCanMove != null && !_pmbCanMove(pmb)) { _pmbSetCanMove(pmb, true); sb.Append(" PMB.canMove"); }
            if (_psCanInteract != null && !_psCanInteract(ps)) { _psSetCanInteract(ps, true); sb.Append(" canInteract"); }
            return sb.Length > 0 ? "repaired:" + sb : null;
        }

        // 1.5 s after a respawn (any original car exit finished): on foot, every control the original exit / taze sequences turn
        // off must be on again, and no car may still be flagged "getting out" without its driver (blocks the next entry).
        void SanityAfterRespawn(object ps)
        {
            if (ps == null || !RespawnRules.RepairOnFoot(_psInVehicle(ps), _psLockpicking(ps), _psHiding(ps), _psHacking(ps), _localDown)) { _log.Info("RESPAWN sanity " + Slot + ": skipped (no player, new capture, vehicle or active interaction)"); return; }
            var sb = new System.Text.StringBuilder();
            var pcbB = _psPCB(ps) as Behaviour; if (pcbB != null && !pcbB.enabled) { pcbB.enabled = true; sb.Append(" PCB.enabled"); }
            var pmbB = _psPMB(ps) as Behaviour; if (pmbB != null && !pmbB.enabled) { pmbB.enabled = true; sb.Append(" PMB.enabled"); }
            string flags = RepairPlayerFlags(ps); if (flags != null) sb.Append(' ').Append(flags);
            var car = _interruptedCar; _interruptedCar = null;
            if (car != null && _ccGettingOut != null && _ccGettingOut(car) && !_ccSitting(car))
            {
                _ccSetGettingOut(car, false); sb.Append(" '").Append(car.name).Append("'.gettingOut");
            }
            _log.Info("RESPAWN sanity " + Slot + ": " + (sb.Length > 0 ? "restored" + sb : "controls, camera and car entry state as the original sets them"));
        }

        static List<object> Snapshot(IList l) { var r = new List<object>(l.Count); foreach (var o in l) r.Add(o); return r; }

        void Place(Vector3 feet, string what)
        {
            if (!_vehicles.SpawnPlace(feet)) { _log.Warn("RESPAWN " + Slot + ": placement failed (no local player); player stays where it was"); return; }
            _log.Info("RESPAWN complete " + Slot + " (episode #" + _ep.Id + "): in place near " + what + " at " + Fmt(feet) + " | after: " + Diag());
        }

        static string Fmt(Vector3 v) { return v.x.ToString("0.0") + "," + v.y.ToString("0.0") + "," + v.z.ToString("0.0"); }

        // ---- 0.1.4 cooperative Jail attempt (JailSync) ----
        internal bool EpisodeOpen { get { return _ep.Open && !_ep.Chosen; } }
        internal bool JailPlacementOpen { get { return _jailArrivalAt > 0; } }
        internal bool PauseMenuOpen
        {
            get { try { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; var o = ps != null && _pauseObj != null ? _pauseObj(ps) as GameObject : null; return o != null && o.activeInHierarchy; } catch { return false; } }
        }
        static Func<object, object> _pauseObj, _psInv; static Func<object, int> _timesCaught, _pickId; static Action<object, int> _setTimesCaught; static Func<object, bool> _hardcore; static Action<object, bool> _setHardcore; static Action<string, int> _prefSet;
        static void ResolveJail()
        {
            var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var inv = AccessTools.TypeByName("Inventory"); var sp = AccessTools.TypeByName("SPrefs"); var pick = AccessTools.TypeByName("Pickupable");
            _pauseObj = Fast.Getter<object>(ps, "PauseMenuObj"); _psInv = Fast.Getter<object>(ps, "invScript"); _timesCaught = Fast.Getter<int>(inv, "timesCaught"); _setTimesCaught = Fast.Setter<int>(inv, "timesCaught");
            _hardcore = Fast.Getter<bool>(gm, "isHardcore"); _setHardcore = Fast.Setter<bool>(gm, "isHardcore"); _pickId = Fast.Getter<int>(pick, "item_ID");
            var si = AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }); if (si != null) _prefSet = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), si);
        }

        // Runs the original SelectJail for a participant of the reset. caught = this player's capture ended the attempt; the teammate was
        // not arrested: no "times caught", no hardcore confiscation. false = no load here (already leaving the Jail).
        internal bool JailRestart(object gm, bool caught, out string why)
        {
            var ps = _gmPS(gm);
            if (_gmDisableSoundSafe(gm))
            {
                bool toJail = _jailArrivalAt > 0 && ReferenceEquals(_jailGmOld, gm);   // hardcore GotCaught / the player's own choice already started it
                why = toJail ? "the original transition was already running" : "this player is already travelling"; return toJail;
            }
            if (ps == null || !_psInJail(ps)) { why = "this player is not a prisoner"; return false; }
            if (_pauseObj == null) ResolveJail();
            if (_ep.Open && !_ep.Chosen) _ep.TryChoose(DeathChoice.Respawn, Now);
            bool own = caught || _ep.Open, hard = false; object inv = null; int times = 0;
            if (!own)
            {
                var nw = NerWorld.Instance; if (nw != null) nw.Enc.LifeEnded("jail attempt reset");   // alarms and calls against this player end with the attempt
                var it = InteractSync.Instance; if (it != null) it.Interrupted();
                var ob = WorldObjectSync.Instance; if (ob != null) ob.InterruptLocalReservations();
                inv = _psInv != null ? _psInv(ps) : null; if (inv != null && _timesCaught != null && _setTimesCaught != null) { times = _timesCaught(inv); _setTimesCaught(inv, times - 1); }
                hard = _hardcore != null && _setHardcore != null && _hardcore(gm);
            }
            bool ok = false;
            try
            {
                _jailReturn = true; TravelHooks.LastLoadReason = "jail attempt reset";
                if (hard) _setHardcore(gm, false);
                AccessTools.Method(gm.GetType(), "SelectJail", Type.EmptyTypes).Invoke(gm, null); ok = _gmDisableSound(gm);
            }
            catch (Exception ex) { _log.Error("JAIL restart threw", ex); }
            finally { _jailReturn = false; if (hard) _setHardcore(gm, true); }
            if (ok) { if (_ep.Open) _respawns++; why = own ? "caught" : "teammate caught; no arrest recorded for this player"; return true; }
            if (inv != null && _setTimesCaught != null) _setTimesCaught(inv, times);
            _failures++; if (_ep.Open) { _ep.Failed(); var co = _gmCaughtObj(gm) as GameObject; if (co != null && !co.activeSelf) co.SetActive(true); }
            why = "the original transition did not start"; return false;
        }

        // Hardcore: items confiscated earlier that still lie in the Jail (JailItems.LoadItems) survive a reset (JailAttemptRules.MergeConfiscated).
        readonly List<int> _oldJail = new List<int>(30); readonly Dictionary<int, int> _lying = new Dictionary<int, int>();
        void RememberConfiscated()
        {
            _oldJail.Clear(); _lying.Clear();
            if (_world.LocalRegion != JailRules.JailRegion || _prefInt == null) return;
            for (int k = 0; k < P2Inventory.MaxJail; k++) { int id = _prefInt("ItemJail" + k); if (id > 0) _oldJail.Add(id); }
            if (_oldJail.Count == 0) return;
            if (_pauseObj == null) ResolveJail();
            if (_pickId == null || _pickT == null) { _oldJail.Clear(); return; }
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_pickT))   // once per reset, only with confiscated items
            {
                int id = _pickId(o), n; if (!_oldJail.Contains(id) || !o.name.EndsWith("(Clone)", StringComparison.Ordinal)) continue;
                _lying.TryGetValue(id, out n); _lying[id] = n + 1;
            }
        }
        void KeepConfiscated()
        {
            if (_oldJail.Count == 0 || _prefSet == null) return;
            var fresh = new List<int>(); for (int k = 0; k < P2Inventory.MaxJail; k++) { int id = _prefInt("ItemJail" + k); if (id > 0) fresh.Add(id); }
            var all = JailAttemptRules.MergeConfiscated(_oldJail, _lying, fresh, P2Inventory.MaxJail);
            for (int k = fresh.Count; k < all.Count; k++) _prefSet("ItemJail" + k, all[k]);
            if (all.Count > fresh.Count) _log.Info("JAIL " + (all.Count - fresh.Count) + " confiscated item(s) still lying in the Jail are kept for the next attempt");
            _oldJail.Clear(); _lying.Clear();
        }

        // ---- jail / quit ----
        static bool JailPrefix(object __instance)
        {
            var d = _inst; if (d == null) return true;
            try { d.RememberConfiscated(); } catch (Exception ex) { d._oldJail.Clear(); d._log.Warn("JAIL confiscated items not read (" + ex.Message + ")"); }
            try { return d.OnJail(__instance); } catch (Exception ex) { d._log.Error("JAIL diagnostics failed (original jail kept)", ex); return true; }
        }

        bool OnJail(object gm)
        {
            if (_jailReturn) { _jails++; return true; }   // Continue inside the jail (already chosen as Respawn, logged by the caller)
            var co = _gmCaughtObj(gm) as GameObject;
            bool screen = co != null && co.activeInHierarchy;
            if (screen && !_ep.TryChoose(DeathChoice.Jail, Now)) { _dupClicks++; _log.Info("DEATH_SCREEN " + Slot + " repeated choice ignored (episode #" + _ep.Id + " already chose " + _ep.Choice + ")"); return false; }
            if (!screen && _ep.Open && !_ep.Chosen) _ep.TryChoose(DeathChoice.Jail, Now);   // hardcore GotCaught(0) path
            _jails++;
            _log.Info((screen ? "DEATH_SCREEN " + Slot + " choice Go to Jail (episode #" + _ep.Id + "); " : "") + "JAIL begin " + Slot
                + ": original SelectJail (crowbar confiscated, timesCaught +1, alerts cleared" + (IsHardcore(gm) ? ", hardcore item confiscation into ItemJail0..29" : "")
                + "; saves the live state first, no checkpoint reload; only this player changes scene) | before: " + Diag());
            return true;
        }

        // W9.2 (WP7): SelectJail IL_0086 clears ItemJail0..29 on every arrest, hardcore IL_0206 writes the confiscated item_IDs.
        // Player 2's sandbox keys are replaced by the campaign snapshot on a rejoin, so the list goes into the host-owned record.
        void NoteP2Confiscation(object gm)
        {
            var p2 = Player2Sync.Instance; if (p2 == null || _prefInt == null) return;
            var ids = new List<int>();
            for (int k = 0; k < P2Inventory.MaxJail; k++) { int id = _prefInt("ItemJail" + k); if (id > 0) ids.Add(id); }
            p2.NoteJail(ids);
        }

        static bool IsHardcore(object gm) { try { var f = AccessTools.Field(gm.GetType(), "isHardcore"); return f != null && (bool)f.GetValue(gm); } catch { return false; } }

        static void JailPostfix(object __instance)
        {
            var d = _inst; if (d == null) return;
            try
            {
                if (d._gmDisableSoundSafe(__instance))
                {
                    WorldObjectSync.JailArrestAt = Time.realtimeSinceStartup;   // W9.1 WP14: arrival re-imprisons
                    d._jailArrivalAt = Now; d._jailSeenAt = -1; d._jailGmOld = __instance as UnityEngine.Object;
                    d.KeepConfiscated();
                    if (d._world.LocalSlot == 2) d.NoteP2Confiscation(__instance);
                    return;
                }
                d._failures++; d._ep.Failed();
                d._log.Warn("JAIL failure " + d.Slot + ": the original jail transition did not start loading");
            }
            catch { }
        }

        bool _gmDisableSoundSafe(object gm) { try { return _gmDisableSound(gm); } catch { return true; } }

        // W9.1 (WP14.2) / W9.3.2: the original has ONE prisoner spawn (GameManager.Start IL_0c9b..IL_0ccc: Player -> jailSpawn) and
        // one player cell with a JailCellTrigger; the other cell belongs to the story associate (ActivateAssociateJail). Both PCs
        // keep the original cell. W9.3.2 symmetric rule (JailPlacement): 1 s after its arrival the arriving player keeps the
        // original spawn unless the teammate stands within 0.8 m of it; then it takes the nearest free spot INSIDE the same cell
        // (rings 0.5..1.5 m x 16 + a 0.4 m grid over the cell trigger bounds; VehicleSync.JailSpot: ground from 1 m above the
        // floor, same floor, free capsule r 0.3, >= 0.8 m from the teammate, no A* snap). 0.36.1 failed here: Player 2 only, 8
        // directions at 0.9 / 1.3 m, the A* snap moved candidates out of the cell, a 3 m ground ray hit the ceiling and 1.2 m
        // teammate clearance. Only after an arrest of this player; the teammate is never moved.
        double _jailArrivalAt = -1, _jailSeenAt = -1; UnityEngine.Object _jailGmOld; long _jailPlaced;
        readonly List<Vec3> _jailCand = new List<Vec3>(128);
        readonly Dictionary<string, int> _jailRejects = new Dictionary<string, int>();
        void JailArrival(UnityEngine.Object gm, object ps)
        {
            if (Now - _jailArrivalAt > 180) { _jailArrivalAt = -1; _log.Info("JAIL placement " + Slot + ": no jail arrival within 180 s"); return; }
            if (gm == null || ReferenceEquals(gm, _jailGmOld) || ps == null || !_psInJail(ps) || _world.LocalRegion != 93) return;
            if (_jailSeenAt < 0) { _jailSeenAt = Now; return; }
            if (Now - _jailSeenAt < 1.0) return;
            _jailArrivalAt = -1; _jailSeenAt = -1;
            var me = ((Component)ps).transform; var anchor = me.position;
            Vector3 mate; bool mateIn; float mateSpeed;
            bool mateHere = _vehicles.TryGetRemoteHere(out mate, out mateIn, out mateSpeed);
            if (JailPlacement.KeepSpawn(mateHere, V(mate), V(anchor)))
            {
                _log.Info("JAIL arrival " + Slot + ": original cell spawn " + Fmt(anchor) + " kept (" + (mateHere ? "teammate " + Flat(mate, anchor).ToString("0.0") + " m away" : "teammate not in the jail") + ")");
                return;
            }
            Bounds cell; bool haveCell = CellBounds(out cell);
            var right = me.right;
            JailPlacement.Candidates(V(anchor), right.x, right.z, _world.LocalSlot, haveCell, V(cell.min), V(cell.max), _jailCand);
            _jailRejects.Clear();
            foreach (var c in _jailCand)
            {
                Vector3 feet; string why;
                if (!_vehicles.JailSpot(new Vector3(c.X, c.Y, c.Z), anchor, mate, out feet, out why)) { int k; _jailRejects.TryGetValue(why, out k); _jailRejects[why] = k + 1; continue; }
                if (!_vehicles.SpawnPlace(feet)) break;
                _jailPlaced++;
                _log.Info("JAIL arrival " + Slot + ": teammate at the cell spawn -> placed at " + Fmt(feet) + ", " + Flat(feet, anchor).ToString("0.0") + " m from the original spawn " + Fmt(anchor)
                    + ", " + Flat(feet, mate).ToString("0.0") + " m from the teammate (" + (haveCell ? "inside the cell trigger bounds" : "cell bounds unknown") + "; " + _jailCand.Count + " candidates, rejected " + Rejects() + ")");
                return;
            }
            _log.Warn("JAIL arrival " + Slot + ": no free spot in the cell beside the spawn " + Fmt(anchor) + (haveCell ? " (cell " + Fmt(cell.min) + ".." + Fmt(cell.max) + ")" : " (cell bounds unknown)")
                + ": original spawn kept; " + _jailCand.Count + " candidates rejected " + Rejects());
        }

        string Rejects() { var sb = new System.Text.StringBuilder(); foreach (var kv in _jailRejects) sb.Append(sb.Length > 0 ? ", " : "").Append(kv.Key).Append(' ').Append(kv.Value); return sb.Length > 0 ? sb.ToString() : "none"; }
        static Vec3 V(Vector3 v) { return new Vec3(v.x, v.y, v.z); }
        static float Flat(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }

        internal static bool CellBounds(out Bounds b)
        {
            b = default(Bounds);
            var cellT = AccessTools.TypeByName("JailCellTrigger"); var f = cellT != null ? AccessTools.Field(cellT, "sensor") : null;
            if (f == null) return false;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(cellT))
            {
                var s = f.GetValue(o) as Component; if (s == null) continue;
                foreach (var col in s.GetComponents<Collider>()) { if (col == null) continue; b = col.bounds; return true; }
            }
            return false;
        }

        // W7.2: the caught screen's Quit To Menu button (GameManager.LoadMenu) is the "Home" action during a session: personal
        // rollback, then the original SelectHideout transition (the safe original hideout load; it saves the live state first,
        // which is the rolled-back personal state). Every other LoadMenu caller runs the original.
        static bool MenuPrefix(object __instance)
        {
            var d = _inst; if (d == null) return true;
            try
            {
                var co = _gmCaughtObj(__instance) as GameObject;
                if (co == null || !co.activeInHierarchy) return true;
                if (JailSync.Pending) { d._dupClicks++; d._log.Info("DEATH_SCREEN " + d.Slot + " Home ignored: the Jail attempt is being reset"); return false; }
                if (!d._ep.TryChoose(DeathChoice.Home, Now)) { d._dupClicks++; d._log.Info("DEATH_SCREEN " + d.Slot + " repeated choice ignored (episode #" + d._ep.Id + " already chose " + d._ep.Choice + ")"); return false; }
                d._log.Info("DEATH_SCREEN " + d.Slot + " choice Home (episode #" + d._ep.Id + "): original LoadMenu NOT called; the original hideout transition (W9: no rollback, no heart refill)");
                LifeSync.NoteHomeChoice(); d.GoHome(__instance);
            }
            catch (Exception ex) { d._log.Error("DEATH_SCREEN Home failed (caught screen stays open)", ex); try { d._ep.Failed(); } catch { } }
            return false;
        }

        void GoHome(object gm)
        {
            var co = _gmCaughtObj(gm) as GameObject;
            _log.Info("HOME begin " + Slot + " episode #" + _ep.Id + ": original SelectHideout (live state saved first, hideout spawn) | before: " + Diag());
            bool started = false;
            try
            {
                if (co != null) co.SetActive(false);   // as SelectJail IL_0001-0007 / LoadCheckpoint IL_001c-0023
                TravelHooks.LastLoadReason = "multiplayer death menu Home (episode #" + _ep.Id + ")";
                _selectHideout.Invoke(gm, null);
                started = _gmDisableSound(gm);       // LoadWait sets disablesound before its first yield
            }
            catch (Exception ex) { _log.Error("HOME SelectHideout threw", ex); }
            if (started) { _homes++; return; }
            _failures++; _ep.Failed();
            if (co != null) co.SetActive(true);
            _log.Warn("HOME failure " + Slot + ": the original hideout transition did not start (travel hook refused / exception); caught screen shown again, choose again");
        }

        // ---- per frame: a few field reads; checkpoints every 0.5 s realtime; completion / timeout are events ----
        public void Update()
        {
            if (_guard != null) _guard.Update();
            var gm = _world.GameManagerObject;
            object ps = gm != null ? _gmPS(gm) : null;
            bool down = gm != null && (_gmCaught(gm) || (_w7 && ps != null && _psCaughtUp(ps)));
            _localDown = down || (_ep.Open && !_ep.Chosen && ReferenceEquals(gm, _epGm));
            if (_w7 && gm != null) TrackCheckpoints(gm, ps, down);
            if (_placePending && Now >= _placeAt && (_leavingSpot == null || !_leavingSpot.gameObject.activeInHierarchy || _spotReady(_leavingSpot)))
            {
                _placePending = false;
                if (ps != null && !down && !_psInVehicle(ps)) Place(_placeFeet, _placeWhat);
                else _log.Warn("RESPAWN " + Slot + ": deferred placement skipped (still seated / no player)");
            }
            if (_sanityPending && !_placePending && Now >= _sanityAt)
            {
                _sanityPending = false;
                try { SanityAfterRespawn(ps); } catch (Exception ex) { _log.Error("RESPAWN sanity failed", ex); }
            }
            if (_jailArrivalAt > 0) { try { JailArrival(gm, ps); } catch (Exception ex) { _jailArrivalAt = -1; _log.Error("JAIL placement failed (original jail spawn kept)", ex); } }
            if (!_ep.Open) return;
            if (_ep.Chosen && gm != null && !ReferenceEquals(gm, _epGm))
            {
                string what = _ep.Choice == DeathChoice.Jail ? "JAIL" : _ep.Choice == DeathChoice.Respawn ? "RESPAWN" : _ep.Choice == DeathChoice.Home ? "HOME" : "DEATH_SCREEN quit";
                _log.Info(what + " complete " + Slot + " (episode #" + _ep.Id + "): new scene, region " + Regions.Name(_world.LocalRegion) + " (was " + Regions.Name(_epLoc) + ") | after: " + Diag());
                _ep.Complete(); _epGm = null; _relabelled.Clear(); _ourText.Clear();
                return;
            }
            if (gm != null && !ReferenceEquals(gm, _epGm) && !_ep.Chosen) { _ep.Complete(); _epGm = null; _relabelled.Clear(); _ourText.Clear(); return; }   // scene changed without a choice
            if (_ep.TimedOut(Now, ChoiceTimeout))
            {
                _failures++;
                _log.Warn((_ep.Choice == DeathChoice.Jail ? "JAIL" : _ep.Choice == DeathChoice.Home ? "HOME" : "RESPAWN") + " failure " + Slot + ": no scene load " + ChoiceTimeout + " s after the choice (episode #" + _ep.Id + "); choice re-opened");
                _ep.Failed();
                var co = _epGm != null ? _gmCaughtObj(_epGm) as GameObject : null;
                if (co != null && !co.activeSelf) co.SetActive(true);
            }
        }

        // Safe checkpoints: grounded, on foot, alive, and the ORIGINAL CheckIfCanSave allows saving here (no chase, not seen,
        // not trespassing, not bleeding, no drone, story not block_saving, not hiding). Never while seated (CheckIfCanSave's
        // door sensor Pulse runs only in a vehicle, so the call has no side effect here).
        void TrackCheckpoints(UnityEngine.Object gm, object ps, bool down)
        {
            int scene = gm.GetInstanceID();
            if (scene != _ringScene) { _ringScene = scene; _ring.BeginScene(scene); _dismissedCars.Clear(); }
            if (down || ps == null || Now < _nextCp) return;
            _nextCp = Now + 0.5;
            try
            {
                if (_psInVehicle(ps) || (_players != null && _players.LocalSeated)) return;
                var cc = _psCC(ps) as CharacterController;
                if (cc == null || !cc.enabled || !cc.isGrounded) return;
                var b = cc.bounds; var f = new Vec3(b.center.x, b.min.y, b.center.z);
                if (!_ring.HasSceneStart) { _ring.SetSceneStart(scene, f); _log.Info("RESPAWN " + Slot + " original placement of this scene recorded at " + f + " (" + Regions.Name(_world.LocalRegion) + ")"); }
                _cpTests++;
                if (_psCanSave(ps)) _ring.Record(scene, f, Now);
            }
            catch { }
        }

        public string Stats { get { return "DEATH_STATS deaths " + _deaths + " respawns " + _respawns + " (in place " + _inPlace + ", fallback " + _fallbacks + ", no-spot retries " + _retries + ") homes " + _homes + " jails " + _jails + " refusedLoads " + _refusedLoads + " failures " + _failures + " dupClicks " + _dupClicks + " dupEvents " + _ep.Duplicates + " checkpoints " + _ring.Recorded + "/" + _cpTests + " tests starSkips " + _starSkips + " labelsKept " + _locKept + "/" + _locHooks + " hooks" + (_guard != null ? " | " + _guard.Stats : ""); } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (_guard != null) { _guard.Dispose(); _guard = null; }
            _localDown = false;
            // a caught screen still open when the session ends gets its original labels back (its buttons run the originals again)
            foreach (var kv in _relabelled) { try { if (kv.Key != null && kv.Value != null) kv.Key.GetType().GetProperty("text").SetValue(kv.Key, kv.Value, null); } catch { } }
            _relabelled.Clear(); _ourText.Clear();

            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
