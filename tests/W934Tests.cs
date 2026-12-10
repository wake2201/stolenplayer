// W9.3.4 offline tests: per reported defect - real Shared code (rules, codecs, host decisions), the source wiring of the Unity
// side, and original-IL facts read from the installed Assembly-CSharp with Mono.Cecil (first argument = the game's Managed
// folder). The real-socket join retry case is NetAuthTests 17. Gameplay is PENDING MANUAL TWO-PC QA (TESTING.md section 71).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W934Tests
{
    static int _passed, _failed;
    static string _managed; static AssemblyDefinition _game;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 join code: hint while typing (incomplete / invalid chars / typo), paste extraction from surrounding text, entropy unchanged (115 bits)", JoinCodeRules);
        Run("02 F8 menu wiring: selectable fitted code field, Copy with clipboard read-back, Paste button, Connect only with a valid code, panel fits narrow windows", MenuGlue);
        Run("03 join nonce: consumed only on acceptance (checked before the gate, added after it), F8 key = join code, F10 key never on F8, campaign kinds kept apart", NonceGlue);
        Run("04 mission objects: story lock / tutorial host-only (fail closed), residence-mission targets open to Player 2 while shared missions run, doors never protected", ProtectionRules);
        Run("05 mission-object wiring: census keeps story and mission sets apart, host validator asks MissionSync.Active, client gate matches, step counted by the mission book", ProtectionGlue);
        Run("06 mission book: a done mission keeps its completing step on the wire, Player 2 runs its own final step once, a step counted before another completion is only presented, popup rule without replay", CompletionRules);
        Run("07 original IL: MissionComplete1 presentation (RefreshInfo, mission_complete_image, PlayMissionComplete) and PlayMissionComplete = popup Play + missionsCompleted++", OriginalCompletionIl);
        Run("08 completion glue: awaiting uses Await, missionsCompleted re-applied after the original, popup queue on both PCs (host for Player 2, client for the host), no reward calls in the popup", CompletionGlue);
        Run("09 notification rules: level-up only for a new shared revision after the first apply, new task / new tip only live and only on the other PC", NotifyRulesCase);
        Run("10 original IL: Side_Info_Spawner.AddNew call sites (Accept_Job new_task, BuyTipp new_tip), level-up flag + sound (CheckLevelUp, RefreshXP, GameManager.Update queue)", OriginalNotifyIl);
        Run("11 notification glue: original side-info cards via the tag + localisation, queued while the UI is missing, host + client wiring, no reward calls", NotifyGlue);
        Run("12 discovery book: codec, buckets, report, original naming patterns written directly, any other key only through a loaded original object, no arbitrary keys", DiscoveryRules);
        Run("13 original IL: Diamond_Marker caches require_pref once in Start (Update reads the cache), SpotCamera / DestroyIcon / OnTriggerEnter write the discovery keys, StashTrigger.Start reads its key", OriginalDiscoveryIl);
        Run("14 knowledge glue: bulbs re-read on every tip change + scene pass, discoveries reported once, merged by the host, applied with the original methods, routed as w93 proposals", DiscoveryGlue);
        Run("15 reward once: Player-2 completion pays once on the host, XP once through the shared ledger, client money excluded, the original completion runs once even when the book arrives before the answer", RewardOnce);
        Run("16 level-up once: Player 2's provisional local level-up (taken-back XP) is not presented, the shared revision presents it once in either arrival order", LevelUpOnce);
        Run("17 camera discovery vs sweep: disjoint original fields, a disabled camera is never re-spotted (OnEnable IL_015b), sweep untouched", CameraVsSweep);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3.4 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3.4 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ 1-3 F8 connection
    static void JoinCodeRules()
    {
        string code = JoinAuth.NewCode(), shown = JoinAuth.Format(code);
        Expect(code.Length == 25 && shown.Length == 29 && JoinAuth.RandomChars * 5 == 115, "25 chars (23 random x 5 bits = 115 bits + 2 check), shown in 5 groups");
        Expect(MenuRules.JoinCodeHint(null) == null && MenuRules.JoinCodeHint("") == null && MenuRules.JoinCodeHint("   ") == null, "empty: no hint");
        Expect(MenuRules.JoinCodeHint(shown) == null && MenuRules.JoinCodeHint(code.ToLowerInvariant()) == null && MenuRules.JoinCodeHint(shown.Replace("-", " ")) == null, "valid formats: no hint");
        Expect(MenuRules.JoinCodeHint(shown.Substring(0, 11)).Contains("unvollständig"), "incomplete");
        Expect(MenuRules.JoinCodeHint(shown.Substring(0, 28) + "!").Contains("ungültige Zeichen"), "invalid character");
        Expect(MenuRules.JoinCodeHint(code + "7").Contains("zu lang"), "too long");
        char last = code[24]; string typo = code.Substring(0, 24) + (last == '0' ? '1' : '0');
        Expect(MenuRules.JoinCodeHint(typo).Contains("Tippfehler"), "check characters catch a typo");
        Expect(JoinAuth.Normalize(MenuRules.ExtractCode(shown)) == code, "plain code pasted");
        Expect(JoinAuth.Normalize(MenuRules.ExtractCode("Beitrittscode: " + shown + "\r\nPort 27960")) == code, "code inside a chat message");
        Expect(JoinAuth.Normalize(MenuRules.ExtractCode("  " + code.ToLowerInvariant() + "  ")) == code, "lower case + spaces");
        Expect(MenuRules.ExtractCode("hallo welt") == null && MenuRules.ExtractCode(null) == null && MenuRules.ExtractCode(typo) == null, "no code / typo: nothing pasted");
        Expect(MenuRules.ExtractCode(new string('A', 5000)) == null, "oversized clipboard ignored");
    }

    static void MenuGlue()
    {
        var ui = Src("Plugin", "MultiplayerMenu.Ui.cs");
        var host = Between(ui, "void DrawHostingPublic(", "void DrawClientPublic(");
        Expect(host.Contains("GUILayout.TextField(_hostCode, st.Code") && !host.Contains("GUILayout.Label(_hostCode"), "code is a selectable field (no clipped label)");
        Expect(host.Contains("FitCode(st, _hostCode, PanelW - 64)"), "font fitted to the panel width");
        Expect(host.IndexOf("CopyCode()") > host.IndexOf("GUILayout.TextField(_hostCode"), "Copy button below the code (inside the panel)");
        var copy = Between(ui, "void CopyCode()", "void PasteCode()");
        Expect(copy.Contains("GUIUtility.systemCopyBuffer = code") && copy.Contains("back = GUIUtility.systemCopyBuffer") && copy.Contains("back == code"), "clipboard write verified by read-back");
        Expect(copy.Contains("CopiedText") && copy.Contains("Strg+C") && !copy.Contains("_log.Info(\"MENU join code copied to the clipboard: \" + code"), "confirmation / fallback text, code never logged");
        var fit = Between(ui, "void FitCode(", "void CopyCode()");
        Expect(fit.Contains("code == _fitFor && width == _fitWidth") && fit.Contains("CalcSize"), "fit computed once per code / width");
        var join = Between(ui, "void DrawJoinTab(", "void DrawHostingPublic(");
        Expect(join.Contains("PasteCode()") && join.Contains("MenuRules.JoinCodeHint(_joinCode)") && join.Contains("GUI.enabled = codeHint == null && !string.IsNullOrEmpty(_joinCode)"), "Paste button, hint, Connect only with a valid code");
        Expect(join.Contains("TextField(_joinCode ?? \"\", 64"), "field long enough for a formatted code with spaces");
        var paste = Between(ui, "void PasteCode()", "void DisposeUi()");
        Expect(paste.Contains("MenuRules.ExtractCode(clip)") && paste.Contains("JoinAuth.Format(n)"), "paste extracts + formats");
        Expect(ui.Contains("Screen.width / (PanelW + 24f)") && ui.Contains("Screen.height / (PanelH + 24f)"), "panel scaled down for small windows");
    }

    static void NonceGlue()
    {
        var sn = Src("Shared", "SessionNode.cs");
        var req = Between(sn, "void OnConnectionRequest(", "static string Trim(");
        int check = req.IndexOf("_seenClientNonces.Contains(hello.ClientNonce)"), gate = req.IndexOf("GateReason()"), add = req.IndexOf("_seenClientNonces.Add(hello.ClientNonce)"), accept = req.IndexOf("req.Accept()");
        Expect(check > 0 && gate > check && add > gate && accept > add, "contains-check before the gate; add only after every refusal and right before Accept");
        Expect(req.Substring(add - 40, 40).Contains("JoinKey != null"), "nonce cache only with a join key");
        var c = new NonceCache(4); var n = new byte[] { 1, 2 };
        Expect(!c.Contains(n) && c.Add(n) && c.Contains(n) && !c.Add(n) && !c.Contains(null), "NonceCache.Contains / Add");
        Expect(MenuRouting.JoinMismatch(JoinKind.Public, true) != null && MenuRouting.JoinMismatch(JoinKind.Developer, false) != null && MenuRouting.JoinMismatch(JoinKind.Public, false) == null, "F8 never joins a test campaign, F10 never a normal one");
        var menu = Src("Plugin", "MultiplayerMenu.cs");
        Expect(menu.Contains("node.JoinKey = kind == JoinKind.Developer ? MenuRouting.SessionKey(true, null) : JoinAuth.DeriveKey(req.Code)"), "F8 client key = join code");
        Expect(!Equal(JoinAuth.DevTestKey(ProtocolInfo.ProtocolVersion), JoinAuth.DeriveKey(JoinAuth.NewCode())), "developer key differs from every code key");
        Expect(!Validation.IsFatal(RejectCode.HostNotReady) && Validation.IsFatal(RejectCode.AuthFailed), "HostNotReady retryable, wrong code fatal");
    }

    // ------------------------------------------------------------------ 4-5 mission-object authorization
    static void ProtectionRules()
    {
        var B = ObjectKind.Breakable; var W = ObjectKind.LockedWindow; var L = ObjectKind.Lockpick;
        Expect(ObjectProtectionRules.Classify(B, true, false, false, true, true) == ObjectProtection.Mission, "toilet / sink / plate with activate_mission_completion + Mission_Item = mission target");
        Expect(ObjectProtectionRules.Classify(B, true, false, false, false, false) == ObjectProtection.Free, "ordinary breakable free");
        Expect(ObjectProtectionRules.Classify(B, false, false, false, false, false) == ObjectProtection.Story, "unreadable metadata fails closed");
        Expect(ObjectProtectionRules.Classify(W, true, false, false, true, false) == ObjectProtection.Mission && ObjectProtectionRules.Classify(W, true, false, false, false, true) == ObjectProtection.Mission, "mission window (complete_mission or Mission_Item)");
        Expect(ObjectProtectionRules.Classify(W, true, true, false, true, true) == ObjectProtection.Story, "tutorial window stays host-only even with a mission flag");
        Expect(ObjectProtectionRules.Classify(L, true, false, true, false, false) == ObjectProtection.Story && ObjectProtectionRules.Classify(L, true, true, false, false, false) == ObjectProtection.Story, "story / tutorial lock");
        Expect(ObjectProtectionRules.Classify(L, true, false, false, false, false) == ObjectProtection.Free && ObjectProtectionRules.Classify(ObjectKind.Door, false, true, true, true, true) == ObjectProtection.Free, "plain lock / door free");
        Expect(!ObjectProtectionRules.RefusedForPlayer2(B, ObjectProtection.Mission, true) && ObjectProtectionRules.RefusedForPlayer2(B, ObjectProtection.Mission, false), "mission target: allowed only while shared missions run");
        Expect(ObjectProtectionRules.RefusedForPlayer2(L, ObjectProtection.Story, true) && ObjectProtectionRules.RefusedForPlayer2(W, ObjectProtection.Story, true), "story lock refused even with shared missions");
        Expect(!ObjectProtectionRules.RefusedForPlayer2(ObjectKind.Door, ObjectProtection.Story, false) && !ObjectProtectionRules.RefusedForPlayer2(B, ObjectProtection.Free, false), "doors / free objects never refused");
        // host validator end to end: the census answer decides, the object transaction is refused / accepted accordingly
        const int Madison = 99; const uint Toilet = 0xCC2AEA8Fu, StoryLock = 0x1234u; bool shared = false;
        var wh = new WorldHost(47); wh.SetPlayerRegion(1, Madison, 0); wh.SetPlayerRegion(2, Madison, 0);
        wh.Objects.Restricted = (k, ns, h) => ObjectProtectionRules.RefusedForPlayer2(k, h == Toilet ? ObjectProtection.Mission : h == StoryLock ? ObjectProtection.Story : ObjectProtection.Free, shared);
        string why; uint rev; int sr; float sh;
        Expect(wh.ObjectScene(1, new ObjectSceneReport { Ns = Madison, Serial = 1, Digest = 0x11, Count = 900 }, 0, out why) == ProposalCode.Accepted, "host scene");
        foreach (var c in ObjectInitChunk.Split(Madison, wh.Objects.EpochOf(Madison), new List<ObjectInitEntry>())) wh.ObjectInit(1, c, 0.1, out why);
        wh.HandleProposal("c2", 2, 1, new StateEntry { Scope = StateScope.Player, ScopeArg = 2, Key = WorldKeys.ObjectScene, Value = new ObjectSceneReport { Ns = Madison, Serial = 2, Digest = 0x11, Count = 900 }.ToBytes() }, 0.2, out rev, out sr, out sh);
        Func<uint, ObjectKind, uint, ProposalCode> p2 = (h, k, pid) => wh.HandleProposal("c2", 2, pid, new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.ObjectTxn,
            Value = new ObjectTxnRequest { Txn = pid, Op = ObjectOp.Set, Kind = (byte)k, Ns = Madison, Hash = h, State = 1, BaseVer = 0, Epoch = wh.Objects.EpochOf(Madison) }.ToBytes() }, 1 + pid, out rev, out sr, out sh);
        Expect(p2(Toilet, B, 10) == ProposalCode.NotAuthorized, "shared missions off: mission target refused (0.36.4 behaviour)");
        shared = true;
        Expect(p2(Toilet, B, 11) == ProposalCode.Accepted, "shared missions on: Player 2 breaks the mission toilet");
        Expect(p2(Toilet, B, 12) != ProposalCode.Accepted, "second break of the same target: no second commit");
        Expect(p2(StoryLock, L, 13) == ProposalCode.NotAuthorized, "story lock still host-only");
    }

    static void ProtectionGlue()
    {
        var census = Src("Plugin", "WorldCensus.cs");
        Expect(census.Contains("ObjectProtectionRules.RefusedForPlayer2(k, ProtectionOf(ns, hash), MissionSync.Active)"), "host validator: story set always, mission set only without shared missions");
        Expect(census.Contains("if (prot == ObjectProtection.Story) restricted.Add(hash); else if (prot == ObjectProtection.Mission) missionObjs.Add(hash);"), "census keeps both sets");
        Expect(census.Contains("_restricted[ns] = restricted; _missionObjs[ns] = missionObjs;"), "sets stored per namespace");
        var prot = Between(census, "ObjectProtection Protection(ObjectKind k, Component c)", "bool StoryCritical(");
        Expect(prot.Contains("_lwMission") && prot.Contains("_doMission") && prot.Contains("_lpTut") && prot.Contains("_missionItemT"), "classification from the original fields (complete_mission, activate_mission_completion, is_tutorial, Mission_Item)");
        Expect(!census.Contains("0xEB3FA76B") && !census.Contains("0xCC2AEA8F") && !census.Contains("house102"), "no hardcoded object ids / house");
        var wos = Src("Plugin", "WorldObjectSync.cs");
        Expect(wos.Contains("if (MissionSync.Active && _b.MissionObject(kind, c)) return false;"), "client gate exempts the same mission targets");
        var rs = Src("Shared", "RegionState.cs");
        Expect(!rs.Contains("until shared missions exist"), "obsolete refusal text removed");
        var ms = Src("Plugin", "MissionSync.cs");
        Expect(ms.Contains("ClientStep") && ms.Contains("HostStep"), "mission step itself goes through the host mission book (counted once)");
        Expect(Calls(Method("DestroyObject", "Destroy_Thing"), "Mission_Item", "Mission_Complete") && Loads(Method("DestroyObject", "Destroy_Thing"), "activate_mission_completion"), "original: Destroy_Thing calls Mission_Complete behind activate_mission_completion");
    }

    // ------------------------------------------------------------------ 6-8 mission completion on both PCs
    static void CompletionRules()
    {
        // host book: Player 2's final photo completes 300_mission_1 (required 2); a parallel mission is still running
        var host = new MissionBook { MissionsCompleted = 4 };
        var e = host.Get(300, 1); e.Key = 1; string why;
        Expect(MissionBookRules.Step(e, 2, 0xA1u, out why) == MissionStepResult.Counted, "first step (host)");
        Expect(MissionBookRules.Step(e, 2, 0xB2u, out why) == MissionStepResult.Completed && e.Key == 2, "final step (Player 2) completes");
        Expect(MissionBookRules.Step(e, 2, 0xC3u, out why) == MissionStepResult.Refused, "no step after completion");
        var r = host.Get(301, 0); r.Key = 1; MissionBookRules.Step(r, 3, 0xD4u, out why);
        host.MissionsCompleted = 5;
        MissionBook wire; Expect(MissionBook.TryParse(host.ToBytes(), out wire), "codec");
        var we = wire.Find(300, 1);
        Expect(we.Key == 2 && we.Count == 2 && we.Steps.Count == 1 && we.Steps[0] == 0xB2u, "done entry carries only its completing step (0.36.4 dropped it -> 5 s timeout, no popup / XP on Player 2)");
        Expect(wire.Find(301, 0).Steps.Count == 1 && wire.MissionsCompleted == 5, "running mission keeps its ids, count");
        Expect(MissionBookRules.Await(we, 0xB2u) == MissionBookRules.AwaitAction.Run, "Player 2's own final step: original completion runs once there");
        Expect(MissionBookRules.Await(we, 0xA1u) == MissionBookRules.AwaitAction.Present, "a step completed by another step: presented only");
        Expect(MissionBookRules.Await(wire.Find(301, 0), 0xD4u) == MissionBookRules.AwaitAction.Run && MissionBookRules.Await(wire.Find(301, 0), 0xEEu) == MissionBookRules.AwaitAction.Wait && MissionBookRules.Await(null, 1) == MissionBookRules.AwaitAction.Wait, "counted / not yet / no entry");
        var before = new MissionEntry { House = 300, Mission = 1, Key = 1, Count = 1 };
        Expect(MissionBookRules.Announce(before, we, false), "live accepted -> done by the other player: popup");
        Expect(!MissionBookRules.Announce(before, we, true), "own completion: the original already showed it");
        Expect(!MissionBookRules.Announce(null, we, false), "first seen (join / snapshot / scene load): no replay");
        Expect(!MissionBookRules.Announce(new MissionEntry { Key = 2 }, we, false) && !MissionBookRules.Announce(before, new MissionEntry { Key = 1 }, false), "already done / still running: no popup");
        // all 51 original missions accepted with full step books still fit the 1000 B record
        var big = new MissionBook();
        for (int i = 0; i < 51; i++) { var x = big.Get(100 + i, 0); x.Key = i % 2 == 0 ? 1 : 2; for (int s = 0; s < 8; s++) x.Steps.Add((uint)(i * 16 + s + 1)); }
        var bytes = big.ToBytes(); MissionBook back;
        Expect(bytes.Length <= MissionBook.MaxBytes && MissionBook.TryParse(bytes, out back) && back.Find(101, 0).Steps.Count == 1 && back.Find(101, 0).Steps[0] == 16 + 8, "51 missions fit; done entries keep their last id");
    }

    static void OriginalCompletionIl()
    {
        var c1 = Method("Mission_Item", "MissionComplete1");
        Expect(Calls(c1, "OnPossesion", "RefreshInfo") && Loads(c1, "mission_complete_image") && Loads(c1, "mission_image") && Calls(c1, "GameManager", "PlayMissionComplete"), "MissionComplete1 presentation");
        Expect(Stores(c1, "moneyAm"), "MissionComplete1 pays: never called again for a presentation");
        var pm = Method("GameManager", "PlayMissionComplete");
        Expect(Loads(pm, "mission_complete_popup") && Calls(pm, "UnityEngine.Animation", "Play") && Stores(pm, "missionsCompleted"), "PlayMissionComplete = popup + count (the observer plays the Animation itself)");
    }

    static void CompletionGlue()
    {
        var ms = Src("Plugin", "MissionSync.cs");
        var upd = Between(ms, "public void Update()", "bool NextExpired(");
        Expect(upd.Contains("MissionBookRules.Await(e, p.Req.Step)") && upd.Contains("AwaitAction.Present") && upd.Contains("if (_announce.Count > 0) DrainAnnounce();"), "awaiting via Await, popup queue drained every frame");
        var run = Between(ms, "void RunOriginal(", "static void PresentStep(");
        Expect(run.Contains("_setMissionsDone(inv, _book.MissionsCompleted)"), "count re-applied after the original PlayMissionComplete");
        var drain = Between(ms, "void DrainAnnounce()", "// ---------------------------------------------------------------- per frame");
        Expect(drain.Contains("anim.Play()") && drain.Contains("anim.isPlaying") && drain.Contains("_refreshInfo(pos)") && drain.Contains("_imgSprite.SetValue"), "original popup, one at a time, residence info refreshed");
        Expect(!drain.Contains("_complete(") && !drain.Contains("PlayMissionComplete") && !drain.Contains("_setMoney") && !drain.Contains("AddXP"), "no reward / count calls in the popup");
        var hc = Between(ms, "void HostComplete(", "bool Publish(");
        Expect(hc.Contains("Announce(m);"), "host shows Player 2's completion");
        var fe = Between(ms, "void FollowEntry(", "public string Stats");
        Expect(fe.Contains("!afterOwnStep && MissionBookRules.Announce(before, e, false)") && fe.Contains("\" -> \" + _getInt(m.Pref)"), "client popup for live host completions; log shows the key after application");
        var fol = Between(ms, "void Follow(MissionBook b)", "void FollowEntry(");
        Expect(fol.Contains("FollowEntry(e, false, o)"), "previous entry passed (no popup for first-seen entries)");
        Expect(fol.Contains("foreach (var p in _pending.Values) if (p.Req.Op == MissionOp.Step"), "book committed before the answer: own unanswered step waits (no popup without the original)");
    }

    // ------------------------------------------------------------------ 9-11 shared original notifications
    static void NotifyRulesCase()
    {
        Expect(NotifyRules.LevelUp(false, true, 7, 8) && NotifyRules.LevelUp(false, true, 7, 10), "host level-up (one or several levels) shown on Player 2");
        Expect(!NotifyRules.LevelUp(true, true, 1, 12), "first apply after join / load: no replay");
        Expect(!NotifyRules.LevelUp(false, false, 7, 8), "drift correction of the same revision: no popup");
        Expect(!NotifyRules.LevelUp(false, true, 8, 8) && !NotifyRules.LevelUp(false, true, 9, 8), "no level change / rollback: no popup");
        Expect(NotifyRules.NewTask(true, 0, 1, 0), "the other player's accept shown live");
        Expect(!NotifyRules.NewTask(false, 0, 1, 0), "first book after join: silent");
        Expect(!NotifyRules.NewTask(true, 0, 1, 1), "own accept: the original Accept_Job already showed it");
        Expect(!NotifyRules.NewTask(true, 1, 1, 0) && !NotifyRules.NewTask(true, 0, 2, 0), "no re-show / completion is not an accept");
        Expect(NotifyRules.NewTip(true, false) && !NotifyRules.NewTip(false, false) && !NotifyRules.NewTip(true, true), "tip: live only, never for one already owned");
    }

    static void OriginalNotifyIl()
    {
        var acc = Method("Mission_UI_Object", "Accept_Job");
        Expect(Calls(acc, "Side_Info_Spawner", "AddNew") && HasString(acc, "new_task") && HasString(acc, "SideInfoSpawner") && Loads(acc, "mission_description") && Loads(acc, "mission_image"), "Accept_Job side info");
        var buy = Method("BuyTip", "BuyTipp");
        Expect(Calls(buy, "Side_Info_Spawner", "AddNew") && HasString(buy, "new_tip") && Loads(buy, "tipTxt") && Loads(buy, "side_info_image"), "BuyTipp side info");
        Expect(Stores(Method("PlayerScript", "CheckLevelUp"), "play_next_level_when_can") && Loads(Method("PlayerScript", "RefreshXP"), "levelupSource"), "level-up flag + sound");
        Expect(Loads(Method("GameManager", "Update"), "play_next_level_when_can"), "GameManager.Update shows the queued popup");
    }

    static void NotifyGlue()
    {
        var on = Src("Plugin", "OriginalNotify.cs");
        Expect(on.Contains("FindGameObjectWithTag(\"SideInfoSpawner\")") && on.Contains("\"AddNew\"") && on.Contains("GleyLocalization.Manager"), "original spawner + localisation");
        Expect(on.Contains("if (spawner == null) return;") && on.Contains("MaxQueued"), "queued (bounded) while the world UI is missing");
        Expect(!on.Contains("moneyAm") && !on.Contains("AddXP") && !on.Contains("Mission_Complete"), "presentation only");
        var ms = Src("Plugin", "MissionSync.cs");
        Expect(Between(ms, "ProposalCode HostAccept(", "ProposalCode HostStep(").Contains("NewTask(m,"), "host shows Player 2's accept");
        Expect(ms.Contains("NotifyRules.NewTask(_live, before != null ? before.Key : 0, e.Key, local)") && ms.Contains("_live = true;") && ms.Contains("_live = false;"), "client: live accepts only");
        var ks = Src("Plugin", "KnowledgeSync.cs");
        Expect(Between(ks, "ProposalCode HostTip(", "ProposalCode Remember(").Contains("NewTip(tip,") && ks.Contains("NotifyRules.NewTip(seen, false)") && ks.Contains("bool seen = _tipsRev != 0;"), "tip card on both PCs, silent first decode");
        var pss = Src("Plugin", "PersonalSaveSync.cs");
        Expect(pss.Contains("NotifyRules.LevelUp(_xpFirst || _appliedLvl < 0, sp.Rev != _appliedRev, _appliedLvl, sp.Xp.Lvl)") && pss.Contains("_setGmLevelFlag(gm, true)") && pss.Contains("src.Play()"), "Player 2 level-up: original sound + popup queue");
        var pl = Between(pss, "void PresentLevelUp(", "static bool SameSkills(");
        Expect(!pl.Contains("_setLvl") && !pl.Contains("_setSkillXp") && !pl.Contains("AddXP"), "no XP / points in the presentation");
    }
    static bool HasString(MethodDefinition m, string s) { return m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == s); }

    // ------------------------------------------------------------------ 12-14 shared knowledge: hint bulbs + discoveries
    static void DiscoveryRules()
    {
        var C = DiscoveryKind.Camera; var St = DiscoveryKind.Stash; var R = DiscoveryKind.Residence;
        foreach (var k in new[] { "Camera_103_1", "Camera_CCTV1", "Camera_406_In_2", "warehouse_camera1", "Camera_Hideout" }) Expect(DiscoveryBook.Persistable(C, k), "camera pattern " + k);
        foreach (var k in new[] { "Stash2", "Stash7", "dig1" }) Expect(DiscoveryBook.Persistable(St, k), "stash pattern " + k);
        Expect(DiscoveryBook.Persistable(R, "203_discover") && DiscoveryBook.Persistable(R, "115_discover"), "residence pattern");
        foreach (var k in new[] { "FreeMode", "102_mission_0", "house102_tip1", "Camera_; DROP", "story12", "_discover", "12345_discover", "Stash", "dig1234" })
        {
            Expect(!DiscoveryBook.Persistable(C, k) && !DiscoveryBook.Persistable(St, k) && !DiscoveryBook.Persistable(R, k), "never written directly: " + k);
        }
        Expect(!DiscoveryBook.Persistable(R, "Camera_103_1") && !DiscoveryBook.Persistable(C, "203_discover"), "pattern belongs to its kind");
        Expect(!DiscoveryBook.Valid((DiscoveryKind)9, "Camera_1") && !DiscoveryBook.Valid(C, "") && !DiscoveryBook.Valid(C, new string('a', 49)) && !DiscoveryBook.Valid(C, "a\nb"), "kind / length / ASCII");
        var list = new List<DiscoveryEntry> { new DiscoveryEntry { Kind = C, Key = "Camera_103_1" }, new DiscoveryEntry { Kind = St, Key = "Stash2" }, new DiscoveryEntry { Kind = R, Key = "203_discover" } };
        List<DiscoveryEntry> back; Expect(DiscoveryBook.TryDecode(DiscoveryBook.Encode(list), out back) && back.Count == 3 && back[0].Key == "Camera_103_1" && back[2].Kind == R, "codec");
        var bad = DiscoveryBook.Encode(list); bad[2] = 9; Expect(!DiscoveryBook.TryDecode(bad, out back), "unknown kind refused");
        DiscoveryEntry e; uint nonce;
        Expect(DiscoveryBook.TryDecodeReport(DiscoveryBook.EncodeReport(list[1], 0xDEADBEEFu), out e, out nonce) && e.Kind == St && e.Key == "Stash2" && nonce == 0xDEADBEEFu, "report codec");
        Expect(list[0].Id != list[1].Id && new DiscoveryEntry { Kind = St, Key = "Camera_103_1" }.Id != list[0].Id, "identity = kind + key");
        // 88 cameras + 36 stashes + 40 residences spread over 8 buckets stay under the registry limit
        var all = new List<DiscoveryEntry>();
        for (int i = 0; i < 88; i++) all.Add(new DiscoveryEntry { Kind = C, Key = "Camera_" + (100 + i) + "_In_" + i });
        for (int i = 0; i < 36; i++) all.Add(new DiscoveryEntry { Kind = St, Key = "Stash" + i });
        for (int i = 0; i < 40; i++) all.Add(new DiscoveryEntry { Kind = R, Key = (100 + i) + "_discover" });
        for (int b = 0; b < DiscoveryBook.Buckets; b++)
        {
            var part = all.Where(x => DiscoveryBook.Bucket(x.Key) == b).ToList();
            var bytes = DiscoveryBook.Encode(part);
            Expect(bytes.Length <= DiscoveryBook.MaxBytes && DiscoveryBook.TryDecode(bytes, out back) && back.Count == part.Count, "bucket " + b + " fits (" + bytes.Length + " B)");
        }
        Expect(WorldKeys.IsW933(WorldKeys.DiscoveryReport) && WorldKeys.IsW933(DiscoveryBook.BucketKey(0)) && WorldKeys.DiscoveryReport != DiscoveryBook.BucketKey(0), "w93 keys (host hook routing)");
    }

    static void OriginalDiscoveryIl()
    {
        var start = Method("Diamond_Marker", "Start");
        Expect(Loads(start, "require_pref") && Calls(start, "SPrefs", "GetInt") && Stores(start, "pref"), "Start caches SPrefs.GetInt(require_pref) in pref");
        var upd = Method("Diamond_Marker", "Update");
        Expect(Loads(upd, "pref") && !Calls(upd, "SPrefs", "GetInt"), "Update only reads the cache (stale after a purchase elsewhere)");
        int writers = 0; foreach (var t in Game().MainModule.GetTypes()) foreach (var m in t.Methods) if (m.HasBody && m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "pref" && ((FieldReference)i.Operand).DeclaringType.Name == "Diamond_Marker")) writers++;
        Expect(writers == 1, "Start is the only writer of Diamond_Marker.pref (found " + writers + ")");
        var spot = Method("SecurityCamera", "SpotCamera");
        Expect(Loads(spot, "discovered_camera_prefs") && Calls(spot, "SPrefs", "SetInt"), "SpotCamera writes the camera key");
        var icon = Method("StashTrigger", "DestroyIcon");
        Expect(Loads(icon, "pref") && Calls(icon, "SPrefs", "SetInt") && Stores(icon, "deleted"), "DestroyIcon writes the stash key");
        var enter = Method("OnPossesion", "OnTriggerEnter");
        Expect(Loads(enter, "prefDiscover") && Calls(enter, "SPrefs", "SetInt"), "residence discovery key");
        Expect(Calls(Method("BuyTip", "BuyTipp"), "SPrefs", "SetInt") && Loads(Method("BuyTip", "BuyTipp"), "TipPref"), "BuyTipp writes TipPref (= the bulb's require_pref)");
    }

    static void DiscoveryGlue()
    {
        var ks = Src("Plugin", "KnowledgeSync.cs"); var kd = Src("Plugin", "KnowledgeSync.Discovery.cs");
        Expect(Between(ks, "ProposalCode HostTip(", "ProposalCode Remember(").Contains("RefreshMarkers(pref)") && ks.Contains("RefreshMarkers(_tipPref(tip))") && ks.Contains("i.RefreshMarkers(pref)"), "bulb re-read on host purchase, Player-2 purchase, both follows");
        Expect(Between(ks, "var te = reg.Get(StateScope.Session, 0, WorldKeys.TipPrefix)", "public string Stats").Contains("RefreshMarkers(pref)"), "client follow re-reads the bulb");
        var rm = Between(kd, "int RefreshMarkers(string pref)", "void ScenePass(");
        Expect(rm.Contains("_dmSetPref(o, _getInt(req))") && rm.Contains("req != pref"), "only bulbs of that tip; value read from the same key (no reveal-all)");
        var pass = Between(kd, "void ScenePass(double now)", "string DiscoveryStats");
        Expect(pass.Contains("RefreshMarkers(null)") && pass.Contains("_spotCamera(o)") && pass.Contains("_destroyIcon(o)") && pass.Contains("_passAt = now + 1.0"), "scene pass after load: discoveries + bulbs");
        Expect(kd.Contains("\"CameraPostfix\"") && kd.Contains("\"StashPostfix\"") && kd.Contains("\"ResidencePostfix\""), "original discovery hooks");
        var found = Between(kd, "void OnFound(", "ProposalCode HostDiscovery(");
        Expect(found.Contains("if (_disc.ContainsKey(id)) return;") && found.Contains("_discReported.Contains(id)") && found.Contains("WorldKeys.DiscoveryReport"), "reported once");
        var app = Between(kd, "int ApplyDiscovery(", "int RefreshMarkers(");
        Expect(app.Contains("DiscoveryBook.Persistable(e.Kind, e.Key)") && app.Contains("_dApplying = true") && !app.Contains("_setMoney") && !app.Contains("AddXP"), "pattern-gated key write, no re-report, nothing granted");
        Expect(Src("Plugin", "MissionSync.cs").Contains("p.Key == WorldKeys.DiscoveryReport") && ks.Contains("if (p.Key == WorldKeys.DiscoveryReport) return HostDiscovery(slot, p);"), "routed to the host plugin");
    }
    static AssemblyDefinition Game() { Method("PlayerScript", "Update"); return _game; }

    // ------------------------------------------------------------------ 15-17 final review
    static void RewardOnce()
    {
        // host book: Player 2's final step completes once; a resent proposal (same step) and a later step are refused
        var host = new MissionBook(); var e = host.Get(400, 0); e.Key = 1; string why;
        Expect(MissionBookRules.Step(e, 1, 0x51u, out why) == MissionStepResult.Completed, "completed once");
        Expect(MissionBookRules.Step(e, 1, 0x51u, out why) == MissionStepResult.Refused && MissionBookRules.Step(e, 1, 0x52u, out why) == MissionStepResult.Refused, "no second completion (same or other step)");
        MissionBook wire; MissionBook.TryParse(host.ToBytes(), out wire);
        // client: book before answer -> entry waits (Follow skips it), answer -> Run exactly once, then nothing
        var we = wire.Find(400, 0);
        Expect(MissionBookRules.Await(we, 0x51u) == MissionBookRules.AwaitAction.Run, "own final step: run once");
        Expect(!MissionBookRules.Announce(new MissionEntry { Key = 1 }, we, true), "own completion never announced (popup comes from the original once)");
        var ms = Src("Plugin", "MissionSync.cs");
        var hc = Between(ms, "void HostComplete(", "bool Publish(");
        Expect(hc.Contains("_setMoney(ps, before + pay)") && !hc.Contains("AddXP") && !hc.Contains("_complete("), "host: pay once into the shared cash, no XP / original completion on the host");
        var upd = Between(ms, "public void Update()", "bool NextExpired(");
        Expect(upd.Contains("_awaiting.RemoveAt(k); RunOriginal(p, e)"), "awaiting entry removed before the original runs (never twice)");
        Expect(Between(ms, "ProposalCode HostProposal(", "ProposalCode HostAccept(").Contains("_answered.TryGetValue(r.Nonce, out prev)"), "a resent proposal gets the stored answer");
        Expect(Between(ms, "bool HostStepPre(", "uint _hostStepId;").Contains("WorldObjectBridge.Applying"), "host replica of Player 2's object change never runs a second step");
        var wp = WalletPolicy.Writers.First(w => w.Type == "Mission_Item" && w.Method == "MissionComplete1");
        Expect(wp.Policy == MoneyPolicy.Exclude, "client copy of mission pay excluded (host pays once)");
        var xp = Src("Plugin", "SharedXpSync.cs");
        Expect(xp.Contains("\"Mission_Item.MissionComplete1\", XpSource.Mission") && xp.Contains("Revert(ps, amount);"), "mission XP on Player 2 taken back and granted once by the host ledger");
        var drain = Between(ms, "void DrainAnnounce()", "// ---------------------------------------------------------------- per frame");
        Expect(!drain.Contains("_setMoney") && !drain.Contains("_complete(") && !drain.Contains("_setMissionsDone"), "popup grants nothing");
    }

    static void LevelUpOnce()
    {
        // order A: drift correction first (local level back to 7), then the new shared revision with 8
        Expect(NotifyRules.LevelUp(false, true, 7, 8), "A: presented once from the last shared level");
        // order B: the new revision (8) arrives while the provisional local level is already 8 -> still presented (last shared = 7)
        Expect(NotifyRules.LevelUp(false, true, 7, 8), "B: same rule input (shared, not live), presented once");
        Expect(!NotifyRules.LevelUp(false, false, 8, 8), "drift correction of the same revision afterwards: nothing");
        var xp = Src("Plugin", "SharedXpSync.cs");
        var undo = Between(xp, "void UndoLocalLevelUp(", "void Give(");
        Expect(undo.Contains("src.Stop()") && undo.Contains("_setGmFlag(gm, false)") && undo.Contains("now <= _preLvl"), "provisional local level-up: sound stopped, popup flag restored");
        Expect(Between(xp, "void Captured(", "void Revert(").Contains("Revert(ps, amount);\n            UndoLocalLevelUp(ps, where);"), "only on Player 2's taken-back XP");
        Expect(Between(xp, "static void Pre(", "static void Post(").Contains("if (!i._host"), "level snapshot on Player 2 only (host level-ups are real)");
        var pss = Src("Plugin", "PersonalSaveSync.cs");
        Expect(pss.Contains("if (!drift) { if (levelUp) PresentLevelUp(gm, _appliedLvl, sp.Xp.Lvl);"), "presented also when the live level already matches");
    }

    static void CameraVsSweep()
    {
        var spot = Method("SecurityCamera", "SpotCamera");
        foreach (var f in new[] { "rot1", "rotatingTowards", "addTime", "isDisabled", "disabledPerma", "reenable" }) Expect(!Stores(spot, f), "SpotCamera never writes sweep / disable field " + f);
        var oe = Method("SecurityCamera", "OnEnable");
        Expect(Loads(oe, "isDisabled") && Loads(oe, "discovered_camera_prefs") && Calls(oe, "SecurityCamera", "SpotCamera"), "original re-spot from the key only for an enabled camera");
        var kd = Src("Plugin", "KnowledgeSync.Discovery.cs");
        Expect(kd.Contains("_camPref(o) == e.Key && !_camDisabled(o)") && kd.Contains("cams.Contains(k) && !_camDisabled(o)"), "applies skip disabled cameras (light stays off)");
        var sw = Src("Plugin", "CameraSweepSync.cs");
        Expect(!sw.Contains("\"SpotCamera\"") && !sw.Contains("\"spotted\"") && !sw.Contains("\"discovered_camera_prefs\"") && !kd.Contains("_setRot1") && !kd.Contains("localRotation"), "sweep and discovery never touch each other's fields");
    }

    // ------------------------------------------------------------------ helpers




    static bool Equal(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
    static bool Stores(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == field); }
    static bool Loads(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Ldflda) && ((FieldReference)i.Operand).Name == field); }
    static bool Calls(MethodDefinition m, string type, string name)
    {
        return m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference
            && ((MethodReference)i.Operand).Name == name && (((MethodReference)i.Operand).DeclaringType.Name == type || ((MethodReference)i.Operand).DeclaringType.FullName == type));
    }
    static MethodDefinition Method(string type, string name) { return Method(type, null, name); }
    static MethodDefinition Method(string type, string nested, string name)
    {
        if (_game == null)
        {
            Expect(_managed != null && File.Exists(Path.Combine(_managed, "Assembly-CSharp.dll")), "game Managed folder required (first argument)");
            var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(_managed);
            _game = AssemblyDefinition.ReadAssembly(Path.Combine(_managed, "Assembly-CSharp.dll"), new ReaderParameters { AssemblyResolver = res });
        }
        var t = _game.MainModule.GetTypes().FirstOrDefault(x => x.FullName == type);
        Expect(t != null, "original type " + type);
        if (nested != null) { t = t.NestedTypes.FirstOrDefault(x => x.Name == nested); Expect(t != null, "original nested type " + type + "/" + nested); }
        var m = t.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        Expect(m != null, "original method " + type + "." + name);
        return m;
    }
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); if (i < 0) throw new Exception("missing: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); if (j < 0) throw new Exception("missing end: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        if (Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "src"))) return Directory.GetCurrentDirectory();
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
