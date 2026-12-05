// W6C.1 + W7: multiplayer-safe death / arrest (rules + verified IL: src/Shared/Death.cs and src/Shared/Respawn.cs headers).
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
        static bool _localDown;
        // W7: caught screen open / taze or gas collapse in progress on THIS instance (sent in every player snapshot).
        internal static bool LocalDown { get { return _localDown; } }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        readonly PlayerSync _players; readonly VehicleSync _vehicles;
        Harmony _h; bool _ok;
        static Func<object, bool> _gmCaught, _gmDisableSound; static Func<object, object> _gmCaughtObj, _gmPS; static Func<object, string> _gmMap;
        static Func<object, bool> _psInVehicle, _psCarrying; static MethodInfo _selectHideout, _getText; static Func<string, int> _prefInt;
        // W7 bridge accessors (resolved once; a missing one disables only the in-place respawn, never the W6C.1 protection)
        Action<object, bool> _gmSetCaught, _psSetCaughtUp, _psSetHideHands, _psSetLookAtEnemy, _psSetCanAttack, _psSetCursorLock, _psSetChase, _psSetFollowed, _psSetCarrying;
        Action<object, float> _psSetTazed; Action<object, Transform> _psSetEnemy, _psSetCarryItem;
        Func<object, bool> _psCaughtUp, _psCursorLock, _psChase, _psHiding, _psInJail, _psCanSave, _psLockpicking, _psHacking;
        Func<object, object> _gmMainCanvas, _gmStoryObj, _psPMB, _psPCB, _psPolice, _psCarryItem, _psCC;
        Action<object> _psHeal, _copBack, _carAway, _pickDrop;
        Func<object, object> _pmCops, _pmCars, _pmChaseUI, _pmMinimap; Action<object, bool> _pmSetOnScene, _pmSetDetection;
        Type _pickT; bool _w7;

        readonly DeathEpisode _ep = new DeathEpisode();
        UnityEngine.Object _epGm; int _epLoc = -1;
        readonly List<Component> _relabelled = new List<Component>(2);
        long _deaths, _respawns, _inPlace, _fallbacks, _jails, _quits, _refusedLoads, _failures, _dupClicks, _cpTests, _retries;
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
            _psSetHideHands = Fast.Setter<bool>(ps, "hideHands"); _psSetLookAtEnemy = Fast.Setter<bool>(ps, "lookAtEnemy"); _psSetCanAttack = Fast.Setter<bool>(ps, "canAttack");
            _psSetEnemy = Fast.Setter<Transform>(ps, "enemyT"); _psCursorLock = Fast.Getter<bool>(ps, "cursorLock"); _psSetCursorLock = Fast.Setter<bool>(ps, "cursorLock");
            _psChase = Fast.Getter<bool>(ps, "isPoliceChase"); _psSetChase = Fast.Setter<bool>(ps, "isPoliceChase"); _psSetFollowed = Fast.Setter<bool>(ps, "isActivelyFollowedByCops");
            _psHiding = Fast.Getter<bool>(ps, "isHiding"); _psInJail = Fast.Getter<bool>(ps, "isInJail"); _psCanSave = BoolCall(ps, "CheckIfCanSave");
            _psLockpicking = Fast.Getter<bool>(ps, "isLockpicking"); _psHacking = Fast.Getter<bool>(ps, "isHacking");
            _psPMB = Fast.Getter<object>(ps, "PMB"); _psPCB = Fast.Getter<object>(ps, "PCB"); _psPolice = Fast.Getter<object>(ps, "PoliceManager"); _psCC = Fast.Getter<object>(ps, "CC");
            _psCarryItem = Fast.Getter<object>(ps, "CarryItem"); _psSetCarryItem = Fast.Setter<Transform>(ps, "CarryItem"); _psSetCarrying = Fast.Setter<bool>(ps, "isCarrying");
            _psHeal = Fast.Call0(ps, "Heal");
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
            if (missing.Count == 0) return true;
            _log.Error("DEATH W7 in-place respawn unavailable (missing: " + string.Join(", ", missing.ToArray()) + "); Respawn uses the W6C.1 hideout transition");
            return false;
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
            if (_ep.Open && !ReferenceEquals(_epGm, gm)) { _ep.Complete(); _relabelled.Clear(); }   // previous scene's episode (not yet seen by Update)
            if (!_ep.Begin(reason, already))
            {
                _log.Info("DEATH repeated GotCaught(" + reason + ") ignored by the original (episode #" + _ep.Id + " already open, " + _ep.Duplicates + " duplicate(s))");
                return;
            }
            _epGm = gm as UnityEngine.Object; _epLoc = _world.LocalRegion; _deaths++; _localDown = true;
            var ps = _gmPS(gm);
            RememberPresentation(gm, ps);
            TravelHooks.LastLoadReason = "caught (GotCaught " + reason + ")";
            _log.Info(DeathRules.Kind(reason) + " " + Slot + " GotCaught(" + reason + ") '" + DeathRules.ReasonKey(reason) + "' episode #" + _ep.Id
                + " inVehicle=" + (ps != null && _psInVehicle != null && _psInVehicle(ps)) + " carrying=" + (ps != null && _psCarrying != null && _psCarrying(ps))
                + " teammate=" + (_players != null ? RespawnRules.Teammate(_players.Teammate()).ToString() : "-") + " checkpoints=" + _ring.Count
                + " | before: " + Diag());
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
            var co = _gmCaughtObj(gm) as GameObject;
            if (co == null || !co.activeInHierarchy)
            {
                // hardcore: SelectJail / SelectHideout ran inside GotCaught (both save the live state first)
                _log.Info("DEATH_SCREEN " + Slot + " not shown (original hardcore transition inside GotCaught, saves the live state first)");
                return;
            }
            int n = Relabel(co, DeathRules.RespawnLabelKey);
            _log.Info("DEATH_SCREEN " + Slot + " shown: options Respawn (" + n + " Load checkpoint button(s) relabelled '" + DeathRules.RespawnLabelKey + "')"
                + (DeathRules.JailOffered(reason, _gmMap(gm)) ? ", Go to Jail" : "") + ", Quit to Menu; game paused locally (original timeScale 0), network continues");
        }

        int Relabel(GameObject caughtObj, string key)
        {
            if (_getText == null) return 0;
            string text = _getText.Invoke(null, new object[] { key }) as string;
            if (string.IsNullOrEmpty(text)) return 0;
            int n = 0;
            foreach (var t in caughtObj.GetComponentsInChildren<Transform>(true))
            {
                if (t.name != "LOAD CHECKPOINT") continue;
                foreach (var c in t.GetComponentsInChildren<Component>(true))
                {
                    if (c == null || c.GetType().FullName != "UnityEngine.UI.Text") continue;
                    var p = c.GetType().GetProperty("text");
                    if (p == null) continue;
                    p.SetValue(c, text, null); n++;
                    if (!_relabelled.Contains(c)) _relabelled.Add(c);
                }
            }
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
            _log.Info("DEATH_SCREEN " + Slot + " choice Respawn (episode #" + _ep.Id + "); CHECKPOINT_LOAD " + DeathRules.SourceName(src) + " replaced: GameManager.LoadCheckpoint NOT called");
            string why = null;
            if (_w7)
            {
                try { if (RespawnInPlace(gm, co, out why)) return false; }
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
                _log.Warn("RESPAWN failure " + Slot + ": " + why + " -> NOT moved to another region (" + Regions.Name(region) + " kept); caught screen stays open: retry Continue, Go to Jail or Quit | " + Diag());
                return false;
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
            if (started) { _respawns++; return false; }
            _failures++; _ep.Failed();
            if (co != null) co.SetActive(true);
            _log.Warn("RESPAWN failure " + Slot + ": the original hideout transition did not start (travel hook refused / exception); caught screen shown again, choose again or quit to menu");
            return false;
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
            RespawnRules.Anchors(mate, _cps, _spawns, _ring.HasSceneStart, _ring.SceneStart, _anchors);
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
            _log.Info("RESPAWN begin " + Slot + " episode #" + _ep.Id + ": in place, " + used.Kind + " (teammate " + mateState + ", " + _cps.Count + " own checkpoint(s), "
                + _police.Count + " police" + (policeRelaxed ? ", police clearance relaxed" : "") + ") -> " + Fmt(feet) + ", " + Vector3.Distance(here, feet).ToString("0.0") + " m from the capture point; "
                + tested + " candidate(s) in " + ms.ToString("0.00") + " ms | before: " + Diag());
            Restore(gm, ps, caughtObj);
            string seat = _vehicles.ReleaseSeatForRespawn(ps as UnityEngine.Object);
            if (seat != null)
            {
                // the original exit (ExitRunningCar) places the player beside the car over ~0.6 s: place after it finished
                _placePending = true; _placeFeet = feet; _placeAt = Now + 1.0; _placeWhat = used.Kind + " after " + seat;
                _log.Info("RESPAWN " + Slot + ": " + seat + "; placement deferred 1.0 s");
            }
            else Place(feet, used.Kind.ToString());
            _respawns++; _inPlace++;
            _ep.Complete(); _epGm = null; _relabelled.Clear(); _localDown = false;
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

        // Undo exactly what GotCaught / GetTazed / CollapseFromGas set (see the file header), then the personal pursuit.
        void Restore(object gm, object ps, GameObject caughtObj)
        {
            _gmSetCaught(gm, false);
            Time.timeScale = _haveCaughtPre ? _preTimeScale : 1f;
            if (caughtObj != null) caughtObj.SetActive(false);
            var mc = _gmMainCanvas(gm) as CanvasGroup; if (mc != null) mc.alpha = _haveCaughtPre ? _preMain : 1f;
            var so = _gmStoryObj(gm) as CanvasGroup; if (so != null) so.alpha = _haveCaughtPre ? _preStory : 1f;
            AudioListener.volume = _haveCaughtPre ? _preVolume : 1f;
            _psSetCursorLock(ps, _haveCaughtPre ? _preCursor : true);
            // taze / gas state (GetTazed IL_0057..IL_00a8)
            _psSetTazed(ps, 0f); _psSetCaughtUp(ps, false); _psSetHideHands(ps, false); _psSetCanAttack(ps, true); _psSetEnemy(ps, null); _psSetLookAtEnemy(ps, false);
            // controls (GotCaught IL_00e9 / IL_00fa; PlayerScript.Update re-disables them only while caughtUp)
            var pmb = _psPMB(ps) as Behaviour; if (pmb != null) pmb.enabled = true;
            var pcb = _psPCB(ps) as Behaviour; if (pcb != null) pcb.enabled = true;
            _psHeal(ps);   // original full heal (bleeding off, blood fill 1)
            string carried = DropCarried(ps);
            string chase = EndPersonalPursuit(ps);
            string open = (_psLockpicking(ps) ? " lockpicking" : "") + (_psHacking(ps) ? " hacking" : "") + (_psHiding(ps) ? " hiding" : "");
            _log.Info("RESPAWN " + Slot + " state restored: caught / caughtUp cleared, timeScale " + Time.timeScale.ToString("0.##") + ", HUD alpha " + (mc != null ? mc.alpha.ToString("0.##") : "-")
                + ", controls on, healed" + (carried != null ? ", " + carried : "") + (chase != null ? ", " + chase : "") + (open.Length > 0 ? "; still open:" + open : ""));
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
            if (!chase && nCops == 0 && nCars == 0) return null;
            _psSetChase(ps, false);   // FIRST: End_Chase (via One_Police_Less) now returns at its guard
            _psSetFollowed(ps, false);
            if (pm != null)
            {
                _pmSetOnScene(pm, false); _pmSetDetection(pm, false);
                var ui = _pmChaseUI(pm) as Animation; if (ui != null && chase) ui.Play("Police_Chase_UI2");
                var mm = _pmMinimap(pm) as Animation; if (mm != null && chase) mm.Play("minimap_cop_off");
            }
            int back = 0, away = 0;
            if (nCops > 0) { foreach (var c in Snapshot(cops)) { try { if (c != null && ((Component)c).gameObject.activeInHierarchy) { _copBack(c); back++; } } catch { } } }
            else if (nCars > 0) { foreach (var c in Snapshot(cars)) { try { if (c != null && ((Component)c).gameObject.activeInHierarchy) { _carAway(c); away++; } } catch { } } }
            return "personal pursuit ended without escape credit (chase " + chase + ", " + back + " policemen back to their car, " + away + " police car(s) driving away)";
        }

        static List<object> Snapshot(IList l) { var r = new List<object>(l.Count); foreach (var o in l) r.Add(o); return r; }

        void Place(Vector3 feet, string what)
        {
            if (!_vehicles.SpawnPlace(feet)) { _log.Warn("RESPAWN " + Slot + ": placement failed (no local player); player stays where it was"); return; }
            _log.Info("RESPAWN complete " + Slot + " (episode #" + _ep.Id + "): in place near " + what + " at " + Fmt(feet) + " | after: " + Diag());
        }

        static string Fmt(Vector3 v) { return v.x.ToString("0.0") + "," + v.y.ToString("0.0") + "," + v.z.ToString("0.0"); }

        // ---- jail / quit ----
        static bool JailPrefix(object __instance)
        {
            var d = _inst; if (d == null) return true;
            try { return d.OnJail(__instance); } catch (Exception ex) { d._log.Error("JAIL diagnostics failed (original jail kept)", ex); return true; }
        }

        bool OnJail(object gm)
        {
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

        static bool IsHardcore(object gm) { try { var f = AccessTools.Field(gm.GetType(), "isHardcore"); return f != null && (bool)f.GetValue(gm); } catch { return false; } }

        static void JailPostfix(object __instance)
        {
            var d = _inst; if (d == null) return;
            try
            {
                if (d._gmDisableSoundSafe(__instance)) return;
                d._failures++; d._ep.Failed();
                d._log.Warn("JAIL failure " + d.Slot + ": the original jail transition did not start loading");
            }
            catch { }
        }

        bool _gmDisableSoundSafe(object gm) { try { return _gmDisableSound(gm); } catch { return true; } }

        static void MenuPrefix(object __instance)
        {
            var d = _inst; if (d == null) return;
            try
            {
                var co = _gmCaughtObj(__instance) as GameObject;
                if (co == null || !co.activeInHierarchy) return;
                if (d._ep.TryChoose(DeathChoice.QuitToMenu, Now)) { d._quits++; d._log.Info("DEATH_SCREEN " + d.Slot + " choice Quit to Menu (episode #" + d._ep.Id + "): original LoadMenu (no save, leaves the session world)"); }
            }
            catch { }
        }

        // ---- per frame: a few field reads; checkpoints every 0.5 s realtime; completion / timeout are events ----
        public void Update()
        {
            var gm = _world.GameManagerObject;
            object ps = gm != null ? _gmPS(gm) : null;
            bool down = gm != null && (_gmCaught(gm) || (_w7 && ps != null && _psCaughtUp(ps)));
            _localDown = down || (_ep.Open && !_ep.Chosen && ReferenceEquals(gm, _epGm));
            if (_w7 && gm != null) TrackCheckpoints(gm, ps, down);
            if (_placePending && Now >= _placeAt)
            {
                _placePending = false;
                if (ps != null && !_psInVehicle(ps)) Place(_placeFeet, _placeWhat);
                else _log.Warn("RESPAWN " + Slot + ": deferred placement skipped (still seated / no player)");
            }
            if (!_ep.Open) return;
            if (_ep.Chosen && gm != null && !ReferenceEquals(gm, _epGm))
            {
                string what = _ep.Choice == DeathChoice.Jail ? "JAIL" : _ep.Choice == DeathChoice.Respawn ? "RESPAWN" : "DEATH_SCREEN quit";
                _log.Info(what + " complete " + Slot + " (episode #" + _ep.Id + "): new scene, region " + Regions.Name(_world.LocalRegion) + " (was " + Regions.Name(_epLoc) + ") | after: " + Diag());
                _ep.Complete(); _epGm = null; _relabelled.Clear();
                return;
            }
            if (gm != null && !ReferenceEquals(gm, _epGm) && !_ep.Chosen) { _ep.Complete(); _epGm = null; _relabelled.Clear(); return; }   // scene changed without a choice
            if (_ep.TimedOut(Now, ChoiceTimeout))
            {
                _failures++;
                _log.Warn((_ep.Choice == DeathChoice.Jail ? "JAIL" : "RESPAWN") + " failure " + Slot + ": no scene load " + ChoiceTimeout + " s after the choice (episode #" + _ep.Id + "); choice re-opened");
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
            if (scene != _ringScene) { _ringScene = scene; _ring.BeginScene(scene); }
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

        public string Stats { get { return "DEATH_STATS deaths " + _deaths + " respawns " + _respawns + " (in place " + _inPlace + ", fallback " + _fallbacks + ", no-spot retries " + _retries + ") jails " + _jails + " quits " + _quits + " refusedLoads " + _refusedLoads + " failures " + _failures + " dupClicks " + _dupClicks + " dupEvents " + _ep.Duplicates + " checkpoints " + _ring.Recorded + "/" + _cpTests + " tests"; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            _localDown = false;
            // a caught screen still open when the session ends gets its original label back (its button reloads the checkpoint again)
            if (_getText != null)
            {
                string orig = null;
                try { orig = _getText.Invoke(null, new object[] { DeathRules.OriginalLabelKey }) as string; } catch { }
                foreach (var c in _relabelled) { try { if (c != null && orig != null) c.GetType().GetProperty("text").SetValue(c, orig, null); } catch { } }
            }
            _relabelled.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
