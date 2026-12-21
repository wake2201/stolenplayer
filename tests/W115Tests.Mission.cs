// W11.5 stage 3: shared mission items and the drone. Evidence (0.1.1 run): host "WLOOT Player-1 pickup of 'flyby drone
// pickup' (5C2237B0, item 89) not shared (StoryPick): original local pickup; Player 2 cannot pick it", client "WLOOT
// Player-2 pickup of 'flyby drone pickup' (5C2237B0) refused: excluded: StoryPick". Audit of every host scene catalog
// (story-flagged, not heavy, not car placement): flyby drone pickup (MadisonSt + MainScene, item 89, StoryPick + story_name),
// ConfLaptop (Hillville, 229, StoryPick + DestroyIfPicked), skyeye pickup (Warehouse, 185, story_name only).
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W115Tests
{
    static partial void RegisterMissionItems()
    {
        Run("M3.01 original: <PickingItem> advances the story only for advance_story_if_picked && current story_description == story_name; a drone item calls DronePickedUp, which assigns only when no drone is assigned", MissionIl);
        Run("M3.02 classification: flyby drone / ConfLaptop / skyeye are shared mission items (0.1.1: excluded by StoryPick / StoryName); heavy, car-placement and non-story drones stay excluded", MissionClassify);
        Run("M3.03 story condition evaluated on the host campaign: only the pickup's own stage advances, never another stage, never without StoryPick", MissionStory);
        Run("M3.04 personal equipment: only drone item types are owed to the other player, never stacked; the laptop is never duplicated", MissionEquipment);
        Run("M3.05 Player 2 picks the drone: one accepted transaction; retransmission Unchanged, Player 1's later pickup / a second request finds it taken", MissionTxn);
        Run("M3.06 Player 1 picks the drone: one durable grant for Player 2, claimed exactly once (retransmission, replay, unknown / wrong grant, reconnect, reload)", MissionGrants);
        Run("M3.07 a grant claim never lists a world object as taken (GrantNamespace != MainScene), codec bounds", MissionGrantWire);
    }

    static void MissionIl()
    {
        var t = T("Pickupable").NestedTypes.First(n => n.Name.StartsWith("<PickingItem>"));
        var il = t.Methods.First(m => m.Name == "MoveNext").Body.Instructions.ToList();
        int adv = il.FindIndex(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "advance_story_if_picked");
        Expect(adv > 0, "advance_story_if_picked read");
        var window = il.Skip(adv).Take(20).ToList();
        Expect(window.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "story_description")
            && window.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "story_name")
            && window.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "AdvanceStory"), "story_description == story_name -> AdvanceStory (MissionItems.AdvancesStory)");
        Expect(Calls(il, "DroneManager::DronePickedUp"), "drone pickup equips through DronePickedUp");
        var dp = Il("DroneManager", "DronePickedUp");
        Expect(dp.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "assigned_drone_script") && Calls(dp, "DroneManager::AssignDrone"), "assigns only when assigned_drone_script == null");
        var story = Il("Pickupable", "WasPlacedInCar");
        Expect(story.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "story_name"), "story_name is otherwise only read by WasPlacedInCar (StoryCar path, still excluded)");
    }

    static LootEntry Flyby() { return new LootEntry { Hash = 0x5C2237B0, Name = "flyby drone pickup", ItemId = 89, Flags = LootFlags.StoryPick | LootFlags.StoryName, Story = "story9" }; }
    static LootEntry Laptop() { return new LootEntry { Hash = 0xA2B9DBC9, Name = "ConfLaptop", ItemId = 229, Flags = LootFlags.DestroyIfPicked | LootFlags.StoryPick | LootFlags.StoryName, Story = "story30" }; }
    static LootEntry Skyeye() { return new LootEntry { Hash = 0x3B0670E2, Name = "skyeye pickup", ItemId = 185, Flags = LootFlags.DestroyIfPicked | LootFlags.StoryName, Story = "story40" }; }
    static ItemFacts Drone() { return new ItemFacts { Known = true, Drone = true, Value = 150, AddXp = 1, MaxAmount = 1 }; }
    static ItemFacts StoryItem() { return new ItemFacts { Known = true, Story = true, Value = 0, AddXp = 0, MaxAmount = 1 }; }

    static void MissionClassify()
    {
        string why;
        Expect((LootFlags.StoryPick & (LootFlags.Heavy | LootFlags.StoryPick | LootFlags.StoryCar | LootFlags.StoryName)) != 0, "negative control: the 0.1.1 blocking mask contained StoryPick / StoryName");
        Expect(LootRules.Classify(Flyby(), Drone(), out why) != LootClass.Excluded, "flyby drone pickup shared: " + why);
        Expect(LootRules.Classify(Laptop(), StoryItem(), out why) == LootClass.UniqueValuable, "ConfLaptop: unique (Item_<name>): " + why);
        Expect(LootRules.Classify(Skyeye(), Drone(), out why) == LootClass.UniqueValuable, "skyeye: unique: " + why);
        var box = new LootEntry { Name = "CardboardBox_FlybyLiteDrone", ItemId = 90, Flags = LootFlags.Heavy | LootFlags.StoryName | LootFlags.SharedName };
        Expect(LootRules.Classify(box, new ItemFacts { Known = true, Heavy = true }, out why) == LootClass.Excluded, "heavy drone box stays on the heavy path");
        var car = new LootEntry { Name = "box", ItemId = 90, Flags = LootFlags.StoryCar | LootFlags.StoryName | LootFlags.DestroyIfPicked };
        Expect(LootRules.Classify(car, Drone(), out why) == LootClass.Excluded && why == "StoryCar", "car-placement story path stays excluded");
        var plain = new LootEntry { Name = "drone_drop", ItemId = 89, Flags = LootFlags.None };
        Expect(LootRules.Classify(plain, Drone(), out why) == LootClass.Excluded, "a drone without story flags is not affected (no global change)");
        Expect(LootRules.Classify(Flyby(), new ItemFacts { Known = true, Special = true }, out why) == LootClass.Excluded, "special-skill items stay excluded even as mission items");
        Expect(LootRules.ClientPolicy(true, true, LootRules.Classify(Flyby(), Drone(), out why), false) == P2PickPolicy.Shared, "Player 2's pickup becomes a host transaction");
    }

    static void MissionStory()
    {
        Expect(MissionItems.AdvancesStory(Flyby(), "story9"), "its own stage advances");
        Expect(!MissionItems.AdvancesStory(Flyby(), "story10") && !MissionItems.AdvancesStory(Flyby(), null), "another stage: original condition false");
        Expect(!MissionItems.AdvancesStory(Skyeye(), "story40"), "story_name without advance_story_if_picked never advances");
        var noName = Flyby(); noName.Story = null;
        Expect(!MissionItems.AdvancesStory(noName, ""), "no story_name: never");
    }

    static void MissionEquipment()
    {
        Expect(MissionItems.PersonalEquipment(Flyby(), Drone()) && MissionItems.OwedToOther(Flyby(), Drone(), 0), "drone owed to the other player");
        Expect(!MissionItems.OwedToOther(Flyby(), Drone(), 1), "the other player already owns one: never stacked");
        Expect(!MissionItems.PersonalEquipment(Laptop(), StoryItem()), "laptop: one unit for the picker only");
        Expect(!MissionItems.PersonalEquipment(new LootEntry { Flags = LootFlags.None, ItemId = 89 }, Drone()), "ordinary loot never owed");
    }

    static LootCatalog Cat(params LootEntry[] es)
    {
        var c = new LootCatalog(Madison) { Digest = 0xABCD };
        foreach (var e in es) c.Add(e.Hash, e.Name, e.ItemId, e.Flags, null, 0, 0);
        return c;
    }

    static void MissionTxn()
    {
        var cat = Cat(Flyby());
        LootClass cls; string why;
        var a = LootDecision.DecideP2(5, 4, true, cat, cat.Digest, Flyby().Hash, 89, Drone(), LootState.Available, true, 0, false, out cls, out why);
        Expect(a == ProposalCode.Accepted, "Player 2's drone pickup accepted: " + why);
        Expect(LootDecision.DecideP2(5, 5, true, cat, cat.Digest, Flyby().Hash, 89, Drone(), LootState.Taken, true, 1, false, out cls, out why) == ProposalCode.Unchanged, "retransmission: Unchanged (no second unit)");
        Expect(LootDecision.DecideP2(6, 5, true, cat, cat.Digest, Flyby().Hash, 89, Drone(), LootState.Taken, true, 1, false, out cls, out why) == ProposalCode.Stale, "a second request: already taken");
        Expect(LootDecision.DecideP2(6, 5, true, cat, cat.Digest, Flyby().Hash, 89, Drone(), LootState.Pending, true, 0, false, out cls, out why) == ProposalCode.Busy, "simultaneous: Player 1's original pickup in progress -> Busy, never both");
        Expect(LootDecision.DecideP2(6, 5, true, cat, cat.Digest, Flyby().Hash, 89, Drone(), LootState.Available, true, 1, false, out cls, out why) == ProposalCode.Invalid, "Player 2 already owns its drone (max 1): refused");
    }

    static void MissionGrants()
    {
        var b = Book(0);
        var g = b.OfferGrant(89);
        Expect(g.Id == 1 && b.Grants.Count == 1, "Player 1's pickup: one grant owed");
        Expect(b.OfferGrant(89).Id == 0 && b.Grants.Count == 1, "repeated callback: no second grant");
        uint t = b.Rec.AppliedTxn + 1;
        Expect(b.ClaimGrant(t, 99, 89) == ProposalCode.Stale, "unknown grant: Stale");
        Expect(b.ClaimGrant(t, g.Id, 90) == ProposalCode.Invalid, "wrong item: Invalid");
        Expect(b.ClaimGrant(t + 1, g.Id, 89) == ProposalCode.Stale && b.Grants.Count == 1, "out-of-order transfer id refused, grant kept");
        P2Book o; string err;
        Expect(P2Book.TryDeserialize(b.Serialize(0), 0, out o, out err) && o.Grants.Count == 1 && o.Grants[0].Id == g.Id && o.GrantSeq == 1, "owed grant survives a host restart / reload: " + err);
        Expect(b.ClaimGrant(t, g.Id, 89) == ProposalCode.Accepted && b.Rec.CountOf(89) == 1 && b.Grants.Count == 0 && b.Rec.AppliedTxn == t, "claimed once: Player 2 owns its own drone");
        Expect(b.ClaimGrant(t, g.Id, 89) == ProposalCode.Unchanged && b.Rec.CountOf(89) == 1, "retransmission after a lost acknowledgment: Unchanged");
        Expect(b.ClaimGrant(t + 1, g.Id, 89) == ProposalCode.Stale && b.Rec.CountOf(89) == 1, "replayed claim with a new id: Stale (no duplicate)");
        Expect(b.OfferGrant(89).Id == 0, "Player 2 owns one now: nothing owed again");
        Expect(P2Book.TryDeserialize(b.Serialize(0), 0, out o, out err) && o.Grants.Count == 0 && o.GrantSeq == 1, "claimed state persisted: " + err);
        var c = Book(0); c.OfferGrant(89); var mark = c.Mark(); c.OfferGrant(185); c.Restore(mark);
        Expect(c.Grants.Count == 1 && c.GrantSeq == 1, "failed durable write rolls the offer back");
    }

    static void MissionGrantWire()
    {
        Expect(MissionItems.GrantNamespace != IdentityNamespace.MainScene && !LootRules.SupportedNamespace(MissionItems.GrantNamespace), "grant namespace is no census namespace");
        var wh = new WorldHost(9);
        wh.SetPlayerRegion(2, Madison, 0);
        wh.Outbox.Clear();
        bool called = false;
        wh.LootTxnHook = (byte slot, LootTxnRequest t, bool inRegion, out string why) => { why = null; called = true; return ProposalCode.Accepted; };
        string w;
        var code = wh.LootTransaction(2, new LootTxnRequest { Txn = 1, Ns = MissionItems.GrantNamespace, Hash = 1, ItemId = 89 }, 0, out w);
        Expect(code == ProposalCode.Accepted && called, "claim decided by the host hook");
        Expect(wh.Loot.StateOf(MissionItems.GrantNamespace, 1) == LootState.Available && wh.Outbox.Count == 0, "no taken-list entry / registry chunk for a grant");
        Expect(wh.LootTransaction(1, new LootTxnRequest { Txn = 1, Ns = MissionItems.GrantNamespace, Hash = 1, ItemId = 89 }, 0, out w) == ProposalCode.NotAuthorized, "only Player 2 claims");
        var l = new List<MissionGrant> { new MissionGrant { Id = 3, ItemId = 89 }, new MissionGrant { Id = 4, ItemId = 185 } };
        List<MissionGrant> back;
        Expect(MissionItems.TryDecode(MissionItems.Encode(l), out back) && back.Count == 2 && back[1].Id == 4 && back[1].ItemId == 185, "codec round trip");
        Expect(MissionItems.TryDecode(MissionItems.Encode(new List<MissionGrant>()), out back) && back.Count == 0, "empty list");
        Expect(!MissionItems.TryDecode(new byte[] { 2, 1, 0 }, out back) && !MissionItems.TryDecode(null, out back), "truncated / missing refused");
    }
}
