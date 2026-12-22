// 0.1.3 full campaign parity on the ORIGINAL StoryManager (rules, stage table and verified IL: src/Shared/StoryCampaign.cs).
//   - Host: evaluates the original per-player stage conditions (at home / in jail / carries an item / gold) for Player 2 from its own
//     records once per second and runs its original AdvanceStory; answers what it knows for the proposals of listed triggers.
//   - Trigger context: tutorial locks (Lockpick.DoorUnlock, MediumLockMaster.Unlocked). HeistManager.StartHeist (story++ without
//     AdvanceStory): on Player 2 the local story++ is switched off for that call and the step is proposed; the travel stays original.
//   - StoryManager.InitiateStory prefix / finalizer: which PC runs the stage-start police chase (StageChaseRule), and no local location
//     skip on Player 2 at its own scene load.
// Cost: one time compare per frame, at most a few integer reads per second while a watched stage is current. No scene search.
using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class StorySync
    {
        static Func<object, bool> _ssHome, _ssJail, _ssHasItem, _ssGold, _ssChase, _ssEscape; static Action<object, bool> _setSsHome, _setSsJail, _setSsChase;
        static Func<object, object> _ssItem, _ssGoldItem, _campPs, _campItems, _psPolice; static Func<object, int> _ssItemReq, _ssGoldReq, _iId, _iAmount, _iStorage, _iLocker; static Func<object, float> _iValue;
        static Func<object, bool> _lpTutorial, _lpAdvance; static Func<object, object> _mlLock; static Func<object, object> _hmHeists; static Func<object, int> _hmSelected;
        static Func<object, bool> _heistAdvance; static Action<object, bool> _setHeistAdvance; static Func<object, string> _heistStory;
        static System.Reflection.MethodInfo _startChase, _updateLast;
        bool _campOk; double _nextCamp; int _campStage = -1; bool _pursuitSeen; StoryTrigger[] _campSales = new StoryTrigger[0]; readonly Dictionary<int, int> _seen = new Dictionary<int, int>();
        byte _advanceBy; bool _commitLive; long _watched; ushort _chaseLife; double _chaseIdle;
        readonly StoryProposalGate _gate = new StoryProposalGate();

        void PatchCampaign()
        {
            try
            {
                var ss = AccessTools.TypeByName("StoryScript"); var sm = AccessTools.TypeByName("StoryManager"); var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var it = AccessTools.TypeByName("ItemID");
                _ssHome = Fast.Getter<bool>(ss, "advance_if_home"); _ssJail = Fast.Getter<bool>(ss, "advance_if_jail"); _ssHasItem = Fast.Getter<bool>(ss, "advance_if_has_item");
                _ssGold = Fast.Getter<bool>(ss, "display_amount_money_required"); _ssChase = Fast.Getter<bool>(ss, "police_chase_on_start"); _ssEscape = Fast.Getter<bool>(ss, "advance_on_police_escape");
                _setSsHome = Fast.Setter<bool>(ss, "advance_if_home"); _setSsJail = Fast.Setter<bool>(ss, "advance_if_jail"); _setSsChase = Fast.Setter<bool>(ss, "police_chase_on_start");
                _ssItem = Fast.Getter<object>(ss, "item"); _ssItemReq = Fast.Getter<int>(ss, "item_amount_req"); _ssGoldItem = Fast.Getter<object>(ss, "required_money_item"); _ssGoldReq = Fast.Getter<int>(ss, "required_money_amount_item");
                _campPs = Fast.Getter<object>(gm, "PS"); _campItems = Fast.Getter<object>(ps, "item_IDs"); _psPolice = Fast.Getter<object>(ps, "PoliceManager");
                _iId = Fast.Getter<int>(it, "item_ID"); _iAmount = Fast.Getter<int>(it, "item_amount"); _iStorage = Fast.Getter<int>(it, "item_amount_storage"); _iLocker = Fast.Getter<int>(it, "item_amount_locker"); _iValue = Fast.Getter<float>(it, "item_value");
                var initiate = sm != null ? AccessTools.Method(sm, "InitiateStory", Type.EmptyTypes) : null;
                _startChase = ps != null ? AccessTools.Method(ps, "StartPoliceChase") : null; var pm = AccessTools.TypeByName("Police_Manager"); _updateLast = pm != null ? AccessTools.Method(pm, "Update_Last_Location", Type.EmptyTypes) : null;
                _campOk = _ssHome != null && _ssJail != null && _ssHasItem != null && _ssGold != null && _ssChase != null && _ssEscape != null && _setSsHome != null && _setSsJail != null && _setSsChase != null && _ssItem != null
                    && _ssItemReq != null && _ssGoldItem != null && _ssGoldReq != null && _campPs != null && _campItems != null && _iId != null && _iAmount != null && _iStorage != null && _iLocker != null && _iValue != null && initiate != null;
                if (!_campOk) { _log.Warn("STORY campaign members not found: stages decided by Player 2's own state stay with Player 1"); return; }
                _h.Patch(initiate, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorySync), "InitiatePre")), finalizer: new HarmonyMethod(AccessTools.Method(typeof(StorySync), "InitiateFin")));
                if (_host) { if (_world.Host != null) _world.Host.StoryFactsHook = Facts; return; }
                // Player 2 only: trigger contexts
                var lp = AccessTools.TypeByName("Lockpick"); var ml = AccessTools.TypeByName("MediumLockMaster");
                _lpTutorial = Fast.Getter<bool>(lp, "is_tutorial"); _lpAdvance = Fast.Getter<bool>(lp, "on_unlock_advance_story"); _mlLock = Fast.Getter<object>(ml, "assignedLockpickScript");
                var unlock = lp != null ? AccessTools.Method(lp, "DoorUnlock", Type.EmptyTypes) : null; var medium = ml != null ? AccessTools.Method(ml, "Unlocked", Type.EmptyTypes) : null;
                if (_lpTutorial != null && _lpAdvance != null && _mlLock != null && unlock != null && medium != null)
                {
                    var fin = new HarmonyMethod(AccessTools.Method(typeof(StorySync), "PracticeFin"));
                    _h.Patch(unlock, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorySync), "PracticePre")), finalizer: fin);
                    _h.Patch(medium, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorySync), "PracticeMediumPre")), finalizer: fin);
                }
                else _log.Warn("STORY tutorial lock members not found: practice-lock stages stay with Player 1");
                var hm = AccessTools.TypeByName("HeistManager"); var he = AccessTools.TypeByName("Heist"); var start = hm != null ? AccessTools.Method(hm, "StartHeist", Type.EmptyTypes) : null;
                _hmHeists = Fast.Getter<object>(hm, "heists"); _hmSelected = Fast.Getter<int>(hm, "selectedHeist"); _heistAdvance = Fast.Getter<bool>(he, "advanceStoryIfStoryName"); _setHeistAdvance = Fast.Setter<bool>(he, "advanceStoryIfStoryName"); _heistStory = Fast.Getter<string>(he, "storyName");
                if (start != null && _hmHeists != null && _hmSelected != null && _heistAdvance != null && _setHeistAdvance != null && _heistStory != null)
                    _h.Patch(start, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorySync), "HeistPre")), finalizer: new HarmonyMethod(AccessTools.Method(typeof(StorySync), "HeistFin")));
                else _log.Warn("STORY HeistManager.StartHeist members not found: heist stages stay with Player 1");
            }
            catch (Exception ex) { _campOk = false; _log.Error("STORY campaign hooks failed: stages decided by Player 2's own state stay with Player 1", ex); }
        }

        // ---------------------------------------------------------------- Player 2: trigger contexts
        static void PracticeContext(object lockpick)
        {
            _ctxPath = null; if (lockpick == null || !_lpTutorial(lockpick) || !_lpAdvance(lockpick)) return;
            _ctxKind = StoryTriggerKind.PracticeLock; _ctxPath = PathOf(((Component)lockpick).transform);
        }
        static void PracticePre(object __instance) { if (Instance == null) return; try { PracticeContext(__instance); } catch (Exception ex) { _ctxPath = null; Instance._log.Error("STORY hook Lockpick.DoorUnlock", ex); } }
        static void PracticeMediumPre(object __instance) { if (Instance == null) return; try { PracticeContext(_mlLock(__instance)); } catch (Exception ex) { _ctxPath = null; Instance._log.Error("STORY hook MediumLockMaster.Unlocked", ex); } }
        static Exception PracticeFin(Exception __exception) { if (_ctxKind == StoryTriggerKind.PracticeLock) _ctxPath = null; return __exception; }

        // HeistManager.StartHeist IL_0000..IL_004f: story++ when the selected heist's storyName is the current stage. The host index is
        // the campaign: the flag is off for this one call, the step is proposed, Select<heist> (travel) runs unchanged.
        static void HeistPre(object __instance, out object __state)
        {
            __state = null; var i = Instance; if (i == null || i._host) return;
            try
            {
                var list = _hmHeists(__instance) as IList; int n = _hmSelected(__instance); if (list == null || n < 0 || n >= list.Count) return;
                var heist = list[n]; if (heist == null || !_heistAdvance(heist)) return;
                int idx; string key; bool free;
                if (!i.Local(out idx, out key, out free) || free || !string.Equals(key, _heistStory(heist), StringComparison.Ordinal)) return;
                __state = heist; _setHeistAdvance(heist, false);
                i.Propose(StoryTriggers.Find(key, StoryTriggerKind.Heist, "HeistManager.StartHeist"), idx, key);
            }
            catch (Exception ex) { i._log.Error("STORY hook HeistManager.StartHeist", ex); }
        }
        static Exception HeistFin(object __state, Exception __exception) { if (__state != null) _setHeistAdvance(__state, true); return __exception; }

        void Propose(StoryTrigger t, int idx, string key)
        {
            if (t == null || !_gate.Allow(idx, t.Kind, Now)) return;
            Send(new Pending { Req = new StoryAdvanceRequest { FromIndex = idx, StageKey = key, Kind = t.Kind, Path = StoryTriggers.Canonical(t) } });
        }

        // ---------------------------------------------------------------- stage start (both PCs)
        struct Stripped { public object Script; public bool Home, Jail, Chase; }
        static void InitiatePre(object __instance, out Stripped __state)
        {
            __state = default(Stripped); var i = Instance; if (i == null || !i._campOk || (!i._host && _applying)) return;   // Follow has its own list
            try
            {
                var scripts = _smScripts(__instance) as IList; int idx = _smStory(__instance);
                if (scripts == null || idx < 0 || idx >= scripts.Count || _smFree(__instance) || !i._node.IsConnected) return;
                var script = scripts[idx]; __state.Script = script;
                byte by = i._advanceBy != 0 ? i._advanceBy : i.CommittedBy(idx);
                if (_ssChase(script) && !StageChaseRule.RunsHere(i._host, by, true))
                {
                    __state.Chase = true; _setSsChase(script, false);
                    i._log.Info("STORY stage " + idx + " '" + _scriptKey(script) + "': its police chase runs on the PC of the player who began it (" + (i._host ? "P2" : "P1") + "), not here");
                }
                if (i._host) return;
                if (_ssHome(script)) { __state.Home = true; _setSsHome(script, false); }   // the host watches Player 2's location (StageWatch)
                if (_ssJail(script)) { __state.Jail = true; _setSsJail(script, false); }
            }
            catch (Exception ex) { i._log.Error("STORY hook InitiateStory", ex); }
        }
        static Exception InitiateFin(Stripped __state, Exception __exception)
        {
            if (__state.Script != null)
            {
                if (__state.Chase) _setSsChase(__state.Script, true);
                if (__state.Home) _setSsHome(__state.Script, true);
                if (__state.Jail) _setSsJail(__state.Script, true);
            }
            return __exception;
        }
        byte CommittedBy(int idx) { var e = _world.Registry.Get(StateScope.Session, 0, WorldKeys.Story); StoryState s; return e != null && StoryState.TryParse(e.Value, out s) && s.Index == idx ? s.By : (byte)0; }

        // The original gives the chase again after an arrest because GotCaught reloads the scene (BeginStory -> InitiateStory). The
        // multiplayer respawn does not reload it: the owner of the chase runs the same original start effect once per ended life.
        void ChaseAfterArrest(object script, int idx, double now)
        {
            var nw = NerWorld.Instance; if (nw == null || _startChase == null || _updateLast == null || _psPolice == null) return;
            ushort life = nw.Enc.Own.Life;
            if (!_ssEscape(script) || !_ssChase(script) || !StageChaseRule.RunsHere(_host, CommittedBy(idx), _node.IsConnected)) { _chaseLife = life; _chaseIdle = 0; return; }
            if (_chaseLife == 0) _chaseLife = life;
            if (life == _chaseLife || nw.Enc.ActiveOf(Slot) || DeathSync.LocalDown || Time.timeScale <= 0f) { _chaseIdle = 0; return; }
            if (_chaseIdle == 0) { _chaseIdle = now; return; }
            if (now - _chaseIdle < 3.0) return;
            _chaseLife = life; _chaseIdle = 0;
            var gm = _world.GameManagerObject; var ps = gm != null ? _campPs(gm) : null; var pm = ps != null ? _psPolice(ps) : null; if (pm == null) return;
            _updateLast.Invoke(pm, null); _startChase.Invoke(ps, new object[] { 1, null });
            _log.Info("STORY stage " + idx + " '" + _scriptKey(script) + "': caught before the escape, the original stage-start chase begins again after the respawn (as after the original reload)");
        }

        // ---------------------------------------------------------------- once per second (both PCs)
        void CampaignFrame(object sm, double now)
        {
            if (!_campOk || now < _nextCamp) return; _nextCamp = now + 1.0;
            int idx; string key; bool free; if (!Local(out idx, out key, out free) || free) return;
            var script = _smCurrent(sm);
            ChaseAfterArrest(script, idx, now);
            if (!_host || _world.Host == null) return;
            if (idx != _campStage)
            {
                _campStage = idx; _pursuitSeen = false; _seen.Clear();
                int n = 0; foreach (var t in StoryTriggers.All) if (t.Items != null && t.StageKey == key) n++;
                _campSales = new StoryTrigger[n]; n = 0; foreach (var t in StoryTriggers.All) if (t.Items != null && t.StageKey == key) _campSales[n++] = t;
            }
            if (!_node.IsConnected) return;
            for (int k = 0; k < _campSales.Length; k++) foreach (var id in _campSales[k].Items) See(id);
            if (_ssEscape(script)) { var nw = NerWorld.Instance; if (nw != null && nw.Enc.ActiveOf(2)) _pursuitSeen = true; }
            var w = new StageWatch { Home = _ssHome(script), Jail = _ssJail(script) };
            if (_ssHasItem(script)) { var it = _ssItem(script); if (Alive(it)) { w.ItemId = _iId(it); w.ItemAmount = _ssItemReq(script); } }
            if (_ssGold(script)) { var it = _ssGoldItem(script); if (Alive(it)) { w.GoldId = _iId(it); w.GoldValue = Mathf.RoundToInt(_iValue(it)); w.GoldRequired = _ssGoldReq(script); } }
            if (!w.Any) return;
            string why;
            if (!w.Met(_world.Host.RegionOf(2), CountP2, CountP1, out why)) return;
            _advanceBy = 2;
            try { if (!Advance(idx)) return; } finally { _advanceBy = 0; }
            _watched++; _world.Host.PublishStory(2); _world.FlushOutbox();
            _log.Info("STORY stage " + idx + " '" + key + "' finished by Player 2: " + why);
        }

        static bool Alive(object o) { var u = o as UnityEngine.Object; return u != null; }
        int CountP2(int id) { var p = Player2Sync.Instance; var r = p != null ? p.HostRecord : null; return r != null ? r.CountOf(id) : 0; }
        int CountP1(int id) { var it = ItemOf(id); return it != null ? _iAmount(it) : 0; }
        object ItemOf(int id)
        {
            var gm = _world.GameManagerObject; var ps = gm != null ? _campPs(gm) : null; var l = ps != null ? _campItems(ps) as IList : null; if (l == null) return null;
            for (int i = 0; i < l.Count; i++) if (l[i] != null && _iId(l[i]) == id) return l[i];
            return null;
        }
        // Sold goods leave Player 2's backpack or the shared locker / car storage (Player2Sync.AllowSale order).
        void See(int id) { var it = ItemOf(id); int n = CountP2(id) + (it != null ? _iStorage(it) + _iLocker(it) : 0), old; if (!_seen.TryGetValue(id, out old) || n > old) _seen[id] = n; }
        int SeenItem(int id) { int n; return _seen.TryGetValue(id, out n) ? n : 0; }

        StoryFacts Facts(byte slot, StoryTrigger t, StoryFacts f)
        {
            f.Key = _prefInt; f.SeenItem = SeenItem;
            if (t.Items != null) foreach (var id in t.Items) See(id);
            var nw = NerWorld.Instance; f.PursuitActive = nw != null && nw.Enc.ActiveOf(slot); f.PursuitSeen = _pursuitSeen;
            return f;
        }
    }
}
