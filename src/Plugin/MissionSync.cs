// W9.3.3 shared residence ("HellNeighbour") missions on the ORIGINAL mission code (rules + IL facts: src/Shared/ResidenceMissions.cs).
// One campaign: the host's mission keys. Every mission of SelectResidence.residence_missions (all 51, nothing hard-coded) is shared;
// the two listed story tasks (110 plant / 105 photo, W6B.3 "missionAct") keep their verified flow in StoryMissions.cs.
// Hooks (event-only):
//   Mission_Item.Mission_Complete   prefix + postfix. Host: a step that Player 2 already counted is not counted again (the item is
//       only presented done); a replica apply of a remote object change (WorldObjectBridge.Applying) never runs it; the postfix books
//       the host's own original step. Player 2: the original does not run yet - "w93step" is proposed; once the host counted it the
//       ORIGINAL Mission_Complete runs here with current_number primed to the shared count (step UI / marker / object; at the last
//       step the original MissionComplete1: UI, own XP via the shared XP report, money reverted by the wallet, story not advanced).
//   Mission_UI_Object.Accept_Job    postfix (Player 2): the original accept ran here (UI, sound, plant package, side info); "w93acc"
//       makes it the campaign's; refused -> the local key follows the shared one again.
// Host: the shared step count lives in the original Mission_Inventory.current_number (so Player 1's original steps continue it);
// a completion by Player 2's step is the campaign part of MissionComplete1 once (key 2, pay into the shared cash, AddMoneyMade,
// display_as_complete, missionsCompleted++, story advance when the stage matches) + the world part on the host's loaded objects.
// Stars: the original Mission_Item.LoadAll (DiamondMarker clone) runs on loaded items when the shared key becomes 1; a counted step
// destroys its marker like the original tail; a done / withdrawn mission removes them.
// Cost: hooks only on accept / step; host 1 Hz key poll over the cached catalog (51 SPrefs reads); client work only on a registry
// head change of "w93mis" (FindObjectsOfType(Mission_Item) only when an entry changed).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    // W9.3.3: one host hook / one client result hook for every "w93*" proposal (missions here, routines / RobTips in KnowledgeSync).
    internal static class W933Router
    {
        public static Func<byte, StateEntry, ProposalCode> Missions, Knowledge, Cars, Counts, Theft, Lift;
        public static Func<uint, ProposalCode, bool> MissionsResult, KnowledgeResult, CarsResult, CountsResult, TheftResult, LiftResult;
        public static ProposalCode Host(byte slot, StateEntry p)
        {
            if (p.Key == WorldKeys.MissionAccept || p.Key == WorldKeys.MissionStep) return Missions != null ? Missions(slot, p) : ProposalCode.Busy;
            if (p.Key == WorldKeys.HabitReport || p.Key == WorldKeys.TipBuy || p.Key == WorldKeys.DiscoveryReport || p.Key == WorldKeys.DigReport) return Knowledge != null ? Knowledge(slot, p) : ProposalCode.Busy;
            if (p.Key == WorldKeys.CountReport) return Counts != null ? Counts(slot, p) : ProposalCode.Busy;
            if (p.Key == WorldKeys.StolenCarReport) return Cars != null ? Cars(slot, p) : ProposalCode.Busy;
            if (p.Key == WorldKeys.TheftReport) return Theft != null ? Theft(slot, p) : ProposalCode.Busy;
            if (p.Key == WorldKeys.LiftReport) return Lift != null ? Lift(slot, p) : ProposalCode.Busy;
            return ProposalCode.Invalid;
        }
        public static bool Result(uint id, ProposalCode code)
        {
            return (MissionsResult != null && MissionsResult(id, code)) || (KnowledgeResult != null && KnowledgeResult(id, code)) || (CarsResult != null && CarsResult(id, code)) || (CountsResult != null && CountsResult(id, code)) || (TheftResult != null && TheftResult(id, code)) || (LiftResult != null && LiftResult(id, code));
        }
        public static void Install(WorldSync world)
        {
            if (world.Host != null) world.Host.W933Hook = Host; else world.ProposalResultHook17 = Result;
        }
    }

    internal sealed class MissionSync : IDisposable
    {
        static MissionSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; bool _ok;
        bool _live;                                            // client: a committed book was followed since the scene load (later changes are live)
        static Func<object, string> _misDescKey;               // Mission_Inventory.mission_description (Accept_Job IL_00be: localised side-info body)
        static Type _miT, _resT, _aiT, _doorT, _peT, _phT;
        static Func<object, int> _miHouse, _miInt, _resHouse, _curNum, _reqNum, _misPay, _uiJob, _missionsDone;
        static Func<object, object> _miRes, _resList, _uiRes, _gmPs, _psInv, _peMission, _phMission;
        static Func<object, string> _misPref, _misDesc; static Func<object, bool> _misAdvance;
        static Func<object, GameObject> _miMarker, _peDisable, _peEnable;
        static Action<object, int> _setCur, _setMoney, _addMoneyMade, _setMissionsDone; static Func<object, int> _money;
        static Action<object, bool> _setShowDone; static MethodInfo _loadAll; static Action<object> _complete;
        static Func<string, int> _getInt; static Action<string, int> _setInt;
        static bool _resume; static int _resumePrime = -1;
        // W9.3.4 original completion popup for a mission the other player completed (MissionComplete1 IL_0010..IL_005a minus the
        // missionsCompleted count of PlayMissionComplete): OnPossesion.RefreshInfo, mission_complete_image.sprite, popup Animation.
        static Func<object, Animation> _gmPopup; static Func<object, object> _gmImage, _misImage, _psPossesion; static Action<object> _refreshInfo;
        static System.Reflection.PropertyInfo _imgSprite;
        readonly Queue<Mis> _announce = new Queue<Mis>();
        long _announced;

        sealed class Mis { public Component R; public int House, Mission; public object Inv; public string Pref; }
        readonly List<Mis> _catalog = new List<Mis>(64);
        double _nextCatalog, _nextPoll;
        MissionBook _book = new MissionBook();                 // host: authoritative; client: last committed
        byte[] _publishedBytes;
        uint _head = uint.MaxValue, _epoch;
        readonly Dictionary<uint, ProposalCode> _answered = new Dictionary<uint, ProposalCode>();   // host: nonce -> stored answer
        readonly Queue<uint> _answeredOrder = new Queue<uint>();

        sealed class Pending { public uint Id; public MissionOpRequest Req; public object Mi; public object Plant, Photo; public double At; public bool Accepted; }
        readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>();
        readonly List<Pending> _awaiting = new List<Pending>();      // accepted, waiting for the committed book that counts the step
        uint _nonce;
        static object _ctxPlant;
        long _steps, _accepts, _counted, _completed, _dups, _refused, _hostSteps, _followed, _stars, _presented, _timeouts;

        internal static bool Active { get { var i = _inst; return i != null && i._ok; } }
        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }
        public const double StepTimeout = 15.0, BookWait = 5.0;

        public MissionSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                _miT = AccessTools.TypeByName("Mission_Item"); _resT = AccessTools.TypeByName("SelectResidence"); var mis = AccessTools.TypeByName("Mission_Inventory");
                var ui = AccessTools.TypeByName("Mission_UI_Object"); _aiT = AccessTools.TypeByName("AI"); _doorT = AccessTools.TypeByName("Door");
                _peT = AccessTools.TypeByName("PlantEvidence"); _phT = AccessTools.TypeByName("Photograph");
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var inv = AccessTools.TypeByName("Inventory"); var sp = AccessTools.TypeByName("SPrefs");
                _miHouse = Fast.Getter<int>(_miT, "house_number"); _miInt = Fast.Getter<int>(_miT, "mission_int"); _miRes = Fast.Getter<object>(_miT, "assigned_residence");
                _miMarker = Fast.Getter<GameObject>(_miT, "diamondMarker");
                _resHouse = Fast.Getter<int>(_resT, "houseNumber"); _resList = Fast.Getter<object>(_resT, "residence_missions");
                _curNum = Fast.Getter<int>(mis, "current_number"); _setCur = Fast.Setter<int>(mis, "current_number"); _reqNum = Fast.Getter<int>(mis, "required_number_complete");
                _misPay = Fast.Getter<int>(mis, "mission_pay"); _misPref = Fast.Getter<string>(mis, "mission_prefs"); _misDesc = Fast.Getter<string>(mis, "story_desc");
                _misAdvance = Fast.Getter<bool>(mis, "on_complete_advance_story"); _setShowDone = Fast.Setter<bool>(mis, "display_as_complete");
                _uiJob = Fast.Getter<int>(ui, "Job_Int"); _uiRes = Fast.Getter<object>(ui, "Residence_Script");
                _gmPs = Fast.Getter<object>(gm, "PS"); _psInv = Fast.Getter<object>(ps, "invScript");
                _money = Fast.Getter<int>(ps, "moneyAm"); _setMoney = Fast.Setter<int>(ps, "moneyAm"); _addMoneyMade = Fast.Call<int>(inv, "AddMoneyMade");
                _missionsDone = Fast.Getter<int>(inv, "missionsCompleted"); _setMissionsDone = Fast.Setter<int>(inv, "missionsCompleted");
                _peMission = Fast.Getter<object>(_peT, "missionToComplete"); _peDisable = Fast.Getter<GameObject>(_peT, "disableObj"); _peEnable = Fast.Getter<GameObject>(_peT, "enableObj");
                _phMission = Fast.Getter<object>(_phT, "missionScript");
                _complete = Fast.Call0(_miT, "Mission_Complete");
                _loadAll = _miT != null ? AccessTools.Method(_miT, "LoadAll", Type.EmptyTypes) : null;
                _gmPopup = Fast.Getter<Animation>(gm, "mission_complete_popup"); _gmImage = Fast.Getter<object>(gm, "mission_complete_image"); _misImage = Fast.Getter<object>(mis, "mission_image");
                _misDescKey = Fast.Getter<string>(mis, "mission_description"); OriginalNotify.Log = log;
                _psPossesion = Fast.Getter<object>(ps, "currentPossesion"); _refreshInfo = Fast.Call0(AccessTools.TypeByName("OnPossesion"), "RefreshInfo");
                var imgT = AccessTools.TypeByName("UnityEngine.UI.Image"); _imgSprite = imgT != null ? imgT.GetProperty("sprite") : null;
                if (_gmPopup == null || _gmImage == null || _misImage == null || _imgSprite == null) _log.Warn("MISSION original completion popup fields not found: the other player's completions are shown without the popup");
                var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null;
                var si = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
                if (gi != null) _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (si != null) _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), si);
                var complete = _miT != null ? AccessTools.Method(_miT, "Mission_Complete", Type.EmptyTypes) : null;
                var accept = ui != null ? AccessTools.Method(ui, "Accept_Job", Type.EmptyTypes) : null;
                var planted = _peT != null ? AccessTools.Method(_peT, "Planted", Type.EmptyTypes) : null;
                if (_miHouse == null || _miInt == null || _miRes == null || _miMarker == null || _resHouse == null || _resList == null || _curNum == null || _setCur == null
                    || _reqNum == null || _misPay == null || _misPref == null || _misDesc == null || _misAdvance == null || _setShowDone == null || _uiJob == null || _uiRes == null
                    || _gmPs == null || _psInv == null || _money == null || _setMoney == null || _addMoneyMade == null || _missionsDone == null || _setMissionsDone == null
                    || _complete == null || _loadAll == null || _getInt == null || _setInt == null || complete == null || accept == null || _aiT == null || _doorT == null)
                { _log.Error("MISSION original residence-mission API incomplete: shared missions NOT installed (missions stay per PC as before)"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.missions");
                _h.Patch(complete, new HarmonyMethod(AccessTools.Method(typeof(MissionSync), "StepPrefix")), new HarmonyMethod(AccessTools.Method(typeof(MissionSync), "StepPostfix")));
                if (!_host)
                {
                    _h.Patch(accept, postfix: new HarmonyMethod(AccessTools.Method(typeof(MissionSync), "AcceptPostfix")));
                    if (planted != null && _peMission != null) _h.Patch(planted, new HarmonyMethod(AccessTools.Method(typeof(MissionSync), "PlantedPre")), new HarmonyMethod(AccessTools.Method(typeof(MissionSync), "PlantedPost")));
                    W933Router.MissionsResult = OnResult;
                }
                else W933Router.Missions = HostProposal;
                W933Router.Install(world);
                UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
                _inst = this; _ok = true;
                _board = new MissionBoard(_log, _getInt);
                _log.Info("MISSION shared residence missions ready (" + (_host ? "host: one campaign, Player-2 accepts / steps validated once" : "client: accepts and steps are host transactions, the original runs after the commit") + "; listed story tasks keep W6B.3)");
            }
            catch (Exception ex) { _log.Error("MISSION init failed (shared missions disabled)", ex); if (_h != null) { try { _h.UnpatchSelf(); } catch { } _h = null; } }
        }

        public void Dispose()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            if (_h != null) { try { _h.UnpatchSelf(); } catch { } _h = null; }
            if (W933Router.Missions == (Func<byte, StateEntry, ProposalCode>)HostProposal) W933Router.Missions = null;
            if (W933Router.MissionsResult == (Func<uint, ProposalCode, bool>)OnResult) W933Router.MissionsResult = null;
            if (_inst == this) _inst = null;
            _ok = false;
        }

        MissionBoard _board; double _nextBoard;   // 0.1.3: the original job page (MissionBoard.cs)

        static bool Listed(int house, int mission) { return MissionTargets.Find(house, mission) != null; }
        object Gm() { return _world.GameManagerObject; }
        object Ps() { var gm = Gm(); return gm != null ? _gmPs(gm) : null; }
        object Inv() { var ps = Ps(); return ps != null ? _psInv(ps) : null; }

        static object InvOf(object mi)
        {
            var res = _miRes(mi); var list = res != null ? _resList(res) as IList : null; int i = _miInt(mi);
            return list != null && i >= 0 && i < list.Count ? list[i] : null;
        }

        // Scene-path identity of one Mission_Item (same scene file on both PCs).
        static uint StepOf(object mi)
        {
            var c = (Component)mi; var sb = new System.Text.StringBuilder(96); var parts = new List<string>(8);
            for (var t = c.transform; t != null && parts.Count < 12; t = t.parent) parts.Add(t.name);
            for (int k = parts.Count - 1; k >= 0; k--) { sb.Append(parts[k]); if (k > 0) sb.Append('/'); }
            return MissionBookRules.StepId(_miHouse(mi), _miInt(mi), c.gameObject.scene.name + ":" + sb);
        }

        // ---------------------------------------------------------------- catalog (SelectResidence.residence_missions, MainScene)
        bool Catalog(double now)
        {
            if (_catalog.Count > 0) return true;
            if (now < _nextCatalog || Gm() == null) return false;
            _nextCatalog = now + 5.0; long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                foreach (var go in GameObject.FindGameObjectsWithTag("Residence_Script"))   // Mission_Item.LoadAll's own lookup (once)
                {
                    var r = go.GetComponent(_resT); if (r == null) continue;
                    var list = _resList(r) as IList; if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var inv = list[i]; if (inv == null) continue;
                        _catalog.Add(new Mis { R = r, House = _resHouse(r), Mission = i, Inv = inv, Pref = _misPref(inv) });
                    }
                }
            }
            catch (Exception ex) { _catalog.Clear(); _log.Error("MISSION catalog read failed", ex); return false; }
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; _builds++; if (ms > _buildMax) _buildMax = ms;
            if (_catalog.Count > 0) _log.Info("MISSION catalog: " + _catalog.Count + " original residence mission(s) shared, read in " + ms.ToString("0.0") + " ms");
            return _catalog.Count > 0;
        }

        Mis Find(int house, int mission) { foreach (var m in _catalog) if (m.House == house && m.Mission == mission) return m; return null; }

        // 0.1.10: the hacking minigame is loaded on top of the world and unloads nothing: the catalogue and the job rows stay valid. Every
        // other scene load reads them again. The rest of the reset is the same for every scene.
        int _builds, _keptCatalogs; double _buildMax;
        void OnSceneLoaded(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m)
        {
            int alive = 0; foreach (var x in _catalog) if (x.R != null) alive++;
            if (MissionBoardRules.KeepCatalog(m == UnityEngine.SceneManagement.LoadSceneMode.Additive, s.name, _catalog.Count, alive)) _keptCatalogs++;
            else { _catalog.Clear(); if (_board != null) _board.SceneChanged(); _nextCatalog = 0; }
            _head = uint.MaxValue; _book = _host ? _book : new MissionBook(); _live = false;   // queued popups survive the load (shown once the new world UI exists)
        }

        // ---------------------------------------------------------------- hooks
        static void PlantedPre(object __instance) { _ctxPlant = __instance; }
        static void PlantedPost() { _ctxPlant = null; }

        static bool StepPrefix(object __instance, ref int __state)
        {
            __state = -1; var i = _inst; if (i == null) return true;
            try
            {
                int house = _miHouse(__instance), mission = _miInt(__instance);
                if (Listed(house, mission)) return true;                                   // W6B.3 listed story task: StoryMissions decides
                var inv = InvOf(__instance); if (inv == null) return true;
                if (_getInt(_misPref(inv)) != 1) return true;                                // the original returns at once
                if (_resume) { if (_resumePrime >= 0) _setCur(inv, _resumePrime); return true; }
                return i._host ? i.HostStepPre(__instance, inv, house, mission, ref __state) : i.ClientStep(__instance, inv, house, mission);
            }
            catch (Exception ex) { i._log.Error("MISSION step gate failed (original runs)", ex); return true; }
        }

        static void StepPostfix(object __instance, int __state)
        {
            var i = _inst; if (i == null || !i._host || __state < 0) return;
            try { i.HostStepPost(__instance, __state); } catch (Exception ex) { i._log.Error("MISSION host step postfix", ex); }
        }

        static void AcceptPostfix(object __instance)
        {
            var i = _inst; if (i == null || i._host) return;
            try { i.ClientAccept(__instance); } catch (Exception ex) { i._log.Error("MISSION accept (client)", ex); }
        }

        // ---------------------------------------------------------------- host
        bool HostStepPre(object mi, object inv, int house, int mission, ref int state)
        {
            uint step = StepOf(mi);
            var e = _book.Find(house, mission);
            if (e != null && e.Steps.Contains(step))
            {   // Player 2 already counted this target: never a second count / payout
                PresentStep(mi); _dups++;
                _log.Info("MISSION host " + house + "_mission_" + mission + " step " + MissionOpRequest.Hex(step) + " already counted (Player 2): presented, not counted again");
                return false;
            }
            if (WorldObjectBridge.Applying)
            {   // a replica of Player 2's object change: Player 2's own "w93step" decides (no double XP / UI on this PC)
                _log.Info("MISSION host " + house + "_mission_" + mission + ": step from a replicated object change - Player 2's step proposal decides");
                return false;
            }
            state = (int)step & 0x7FFFFFFF; _hostStepId = step;
            return true;
        }
        uint _hostStepId;

        void HostStepPost(object mi, int state)
        {
            var inv = InvOf(mi); if (inv == null) return;
            var e = _book.Get(_miHouse(mi), _miInt(mi));
            if (!e.Steps.Contains(_hostStepId) && e.Steps.Count < MissionBook.MaxSteps) e.Steps.Add(_hostStepId);
            e.Count = Math.Min(255, Math.Max(0, _curNum(inv))); e.Key = _getInt(_misPref(inv));
            _hostSteps++;
            _log.Info("MISSION host P1 step " + e + " (original Mission_Complete)");
            Publish(true);
        }

        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            MissionOpRequest r;
            if (!MissionOpRequest.TryParse(p.Value, out r)) { _refused++; return ProposalCode.Invalid; }
            ProposalCode prev; if (_answered.TryGetValue(r.Nonce, out prev)) return prev;
            if (Gm() == null || !Catalog(Now)) return ProposalCode.Busy;
            var code = r.Op == MissionOp.Accept ? HostAccept(slot, r) : HostStep(slot, r);
            _answered[r.Nonce] = code; _answeredOrder.Enqueue(r.Nonce);
            while (_answeredOrder.Count > 256) _answered.Remove(_answeredOrder.Dequeue());
            Publish(true);
            return code;
        }

        ProposalCode HostAccept(byte slot, MissionOpRequest r)
        {
            var m = Find(r.House, r.Mission); if (m == null) { _refused++; _log.Warn("MISSION P" + slot + " accept " + r.Key + " refused: no such original mission"); return ProposalCode.Invalid; }
            string why; var code = MissionBookRules.Accept(_getInt(m.Pref), int.MaxValue, 0, out why);   // the original UI already applied required_level (shared level)
            if (code != ProposalCode.Accepted) { _refused++; _log.Info("MISSION P" + slot + " accept " + r.Key + " -> " + code + " (" + why + ")"); return code; }
            _setInt(m.Pref, 1); _setCur(m.Inv, 0);
            var e = _book.Get(r.House, r.Mission); MissionBookRules.Follow(e, 0); e.Key = 1;
            int stars = RefreshStars(r.House, r.Mission);
            _accepts++;
            NewTask(m, "Player 2 accepted " + r.Key);   // W9.3.4: the original "new_task" card on the host too
            _log.Info("MISSION P" + slot + " accepted " + r.Key + " (original Accept_Job on Player 2): shared, " + stars + " original star(s) refreshed here");
            return ProposalCode.Accepted;
        }

        ProposalCode HostStep(byte slot, MissionOpRequest r)
        {
            int region = _world.Host != null ? _world.Host.RegionOf(slot) : Regions.None;
            if (region != r.Region) { _refused++; _log.Info("MISSION P" + slot + " " + r + " refused: reported region " + Regions.Name(r.Region) + ", host knows " + Regions.Name(region)); return ProposalCode.NotAuthorized; }
            var m = Find(r.House, r.Mission); if (m == null || Listed(r.House, r.Mission)) { _refused++; return ProposalCode.Invalid; }
            var e = _book.Get(r.House, r.Mission);
            MissionBookRules.Follow(e, _getInt(m.Pref));
            e.Count = Math.Min(255, Math.Max(e.Count, _curNum(m.Inv)));
            string why; var res = MissionBookRules.Step(e, _reqNum(m.Inv), r.Step, out why);
            if (res == MissionStepResult.Refused || res == MissionStepResult.Duplicate)
            {
                if (res == MissionStepResult.Duplicate) _dups++; else _refused++;
                _log.Info("MISSION P" + slot + " " + r + " -> " + res + " (" + why + ")");
                return MissionBookRules.Code(res);
            }
            _setCur(m.Inv, e.Count);
            int shown = PresentStepById(r.House, r.Mission, r.Step);
            if (res == MissionStepResult.Counted) { _counted++; _log.Info("MISSION P" + slot + " " + r + " counted once: " + e + " (" + shown + " loaded object(s) here)"); return ProposalCode.Accepted; }
            _completed++;
            HostComplete(m, slot);
            e.Key = _getInt(m.Pref);
            return ProposalCode.Accepted;
        }

        // Campaign part of MissionComplete1 once (no UI / XP: those are the actor's), world part on the host's loaded objects.
        void HostComplete(Mis m, byte slot)
        {
            var ps = Ps(); var inv = Inv();
            int pay = _misPay(m.Inv), before = ps != null ? _money(ps) : 0;
            _setInt(m.Pref, 2);
            if (ps != null) _setMoney(ps, before + pay);
            if (inv != null) { _addMoneyMade(inv, pay); _setMissionsDone(inv, _missionsDone(inv) + 1); }   // GameManager.PlayMissionComplete count
            _setShowDone(m.Inv, true);
            string adv = "story unchanged";
            if (_misAdvance(m.Inv)) { var st = StorySync.Instance; if (st != null) adv = st.AdvanceIfStage(_misDesc(m.Inv)); }
            int shown = PresentDone(m.House, m.Mission);
            Announce(m);   // W9.3.4: the original completion popup on the host too (no reward: the campaign part above ran once)
            _log.Info("MISSION host completed " + m.Pref + " for Player " + slot + ": key 2, pay " + pay + " once (shared cash " + before + " -> " + (ps != null ? _money(ps) : 0)
                + "), missionsCompleted " + (inv != null ? _missionsDone(inv) : -1) + ", " + adv + ", " + shown + " loaded object(s) here");
        }

        // 1 Hz: the host's keys (own accepts / completions, story accepts, checkpoint reloads) into the shared book.
        bool Publish(bool force)
        {
            if (!_host || _world.Host == null || !Catalog(Now)) return false;
            foreach (var m in _catalog)
            {
                int key = _getInt(m.Pref);
                var e = _book.Find(m.House, m.Mission);
                if (e == null) { if (key == 0) continue; e = _book.Get(m.House, m.Mission); }
                MissionBookRules.Follow(e, key);
                if (key == 1) e.Count = Math.Min(255, Math.Max(0, _curNum(m.Inv)));
            }
            var inv = Inv(); if (inv != null) _book.MissionsCompleted = _missionsDone(inv);
            var bytes = _book.ToBytes();
            if (_publishedBytes != null && Same(bytes, _publishedBytes)) return false;
            _world.Host.CommitW9(0, WorldKeys.MissionBookKey, bytes); _publishedBytes = bytes;
            _log.Info("MISSION host published " + _book.Summary());
            _world.FlushOutbox();
            return true;
        }

        static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int k = 0; k < a.Length; k++) if (a[k] != b[k]) return false; return true; }

        // ---------------------------------------------------------------- client
        bool ClientStep(object mi, object inv, int house, int mission)
        {
            uint step = StepOf(mi);
            var e = _book.Find(house, mission);
            if (e != null && e.Steps.Contains(step)) { PresentStep(mi); _dups++; return false; }   // counted already (by either player)
            foreach (var p in _pending.Values) if (p.Req.Step == step) return false;
            foreach (var p in _awaiting) if (p.Req.Step == step) return false;
            object plant = null, photo = null;
            if (_ctxPlant != null && ReferenceEquals(_peMission(_ctxPlant), mi)) plant = _ctxPlant;
            else foreach (var c in ((Component)mi).GetComponentsInChildren(_phT, true)) if (ReferenceEquals(_phMission(c), mi)) { photo = c; break; }
            if (!_node.IsConnected || !_world.Synced)
            {
                _refused++; Undo(plant, photo);
                _log.Info("MISSION Player-2 step of " + house + "_mission_" + mission + " refused: not connected - nothing counted");
                return false;
            }
            var req = new MissionOpRequest { Op = MissionOp.Step, House = house, Mission = mission, Region = _world.LocalRegion, Step = step, Nonce = ++_nonce };
            var pend = new Pending { Req = req, Mi = mi, Plant = plant, Photo = photo, At = Now };
            pend.Id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.MissionStep, Value = req.ToBytes() });
            _pending[pend.Id] = pend; _steps++;
            _log.Info("MISSION Player-2 " + req + " proposed #" + pend.Id + ": the host counts it once, then the original step runs here");
            return false;
        }

        void ClientAccept(object ui)
        {
            var res = _uiRes(ui); if (res == null) return;
            int house = _resHouse(res), mission = _uiJob(ui);
            var e = _book.Find(house, mission);
            if (e != null && e.Key >= 1) return;                                         // shared already (the follow set the key)
            var req = new MissionOpRequest { Op = MissionOp.Accept, House = house, Mission = mission, Region = _world.LocalRegion, Nonce = ++_nonce };
            if (!_node.IsConnected || !_world.Synced) { _setInt(req.Key, e != null ? e.Key : 0); _log.Info("MISSION Player-2 accept " + req.Key + " refused: not connected"); return; }
            var p = new Pending { Req = req, At = Now };
            p.Id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.MissionAccept, Value = req.ToBytes() });
            _pending[p.Id] = p; _accepts++;
            _log.Info("MISSION Player-2 accepted " + req.Key + " with the original Accept_Job: proposed #" + p.Id);
        }

        bool OnResult(uint id, ProposalCode code)
        {
            Pending p; if (!_pending.TryGetValue(id, out p)) return false;
            _pending.Remove(id);
            if (p.Req.Op == MissionOp.Accept)
            {
                if (code != ProposalCode.Accepted) { var e = _book.Find(p.Req.House, p.Req.Mission); _setInt(p.Req.Key, e != null ? e.Key : 0); _refused++; }
                _log.Info("MISSION Player-2 accept " + p.Req.Key + " #" + id + " -> " + code + (code == ProposalCode.Accepted ? "" : ": local key follows the shared campaign"));
                _head = uint.MaxValue;
                return true;
            }
            if (code == ProposalCode.Accepted) { p.Accepted = true; p.At = Now; _awaiting.Add(p); _head = uint.MaxValue; return true; }
            if (code == ProposalCode.Unchanged) { _dups++; if (p.Mi as Component != null) PresentStep(p.Mi); _log.Info("MISSION Player-2 " + p.Req + " #" + id + ": already counted (the other player) - presented"); return true; }
            _refused++; Undo(p.Plant, p.Photo);
            _log.Info("MISSION Player-2 " + p.Req + " #" + id + " -> " + code + ": nothing counted (plant / photo undone)");
            return true;
        }

        // The original interaction changed these before Mission_Complete: restore them (StoryMissions.Undo, same IL facts).
        void Undo(object plant, object photo)
        {
            try
            {
                if (plant != null) { var d = _peDisable(plant); var en = _peEnable(plant); if (d != null) d.SetActive(true); if (en != null) en.SetActive(false); }
                if (photo != null) ((Behaviour)photo).enabled = true;
            }
            catch (Exception ex) { _log.Error("MISSION undo failed", ex); }
        }

        // Accepted + the committed book counts it: the ORIGINAL step here with current_number primed to the shared count.
        void RunOriginal(Pending p, MissionEntry e)
        {
            var mb = p.Mi as Component;
            if (mb == null) { _log.Info("MISSION Player-2 " + p.Req + ": local object gone - shown from the shared book"); return; }
            int prime = Math.Max(0, e.Count - 1);                 // the original adds this step: count = shared count (last step -> MissionComplete1)
            _setInt(p.Req.Key, 1);
            _resume = true; _resumePrime = prime;
            try { _complete(p.Mi); }
            catch (Exception ex) { _log.Error("MISSION Player-2 " + p.Req + ": original Mission_Complete after the commit failed", ex); }
            finally { _resume = false; _resumePrime = -1; }
            var inv = Inv(); if (inv != null && _missionsDone(inv) != _book.MissionsCompleted) _setMissionsDone(inv, _book.MissionsCompleted);   // PlayMissionComplete counted here; the host's count is the campaign's
            _log.Info("MISSION Player-2 " + p.Req + " committed (" + e + "): original step ran here (key " + _getInt(p.Req.Key) + ")");
        }

        // ---------------------------------------------------------------- world part on loaded objects
        static void PresentStep(object mi)
        {
            var mb = (Behaviour)mi;
            var marker = _miMarker(mi); if (marker != null) UnityEngine.Object.Destroy(marker);
            if (mb.GetComponent(_aiT) == null) mb.enabled = false;                          // Mission_Complete tail
        }

        int PresentStepById(int house, int mission, uint step)
        {
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_miT))
                if (_miHouse(o) == house && _miInt(o) == mission && StepOf(o) == step) { PresentStep(o); n++; _presented++; }
            return n;
        }

        int PresentDone(int house, int mission)
        {
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_miT))
            {
                if (_miHouse(o) != house || _miInt(o) != mission) continue;
                var mb = (Behaviour)o;
                var marker = _miMarker(o); if (marker != null) UnityEngine.Object.Destroy(marker);
                if (mb.GetComponent(_aiT) == null) { mb.enabled = false; if (mb.GetComponent(_doorT) == null) mb.gameObject.SetActive(false); }   // MissionComplete1 tail
                n++; _presented++;
            }
            return n;
        }

        int RemoveStars(int house, int mission)
        {
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_miT))
                if (_miHouse(o) == house && _miInt(o) == mission) { var marker = _miMarker(o); if (marker != null) { UnityEngine.Object.Destroy(marker); n++; } }
            return n;
        }

        // The original Mission_Item.LoadAll on enabled, loaded items of the mission (spawns the DiamondMarker when key 1 + spawn_marker).
        int RefreshStars(int house, int mission)
        {
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_miT))
            {
                var mb = (MonoBehaviour)o;
                if (_miHouse(o) != house || _miInt(o) != mission || !mb.enabled || !mb.gameObject.activeInHierarchy || _miMarker(o) != null) continue;
                var it = _loadAll.Invoke(o, null) as IEnumerator; if (it == null) continue;
                mb.StartCoroutine(it); n++; _stars++;
            }
            return n;
        }

        // ---------------------------------------------------------------- W9.3.4 completion popup for the other player's completion
        // Queued: one popup at a time (the original Animation restarts on Play), only while the world UI exists; bounded.
        void Announce(Mis m)
        {
            if (_gmPopup == null || _gmImage == null || _misImage == null || _imgSprite == null) return;
            if (_announce.Count >= 8) { _log.Warn("MISSION completion popup queue full: " + m.Pref + " not shown"); return; }
            _announce.Enqueue(m);
        }

        // The original Accept_Job side info (IL_008f..IL_00e3): "new_task", the localised mission description, mission_image.
        void NewTask(Mis m, string what)
        {
            string body = null; object sprite = null;
            try { body = _misDescKey != null ? OriginalNotify.Localized(_misDescKey(m.Inv)) : null; sprite = _misImage != null ? _misImage(m.Inv) : null; } catch { }
            OriginalNotify.SideInfo("new_task", body, sprite, what);
        }

        void DrainAnnounce()

        {
            var gm = Gm(); if (gm == null) return;                                       // world not loaded: kept for later
            Animation anim; try { anim = _gmPopup(gm); } catch { anim = null; }
            if (anim == null || anim.isPlaying) return;
            var m = _announce.Dequeue();
            try
            {
                var ps = Ps(); var pos = ps != null ? _psPossesion(ps) : null;
                if (pos as UnityEngine.Object != null && _refreshInfo != null) _refreshInfo(pos);                        // MissionComplete1 IL_0010..IL_002e
                var img = _gmImage(gm); if (img as UnityEngine.Object != null) _imgSprite.SetValue(img, _misImage(m.Inv), null);   // IL_0033..IL_0054
                anim.Play();                                                                                           // the popup Animation only (IL_0000 of the game manager call; no count, no reward)
                _announced++;
                _log.Info("MISSION completion popup for " + m.Pref + " (completed by the other player; original UI only, nothing granted)");
            }
            catch (Exception ex) { _log.Error("MISSION completion popup failed for " + m.Pref, ex); }
        }

        // ---------------------------------------------------------------- per frame

        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            if (_announce.Count > 0) DrainAnnounce();
            OriginalNotify.Pump();
            if (now >= _nextBoard && _node.IsConnected && _catalog.Count > 0)
            {
                _nextBoard = now + 1.0;
                try { _board.Tick(Ps()); } catch (Exception ex) { _log.Error("MISSION board", ex); _nextBoard = now + 30.0; }
            }
            if (_host)
            {
                if (now < _nextPoll || _world.Host == null || Gm() == null) return;
                _nextPoll = now + 1.0;
                Publish(false);
                return;
            }
            if (_pending.Count > 0 && (!_node.IsConnected || NextExpired(now)))
            {
                var dead = new List<uint>();
                foreach (var kv in _pending) if (!_node.IsConnected || now - kv.Value.At > StepTimeout) dead.Add(kv.Key);
                foreach (var id in dead) { var p = _pending[id]; _pending.Remove(id); _timeouts++; if (p.Req.Op == MissionOp.Step) Undo(p.Plant, p.Photo); _log.Warn("MISSION Player-2 " + p.Req + " #" + id + " unanswered: nothing counted here; a late host commit is shown from the shared book"); }
                _head = uint.MaxValue; _book = new MissionBook();   // W9.3.4: full re-follow (an entry skipped for an unanswered step is applied now; first-seen = no popup)
            }
            var reg = _world.Registry;
            if (reg.HeadRev == _head && reg.Epoch == _epoch && _awaiting.Count == 0) return;
            bool changed = reg.HeadRev != _head || reg.Epoch != _epoch;
            _head = reg.HeadRev; _epoch = reg.Epoch;
            if (changed)
            {
                var ent = reg.Get(StateScope.Session, 0, WorldKeys.MissionBookKey); MissionBook b;
                if (ent != null && MissionBook.TryParse(ent.Value, out b) && !b.SameAs(_book)) { Follow(b); }
            }
            for (int k = _awaiting.Count - 1; k >= 0; k--)
            {
                var p = _awaiting[k]; var e = _book.Find(p.Req.House, p.Req.Mission);
                var act = MissionBookRules.Await(e, p.Req.Step);   // W9.3.4: a done entry keeps its completing step id
                if (act == MissionBookRules.AwaitAction.Run) { _awaiting.RemoveAt(k); RunOriginal(p, e); FollowEntry(e, true); continue; }
                if (act == MissionBookRules.AwaitAction.Present) { _awaiting.RemoveAt(k); if (p.Mi as Component != null) PresentStep(p.Mi); _log.Info("MISSION Player-2 " + p.Req + ": counted, the mission was completed by another step (" + e + ") - presented, no second completion"); continue; }
                if (now - p.At > BookWait) { _awaiting.RemoveAt(k); _timeouts++; if (p.Mi as Component != null) PresentStep(p.Mi); _log.Warn("MISSION Player-2 " + p.Req + ": accepted but no committed count within " + BookWait + " s - presented from the shared book"); }
            }
        }

        bool NextExpired(double now) { foreach (var p in _pending.Values) if (now - p.At > StepTimeout) return true; return false; }

        // Player 2: the committed book onto the sandbox keys, Mission_Inventory counts and loaded objects.
        void Follow(MissionBook b)
        {
            if (Gm() == null || !Catalog(Now)) { _head = uint.MaxValue; return; }   // retried once the world is loaded
            var old = _book; _book = b;
            foreach (var e in b.Entries)
            {
                bool waiting = false; foreach (var p in _awaiting) if (p.Req.House == e.House && p.Req.Mission == e.Mission && e.Steps.Contains(p.Req.Step)) waiting = true;
                // W9.3.4: the host commits the book before it answers the proposal - an own step still unanswered but already in
                // the book waits for its answer (then RunOriginal), never a popup without the original completion here
                foreach (var p in _pending.Values) if (p.Req.Op == MissionOp.Step && p.Req.House == e.House && p.Req.Mission == e.Mission && e.Steps.Contains(p.Req.Step)) waiting = true;
                if (waiting) continue;                                                       // its original step runs first (RunOriginal)
                var o = old.Find(e.House, e.Mission);
                if (o != null && o.Key == e.Key && o.Count == e.Count && o.Steps.Count == e.Steps.Count) continue;
                FollowEntry(e, false, o);
            }
            foreach (var o in old.Entries) if (b.Find(o.House, o.Mission) == null) FollowEntry(new MissionEntry { House = o.House, Mission = o.Mission, Key = 0 }, false);
            var inv = Inv(); if (inv != null && _missionsDone(inv) != b.MissionsCompleted) _setMissionsDone(inv, b.MissionsCompleted);
            _live = true;
            _log.Info("MISSION shared " + b.Summary());
        }

        void FollowEntry(MissionEntry e, bool afterOwnStep, MissionEntry before = null)
        {
            var m = Find(e.House, e.Mission); if (m == null) return;
            int local = _getInt(m.Pref);
            bool listed = Listed(e.House, e.Mission);                                         // W6B.3 sets listed keys; stars only here
            if (!listed && local != e.Key) _setInt(m.Pref, e.Key);
            if (e.Key == 1 || (e.Key >= 2 && !listed)) _setCur(m.Inv, e.Count);
            int stars = 0, shown = 0;
            if (e.Key == 1)
            {
                foreach (var o in UnityEngine.Object.FindObjectsOfType(_miT))
                    if (_miHouse(o) == e.House && _miInt(o) == e.Mission && ((Behaviour)o).enabled && e.Steps.Contains(StepOf(o))) { PresentStep(o); shown++; }
                if (MissionBookRules.ShowStars(local, e.Key) || afterOwnStep || local == 1) stars = RefreshStars(e.House, e.Mission);
                if (!listed && NotifyRules.NewTask(_live, before != null ? before.Key : 0, e.Key, local)) NewTask(m, "the host accepted " + m.Pref);
            }
            else if (!listed && MissionBookRules.PresentDone(local, e.Key))
            {
                _setShowDone(m.Inv, true); shown = PresentDone(e.House, e.Mission);
                if (!afterOwnStep && MissionBookRules.Announce(before, e, false)) Announce(m);   // live completion by the host: original popup, no reward
            }
            else if (MissionBookRules.RemoveStars(local, e.Key)) { _setCur(m.Inv, 0); stars = RemoveStars(e.House, e.Mission); }
            _followed++;
            if (local != e.Key || shown > 0) _log.Info("MISSION " + e + " followed (local key " + local + " -> " + _getInt(m.Pref) + "): " + shown + " object(s) presented, " + stars + " star(s) " + (e.Key == 0 ? "removed" : "shown"));
        }

        public string Stats
        {
            get
            {
                return "MISSION_STATS catalog=" + _catalog.Count + " builds=" + _builds + " kept=" + _keptCatalogs + " buildMax=" + _buildMax.ToString("0.0") + "ms" + " steps=" + _steps + " accepts=" + _accepts + " counted=" + _counted + " completed=" + _completed + " duplicates=" + _dups
                    + " refused=" + _refused + " hostSteps=" + _hostSteps + " followed=" + _followed + " stars=" + _stars + " presented=" + _presented + " popups=" + _announced + " timeouts=" + _timeouts
                    + (_board != null ? " " + _board.Stats : "") + " pending=" + _pending.Count + " awaiting=" + _awaiting.Count + " | " + _book.Summary();
            }
        }
    }
}
