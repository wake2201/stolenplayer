// W9 personal progression + in-session pause menu (codecs: src/Shared/PersonalSave.cs, src/Shared/Lives.cs ProgressRecord).
//   The W7.2 personal checkpoint / rollback death mechanic is SUPERSEDED (W9 product decision 2026-12-07): death never
//   restores XP, skills, inventory or money; the only ordinary death penalty is a percentage of cash + bank, charged to the shared cash, + the personal
//   heart (src/Plugin/LifeSync.cs). No checkpoint is created any more; old checkpoint files / book fields stay readable and
//   are never applied (they can never overwrite newer live progression).
//   Player 1 (host): durable progression record "progress-p1-<profile>.dat" written on change (every 2 s check) with the
//     revision watermark "TS2MP_ProgRev" in the save memory -> a quit to the main menu without an original save loses no
//     XP / level / skill points / skills: at the next session start a record newer than the loaded save is applied once,
//     after the scene finished loading (GameManager.loadedMap, i.e. after the original Start methods read the keys).
//   Player 2 (W9.2): owns no progression. The host's live progression IS the shared campaign progression, committed as
//     "w9prog" (revision + XP / level / points / skills); Player 2 mirrors it after its original skill / player
//     initialisation (W9.3.1 marker CLIENT_PROGRESSION_READY). "p2xpRep" / book "p2xp" are retired (old value kept as backup).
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
        Harmony _h; bool _ok, _xpOk;
        // XP accessors
        Func<object, object> _gmPs, _psSkillMgr, _smSkills, _psWarner; Func<object, int> _lvl, _skillXp, _special, _score, _extra; Func<object, float> _xp, _maxXp;
        Action<object, int> _setLvl, _setSkillXp, _setSpecial, _setScore, _setExtra; Action<object, float> _setXp, _setMaxXp;
        Func<object, string> _siPref, _siName; Func<object, bool> _siLearned, _siExtra; Func<object, int> _siUpgrade; Action<object, bool> _siSetLearned; Action<object, int> _siSetUpgrade;
        Func<string, int> _getInt; Action<string, int> _setInt; Action<string, float> _setFloat; Action<object, string> _warn;
        Action<object> _updBars, _checkSkills; Func<object, int> _invSpecial; Action<object, int> _setInvSpecial; Func<object, bool> _siSpecialSkill;
        Func<object, object> _invQuitAsk, _invGameButtons; Func<object, object> _psInv; Func<object, bool> _gmLoaded;
        // Player 1 durable progression
        string _progPath; int _progProfile = int.MinValue; bool _progBound; ProgressRecord _prog; FleetWriter _progWriter; double _nextProg;
        // Player 2 (client)
        double _nextXp; object _xpScene; bool _xpFirst = true;
        // W9.3.4 level-up presentation on Player 2 (PlayerScript.RefreshXP IL_00d4..IL_00da / CheckLevelUp IL_00a5): the level-up
        // sound and GameManager.play_next_level_when_can -> the original Level_Up_Popup queue (GameManager.Update IL_0247).
        Func<object, AudioSource> _psLevelSound; Func<object, bool> _gmLevelFlag; Action<object, bool> _setGmLevelFlag; long _levelUps; int _appliedLvl = -1;   // level of the last shared revision taken over
        // W9.2 shared progression: host publication / client mirror
        PersonalXp _pubXp; uint _pubRev, _appliedRev; double _pendSince = -1; long _published, _drifts; bool _backupDone;
        internal static Action SkillsChanged;   // ProgressionSync: refresh the open original skill page
        GameObject _hiddenSaveTab; bool _quitRelabelled; double _nextMenu;
        long _progWrites, _progApplied, _xpApplied, _refusedSaves, _quitNoSave, _corrupt;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        public PersonalSaveSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var sm = AccessTools.TypeByName("Skill_Manager");
                var si = AccessTools.TypeByName("Skill_Instance"); var sp = AccessTools.TypeByName("SPrefs"); var inv = AccessTools.TypeByName("Inventory");
                var ws = AccessTools.TypeByName("WarningTextSpawner");
                _gmPs = Fast.Getter<object>(gm, "PS"); _gmLoaded = Fast.Getter<bool>(gm, "loadedMap"); _psSkillMgr = Fast.Getter<object>(ps, "skill_manager"); _smSkills = Fast.Getter<object>(sm, "skills");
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
                _psLevelSound = Fast.Getter<AudioSource>(ps, "levelupSource");
                var gmT = AccessTools.TypeByName("GameManager"); _gmLevelFlag = Fast.Getter<bool>(gmT, "play_next_level_when_can"); _setGmLevelFlag = Fast.Setter<bool>(gmT, "play_next_level_when_can");
                _updBars = Fast.Call0(ps, "UpdateXPBars"); _checkSkills = Fast.Call0(inv, "CheckSkills"); _siSpecialSkill = Fast.Getter<bool>(si, "is_special_skill");
                _invSpecial = Fast.Getter<int>(inv, "specialSkillsLearned"); _setInvSpecial = Fast.Setter<int>(inv, "specialSkillsLearned");
                _invQuitAsk = Fast.Getter<object>(inv, "QuitAsk"); _invGameButtons = Fast.Getter<object>(inv, "GameButtons");
                var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null; var sti = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
                var stf = sp != null ? AccessTools.Method(sp, "SetFloat", new[] { typeof(string), typeof(float) }) : null;
                if (gi != null) _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (sti != null) _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), sti);
                if (stf != null) _setFloat = (Action<string, float>)Delegate.CreateDelegate(typeof(Action<string, float>), stf);
                _xpOk = _lvl != null && _setLvl != null && _skillXp != null && _setSkillXp != null && _special != null && _setSpecial != null && _score != null && _setScore != null
                    && _extra != null && _setExtra != null && _xp != null && _setXp != null && _maxXp != null && _setMaxXp != null && _psSkillMgr != null && _smSkills != null
                    && _siPref != null && _siName != null && _siLearned != null && _siExtra != null && _siUpgrade != null && _siSetLearned != null && _siSetUpgrade != null
                    && _getInt != null && _setInt != null && _setFloat != null && _gmLoaded != null;
                if (!_xpOk) _log.Warn("PERSONAL XP / skill accessors incomplete: progression is not mirrored (the original save path only)");
                if (_gmPs == null) { _log.Error("PERSONAL GameManager.PS not found: personal progression / pause menu disabled"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.personal");
                PatchPause(inv, ps, gm);
                if (!_host) world.ProposalResultHook13 = OnResult;
                _ok = true; Instance = this;
                _log.Info("PERSONAL shared progression + pause rules ready (" + (_host ? "host: durable progression record, publishes the shared progression w9prog" : "client: mirrors the host's shared progression w9prog") + (_xpOk ? "" : ", XP not mirrored")
                    + "); death never rolls back progression (W9); pause menu: manual saves refused, quit = back to the main menu without saving");
            }
            catch (Exception ex) { _log.Error("PERSONAL init failed (personal progression disabled)", ex); _ok = false; if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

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
        bool SceneLoaded() { var gm = _world.GameManagerObject; return gm != null && _gmLoaded != null && _gmLoaded(gm); }

        // ======================================================================== XP
        internal PersonalXp CaptureXp() { var x = CaptureRaw(); string why; return x != null && x.Valid(out why) ? x : null; }

        PersonalXp CaptureRaw()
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
            return x;
        }

        IList Skills(object ps) { var sm = _psSkillMgr(ps); return sm != null ? _smSkills(sm) as IList : null; }

        // 0.1.11 (host): Player 2 took a special item: the original ItemID.Item_Picked step specialSkillXP++ on the shared balance, once
        // per accepted loot transaction. Published by the normal progression revision, saved by the original save.
        internal static bool HostSpecialPoint()
        {
            var i = Instance; if (i == null || !i._xpOk) return false;
            var ps = i.Ps(); if (ps == null) return false;
            i._setSpecial(ps, i._special(ps) + 1);
            return true;
        }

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

        // W9.2: after a shared-progression apply - the original consequences of the changed state: XP bar / level text
        // (PlayerScript.UpdateXPBars, read-only), the special-skill counter the original keeps beside the learned flags
        // (SkillPage.LearnSkill IL_00c1..IL_00d3, saved as "SpecialSkillsLearned"), skill effects (Inventory.CheckSkills, as at
        // the end of SkillPage.LearnSkill IL_018a) and the open original skill page.
        internal void AfterApply(bool skillsChanged)
        {
            var ps = Ps(); if (ps == null) return;
            try { if (_updBars != null) _updBars(ps); } catch (Exception ex) { _log.Warn("PROGRESS UpdateXPBars failed (" + ex.Message + ")"); }
            if (!skillsChanged) return;
            var inv = _psInv != null ? _psInv(ps) : null;
            try
            {
                var list = Skills(ps);
                if (inv != null && list != null && _siSpecialSkill != null && _setInvSpecial != null && _invSpecial != null)
                {
                    int n = 0;
                    for (int i = 0; i < list.Count; i++) { var s = list[i]; if (s != null && _siSpecialSkill(s) && _siLearned(s)) n++; }
                    if (_invSpecial(inv) != n) { _setInvSpecial(inv, n); _setInt("SpecialSkillsLearned", n); }
                }
                if (inv != null && _checkSkills != null) _checkSkills(inv);
            }
            catch (Exception ex) { _log.Warn("PROGRESS skill effects refresh failed (" + ex.Message + ")"); }
            try { if (SkillsChanged != null) SkillsChanged(); } catch (Exception ex) { _log.Warn("PROGRESS skill page refresh failed (" + ex.Message + ")"); }
        }

        // ======================================================================== Player 1 durable progression (host)
        void HostFrame()
        {
            var p2 = Player2Sync.Instance;
            if (!_xpOk || p2 == null || !p2.HostBookReady) return;
            int profile = p2.HostHistoryId;
            if (profile != _progProfile)
            {
                if (_progWriter != null) _progWriter.Flush(2000);
                _progProfile = profile; _progBound = false; _prog = null;
                _progPath = Path.Combine(p2.DataDir, "progress-p1-" + p2.HostProfile + ".dat");
                _progWriter = new FleetWriter(new FleetStore(_progPath));
            }
            if (!SceneLoaded() || Ps() == null) return;   // after the original Start methods loaded the keys
            if (!_progBound) { BindProgress(); return; }
            if (Now < _nextProg) return;
            _nextProg = Now + 0.5;
            var x = CaptureXp();
            if (x == null) return;
            Publish(x);
            if (_prog != null && _prog.Xp != null && _prog.Xp.SameContent(x)) return;
            var rec = new ProgressRecord { Profile = _progProfile, Rev = (_prog != null ? _prog.Rev : 0) + 1, Xp = x };
            var bytes = rec.Encode(); if (bytes == null) return;
            _progWriter.Queue(bytes); _prog = rec; _progWrites++;
            _setInt(LifeRules.ProgressMarkKey, (int)rec.Rev);   // persisted by the next original save together with the XP keys
        }

        // W9.2 (WP1): the host's live progression IS the shared campaign progression -> committed "w9prog" for Player 2.
        // Only a settled state is published (a pending original level-up is held back <= ProgressRules.HoldSeconds).
        void Publish(PersonalXp x)
        {
            if (_pubXp != null && ProgressRules.SameShared(x, _pubXp)) { _pendSince = -1; return; }
            if (ProgressRules.LevelUpPending(x)) { if (_pendSince < 0) _pendSince = Now; if (!ProgressRules.MayPublish(x, Now - _pendSince)) return; }
            _pendSince = -1;
            var sp = new SharedProgress { Rev = ++_pubRev, Xp = x };
            byte[] d; if (!sp.TryEncode(out d)) { _pubRev--; return; }
            _world.Host.CommitW9(0, WorldKeys.Prog, d); _world.FlushOutbox();
            _pubXp = x; _published++;
            if (_published <= 20 || _published % 50 == 0) _log.Info("PROGRESS shared progression rev " + _pubRev + " published: " + x);
        }

        // W9.2: publish on the next frame (a shared skill purchase / XP grant just changed the canonical state)
        internal void PublishSoon() { _nextProg = 0; }

        // Once per profile: a record newer than the loaded save (rev > watermark) is applied; otherwise the save is current.
        void BindProgress()
        {
            _progBound = true;
            int mark = _getInt(LifeRules.ProgressMarkKey);
            foreach (var path in new[] { _progPath, _progPath + ".bak" })
            {
                if (!File.Exists(path)) continue;
                ProgressRecord r; string why;
                if (!ProgressRecord.TryDecode(File.ReadAllBytes(path), _progProfile, out r, out why))
                {
                    _corrupt++;
                    _log.Warn("PERSONAL P1 progression record " + Path.GetFileName(path) + " unusable (" + why + "): never applied, the loaded save is used");
                    continue;
                }
                _prog = r;
                RefundOvercharge(r.Xp);
                var live = CaptureXp();
                if (ProgressRecord.ShouldApply(r.Rev, mark) && !P2Book.Older(r.Xp, live))
                {
                    ApplyXp(r.Xp, "P1 progression record rev " + r.Rev + " newer than the loaded save (watermark " + mark + "): progress since the last original save restored");
                    _setInt(LifeRules.ProgressMarkKey, (int)r.Rev); _progApplied++;
                }
                else _log.Info("PERSONAL P1 progression record rev " + r.Rev + " (loaded save watermark " + mark + "): the save is current, nothing applied");
                return;
            }
            RefundOvercharge(null);
            _log.Info("PERSONAL P1 progression record: none yet for profile " + _progProfile + " (created on the next change)");
        }

        // 0.1.11: a save written while a double skill purchase (0.1.10 and older) had left negative points
        void RefundOvercharge(PersonalXp record)
        {
            var raw = CaptureRaw(); var fixedXp = SkillRepair.Refund(raw, record);
            if (fixedXp == null) return;
            ApplyXp(fixedXp, "skill points charged twice by an earlier version given back: " + raw.XPPoints + " / " + raw.SpecialPoints + " / " + raw.ExtraPoints + " -> " + fixedXp.XPPoints + " / " + fixedXp.SpecialPoints + " / " + fixedXp.ExtraPoints);
        }

        // W7.2 hook kept for its callers (Player2Sync / WorldItemSync shared moves): checkpoints are gone, nothing to note.
        internal static void NoteP1Shared(int itemId, int delta) { }

        // ======================================================================== Player 2 (client)
        // W9.2 (WP1): Player 2 no longer owns or reports progression ("p2xpRep" / book "p2xp" retired: the book value stays as
        // the untouched pre-W9.2 backup). It mirrors the host-committed canonical "w9prog" whenever the host revision changes
        // or its live state drifted (the original Start methods loading the sandbox keys after a scene change, a local
        // level-up), keeping its own weekly cat key.
        bool OnResult(uint id, ProposalCode code) { return false; }

        // the canonical shared progression of this connection is in place (shared XP reports may be sent)
        internal bool XpBaseApplied { get { return !_xpFirst; } }
        internal void ReportXpSoon() { _nextXp = 0; }

        void ClientFrame()
        {
            var p2 = Player2Sync.Instance;
            if (p2 == null || !_node.IsConnected || !_xpOk) return;
            double now = Now;
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _xpScene)) { _xpScene = gm; _nextXp = 0; }   // new scene: check at once after its load
            if (!p2.Restored || !SceneLoaded() || Ps() == null || now < _nextXp) return;
            _nextXp = now + 0.5;
            var e = _world.Registry.Get(StateScope.Session, 0, WorldKeys.Prog);
            SharedProgress sp;
            if (e == null || !SharedProgress.TryParse(e.Value, out sp)) return;
            var live = CaptureXp(); if (live == null) return;
            bool drift = !ProgressRules.SameShared(live, sp.Xp);
            if (!ProgressRules.ShouldApply(sp.Rev, _appliedRev, drift)) return;
            // W9.3.4: compared with the last SHARED level (not the live one: a provisional local level-up of Player 2 is undone by
            // SharedXpSync and may already equal the new shared level when this revision arrives)
            int prevLvl = _appliedLvl; bool levelUp = NotifyRules.LevelUp(_xpFirst || _appliedLvl < 0, sp.Rev != _appliedRev, _appliedLvl, sp.Xp.Lvl);
            if (!drift) { if (levelUp) PresentLevelUp(gm, _appliedLvl, sp.Xp.Lvl); _appliedLvl = sp.Xp.Lvl; _appliedRev = sp.Rev; _xpFirst = false; LoadGate.Once(LifecycleMarkers.ProgressionReady, "shared progression rev " + sp.Rev + " already in place"); return; }
            if (_xpFirst && !_backupDone) Backup(p2, live, sp.Xp);
            bool newSkills = false; foreach (var i in sp.Xp.Learned) if (!live.Learned.Contains(i)) { newSkills = true; break; }
            string why = sp.Rev != _appliedRev ? "shared progression rev " + sp.Rev + " from the host" : "local drift corrected to shared rev " + sp.Rev + " (original load / local level-up)";
            if (sp.Rev == _appliedRev) _drifts++;
            if (!ApplyXp(ProgressRules.ForClient(sp.Xp, live.CatWeek), why)) return;
            _appliedRev = sp.Rev; _xpFirst = false; _appliedLvl = sp.Xp.Lvl;
            if (levelUp) PresentLevelUp(gm, prevLvl, sp.Xp.Lvl);
            AfterApply(newSkills || !SameSkills(live, sp.Xp));
            LoadGate.Once(LifecycleMarkers.ProgressionReady, "shared progression rev " + sp.Rev + " applied after the original skill / player initialisation");
        }

        // The original presentation only (no XP / points: those came with the shared record). One flag = one original popup,
        // also for several levels at once (the popup reads the applied level); it waits for PMB enabled / canMove / timeScale.
        void PresentLevelUp(object gm, int from, int to)
        {
            try
            {
                var ps = Ps(); var src = ps != null && _psLevelSound != null ? _psLevelSound(ps) : null;
                if (src != null) src.Play();
                if (gm != null && _setGmLevelFlag != null && _gmLevelFlag != null && !_gmLevelFlag(gm)) _setGmLevelFlag(gm, true);
                _levelUps++;
                _log.Info("PERSONAL shared level " + from + " -> " + to + " (earned by the other player / shared XP): original level-up sound + popup queued (nothing granted here)");
            }
            catch (Exception ex) { _log.Error("PERSONAL level-up presentation failed", ex); }
        }

        static bool SameSkills(PersonalXp a, PersonalXp b)
        {
            if (a.Learned.Count != b.Learned.Count || a.Upgrades.Count != b.Upgrades.Count || a.XPPoints != b.XPPoints || a.SpecialPoints != b.SpecialPoints || a.ExtraPoints != b.ExtraPoints) return false;
            foreach (var i in a.Learned) if (!b.Learned.Contains(i)) return false;
            foreach (var kv in a.Upgrades) { int v; if (!b.Upgrades.TryGetValue(kv.Key, out v) || v != kv.Value) return false; }
            return true;
        }

        // Migration (first canonical apply on this PC for this record): the previous own values are kept as a backup file,
        // never merged (ProgressRules.MigrationSummary).
        void Backup(Player2Sync p2, PersonalXp live, PersonalXp canonical)
        {
            _backupDone = true;
            try
            {
                var path = Path.Combine(p2.DataDir, "progress-p2-premigration-" + p2.ClientRecordId + ".dat");
                byte[] d;
                if (!File.Exists(path) && live.TryEncode(out d)) { File.WriteAllBytes(path, d); _log.Info("PROGRESS Player-2 pre-W9.2 progression backed up to " + Path.GetFileName(path) + ": " + ProgressRules.MigrationSummary(canonical, live)); }
                else _log.Info("PROGRESS joining the shared progression: " + ProgressRules.MigrationSummary(canonical, live));
            }
            catch (Exception ex) { _log.Warn("PROGRESS backup of the previous Player-2 progression failed (" + ex.Message + "); the shared progression is applied anyway"); }
        }
        // ======================================================================== pause menu (session only)
        static bool QuitPrefix(ref bool __0)
        {
            var i = Instance; if (i == null) return true;
            try
            {
                bool forced = PauseRules.ForceNoSave(true, __0);
                if (__0 != forced) { __0 = forced; i._quitNoSave++; }
                i._log.Info("PERSONAL pause menu quit: back to the main menu WITHOUT the original save (multiplayer session ends; hearts, bank penalties and progression are already durable mod records)");
            }
            catch { }
            return true;
        }

        static bool QuicksavePrefix(object __instance, bool __0)
        {
            var i = Instance; if (i == null) return true;
            if (PauseRules.QuicksaveAllowed(true, __0)) return true;   // the original autosave (showmessage false) stays
            i._refusedSaves++; i.Warn(__instance);
            i._log.Info("PERSONAL manual save refused during the multiplayer session (quicksave / save and quit)");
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
            if (_host) HostFrame(); else ClientFrame();
            MenuFrame();
        }

        public string Stats
        {
            get
            {
                return "PERSONAL_STATS " + (_host ? "P1 progression writes " + _progWrites + " applied " + _progApplied + " rev " + (_prog != null ? _prog.Rev.ToString() : "-") + " shared rev " + _pubRev + " published " + _published : "P2 shared rev applied " + _appliedRev + " drifts " + _drifts)
                    + " xpApplied " + _xpApplied + " refusedSaves " + _refusedSaves + " quitNoSave " + _quitNoSave + " corrupt " + _corrupt;
            }
        }

        public void Dispose()
        {
            if (_hiddenSaveTab != null) { try { _hiddenSaveTab.SetActive(true); } catch { } _hiddenSaveTab = null; }
            if (_progWriter != null) { try { _progWriter.Flush(2000); } catch { } }
            if (!_host && _world.ProposalResultHook13 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook13 = null;
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
