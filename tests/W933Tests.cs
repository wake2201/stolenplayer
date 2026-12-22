// W9.3.3 offline tests: per reported defect - real Shared code (rules, codecs, host decisions), source glue of the Unity side,
// and original-IL facts read from the installed Assembly-CSharp with Mono.Cecil (first argument = the game's Managed folder).
// They prove rules / codecs / wiring / original facts only: gameplay is PENDING MANUAL TWO-PC QA (TESTING.md section 70).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W933Tests
{
    static int _passed, _failed;
    static string _managed; static AssemblyDefinition _game;
    const int Madison = 99;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 original IL: AI.DogSmellMeat(Dog_Meat) is the dog's claim (meat_object, eat_meat, feed-dog Mission_Complete); only caller Dog_Meat.DetectedDogs", OriginalDogIl);
        Run("02 item ops: Place = settled item without inventory change, Consume removes, one winner between pickup / dog, ops 5..6 on the wire only", PlaceConsumeRules);
        Run("03 meat glue: rest -> RegisterThrown (host in place + HostDropMark, client Place proposal), Gone after the commit, copies not pickable, dog claim hook", MeatGlue);
        Run("04 original IL: Mission_Complete counts current_number to required_number_complete, MissionComplete1 rewards once, Accept_Job key, LoadAll star", OriginalMissionIl);
        Run("05 mission book: accept once, steps of both players add up, same target once, reward once, rollback, codec, 51 missions fit", MissionBookCase);
        Run("06 mission glue: original step deferred on Player 2, host counts once + pays once, stars via LoadAll, listed tasks untouched, mission objects usable", MissionGlue);
        Run("07 original IL: DiscoverHabit hours + _spot + spottedPeople, bulk discoveries, BuyTipp price gate + deduction + keys + habit learning", OriginalKnowledgeIl);
        Run("08 routines + RobTips rules: OR merge, spot once, bounded buckets, tip once at the original price from the shared cash, codecs, HostTxn policy", KnowledgeRules);
        Run("09 routines + RobTips glue: original hooks, host merge + charge once, client request before any purchase, original BuyTipp after the commit", KnowledgeGlue);
        Run("10 original IL: PolicemanAI arrival step (Remove, Destroy, DriveAway); taser branch writes taze fields before GetTazed", OriginalPoliceIl);
        Run("11 police cleanup: stale officers never enter the taser branch, incident officers removed at the arrest (W10), guards untouched", PoliceRetire);
        Run("12 name tag + minimap: rendering camera (drone), arrow from the original NPC item on the synced pose (foot + vehicle), slot colours P1 #EC4899 / P2 #FF4C4C", LabelsGlue);
        Run("13 death penalty audit: one original money write (hardcore reason 6), shared penalty 5 % / 10 % of cash + bank from the cash once per episode", PenaltyAudit);
        Run("14 prologue: index 0 kept, F10 explains host-only", PrologueHostOnly);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3.3 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3.3 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ 1-3 Dog Meat
    static void OriginalDogIl()
    {
        var smell = Method("AI", "DogSmellMeat");
        Expect(smell.Parameters.Count == 1 && smell.Parameters[0].ParameterType.Name == "Dog_Meat", "DogSmellMeat(Dog_Meat)");
        Expect(Stores(smell, "meat_object") && Stores(smell, "eat_meat"), "the dog takes the meat (meat_object, eat_meat)");
        Expect(Calls(smell, "Mission_Item", "Mission_Complete"), "feed-dog mission step on the smelling dog");
        int callers = 0;
        foreach (var t in _game.MainModule.GetTypes()) foreach (var m in t.Methods) if (m.HasBody && Calls(m, "AI", "DogSmellMeat")) { callers++; Expect(t.Name == "Dog_Meat" && m.Name == "DetectedDogs", "unexpected caller " + t.Name + "." + m.Name); }
        Expect(callers == 1, "exactly one caller (Dog_Meat.DetectedDogs), found " + callers);
        Expect(Calls(Method("PlayerScript", "<Attack>d__703", "MoveNext"), "UnityEngine.Object", "Instantiate"), "the throw instantiates the original prefab");
    }

    static void PlaceConsumeRules()
    {
        var wh = new WorldHost(7);
        wh.SetPlayerRegion(1, Madison, 0); wh.SetPlayerRegion(2, Madison, 0);
        wh.ItemTxnHook = (s, t) => ProposalCode.Accepted;
        string why;
        var place = new ItemTxnRequest { Op = ItemOp.Place, Txn = 0x80000001u, ItemId = 42, Region = Madison, Pos = new Vec3(1, 2, 3), Rot = Quat16.From(0, 0, 0, 1) };
        ItemTxnRequest back; Expect(ItemTxnRequest.TryParse(place.Encode(), out back) && back.Op == ItemOp.Place && back.Txn == 0x80000001u, "Place round trip");
        var bad = place.Encode(); bad[0] = 7; Expect(!ItemTxnRequest.TryParse(bad, out back), "op 7 refused");
        Expect(wh.ItemTransaction(2, place, 1, out why) == ProposalCode.Accepted, "P2 places its resting meat");
        var l = wh.Items.InRegion(Madison);
        Expect(l.Count == 1 && l[0].Settled && l[0].Origin == 2 && l[0].OriginTxn == 0x80000001u && l[0].Sim == 2, "placed item is settled at the reported pose, origin P2");
        uint id = l[0].Id;
        Expect(wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Place, ItemId = 42, Region = 97, Pos = new Vec3(0, 0, 0), Rot = Quat16.From(0, 0, 0, 1) }, 1, out why) == ProposalCode.NotAuthorized, "place only in the own region");
        // dog first, then a pickup: the pickup loses
        Expect(wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Consume, WorldId = id, Region = Madison, ItemId = 42 }, 2, out why) == ProposalCode.Accepted, "P1's dog claims it");
        Expect(wh.ItemTransaction(2, new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = id, Region = Madison, ItemId = 42 }, 2, out why) == ProposalCode.Stale, "pickup after the dog claim refused");
        Expect(wh.Items.InRegion(Madison).Count == 0 && wh.Items.Consumed == 1 && wh.Items.Placed == 1, "registry empty, counters");
        // pickup first, then a dog: the dog loses; two pieces stay independent
        wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Place, ItemId = 42, Region = Madison, Pos = new Vec3(5, 0, 5), Rot = Quat16.From(0, 0, 0, 1) }, 3, out why);
        wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Place, ItemId = 42, Region = Madison, Pos = new Vec3(6, 0, 5), Rot = Quat16.From(0, 0, 0, 1) }, 3, out why);
        var two = wh.Items.InRegion(Madison); Expect(two.Count == 2 && two[0].Id != two[1].Id, "two pieces, two ids");
        Expect(wh.ItemTransaction(2, new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = two[0].Id, Region = Madison, ItemId = 42 }, 4, out why) == ProposalCode.Accepted, "P2 picks up piece 1");
        Expect(wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = two[0].Id, Region = Madison, ItemId = 42 }, 4, out why) == ProposalCode.Stale, "P1 simultaneous pickup of piece 1 loses");
        Expect(wh.ItemTransaction(2, new ItemTxnRequest { Op = ItemOp.Consume, WorldId = two[0].Id, Region = Madison, ItemId = 42 }, 4, out why) == ProposalCode.Stale, "a dog after the pickup loses");
        Expect(wh.Items.InRegion(Madison).Count == 1 && wh.Items.InRegion(Madison)[0].Id == two[1].Id, "piece 2 untouched");
    }

    static void MeatGlue()
    {
        var wis = Src("Plugin", "WorldItemSync.cs"); var ts = Src("Plugin", "ThrowSync.cs");
        var reg = Between(wis, "internal bool RegisterThrown(", "static bool DogSmellPrefix(");
        Expect(reg.Contains("ItemOp.Place") && reg.Contains("HostDropMark") && reg.Contains("_world.Host.ItemTransaction") && reg.Contains("SendProposal") && reg.Contains("0x80000000u"), "host commits in place (drop mark), client proposes Place with a nonce outside the record txn range");
        Expect(reg.Contains("MeatShowable(itemId)") && wis.Contains("_itemDrop(it) as GameObject != null"), "only the original meat item with a drop_object");
        var hook = Between(wis, "case ItemOp.Place:", "case ItemOp.Convert:");
        Expect(hook.Contains("MeatShowable(t.ItemId)") && hook.Contains("case ItemOp.Consume:") && hook.Contains("Stale"), "host validates Place / Consume");
        Expect(!hook.Contains("HostP2ItemTxn"), "Place / Consume never change the Player-2 record");
        Expect(wis.Contains("AccessTools.Method(aiT, \"DogSmellMeat\", new[] { meatT })") && wis.Contains("\"DogSmellPrefix\""), "dog claim hook on the original AI.DogSmellMeat");
        var dog = Between(wis, "bool AllowDogMeat(", "void ApplyThrow(");
        Expect(dog.Contains("_eatOk.Contains(go)") && dog.Contains("ItemOp.Consume") && dog.Contains("Unbind(wid, false)") && dog.Contains("return false;"), "dog waits for / takes the claim, keeps the original object it eats");
        Expect(wis.Contains("if (ThrowSync.IsCopy(pick.gameObject)) return false;"), "in-flight copies are not pickable (no WLOOT refusal)");
        Expect(wis.Contains("if (t.Op == ItemOp.Place || t.Op == ItemOp.Consume) { ApplyThrow(t, why); return; }"), "client acknowledgments bypass the record path");
        Expect(wis.Contains("(_txn.Op == ItemOp.Drop || _txn.Op == ItemOp.Place) && it.Origin == _me"), "own pending Place not spawned twice");
        Expect(ts.Contains("WorldItemSync.ThrownRegistered = OnRegistered;") && ts.Contains("if (o.Rested) { TryRegister(o, now); continue; }"), "owner registers at rest");
        var on = Between(ts, "static void OnRegistered(", "internal static bool IsCopy(");
        Expect(on.Contains("ThrowOp.Gone") && on.Contains("o.Shared = true") && !on.Contains("_own.Remove"), "copy removed on the other PC after the commit, no removal while enumerating");
    }

    // ------------------------------------------------------------------ 4-6 shared residence missions + stars
    static void OriginalMissionIl()
    {
        var step = Method("Mission_Item", "Mission_Complete");
        Expect(Loads(step, "current_number") && Stores(step, "current_number") && Loads(step, "required_number_complete") && Calls(step, "Mission_Item", "MissionComplete1"), "step: current_number++ and MissionComplete1 at required_number_complete");
        Expect(Loads(step, "diamondMarker") && Calls(step, "SPrefs", "GetInt"), "step gated by the mission key, marker destroyed");
        var done = Method("Mission_Item", "MissionComplete1");
        Expect(Calls(done, "GameManager", "PlayMissionComplete") && Loads(done, "mission_pay") && Stores(done, "display_as_complete") && Calls(done, "SPrefs", "SetInt"), "reward: missionsCompleted, pay, display, key 2");
        Expect(Stores(Method("GameManager", "PlayMissionComplete"), "missionsCompleted"), "PlayMissionComplete counts missionsCompleted");
        var acc = Method("Mission_UI_Object", "Accept_Job");
        Expect(Calls(acc, "SPrefs", "SetInt") && Loads(acc, "Job_Int") && Loads(acc, "Residence_Script"), "Accept_Job writes the key of Residence_Script / Job_Int");
        Expect(GameType("Mission_Item").Methods.Any(m => m.Name == "LoadAll" && m.Parameters.Count == 0 && m.ReturnType.Name == "IEnumerator"), "LoadAll() coroutine (stars)");
        var load = GameType("Mission_Item").NestedTypes.First(t => t.Name.StartsWith("<LoadAll>")).Methods.First(m => m.Name == "MoveNext");
        Expect(Loads(load, "spawn_marker") && Stores(load, "diamondMarker") && Calls(load, "GameObject", "FindGameObjectWithTag"), "LoadAll spawns the DiamondMarker clone once (diamondMarker)");
        Expect(GameType("Mission_Inventory").Fields.Any(f => f.Name == "current_number") && GameType("Inventory").Fields.Any(f => f.Name == "missionsCompleted"), "fields");
    }

    static void MissionBookCase()
    {
        var acc = new MissionOpRequest { Op = MissionOp.Accept, House = 102, Mission = 1, Region = Madison, Nonce = 7 };
        MissionOpRequest r; Expect(MissionOpRequest.TryParse(acc.ToBytes(), out r) && r.Key == "102_mission_1" && r.Nonce == 7, "accept round trip");
        var st = new MissionOpRequest { Op = MissionOp.Step, House = 402, Mission = 0, Region = Madison, Step = 0, Nonce = 1 };
        Expect(!MissionOpRequest.TryParse(st.ToBytes(), out r), "step without id refused");
        var bad = acc.ToBytes(); bad[1] = 9; Expect(!MissionOpRequest.TryParse(bad, out r), "unknown op refused");
        Expect(!MissionOpRequest.TryParse(new byte[5], out r), "short refused");
        string why;
        Expect(MissionBookRules.Accept(0, 5, 3, out why) == ProposalCode.Accepted, "fresh accept");
        Expect(MissionBookRules.Accept(1, 5, 3, out why) == ProposalCode.Stale && MissionBookRules.Accept(2, 5, 3, out why) == ProposalCode.Stale, "accepted / done -> Stale");
        Expect(MissionBookRules.Accept(0, 2, 3, out why) == ProposalCode.NotAuthorized, "level gate");
        // 102_mission_1 "Smash a few things" count 3: P1 + P2 steps add up, the same target never twice, reward once
        var e = new MissionEntry { House = 102, Mission = 1, Key = 1 };
        uint a = MissionBookRules.StepId(102, 1, "MainScene:A/vase"), b = MissionBookRules.StepId(102, 1, "MainScene:A/tv"), c = MissionBookRules.StepId(102, 1, "MainScene:A/pc");
        Expect(a != b && b != c && MissionBookRules.StepId(102, 1, "x") != MissionBookRules.StepId(102, 0, "x"), "step ids differ per target / mission");
        Expect(MissionBookRules.Step(e, 3, a, out why) == MissionStepResult.Counted && e.Count == 1, "P1 step 1");
        Expect(MissionBookRules.Step(e, 3, a, out why) == MissionStepResult.Duplicate && e.Count == 1, "same target again (P2) -> duplicate");
        Expect(MissionBookRules.Step(e, 3, b, out why) == MissionStepResult.Counted && e.Count == 2, "P2 step 2");
        Expect(MissionBookRules.Step(e, 3, c, out why) == MissionStepResult.Completed && e.Key == 2 && e.Count == 3, "step 3 completes once");
        Expect(MissionBookRules.Step(e, 3, MissionBookRules.StepId(102, 1, "d"), out why) == MissionStepResult.Refused, "after completion refused (no second reward)");
        Expect(MissionBookRules.Code(MissionStepResult.Duplicate) == ProposalCode.Unchanged && MissionBookRules.Code(MissionStepResult.Refused) == ProposalCode.Stale, "codes");
        var one = new MissionEntry { House = 207, Mission = 0, Key = 1 };
        Expect(MissionBookRules.Step(one, 0, 5, out why) == MissionStepResult.Completed && one.Key == 2, "single-step mission (feed dog) completes at once");
        var na = new MissionEntry { House = 1, Mission = 0, Key = 0 };
        Expect(MissionBookRules.Step(na, 2, 5, out why) == MissionStepResult.Refused, "not accepted refused");
        // host checkpoint reload: key 1 -> 0 forgets the steps (a fresh accept starts at 0 like the unsaved current_number)
        var ck = new MissionEntry { House = 3, Mission = 0, Key = 1, Count = 2 }; ck.Steps.Add(1); ck.Steps.Add(2);
        MissionBookRules.Follow(ck, 0); Expect(ck.Key == 0 && ck.Count == 0 && ck.Steps.Count == 0, "rollback clears");
        // codec
        var book = new MissionBook { MissionsCompleted = 12 }; book.Entries.Add(e.Clone()); book.Get(207, 0).Key = 1; book.Get(110, 0).Key = 2; book.Get(402, 0).Key = 1; book.Get(402, 0).Count = 1; book.Get(402, 0).Steps.Add(9);
        MissionBook back; Expect(MissionBook.TryParse(book.ToBytes(), out back) && back.MissionsCompleted == 12 && back.Find(102, 1).Key == 2 && back.Find(102, 1).Steps.Count == 1 && back.Find(102, 1).Steps[0] == e.Steps[e.Steps.Count - 1] && back.Find(110, 0).Steps.Count == 0 && back.Find(402, 0).Steps[0] == 9 && back.Find(402, 0).Count == 1 && back.Find(207, 0).Key == 1, "book round trip (W9.3.4: a done mission keeps only its completing id)");
        var full = new MissionBook(); for (int h = 0; h < 51; h++) { var x = full.Get(100 + h, h % 3); x.Key = 1; for (int k = 0; k < MissionBook.MaxSteps; k++) x.Steps.Add((uint)(k + 1)); }
        Expect(full.ToBytes().Length <= 1024 && MissionBook.TryParse(full.ToBytes(), out back) && back.Entries.Count == 51, "51 accepted missions with 8 ids each stay under the 1024 B registry limit");
        var mix = new MissionBook(); for (int h = 0; h < 51; h++) { var x = mix.Get(100 + h, 0); x.Key = h < 16 ? 1 : 2; for (int k = 0; k < MissionBook.MaxSteps; k++) x.Steps.Add((uint)(k + 1)); }
        Expect(MissionBook.TryParse(mix.ToBytes(), out back) && back.Find(100, 0).Steps.Count == 8 && back.Find(150, 0).Steps.Count == 1 && back.Find(150, 0).Steps[0] == 8, "W9.3.4: done missions carry only their completing id, 16 accepted keep all of theirs");
        var trunc = book.ToBytes(); Array.Resize(ref trunc, trunc.Length - 1); Expect(!MissionBook.TryParse(trunc, out back), "truncated refused");
        Expect(MissionBookRules.ShowStars(0, 1) && !MissionBookRules.ShowStars(1, 1) && MissionBookRules.PresentDone(1, 2) && MissionBookRules.RemoveStars(1, 0), "client presentation rules");
        // router + host dispatch: only Player 2 speaking for itself
        var wh = new WorldHost(3); ProposalCode seen = ProposalCode.Invalid;
        wh.W933Hook = (s, p) => { seen = ProposalCode.Accepted; return ProposalCode.Accepted; };
        Expect(WorldKeys.IsW933(WorldKeys.MissionStep) && WorldKeys.IsW933(WorldKeys.MissionBookKey) && WorldKeys.IsW9(WorldKeys.MissionBookKey) && !WorldKeys.IsW933("w9xp"), "key families");
    }

    static void MissionGlue()
    {
        var ms = Src("Plugin", "MissionSync.cs");
        Expect(ms.Contains("AccessTools.Method(_miT, \"Mission_Complete\", Type.EmptyTypes)") && ms.Contains("\"StepPrefix\"") && ms.Contains("\"StepPostfix\""), "step hook on the original Mission_Complete");
        Expect(ms.Contains("AccessTools.Method(ui, \"Accept_Job\", Type.EmptyTypes)") && ms.Contains("\"AcceptPostfix\""), "accept hook on the original Accept_Job");
        Expect(ms.Contains("if (Listed(house, mission)) return true;"), "listed story tasks keep W6B.3");
        Expect(ms.Contains("GameObject.FindGameObjectsWithTag(\"Residence_Script\")") && !ms.Contains("102_mission"), "catalog from the original residences, nothing hard-coded");
        var pre = Between(ms, "bool HostStepPre(", "void HostStepPost(");
        Expect(pre.Contains("e.Steps.Contains(step)") && pre.Contains("WorldObjectBridge.Applying") && pre.Contains("return false;"), "host: no second count of a Player-2 step, replica applies never count");
        var hc = Between(ms, "void HostComplete(", "bool Publish(");
        Expect(hc.Contains("_setInt(m.Pref, 2)") && hc.Contains("_setMoney(ps, before + pay)") && hc.Contains("_setMissionsDone(inv, _missionsDone(inv) + 1)") && hc.Contains("AdvanceIfStage") && !hc.Contains("XP"), "host completion once: key, shared cash, missionsCompleted, story; XP stays the actor's");
        var cs = Between(ms, "bool ClientStep(", "void ClientAccept(");
        Expect(cs.Contains("WorldKeys.MissionStep") && cs.Contains("return false;") && !cs.Contains("_complete("), "client: original deferred until the host counted it");
        var ro = Between(ms, "void RunOriginal(", "static void PresentStep(");
        Expect(ro.Contains("_resume = true; _resumePrime = prime;") && ro.Contains("_complete(p.Mi)") && ro.Contains("finally { _resume = false;"), "original step after the commit with the shared count");
        Expect(ms.Contains("var it = _loadAll.Invoke(o, null) as IEnumerator;") && ms.Contains("_miMarker(o) != null) continue;"), "stars via the original LoadAll, never twice");
        Expect(Src("Plugin", "WorldObjectSync.cs").Contains("if (MissionSync.Active && _b.MissionObject(kind, c)) return false;"), "Player 2 may use mission windows / breakables");
        var mo = Between(Src("Plugin", "WorldObjectBridge.cs"), "public bool MissionObject(", "// 0.1.3: a practice object");
        Expect(mo.Contains("!_lwTut(c)") && !mo.Contains("Lockpick"), "tutorial windows and story locks stay blocked");
        var wt = Src("Shared", "WorldTime.cs");
        Expect(wt.Contains("WorldKeys.IsW933(p.Key)") && wt.Contains("if (p.ScopeArg != senderSlot || senderSlot != 2) code = ProposalCode.NotAuthorized;"), "host dispatch: only Player 2 for itself");
        Expect(wt.IndexOf("WorldKeys.IsW933(p.Key)", StringComparison.Ordinal) < wt.IndexOf("WorldKeys.IsW9(p.Key)", StringComparison.Ordinal), "w93 before the w9 family");
        Expect(Src("Shared", "Wallet.cs").Contains("new MoneyWriter(\"Mission_Item\", \"MissionComplete1\", MoneyPolicy.Exclude"), "client reward money stays excluded (host pays once)");
        Expect(Src("Plugin", "Plugin.cs").Contains("_missions = new MissionSync(node, log, _world)") && Src("Plugin", "Plugin.cs").Contains("_missions.Update()"), "wired");
    }

    // ------------------------------------------------------------------ 7-9 routines + RobTips
    static void OriginalKnowledgeIl()
    {
        var dh = Method("AI", "DiscoverHabit");
        Expect(Stores(dh, "spottedPeople") && Calls(dh, "SPrefs", "SetInt") && Loads(dh, "prefsHabitName") && Loads(dh, "discoveredHabits"), "DiscoverHabit: hours + _spot keys, spottedPeople once");
        Expect(Loads(Method("AI", "DiscoverAllHabits"), "discoveredHabits") && Loads(Method("AI", "DiscoverWhenNotHome"), "discoveredHabits"), "bulk discoveries write the same array");
        var buy = Method("BuyTip", "BuyTipp");
        Expect(Loads(buy, "moneyAm") && Stores(buy, "moneyAm") && Loads(buy, "price") && Calls(buy, "SPrefs", "SetInt") && Calls(buy, "BuyTip", "CheckTip") && Loads(buy, "unlock_cameras") && Calls(buy, "BuyTip", "HabitsLearnIE"), "BuyTipp: price gate, deduction, TipPref, cameras, habit learning");
        Expect(GameType("BuyTip").Fields.Any(f => f.Name == "TipPref") && GameType("BuyTip").Fields.Any(f => f.Name == "price"), "fields");
    }

    static void KnowledgeRules()
    {
        uint a = 0x7u, b = 0x30u | HabitEntry.SpotBit;
        Expect(HabitEntry.Merge(a, b) == (0x37u | HabitEntry.SpotBit) && HabitEntry.Adds(a, b) && !HabitEntry.Adds(HabitEntry.Merge(a, b), a), "OR merge, nothing removed, nothing re-reported");
        Expect(HabitEntry.Merge(0, 0x7F000000u) == 0, "bits 24..30 ignored");
        Expect(!HabitEntry.ValidName("") && !HabitEntry.ValidName(new string('x', 49)) && HabitEntry.ValidName("Tenant_103"), "names");
        var list = new List<HabitEntry> { new HabitEntry { Name = "Tenant_103", Mask = 0x00FF00u | HabitEntry.SpotBit }, new HabitEntry { Name = "Dog_207", Mask = 1 } };
        List<HabitEntry> back; Expect(HabitBook.TryDecode(HabitBook.Encode(list), out back) && back.Count == 2 && back[0].Name == "Tenant_103" && back[0].Spot && back[1].Mask == 1, "bucket round trip");
        var big = new List<HabitEntry>(); for (int i = 0; i < 200; i++) big.Add(new HabitEntry { Name = "Resident_" + i + "_xxxxxxxxxxxx", Mask = 0xFFFFFFu });
        Expect(HabitBook.Encode(big).Length <= 1024, "bucket under the registry limit");
        HabitEntry e; uint nonce;
        Expect(HabitBook.TryDecodeReport(HabitBook.EncodeReport(list[0], 77), out e, out nonce) && nonce == 77 && e.Name == "Tenant_103", "report round trip");
        var bad = HabitBook.EncodeReport(list[0], 1); bad[4] = 0x40; Expect(!HabitBook.TryDecodeReport(bad, out e, out nonce), "reserved bits refused");
        Expect(HabitBook.Key(HabitBook.Bucket("Tenant_103")).StartsWith("w93h") && HabitBook.Key(3) != WorldKeys.HabitReport, "bucket keys distinct from the report");
        // RobTips: once, original price, shared cash
        string why;
        Expect(TipBook.Decide(false, 500, 500, 600, out why) == ProposalCode.Accepted, "first purchase");
        Expect(TipBook.Decide(true, 500, 500, 600, out why) == ProposalCode.Stale, "second purchase (other player / simultaneous) refused - no double charge");
        Expect(TipBook.Decide(false, 500, 1, 600, out why) == ProposalCode.Invalid, "price not the original");
        Expect(TipBook.Decide(false, 500, 500, 499, out why) == ProposalCode.NotAuthorized, "shared cash too low");
        var tips = new HashSet<uint> { TipBook.Id("tip_103"), TipBook.Id("tip_207") }; HashSet<uint> tb;
        Expect(TipBook.TryDecode(TipBook.Encode(tips), out tb) && tb.SetEquals(tips) && TipBook.Encode(new HashSet<uint>(Enumerable.Range(1, 300).Select(x => (uint)x))).Length <= 1024, "tip book round trip, bounded");
        TipBuyRequest tr; Expect(TipBuyRequest.TryParse(new TipBuyRequest { Tip = 5, Price = 500, Nonce = 2 }.ToBytes(), out tr) && tr.Price == 500 && !TipBuyRequest.TryParse(new TipBuyRequest { Tip = 0, Price = 1 }.ToBytes(), out tr), "purchase codec");
        Expect(WalletPolicyOf("BuyTip.BuyTipp") == MoneyPolicy.HostTxn, "BuyTipp = host transaction (refused if its hook is missing)");
    }

    static void KnowledgeGlue()
    {
        var k = Src("Plugin", "KnowledgeSync.cs");
        Expect(k.Contains("AccessTools.Method(_aiT, \"DiscoverHabit\", new[] { typeof(int) })") && k.Contains("\"DiscoverAllHabits\"") && k.Contains("\"DiscoverWhenNotHome\"") && k.Contains("\"HabitPostfix\""), "routine hooks on the original discoveries");
        var hh = Between(k, "ProposalCode HostHabit(", "void Apply(");
        Expect(hh.Contains("_getInt(e.Name + \"_spot\") == 0") && hh.Contains("_setSpotted(inv, _spotted(inv) + 1)") && hh.Contains("HabitEntry.Merge"), "host: merge, spot reward only when the host key was 0");
        var ap = Between(k, "void Apply(", "_habitApplied++;");   // W10.6: Present (original notice for a teammate-found routine) follows Apply; Apply itself never runs the discovery
        Expect(ap.Contains("_setInt(name + \"_\" + h, 1)") && ap.Contains("a[h] = 1") && !ap.Contains("DiscoverHabit") && ap.Contains("_applying = true"), "apply: keys + loaded arrays, no original discovery (no anim / reward / story)");
        var ht = Between(k, "ProposalCode HostTip(", "ProposalCode Remember(");
        Expect(ht.Contains("TipBook.Decide(_getInt(pref) == 1 || _tips.Contains(r.Tip)") && ht.Contains("_setMoney(ps, before - _tipPrice(tip))") && ht.Contains("_answered.TryGetValue(r.Nonce"), "host charges once (replay answered from memory)");
        var cb = Between(k, "bool ClientBuy(", "ProposalCode HostTip(");
        Expect(cb.Contains("WorldKeys.TipBuy") && cb.Contains("return false;") && cb.Contains("_tips.Contains(id) || _getInt(pref) == 1"), "client: request first, never a local purchase, bought tips refused");
        var ro = Between(k, "void RunOriginalBuy(", "public void Update()");
        Expect(ro.Contains("_setMoney(ps, before + price)") && ro.Contains("finally { _resume = false; if (_money(ps) != before) _setMoney(ps, before); }"), "original BuyTipp after the commit, own deduction netted out");
        Expect(k.Contains("HostTxnHooks.Claim(\"BuyTip.BuyTipp\")") && k.Contains("Resources.FindObjectsOfTypeAll(_tipT)") && k.Contains("c.gameObject.scene.IsValid()"), "claim + scene pages only");
        var pl = Src("Plugin", "Plugin.cs");
        Expect(pl.IndexOf("_knowledge = new KnowledgeSync", StringComparison.Ordinal) < pl.IndexOf("_wallet = new WalletSync", StringComparison.Ordinal), "claimed before the wallet installs its policy");
    }

    // ------------------------------------------------------------------ 10-11 police
    static void OriginalPoliceIl()
    {
        var upd = Method("PolicemanAI", "Update");
        var ins = upd.Body.Instructions;
        int remove = -1, destroy = -1, drive = -1;
        for (int i = 0; i < ins.Count; i++)
        {
            var mr = ins[i].Operand as MethodReference; if (mr == null) continue;
            if (remove < 0 && mr.Name == "Remove" && mr.DeclaringType.Name.StartsWith("List")) remove = i;
            if (remove >= 0 && destroy < 0 && mr.Name == "Destroy") destroy = i;
            if (destroy >= 0 && drive < 0 && mr.Name == "DriveAway") drive = i;
        }
        Expect(remove > 0 && destroy > remove && drive > destroy, "arrival step: spawned_policemen.Remove, Destroy, CopCar.DriveAway");
        Expect(Loads(upd, "spawned_policemen") && Loads(upd, "backToCar") && Loads(upd, "goBackToCarPos"), "back-to-car branch");
        int taze = -1, fields = -1;
        for (int i = 0; i < ins.Count; i++)
        {
            if (fields < 0 && ins[i].OpCode == OpCodes.Stfld && ((FieldReference)ins[i].Operand).Name == "playTazedAnim") fields = i;
            var mr = ins[i].Operand as MethodReference; if (mr != null && mr.Name == "GetTazed") taze = i;
        }
        Expect(fields > 0 && taze > fields, "taser branch writes the player's taze fields before GetTazed (prefix on GetTazed alone is too late)");
        Expect(Loads(upd, "seesPlayerChase") && Loads(upd, "tryShooting"), "taser / shooting gated by seesPlayerChase / tryShooting");
    }

    static void PoliceRetire()
    {
        // W10 (intentional change): the W9.3.3 timed retirement (6 s out of sight / 30 s) is replaced by the immediate removal
        // of the caught player's incident at the arrest (src/Plugin/NerPolice.cs (W11; was PoliceIncidents.cs), W10Tests police cases).
        var g = Src("Plugin", "PursuitGuard.cs");
        Expect(!g.Contains("RetireStale") && !g.Contains("Destroy("), "no timed retirement left in the guard, nothing destroyed there");
        var p = Src("Plugin", "NerPolice.cs");
        Expect(p.Contains("cops.RemoveAt(k); UnityEngine.Object.Destroy(cop.gameObject);") && p.Contains("if (!Owned(cop)) continue;"), "incident officers unregistered and despawned at the arrest, others kept");
        var u = Between(g, "static void StaleUpdatePrefix(", "static bool TazePrefix(");
        Expect(u.Contains("_stale.ContainsKey") && u.Contains("_copSetSeesChase(__instance, false)") && u.Contains("_copSetTry(__instance, false)"), "stale officers never enter the taser branch");
        Expect(g.Contains("_h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), \"StaleUpdatePrefix\")))"), "Update prefix installed");
        Expect(Src("Plugin", "DeathSync.cs").Contains("if (cars != null) foreach (var c in cars) { var o = c as UnityEngine.Object; if (o != null) _dismissedCars.Add(o.GetInstanceID()); }"), "dismissed cars never count down a new chase");
    }

    // ------------------------------------------------------------------ 12-14 name tag, minimap, penalty audit, prologue
    static void LabelsGlue()
    {
        var l = Src("Plugin", "PlayerLabels.cs");
        var tag = Between(l, "public bool TryTag(", "void EnsureStyle(");
        // W11.4 (phase 7): RenderCamera takes the teammate's layer (CameraPick) - same assertion
        Expect(tag.Contains("var cam = RenderCamera(av != null ? av.gameObject.layer : 0);") && !tag.Contains("= Camera.main"), "name tag projects with the rendering camera, not Camera.main");
        var rc = Between(l, "internal Camera RenderCamera(int avatarLayer)", "Camera _lastCam;");
        Expect(rc.Contains("Camera.GetAllCameras(_camBuf)") && rc.Contains("CameraPick.World(c.targetTexture != null") && rc.Contains("c.depth > best.depth") && rc.Contains("!c.enabled"), "enabled on-screen camera with the highest depth (drone camera while flying), no allocation");
        var up = Between(l, "public void Update()", "string ReadLayout()");
        Expect(up.Contains("TryGetRemotePose(out pos, out yaw, out inVehicle)") && up.Contains("SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f))") && !up.Contains("SetParent(avatar"), "arrow follows the synced pose on foot, not the hidden avatar (W10.1 supersedes \"in vehicles\": hidden while seated, the car icon shows the player)");
        Expect(up.Contains("now - _poseLostAt > 1.0) DropBlip()") && up.Contains("SlotColor(_remoteSlot)"), "stale pose drops it; colour by the other player's slot");
        // W10 (intentional change): the W9.3.3 template search (with its fallback to any icon) is replaced by the verified
        // original resident arrow sprite GameManager.newNPCicon at the original size - W10Tests 01-02 cover it.
        Expect(up.Contains("_gmNpcIcon(gm) as Sprite") && !l.Contains("object FindTemplate()"), "original NPC arrow sprite only, no template fallback");
        Expect(PlayerLabelsColor(0xEC, 0x48, 0x99, l, "P1Color") && PlayerLabelsColor(0xFF, 0x4C, 0x4C, l, "P2Color"), "P1 #EC4899, P2 #FF4C4C");
        var ps = Src("Plugin", "PlayerSync.cs");
        var pose = Between(ps, "internal bool TryGetRemotePose(", "internal bool TryGetAvatarHead(");
        Expect(pose.Contains("_remoteSceneHash != _sceneHash") && pose.Contains("Now - _lastRecvAt > 3.0") && pose.Contains("yaw = s.Yaw"), "same scene, fresh data only");
    }
    static bool PlayerLabelsColor(int r, int g, int b, string src, string name)
    {
        var line = Between(src, "public static readonly Color P1Color", ";");
        var want = name == "P1Color" ? "new Color(0x" + r.ToString("X2") + " / 255f, 0x" + g.ToString("X2") + " / 255f, 0x" + b.ToString("X2") + " / 255f, 1f)" : "P2Color = new Color(1f, 0x" + g.ToString("X2") + " / 255f, 0x" + b.ToString("X2") + " / 255f, 1f)";
        return line.Contains(want);
    }

    static void PenaltyAudit()
    {
        // original: GotCaught changes moneyAm only in the hardcore reason-6 branch (no screen); every other capture: no money change
        var gc = Method("GameManager", "GotCaught"); var ins = gc.Body.Instructions; int stores = 0;
        foreach (var i in ins) if (i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "moneyAm") stores++;
        Expect(stores == 1, "one original money write in GotCaught (hardcore reason 6), found " + stores);
        // shared penalty: base cash + bank, 5 % with a heart, 10 % without, only cash, capped, exactly once (W9 ledger)
        int due;
        Expect(LifeRules.PenaltyPct(1) == 5 && LifeRules.PenaltyPct(0) == 10, "5 % / 10 %");
        Expect(LifeRules.CashPenalty(1000, 1000, 5, out due) == 100 && due == 100, "5 % of cash + bank from the cash");
        Expect(LifeRules.CashPenalty(50, 1000, 10, out due) == 50 && due == 105, "capped at the cash, bank untouched");
        var d = Src("Plugin", "DeathSync.cs");
        Expect(d.Contains("LifeSync.OnLocalDeath(reason, _epLoc);   // W9: one penalty transaction per episode"), "one death transaction per episode (duplicate GotCaught calls return before it)");
        Expect(Between(d, "void OnCaughtBegin(", "LifeSync.OnLocalDeath").Contains("if (!_ep.Begin(reason, already))"), "duplicate calls of one episode never charge again");
        Expect(Src("Shared", "Wallet.cs").Contains("new MoneyWriter(\"GameManager\", \"GotCaught\", MoneyPolicy.Count"), "Player 2's original hardcore loss counted once (no second wallet path)");
    }

    static void PrologueHostOnly()
    {
        var m = Src("Plugin", "MultiplayerMenu.Dev.cs");
        Expect(m.Contains("selLaunch != null && selLaunch.Intro") && m.Contains("IntroHostOnlyNote"), "F10 explains the host-only prologue when index 0 is selected");
        Expect(Between(m, "internal const string IntroHostOnlyNote", ";").Contains("HOST ONLY"), "English, explicit");
        Expect(StoryLaunch.For(0) != null && StoryLaunch.For(0).Intro, "index 0 = original intro launch kept");
    }

    // ------------------------------------------------------------------ helpers
    static MoneyPolicy WalletPolicyOf(string tm) { foreach (var w in WalletPolicy.Writers) if (w.Type + "." + w.Method == tm) return w.Policy; throw new Exception("no writer " + tm); }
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
    static TypeDefinition GameType(string fullName) { Method("PlayerScript", "Update"); var t = _game.MainModule.GetTypes().FirstOrDefault(x => x.FullName == fullName); Expect(t != null, "original type " + fullName); return t; }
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
