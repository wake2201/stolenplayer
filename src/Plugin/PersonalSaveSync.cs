// W7.2 / W8 personal save rollback + in-session pause menu (rules and codecs: src/Shared/PersonalSave.cs).
//   Checkpoint event: postfix of the ORIGINAL SaveGame.SaveGameNewSystem(bool, float) on that player's PC (hideout sleep,
//     travel / hideout departure, the original jail / hideout transitions, original autosave) + a session-start checkpoint.
//     Player 1 (host): host-local file personal-p1-<profile>.dat (atomic replace, corrupt files quarantined, never applied).
//     Player 2: request "pcp" Create naming the committed record revision; the host stores it in the Player-2 book (p2inv v6).
//   Rollback (death screen Load Save / Home, DeathSync): Player 1 locally in one step (backpack, tools, own net money,
//     XP); Player 2 through the host (one durable book write, then record + XP committed; the client discards unconfirmed
//     local changes and restores the scene from the record through the established Player-2 restore path).
//   Player-2 XP: reported on change ("p2xpRep"), stored host-owned and persistent ("p2xp"); applied on the client at the
//     first restore of a connection and after a rollback (later scenes keep the sandbox value the original saved).
//   Pause menu during a session: manual saves refused (quicksave key / quit-with-save -> the original "cant_save_now"
//     warning; save slots), the save tab hidden, quit = one action back to the main menu WITHOUT saving (the original
//     QuitGame(false) path; the established menu-return lifecycle ends the session).
// Installed only while a session runs; single-player is the original.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class PersonalSaveSync : IDisposable
    {
        internal static PersonalSaveSync Instance;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; bool _ok;
        // XP accessors
        Func<object, object> _gmPs, _psSkillMgr, _smSkills, _psWarner; Func<object, int> _lvl, _skillXp, _special, _score, _extra; Func<object, float> _xp, _maxXp;
        Action<object, int> _setLvl, _setSkillXp, _setSpecial, _setScore, _setExtra; Action<object, float> _setXp, _setMaxXp;
        Func<object, string> _siPref, _siName; Func<object, bool> _siLearned, _siExtra; Func<object, int> _siUpgrade; Action<object, bool> _siSetLearned; Action<object, int> _siSetUpgrade;
        Func<string, int> _getInt; Action<string, int> _setInt; Action<string, float> _setFloat; Action<object, string> _warn;
        Func<object, object> _invQuitAsk, _invGameButtons, _invPauseObj; Func<object, object> _psInv;
        // Player 1
        PersonalCheckpoint _p1; string _p1Path; int _p1Profile = int.MinValue; bool _p1SavePending; CheckpointReason _p1Reason;
        // Player 2 (client)
        bool _cpPending; CheckpointReason _cpReason; double _cpSince; uint _cpId;
        uint _rbId, _rbNonce; DeathAction _rbAction; double _rbAt; bool _rbBusy; int _rbResult;   // 0 pending, 1 ok, 2 refused, 3 failed
        string _rbWhy;
        PersonalXp _sentXp; uint _xpId; double _nextXp; bool _xpApply; object _xpScene; bool _xpFirst = true;
        GameObject _hiddenSaveTab; bool _quitRelabelled; double _nextMenu;
        long _p1Checkpoints, _p1Rollbacks, _p2Requests, _p2Rollbacks, _xpReports, _xpApplied, _refusedSaves, _quitNoSave, _corrupt;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        public PersonalSaveSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var sm = AccessTools.TypeByName("Skill_Manager");
                var si = AccessTools.TypeByName("Skill_Instance"); var sp = AccessTools.TypeByName("SPrefs"); var inv = AccessTools.TypeByName("Inventory"); var sg = AccessTools.TypeByName("SaveGame");
                var ws = AccessTools.TypeByName("WarningTextSpawner");
                _gmPs = Fast.Getter<object>(gm, "PS"); _psSkillMgr = Fast.Getter<object>(ps, "skill_manager"); _smSkills = Fast.Getter<object>(sm, "skills");
                _psWarner = Fast.Getter<object>(ps, "warningSpawner"); _warn = Fast.Call<string>(ws, "SpawnWarning"); _psInv = Fast.Getter<object>(ps, "invScript");
                _lvl = Fast.Getter<int>(ps, "currentLvl"); _setLvl = Fast.Setter<int>(ps, "currentLvl");
                _skillXp = Fast.Getter<int>(ps, "skillXP"); _setSkillXp = Fast.Setter<int>(ps, "skillXP");
                _special = Fast.Getter<int>(ps, "specialSkillXP"); _setSpecial = Fast.Setter<int>(ps, "specialSkillXP");
                _score = Fast.Getter<int>(ps, "currentThiefScore"); _setScore = Fast.Setter<int>(ps, "currentThiefScore");
                _extra = Fast.Getter<int>(ps, "extraSkillPoints"); _setExtra = Fast.Setter<int>(ps, "extraSkillPoints");
                _xp = Fast.Getter<float>(ps, "currentXPPoints"); _setXp = Fast.Setter<float>(ps, "currentXPPoints");
                _maxXp = Fast.Getter<float>(ps, "nextLevelPoints"); _setMaxXp = Fast.Setter<float>(ps, "nextLevelPoints");
                _siPref = Fast.Getter<string>(si, "skill_pref"); _siName = Fast.Getter<string>(si, "skill_name"); _siLearned = Fast.Getter<bool>(si, "isLearned");
                _siExtra = Fast.Getter<bool>(si, "is_extra_skill"); _siUpgrade = Fast.Getter<int>(si, "currentUpgrade");
                _siSetLearned = Fast.Setter<bool>(si, "isLearned"); _siSetUpgrade = Fast.Setter<int>(si, "currentUpgrade");
                _invQuitAsk = Fast.Getter<object>(inv, "QuitAsk"); _invGameButtons = Fast.Getter<object>(inv, "GameButtons"); _invPauseObj = Fast.Getter<object>(inv, "PauseObj");
                var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null; var sti = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
                var stf = sp != null ? AccessTools.Method(sp, "SetFloat", new[] { typeof(string), typeof(float) }) : null;
                if (gi != null) _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (sti != null) _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), sti);
                if (stf != null) _setFloat = (Action<string, float>)Delegate.CreateDelegate(typeof(Action<string, float>), stf);
                bool xpOk = _lvl != null && _setLvl != null && _skillXp != null && _setSkillXp != null && _special != null && _setSpecial != null && _score != null && _setScore != null
                    && _extra != null && _setExtra != null && _xp != null && _setXp != null && _maxXp != null && _setMaxXp != null && _psSkillMgr != null && _smSkills != null
                    && _siPref != null && _siName != null && _siLearned != null && _siExtra != null && _siUpgrade != null && _siSetLearned != null && _siSetUpgrade != null
                    && _getInt != null && _setInt != null && _setFloat != null;
                if (!xpOk) _log.Warn("PERSONAL XP / skill accessors incomplete: checkpoints carry no XP (rollback leaves XP unchanged)");
                else _xpOk = true;
                var save = sg != null ? AccessTools.Method(sg, "SaveGameNewSystem", new[] { typeof(bool), typeof(float) }) : null;
                if (save == null || _gmPs == null) { _log.Error("PERSONAL SaveGame.SaveGameNewSystem not found: personal checkpoints disabled"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.personal");
                _h.Patch(save, postfix: new HarmonyMethod(AccessTools.Method(typeof(PersonalSaveSync), "SavePostfix")));
                PatchPause(inv, ps, gm);
                if (!_host) world.ProposalResultHook13 = OnResult;
                _ok = true; Instance = this;
                _log.Info("PERSONAL personal checkpoints ready (" + (_host ? "host: Player 1 file + Player-2 book" : "client: Player-2 checkpoint via the host") + "; event = successful original save"
                    + (_xpOk ? ", XP / level / skills included" : ", XP not included") + "); pause menu: manual saves refused, quit = back to the main menu without saving");
            }
            catch (Exception ex) { _log.Error("PERSONAL init failed (personal checkpoints disabled)", ex); _ok = false; if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }
        bool _xpOk;

        void PatchPause(Type inv, Type ps, Type gm)
        {
            var quit = inv != null ? AccessTools.Method(inv, "QuitGame", new[] { typeof(bool) }) : null;
            var quitD = inv != null ? AccessTools.Method(inv, "QuitGameDesktop", new[] { typeof(bool) }) : null;
            var quick = ps != null ? AccessTools.Method(ps, "Quicksave", new[] { typeof(bool) }) : null;
            var slot = gm != null ? AccessTools.Method(gm, "SaveToProfile", new[] { typeof(int) }) : null;
            var ask = inv != null ? AccessTools.Method(inv, "QuitAskk", Type.EmptyTypes) : null;
            if (quit != null) _h.Patch(quit, new HarmonyMethod(AccessTools.Method(typeof(PersonalSaveSync), "QuitPrefix")));
            if (quitD != null) _h.Patch(quitD, new HarmonyMethod(AccessTools.Method(typeof(PersonalSaveSync), "QuitPrefix")));
            if (quick != null) _h.Patch(quick, new HarmonyMethod(AccessTools.Method(typeof(PersonalSaveSync), "QuicksavePrefix")));
            if (slot != null) _h.Patch(slot, new HarmonyMethod(AccessTools.Method(typeof(PersonalSaveSync), "SlotSavePrefix")));
            if (ask != null) _h.Patch(ask, postfix: new HarmonyMethod(AccessTools.Method(typeof(PersonalSaveSync), "QuitAskPostfix")));
            if (quit == null || quick == null || slot == null) _log.Warn("PERSONAL pause-menu hooks incomplete (QuitGame " + (quit != null) + ", Quicksave " + (quick != null) + ", SaveToProfile " + (slot != null) + ")");
        }

        object Ps() { var gm = _world.GameManagerObject; return gm != null ? _gmPs(gm) : null; }

        // ======================================================================== XP
        internal PersonalXp CaptureXp()
        {
            if (!_xpOk) return null;
            var ps = Ps(); if (ps == null) return null;
            var x = new PersonalXp { Lvl = _lvl(ps), XPPoints = _skillXp(ps), XP = _xp(ps), MaxXP = _maxXp(ps), SpecialPoints = _special(ps), ThiefScore = _score(ps), ExtraPoints = _extra(ps), CatWeek = Math.Max(0, _getInt(PersonalKeys.CatWeek)) };
            var list = Skills(ps);
            if (list != null)
            {
                for (int i = 0; i < list.Count && i < PersonalXp.MaxSkills; i++)
                {
                    var s = list[i]; if (s == null) continue;
                    string pref = _siPref(s);
                    if (_siLearned(s) || (!string.IsNullOrEmpty(pref) && _getInt(pref) >= 1)) x.Learned.Add(i);
                    if (_siExtra(s)) { string n = _siName(s); if (!string.IsNullOrEmpty(n) && n.Length <= PersonalXp.MaxNameLen && x.Upgrades.Count < PersonalXp.MaxUpgrades) x.Upgrades[n] = Math.Max(0, Math.Min(100, _siUpgrade(s))); }
                }
            }
            string why; return x.Valid(out why) ? x : null;
        }

        IList Skills(object ps) { var sm = _psSkillMgr(ps); return sm != null ? _smSkills(sm) as IList : null; }

        // Live fields + the original keys (Save_XP_And_Level / Learn_Skill / Skill_Manager.Start) - allowlisted keys only.
        internal bool ApplyXp(PersonalXp x, string why)
        {
            if (!_xpOk || x == null) return false;
            var ps = Ps(); if (ps == null) return false;
            _setLvl(ps, x.Lvl); _setSkillXp(ps, x.XPPoints); _setXp(ps, x.XP); _setMaxXp(ps, x.MaxXP); _setSpecial(ps, x.SpecialPoints); _setScore(ps, x.ThiefScore); _setExtra(ps, x.ExtraPoints);
            _setInt(PersonalKeys.Lvl, x.Lvl); _setInt(PersonalKeys.XPPoints, x.XPPoints); _setFloat(PersonalKeys.XP, x.XP); _setFloat(PersonalKeys.MaxXP, x.MaxXP);
            _setInt(PersonalKeys.SpecialPoints, x.SpecialPoints); _setInt(PersonalKeys.ThiefScore, x.ThiefScore); _setInt(PersonalKeys.ExtraPoints, x.ExtraPoints); _setInt(PersonalKeys.CatWeek, x.CatWeek);   // own weekly cat reward (CatAI.TouchCat reads it)
            var list = Skills(ps); int changed = 0;
            if (list != null)
            {
                for (int i = 0; i < list.Count && i < PersonalXp.MaxSkills; i++)
                {
                    var s = list[i]; if (s == null) continue;
                    bool want = x.Learned.Contains(i); string pref = _siPref(s);
                    bool had = _siLearned(s) || (!string.IsNullOrEmpty(pref) && _getInt(pref) >= 1);
                    if (want != had) changed++;
                    _siSetLearned(s, want);
                    if (!string.IsNullOrEmpty(pref) && pref.StartsWith(PersonalKeys.SkillPrefix, StringComparison.Ordinal)) _setInt(pref, want ? 1 : 0);
                    if (_siExtra(s)) { string n = _siName(s); int v; if (!string.IsNullOrEmpty(n) && x.Upgrades.TryGetValue(n, out v)) { _siSetUpgrade(s, v); _setInt(n, v); } }
                }
            }
            _xpApplied++;
            _log.Info("PERSONAL XP applied (" + why + "): " + x + (changed > 0 ? ", " + changed + " skill(s) changed" : ""));
            return true;
        }

        // ======================================================================== checkpoint event
        static void SavePostfix()
        {
            var i = Instance; if (i == null) return;
            try { i.OnOriginalSave(); } catch (Exception ex) { i._log.Error("PERSONAL checkpoint on save failed (previous checkpoint kept)", ex); }
        }

        void OnOriginalSave()
        {
            if (_host) { _p1SavePending = true; _p1Reason = CheckpointReason.OriginalSave; TryP1Checkpoint(); return; }
            _cpPending = true; _cpReason = CheckpointReason.OriginalSave; _cpSince = Now;
            var p2 = Player2Sync.Instance; if (p2 != null) p2.ReportNow();   // the checkpoint names a committed revision: report first
        }

        // ---------------- Player 1 (host)
        void BindP1()
        {
            var p2 = Player2Sync.Instance;
            if (p2 == null || !p2.HostBookReady) return;
            int profile = p2.HostHistoryId;
            if (profile == _p1Profile) return;
            _p1Profile = profile; _p1 = null;
            _p1Path = Path.Combine(p2.DataDir, "personal-p1-" + p2.HostProfile + ".dat");
            foreach (var path in new[] { _p1Path, _p1Path + ".bak" })
            {
                if (!File.Exists(path)) continue;
                PersonalCheckpoint cp; string why;
                if (PersonalCheckpoint.TryDecodeFile(File.ReadAllBytes(path), 1, profile, out cp, out why)) { _p1 = cp; _log.Info("PERSONAL P1 checkpoint loaded from " + Path.GetFileName(path) + ": " + cp); break; }
                _corrupt++;
                string q = Quarantine(path);
                _log.Warn("PERSONAL P1 checkpoint " + Path.GetFileName(path) + " REFUSED (" + why + "): never applied" + (q != null ? ", kept as " + q : ""));
            }
            if (_p1 == null) { _p1SavePending = true; _p1Reason = CheckpointReason.SessionStart; }
        }

        static string Quarantine(string path)
        {
            try { string q = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"); File.Move(path, q); return Path.GetFileName(q); } catch { return null; }
        }

        void TryP1Checkpoint()
        {
            BindP1();
            var p2 = Player2Sync.Instance;
            if (!_p1SavePending || p2 == null || !p2.HostBookReady || _p1Path == null) return;
            var items = new SortedDictionary<int, int>(); int baton, crowbar;
            if (!p2.LocalItems(items, out baton, out crowbar)) return;   // scene not ready: retried from Update
            var cp = new PersonalCheckpoint { Slot = 1, Profile = _p1Profile, Seq = (_p1 != null ? _p1.Seq : 0) + 1, CreatedUtcTicks = DateTime.UtcNow.Ticks, Reason = _p1Reason, Region = _world.LocalRegion,
                BatonLife = baton, CrowbarLife = crowbar, MoneyMark = PersonalRollback.HostMoneyMark(p2.LocalMoney, p2.HostP2Wallet), Xp = CaptureXp() };
            foreach (var kv in items) cp.Items[kv.Key] = kv.Value;
            if (!WriteP1(cp)) return;
            _p1 = cp; _p1SavePending = false; _p1Checkpoints++;
            _log.Info("PERSONAL checkpoint stored for P1 (" + cp.Reason + "): " + cp);
        }

        bool WriteP1(PersonalCheckpoint cp)
        {
            try { new FleetStore(_p1Path).WriteAtomic(cp.EncodeFile()); return true; }
            catch (Exception ex) { _log.Error("PERSONAL P1 checkpoint write failed (previous checkpoint kept)", ex); return false; }
        }

        // Player 1's backpack <-> a shared place (storage / locker, world drop / pickup, world loot): kept by a rollback.
        internal static void NoteP1Shared(int itemId, int delta)
        {
            var i = Instance; if (i == null || !i._host || delta == 0) return;
            try
            {
                if (i._p1 == null) return;
                i._p1.NoteShared(itemId, delta);
                i.WriteP1(i._p1);
            }
            catch { }
        }

        // Death screen Load Save / Home on the host: one local transaction (validate, plan, apply, checkpoint keeps its shared
        // list). Returns a summary for the log, or null with why when nothing was restored.
        internal bool RollbackP1(DeathAction a, out string summary)
        {
            summary = null;
            BindP1();
            var p2 = Player2Sync.Instance;
            if (p2 == null || !p2.HostBookReady) { summary = "host book not ready"; return false; }
            string refuse = PersonalRollback.Refusal(_p1, 1, _p1Profile);
            if (refuse != null) { summary = refuse; return false; }
            var items = new SortedDictionary<int, int>(); int baton, crowbar;
            if (!p2.LocalItems(items, out baton, out crowbar)) { summary = "no local inventory"; return false; }
            var plan = PersonalRollback.Plan(_p1, items, PersonalRollback.HostMoneyMark(p2.LocalMoney, p2.HostP2Wallet));
            string err;
            if (!p2.ApplyLocalPlan(plan, out err)) { summary = err; return false; }
            if (plan.Xp != null) ApplyXp(plan.Xp, "P1 rollback to checkpoint #" + _p1.Seq);
            _p1Rollbacks++;
            summary = "P1 rollback (" + a + ") to checkpoint #" + _p1.Seq + " (" + _p1.Reason + "): " + plan.Summary();
            _log.Info("PERSONAL " + summary);
            return true;
        }

        // ---------------- Player 2 (client)
        // Death screen Load Save / Home: one request; DeathSync polls RollbackState until the host answered.
        internal bool BeginP2Rollback(DeathAction a)
        {
            if (_host || !_node.IsConnected) return false;
            if (_rbBusy) return true;
            var p2 = Player2Sync.Instance; if (p2 == null) return false;
            _rbNonce = (uint)UnityEngine.Random.Range(1, int.MaxValue) ^ (uint)Environment.TickCount; if (_rbNonce == 0) _rbNonce = 1;
            var q = new PersonalRequest { Op = PersonalOp.Rollback, Nonce = _rbNonce, BaseRev = p2.ClientRecordRev, Reason = CheckpointReason.Rollback, Action = a };
            p2.ClientHold = true;
            _rbId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.PersonalReq, Value = q.Encode() });
            if (_rbId == 0) { p2.ClientHold = false; return false; }
            _rbBusy = true; _rbAction = a; _rbAt = Now; _rbResult = 0; _rbWhy = null; _p2Requests++;
            _log.Info("PERSONAL P2 rollback (" + a + ") requested from the host (proposal " + _rbId + ", nonce " + _rbNonce.ToString("X8") + ")");
            return true;
        }

        // 0 pending, 1 committed, 2 refused by the host (nothing changed), 3 no answer (connection / timeout: nothing known)
        internal int RollbackState(out string why) { why = _rbWhy; return _rbResult; }
        internal void RollbackConsumed() { _rbResult = 0; _rbWhy = null; }

        bool OnResult(uint id, ProposalCode code)
        {
            if (id == 0) return false;
            if (id == _rbId)
            {
                _rbId = 0; _rbBusy = false;
                var p2 = Player2Sync.Instance;
                bool ok = code == ProposalCode.Accepted || code == ProposalCode.Unchanged;
                if (ok)
                {
                    if (p2 != null) p2.ClientRestoreAfterRollback();
                    _xpApply = true; _p2Rollbacks++; _rbResult = 1;
                    _log.Info("PERSONAL P2 rollback (" + _rbAction + ") committed by the host (" + code + "): inventory / money / XP restored from the checkpoint");
                }
                else { _rbResult = 2; _rbWhy = code.ToString(); _log.Info("PERSONAL P2 rollback (" + _rbAction + ") refused by the host: " + code + " (nothing changed)"); }
                if (p2 != null) p2.ClientHold = false;
                return true;
            }
            if (id == _cpId)
            {
                _cpId = 0;
                if (code == ProposalCode.Accepted) { _cpPending = false; _log.Info("PERSONAL P2 checkpoint (" + _cpReason + ") stored by the host"); }
                else if (code == ProposalCode.Stale) _log.Info("PERSONAL P2 checkpoint request stale (report not committed yet): asked again");
                else { _cpPending = false; _log.Warn("PERSONAL P2 checkpoint request refused: " + code + " (previous checkpoint kept)"); }
                return true;
            }
            if (id == _xpId)
            {
                _xpId = 0;
                if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) { _sentXp = null; _log.Warn("PERSONAL P2 XP report -> " + code + " (sent again)"); }
                return true;
            }
            return false;
        }

        void ClientFrame()
        {
            var p2 = Player2Sync.Instance;
            if (p2 == null || !_node.IsConnected) return;
            double now = Now;
            if (_rbBusy && now - _rbAt > 10.0)
            {
                _rbBusy = false; _rbId = 0; p2.ClientHold = false; _rbResult = 3; _rbWhy = "no answer from the host within 10 s";
                _log.Warn("PERSONAL P2 rollback (" + _rbAction + "): " + _rbWhy + " (state unknown until the host record arrives; the choice re-opens)");
            }
            // a new scene: the first restore of this connection takes the host XP; later scenes keep the sandbox value
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _xpScene)) { _xpScene = gm; if (_xpFirst) _xpApply = true; _sentXp = null; }
            if (!p2.Restored) return;
            if (_xpApply)
            {
                var e = _world.Registry.Get(StateScope.Session, 2, WorldKeys.P2Xp);
                PersonalXp hx;
                if (e != null && PersonalXp.TryParse(e.Value, out hx)) { if (ApplyXp(hx, _xpFirst ? "host-owned Player-2 XP, first scene of this connection" : "after the personal rollback")) { _xpApply = false; _xpFirst = false; _sentXp = hx; } }
                else if (_xpFirst) { _xpApply = false; _xpFirst = false; _log.Info("PERSONAL no host-owned Player-2 XP yet (first session with 0.33): this PC's XP is reported and becomes persistent"); }
                else if (now - _rbAt > 5.0) _xpApply = false;   // the rollback carried no XP (checkpoint without XP)
                if (_xpApply) return;
            }
            if (_cpPending && _cpId == 0 && p2.ClientSettled)
            {
                var q = new PersonalRequest { Op = PersonalOp.Create, Nonce = (uint)Environment.TickCount | 1u, BaseRev = p2.ClientRecordRev, Reason = _cpReason, Action = 0 };
                _cpId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.PersonalReq, Value = q.Encode() });
            }
            if (_cpPending && now - _cpSince > 60.0) { _cpPending = false; _log.Warn("PERSONAL P2 checkpoint not stored within 60 s (reports not settling): previous checkpoint kept"); }
            if (_xpId == 0 && now >= _nextXp && _xpOk)
            {
                _nextXp = now + 2.0;
                var x = CaptureXp();
                if (x != null && (_sentXp == null || !_sentXp.SameContent(x)))
                {
                    byte[] d;
                    if (x.TryEncode(out d)) { _xpId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.P2XpReport, Value = d }); if (_xpId != 0) { _sentXp = x; _xpReports++; } }
                }
            }
        }

        // ======================================================================== pause menu (session only)
        static bool QuitPrefix(ref bool __0)
        {
            var i = Instance; if (i == null) return true;
            try
            {
                bool forced = PauseRules.ForceNoSave(true, __0);
                if (__0 != forced) { __0 = forced; i._quitNoSave++; }
                i._log.Info("PERSONAL pause menu quit: back to the main menu WITHOUT saving (multiplayer session ends; unsaved personal progress since the last checkpoint is lost)");
            }
            catch { }
            return true;
        }

        static bool QuicksavePrefix(object __instance, bool __0)
        {
            var i = Instance; if (i == null) return true;
            if (PauseRules.QuicksaveAllowed(true, __0)) return true;   // the original autosave (showmessage false) stays
            i._refusedSaves++; i.Warn(__instance);
            i._log.Info("PERSONAL manual save refused during the multiplayer session (quicksave / save and quit); checkpoints come from the original automatic saves");
            return false;
        }

        static bool SlotSavePrefix(object __instance)
        {
            var i = Instance; if (i == null) return true;
            i._refusedSaves++; i.Warn(i.Ps());
            i._log.Info("PERSONAL save-slot save refused during the multiplayer session");
            return false;
        }

        void Warn(object ps) { try { var w = ps != null && _psWarner != null ? _psWarner(ps) : null; if (w != null && _warn != null) _warn(w, "cant_save_now"); } catch { } }

        static void QuitAskPostfix(object __instance)
        {
            var i = Instance; if (i == null) return;
            try { i.RelabelQuit(__instance); } catch (Exception ex) { i._log.Warn("PERSONAL quit dialog relabel failed (" + ex.Message + "): original labels kept, quit still never saves"); }
        }

        // The original quit question: its buttons call QuitGame(true / false) / QuitGameDesktop. During a session every one of
        // them leaves WITHOUT saving (QuitPrefix); the labels say so (the user-requested German text, original font).
        void RelabelQuit(object inv)
        {
            var ask = _invQuitAsk(inv) as GameObject; if (ask == null) return;
            int buttons = 0, texts = 0;
            foreach (var c in ask.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c.GetType().FullName != "UnityEngine.UI.Button") continue;
                string m = PersistentMethod(c);
                if (m != "QuitGame") continue;
                var t = FirstText(c.gameObject); if (t != null) { SetText(t, PauseRules.QuitLabel); buttons++; }
            }
            foreach (var c in ask.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c.GetType().FullName != "UnityEngine.UI.Text" || c.GetComponentInParent(c.GetType().Assembly.GetType("UnityEngine.UI.Button")) != null) continue;
                SetText(c, PauseRules.QuitConfirm); texts++; break;   // the dialog question (first label outside a button)
            }
            if (!_quitRelabelled) { _quitRelabelled = true; _log.Info("PERSONAL quit dialog: " + buttons + " quit button(s) labelled '" + PauseRules.QuitLabel + "', " + texts + " question label(s) -> confirmation text (original font)"); }
        }

        static string PersistentMethod(Component button)
        {
            try
            {
                var ev = button.GetType().GetProperty("onClick").GetValue(button, null);
                var cnt = (int)ev.GetType().GetMethod("GetPersistentEventCount").Invoke(ev, null);
                for (int k = 0; k < cnt; k++) { var n = ev.GetType().GetMethod("GetPersistentMethodName").Invoke(ev, new object[] { k }) as string; if (n == "QuitGame" || n == "QuitGameDesktop") return n; }
            }
            catch { }
            return null;
        }

        static Component FirstText(GameObject go)
        {
            foreach (var c in go.GetComponentsInChildren<Component>(true)) if (c != null && c.GetType().FullName == "UnityEngine.UI.Text") return c;
            return null;
        }
        static void SetText(Component t, string s) { var p = t.GetType().GetProperty("text"); if (p != null) p.SetValue(t, s, null); }

        // Save tab of the pause menu (Inventory.OpenSave(false) colours GameButtons[6]; [7] = Load) hidden while a session runs.
        void MenuFrame()
        {
            if (Now < _nextMenu) return;
            _nextMenu = Now + 0.5;
            var ps = Ps(); var inv = ps != null && _psInv != null ? _psInv(ps) : null;
            if (inv == null || _invGameButtons == null) return;
            var arr = _invGameButtons(inv) as Array;
            if (arr == null || arr.Length <= 6) return;
            var img = arr.GetValue(6) as Component;
            if (img == null) return;
            if (img.gameObject.activeSelf) { img.gameObject.SetActive(false); if (!ReferenceEquals(_hiddenSaveTab, img.gameObject)) { _hiddenSaveTab = img.gameObject; _log.Info("PERSONAL pause menu save tab '" + img.gameObject.name + "' hidden during the session"); } }
        }

        // ======================================================================== frame
        public void Update()
        {
            if (!_ok) return;
            if (_host) { if (_p1SavePending) TryP1Checkpoint(); else BindP1(); }
            else ClientFrame();
            MenuFrame();
        }

        public string Stats
        {
            get
            {
                var p2 = Player2Sync.Instance;
                return "PERSONAL_STATS " + (_host ? "P1 checkpoints " + _p1Checkpoints + " rollbacks " + _p1Rollbacks + " cp " + (_p1 != null ? "#" + _p1.Seq + " shared " + _p1.Shared.Count : "none") + " | " + (p2 != null ? p2.BookPersonalStats : "-")
                    : "P2 requests " + _p2Requests + " rollbacks " + _p2Rollbacks + " xpReports " + _xpReports) + " xpApplied " + _xpApplied + " refusedSaves " + _refusedSaves + " quitNoSave " + _quitNoSave + " corrupt " + _corrupt;
            }
        }

        public void Dispose()
        {
            if (_hiddenSaveTab != null) { try { _hiddenSaveTab.SetActive(true); } catch { } _hiddenSaveTab = null; }
            var p2 = Player2Sync.Instance; if (p2 != null) p2.ClientHold = false;
            if (!_host && _world.ProposalResultHook13 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook13 = null;
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
