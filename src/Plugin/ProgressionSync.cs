// W9.2 (WP1) shared skill purchases on the ONE shared progression (rules: src/Shared/Progression.cs).
//   Both players' purchases are decided by one SkillDesk (0.1.11, src/Shared/Progression.cs) on the host main thread.
//   Host (Player 1): the original SkillPage.LearnSkill / LearnSkillExtra check nothing themselves, so a prefix decides the click with
//     the same gates (a refused click only refreshes the stale page); an accepted click runs the original unchanged on the canonical
//     state and a postfix publishes the new state at once. Player-2 proposal "w9skill" {nonce, kind, index}: validated against the
//     CANONICAL state with the original gates (SkillRules.Check: level, points, SkillConnection prerequisites incl.
//     garageRequired, extra: upgrade cap / extra points / rounded thief rating), then the original effect is applied once
//     (SkillRules.Apply -> PersonalSaveSync.ApplyXp: Skill_Manager keys / isLearned / currentUpgrade, the point fields and
//     their SPrefs keys = what LearnSkill / LearnSkillExtra write) + AfterApply (special counter, Inventory.CheckSkills, open
//     skill page). Serialized on the host main thread: the second of two purchases sees the first (no double charge, never
//     negative points). A replayed nonce gets its stored answer.
//   Player 2: the original Learn buttons are intercepted (prefix false) and sent to the host; the original learn sound
//     plays when the host accepted; the new state arrives with "w9prog" (PersonalSaveSync mirror). A refusal changes
//     nothing (BepInEx log only, AGENTS rule 4).
//   Both: an open original skill page is refreshed when the shared state changed (SelectSkill.CheckIfLearned / CheckText,
//     SkillPage.skillConnections CheckIf, point texts as LearnSkillExtra IL_00b7..IL_0120 writes them, the selected skill
//     re-selected with its click sound muted).
using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class ProgressionSync : IDisposable
    {
        static ProgressionSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; bool _ok;
        Type _pageT, _selT, _connT;
        Func<object, object> _pageScr, _pageClick, _pageLearnSound, _pageConns, _pageRemain, _pageSpecial, _pageExtra;
        Func<object, bool> _pageSelected; Func<object, int> _selIdx;
        Func<object, object> _gmPs, _psSkillMgr, _smSkills, _gmRating; Func<object, bool> _gmGarage; Func<object, float> _ratingStars;
        Func<object, string> _siName; Func<object, bool> _siSpecial, _siAbility, _siExtra;
        Func<object, int> _siPoints, _siMaxUp, _siRating, _siExtraPts, _siLevel;
        Func<object, object> _connScripts, _connNext; Func<object, bool> _connGarage;
        Action<object> _selCheck, _selText, _connCheck; MethodInfo _pageSelect;
        readonly SkillDesk _desk = new SkillDesk(); Func<object, object> _selMgr;
        uint _pendingId; double _pendingAt; object _pendingPage; string _pendingWhat;
        long _requests, _accepted, _refused, _hostLearned, _refreshes; bool _noConnWarned;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        public ProgressionSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                _pageT = AccessTools.TypeByName("SkillPage"); _selT = AccessTools.TypeByName("SelectSkill"); _connT = AccessTools.TypeByName("SkillConnection");
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var sm = AccessTools.TypeByName("Skill_Manager");
                var si = AccessTools.TypeByName("Skill_Instance"); var tr = AccessTools.TypeByName("ThiefRating");
                _pageScr = Fast.Getter<object>(_pageT, "skillScr"); _pageClick = Fast.Getter<object>(_pageT, "clickSound"); _pageLearnSound = Fast.Getter<object>(_pageT, "learnSound");
                _pageConns = Fast.Getter<object>(_pageT, "skillConnections"); _pageSelected = Fast.Getter<bool>(_pageT, "skillSelected");
                _pageRemain = Fast.Getter<object>(_pageT, "remainingSkillPoints"); _pageSpecial = Fast.Getter<object>(_pageT, "specialPointsTxt"); _pageExtra = Fast.Getter<object>(_pageT, "extraSkillPointsTxt");
                _selIdx = Fast.Getter<int>(_selT, "array_skill"); _selMgr = Fast.Getter<object>(_selT, "skillMgr"); _selCheck = Fast.Call0(_selT, "CheckIfLearned"); _selText = Fast.Call0(_selT, "CheckText");
                _connScripts = Fast.Getter<object>(_connT, "skillScript"); _connNext = Fast.Getter<object>(_connT, "nextSkill"); _connGarage = Fast.Getter<bool>(_connT, "garageRequired"); _connCheck = Fast.Call0(_connT, "CheckIf");
                _pageSelect = _pageT != null && _selT != null ? AccessTools.Method(_pageT, "SelectSkill", new[] { _selT }) : null;
                _gmPs = Fast.Getter<object>(gm, "PS"); _psSkillMgr = Fast.Getter<object>(ps, "skill_manager"); _smSkills = Fast.Getter<object>(sm, "skills");
                _gmGarage = Fast.Getter<bool>(gm, "boughtGarage"); _gmRating = Fast.Getter<object>(gm, "ratingScript"); _ratingStars = Fast.Getter<float>(tr, "starsDisplay");
                _siName = Fast.Getter<string>(si, "skill_name"); _siSpecial = Fast.Getter<bool>(si, "is_special_skill"); _siAbility = Fast.Getter<bool>(si, "is_ability"); _siExtra = Fast.Getter<bool>(si, "is_extra_skill");
                _siPoints = Fast.Getter<int>(si, "required_points"); _siMaxUp = Fast.Getter<int>(si, "maxUpgrades"); _siRating = Fast.Getter<int>(si, "requiredRating");
                _siExtraPts = Fast.Getter<int>(si, "requiredExtraPoints"); _siLevel = Fast.Getter<int>(si, "required_level");
                var learn = _pageT != null ? AccessTools.Method(_pageT, "LearnSkill", Type.EmptyTypes) : null;
                var extra = _pageT != null ? AccessTools.Method(_pageT, "LearnSkillExtra", Type.EmptyTypes) : null;
                if (learn == null || extra == null || _pageScr == null || _selIdx == null || _gmPs == null || _psSkillMgr == null || _smSkills == null || _siName == null || _siPoints == null || _siLevel == null)
                { _log.Error("PROGRESS original skill page API incomplete: shared skill purchases NOT installed (Player 2 cannot learn skills in the session)"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.progression");
                if (_host)
                {
                    var post = new HarmonyMethod(AccessTools.Method(typeof(ProgressionSync), "HostLearnPostfix"));
                    _h.Patch(learn, new HarmonyMethod(AccessTools.Method(typeof(ProgressionSync), "HostLearnPrefix")), post);
                    _h.Patch(extra, new HarmonyMethod(AccessTools.Method(typeof(ProgressionSync), "HostExtraPrefix")), post);
                    SharedXpSync.SkillHook = HostSkill;
                }
                else
                {
                    _h.Patch(learn, new HarmonyMethod(AccessTools.Method(typeof(ProgressionSync), "ClientLearnPrefix")));
                    _h.Patch(extra, new HarmonyMethod(AccessTools.Method(typeof(ProgressionSync), "ClientExtraPrefix")));
                    world.ProposalResultHook16 = OnResult;
                }
                PersonalSaveSync.SkillsChanged = RefreshPage;
                _inst = this; _ok = true;
                _log.Info("PROGRESS shared skill purchases ready (" + (_host ? "host: original purchase on the shared state + Player-2 requests validated with the original gates" : "client: purchases are host transactions") + ")");
            }
            catch (Exception ex) { _log.Error("PROGRESS init failed (shared skill purchases disabled)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        // ---- host ----
        static bool HostLearnPrefix(object __instance, out bool __state) { var i = _inst; return __state = i == null || i.HostOwn(__instance, SkillOpKind.Learn); }
        static bool HostExtraPrefix(object __instance, out bool __state) { var i = _inst; return __state = i == null || i.HostOwn(__instance, SkillOpKind.Extra); }

        // Player 1's click: same decision as a Player-2 request, at the moment of the click. true = the original purchase runs.
        bool HostOwn(object page, SkillOpKind kind)
        {
            int idx = -1; SkillDef d = default(SkillDef); SkillTicket t; PersonalXp cur;
            try { var scr = _pageScr(page); if (scr != null) idx = _selIdx(scr); t = Decide(0, kind, idx, out d, out cur); }
            catch (Exception ex) { _log.Warn("PROGRESS P1 purchase could not be checked (" + ex.Message + "): not executed"); return false; }
            if (t.Ok) return true;
            _refused++;
            _log.Info("PROGRESS P1 " + kind + " skill " + idx + " (" + d.Name + ") refused by the original gate: " + (t.Retry ? "no valid shared state" : t.Verdict.ToString()) + " (stale page: the purchase does not run) | shared " + cur);
            SafeRefresh();
            return false;
        }

        SkillTicket Decide(uint nonce, SkillOpKind kind, int index, out SkillDef d, out PersonalXp cur)
        {
            var pss = PersonalSaveSync.Instance; cur = pss != null ? pss.CaptureXp() : null;
            bool known = TryDef(index, out d);
            return _desk.Decide(nonce, kind, cur, known, d, cur != null && (kind == SkillOpKind.Extra || Prerequisites(index, cur)), Rating());
        }

        static void HostLearnPostfix(object __instance, bool __state)
        {
            var i = _inst; if (i == null || !__state) return;
            i._hostLearned++;
            var pss = PersonalSaveSync.Instance; if (pss != null) pss.PublishSoon();
            try { var scr = i._pageScr(__instance); i._log.Info("PROGRESS P1 learned / upgraded skill " + (scr != null ? i._selIdx(scr).ToString() : "?") + " with the original purchase: shared with Player 2 (one shared progression)"); } catch { }
        }

        ProposalCode HostSkill(byte slot, byte[] v)
        {
            SkillOp op;
            if (!SkillOp.TryParse(v, out op) || op.Origin != slot) { _refused++; return ProposalCode.Invalid; }
            SkillDef d; PersonalXp cur; var t = Decide(op.Nonce, op.Kind, op.Index, out d, out cur);
            if (t.Replayed) return t.Ok ? ProposalCode.Accepted : ProposalCode.Stale;   // stored answer
            if (t.Retry) return ProposalCode.Busy;   // no loaded host world: Player 2 may click again later
            if (!t.Ok)
            {
                _refused++;
                _log.Info("PROGRESS P2 " + op.Kind + " skill " + op.Index + " (" + d.Name + ") refused by the original gate: " + t.Verdict + " | shared " + cur);
                return ProposalCode.Stale;
            }
            var pss = PersonalSaveSync.Instance; var next = t.Next;
            if (!pss.ApplyXp(next, "Player 2 " + (op.Kind == SkillOpKind.Extra ? "upgraded" : "learned") + " skill " + op.Index + " (" + d.Name + ") for both players")) return ProposalCode.Busy;
            pss.AfterApply(true); pss.PublishSoon();
            _desk.Close(op.Nonce, true); _accepted++;
            _log.Info("PROGRESS P2 " + op.Kind + " skill " + op.Index + " (" + d.Name + ") accepted: cost charged once to the shared points, both players have it | shared " + next);
            return ProposalCode.Accepted;
        }

        object Ps() { var gm = _world.GameManagerObject; return gm != null ? _gmPs(gm) : null; }

        bool TryDef(int index, out SkillDef d)
        {
            d = default(SkillDef);
            var ps = Ps(); var sm = ps != null ? _psSkillMgr(ps) : null; var list = sm != null ? _smSkills(sm) as IList : null;
            if (list == null || index < 0 || index >= list.Count || list[index] == null) return false;
            var s = list[index];
            d = new SkillDef
            {
                Index = index, Name = _siName(s), Special = _siSpecial != null && _siSpecial(s), Ability = _siAbility != null && _siAbility(s), Extra = _siExtra != null && _siExtra(s),
                RequiredLevel = _siLevel(s), RequiredPoints = _siPoints(s), MaxUpgrades = _siMaxUp != null ? _siMaxUp(s) : 0,
                RequiredExtraPoints = _siExtraPts != null ? _siExtraPts(s) : 0, RequiredRating = _siRating != null ? _siRating(s) : 0,
            };
            return true;
        }

        int Rating()
        {
            try { var gm = _world.GameManagerObject; var r = gm != null && _gmRating != null ? _gmRating(gm) : null; return r != null && _ratingStars != null ? Mathf.RoundToInt(_ratingStars(r)) : 0; }
            catch { return 0; }
        }

        // SkillConnection.CheckIf: a skill behind a connection needs every prerequisite SelectSkill learned (+ the garage).
        // Checked on the canonical learned set (not the UI flags). Every connection that leads to the skill must pass.
        bool Prerequisites(int index, PersonalXp cur)
        {
            if (_connT == null || _connScripts == null || _connNext == null) return true;
            int gates = 0;
            foreach (var o in Resources.FindObjectsOfTypeAll(_connT))
            {
                var c = o as Component; if (c == null || !c.gameObject.scene.IsValid()) continue;
                var next = _connNext(c) as Array; if (next == null) continue;
                bool leads = false;
                foreach (var img in next) { var ic = img as Component; var sel = ic != null ? ic.GetComponent(_selT) : null; if (sel != null && _selIdx(sel) == index) { leads = true; break; } }
                if (!leads) continue;
                gates++;
                var pre = _connScripts(c) as Array;
                if (pre != null) foreach (var p in pre) { var pc = p as Component; if (pc == null) continue; if (!cur.Learned.Contains(_selIdx(pc))) return false; }
                if (_connGarage != null && _connGarage(c)) { var gm = _world.GameManagerObject; if (gm == null || _gmGarage == null || !_gmGarage(gm)) return false; }
            }
            if (gates == 0 && !_noConnWarned && Resources.FindObjectsOfTypeAll(_connT).Length == 0) { _noConnWarned = true; _log.Warn("PROGRESS no original SkillConnection objects found: prerequisites checked by Player 2's own original skill page only"); }
            return true;
        }

        // ---- client ----
        static bool ClientLearnPrefix(object __instance) { var i = _inst; return i == null || i.Request(__instance, SkillOpKind.Learn); }
        static bool ClientExtraPrefix(object __instance) { var i = _inst; return i == null || i.Request(__instance, SkillOpKind.Extra); }

        // returns whether the original may run (only outside a connected session)
        bool Request(object page, SkillOpKind kind)
        {
            if (!_node.IsConnected) return true;
            try
            {
                var scr = _pageScr(page); if (scr == null) return false;
                int idx = _selIdx(scr);
                if (idx < 0 || idx >= PersonalXp.MaxSkills) return false;
                if (_pendingId != 0 && Now - _pendingAt < 5.0) { _log.Info("PROGRESS skill request ignored: the previous one is still waiting for the host"); return false; }
                var op = new SkillOp { Nonce = NewNonce(), Kind = kind, Index = (byte)idx, Origin = 2 };
                _pendingId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.SkillOp, Value = op.ToBytes() });
                _pendingAt = Now; _pendingPage = page; _pendingWhat = kind + " skill " + idx; _requests++;
                _log.Info("PROGRESS P2 " + _pendingWhat + " sent to the host (one shared purchase; the original purchase does not run on this PC)");
            }
            catch (Exception ex) { _log.Warn("PROGRESS skill request failed (" + ex.Message + ")"); }
            return false;
        }

        static uint NewNonce() { uint n = (uint)Guid.NewGuid().GetHashCode(); return n == 0 ? 1u : n; }

        bool OnResult(uint id, ProposalCode code)
        {
            if (id == 0 || id != _pendingId) return false;
            _pendingId = 0;
            if (code == ProposalCode.Accepted)
            {
                _accepted++;
                try { var a = _pendingPage != null ? _pageLearnSound(_pendingPage) as Component : null; if (a != null) a.GetType().GetMethod("Play", Type.EmptyTypes).Invoke(a, null); } catch { }
                _log.Info("PROGRESS P2 " + _pendingWhat + " accepted by the host: shared by both players (state follows with the shared progression)");
            }
            else { _refused++; _log.Info("PROGRESS P2 " + _pendingWhat + " -> " + code + " (original gate on the shared state or busy host): nothing changed"); SafeRefresh(); }
            return true;
        }

        // ---- both: open original skill page ----
        void SafeRefresh() { try { RefreshPage(); } catch (Exception ex) { _log.Warn("PROGRESS skill page refresh failed (" + ex.Message + ")"); } }

        // SelectSkill.skillMgr is set by its OnEnable: a row of a tab that was never opened has none and CheckIfLearned / CheckText throw
        // on it (0.1.10 logs: the refresh ended there and left the page with a Learn button of a skill both players already had). Such a
        // row reads the state itself when its tab opens.
        bool RowReady(object row) { return _selMgr != null ? _selMgr(row) as UnityEngine.Object != null : ((Component)row).gameObject.activeInHierarchy; }

        void RefreshPage()
        {
            if (_pageT == null) return;
            var page = UnityEngine.Object.FindObjectOfType(_pageT) as Component;
            if (page == null || !page.gameObject.activeInHierarchy) return;   // closed: SkillPage.OnEnable reads the state when opened
            _refreshes++;
            foreach (var c in page.GetComponentsInChildren(_selT, true)) { if (!RowReady(c)) continue; if (_selCheck != null) _selCheck(c); if (_selText != null) _selText(c); }
            var conns = _pageConns != null ? _pageConns(page) as IList : null;
            if (conns != null && _connCheck != null) foreach (var c in conns) if (c != null) _connCheck(c);
            var x = PersonalSaveSync.Instance != null ? PersonalSaveSync.Instance.CaptureXp() : null;
            if (x != null)
            {
                SetText(_pageRemain != null ? _pageRemain(page) : null, " " + x.XPPoints);
                SetText(_pageSpecial != null ? _pageSpecial(page) : null, " " + x.SpecialPoints);
                SetText(_pageExtra != null ? _pageExtra(page) : null, " " + x.ExtraPoints);
            }
            var scr = _pageScr(page);
            if (scr != null && _pageSelect != null && _pageSelected != null && _pageSelected(page))
            {
                var click = _pageClick != null ? _pageClick(page) as Component : null; var mute = click != null ? click.GetType().GetProperty("mute") : null;
                bool was = false;
                try { if (mute != null) { was = (bool)mute.GetValue(click, null); mute.SetValue(click, true, null); } _pageSelect.Invoke(page, new[] { scr }); }
                finally { if (mute != null) mute.SetValue(click, was, null); }
            }
        }

        static void SetText(object t, string s) { if (t == null) return; var p = t.GetType().GetProperty("text"); if (p != null) p.SetValue(t, s, null); }

        public string Stats { get { return "PROGRESS_STATS requests " + _requests + " accepted " + _accepted + " refused " + _refused + " hostPurchases " + _hostLearned + " pageRefreshes " + _refreshes; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (PersonalSaveSync.SkillsChanged == (Action)RefreshPage) PersonalSaveSync.SkillsChanged = null;
            if (_host && SharedXpSync.SkillHook == (Func<byte, byte[], ProposalCode>)HostSkill) SharedXpSync.SkillHook = null;
            if (!_host && _world.ProposalResultHook16 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook16 = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
