// 0.1.3 full campaign parity (pure, Unity-free). Unity side: src/Plugin/StorySync.cs + StoryCampaignSync.cs. The stage table is the
// source of docs/MISSION_COVERAGE.md.
//
// Every one of the 81 stages has exactly one way in which PLAYER 2 can finish it while Player 1 does nothing (or a documented
// boundary). The host's StoryManager stays the only campaign; nothing here lets a client choose a story index:
//   Shared     the original poll / trigger on the host reads state that is already shared (skills, XP, tips, missions, residences, garage,
//              money, picked story objects). Player 2's action changes that state, the host's own original code advances.
//   Watch      the original condition is a fact about the player (at home / in jail / carries an item). The host evaluates the same
//              condition for Player 2 from its own records (committed region, Player-2 inventory record) once per second. No request.
//   Trigger    the original trigger ran on Player 2's PC and is proposed (StoryTriggers); the host verifies the objective (StoryRules.Verify).
//   Mission    a residence mission (MissionSync / StoryMissions): shared accept / step / completion transactions.
//   Prologue   original host-only prologue. Ending / End: the original ending and the stages after it.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    // What the host knows about the acting player when it verifies a trigger.
    public struct StoryFacts
    {
        public int Region; public float Hour;                 // committed region, that region's clock (NaN = unknown)
        public Func<string, int> Key;                         // the host's campaign keys (SPrefs)
        public Func<int, int> SeenItem;                       // highest amount seen during this stage (Player-2 record + shared lockers)
        public bool PursuitSeen, PursuitActive;               // Player 2's own encounter since the stage began
    }

    public enum StageWay : byte { Prologue, Shared, Watch, Trigger, Mission, Ending, End }

    public sealed class StageInfo
    {
        public readonly int Index; public readonly string Key; public readonly StageWay Way; public readonly string How;
        public StageInfo(int index, string key, StageWay way, string how) { Index = index; Key = key; Way = way; How = how; }
    }

    // Host watch: the original per-player stage conditions, evaluated for Player 2.
    public struct StageWatch
    {
        public bool Home, Jail; public int ItemId, ItemAmount; public int GoldId, GoldValue, GoldRequired;
        public bool Any { get { return Home || Jail || ItemId > 0 || GoldRequired > 0; } }

        // p2 = Player 2's committed record count of an item, p1 = the host's own carried amount.
        public bool Met(int p2Region, Func<int, int> p2, Func<int, int> p1, out string why)
        {
            why = null;
            // InitiateStory IL_0053 / IL_0091: CurrentLocation == 0 / == 93
            if (Home && p2Region == 0) { why = "Player 2 is at the hideout (advance_if_home)"; return true; }
            if (Jail && p2Region == 93) { why = "Player 2 is in jail (advance_if_jail)"; return true; }
            // StoryManager.Update IL_0375: item.item_amount >= item_amount_req, for the player who carries them
            if (ItemId > 0 && p2 != null && p2(ItemId) >= Math.Max(1, ItemAmount)) { why = "Player 2 carries item " + ItemId + " x" + p2(ItemId) + " (advance_if_has_item " + Math.Max(1, ItemAmount) + ")"; return true; }
            // StoryManager.Update IL_0495: item_amount * item_value >= required. The bars of one vault are split between two backpacks,
            // so the campaign counts what both players carry together.
            if (GoldRequired > 0 && GoldValue > 0 && p2 != null && p1 != null)
            {
                int n = Math.Max(0, p1(GoldId)) + Math.Max(0, p2(GoldId));
                if (p2(GoldId) > 0 && (long)n * GoldValue >= GoldRequired) { why = "both players carry " + n + " x item " + GoldId + " = " + (long)n * GoldValue + "$ of " + GoldRequired + "$"; return true; }
            }
            return false;
        }
    }

    // Player 2: when the same trigger may be proposed (original polls repeat every 1-3 s while their condition holds).
    public sealed class StoryProposalGate
    {
        public const double Repeat = 5.0;
        int _index = -1; StoryTriggerKind _kind; double _at; bool _open;
        public bool Allow(int index, StoryTriggerKind kind, double now)
        {
            if (index == _index && kind == _kind && (_open || now - _at < Repeat)) return false;
            _index = index; _kind = kind; _at = now; _open = true; return true;
        }
        public void Closed(double now) { _open = false; _at = now; }   // final answer (or connection lost)
        public void Reset() { _index = -1; _open = false; }
    }

    // Stage 12 "Hide from the police": the original chase belongs to the player whose action began the stage.
    public static class StageChaseRule
    {
        public const string Flag = "police_chase_on_start";
        // by = who caused the committed advance (0 = host campaign / Player 1). A Player-2 chase runs on Player 2's PC only while
        // Player 2 is there; otherwise the host's original start effect keeps the stage completable.
        public static bool RunsHere(bool host, byte by, bool otherConnected) { return host ? by != 2 || !otherConnected : by == 2; }
    }

    public static class StoryCampaign
    {
        const int Madison = 99, Hideout = 0, AutoShop = 3;

        static StoryTrigger T(string key, StoryTriggerKind kind, string path, string evidence) { return new StoryTrigger(key, kind, path, evidence) { Contextless = true }; }
        static StoryTrigger Sale(string key, string path, int amount, params int[] items)
        {
            return new StoryTrigger(key, StoryTriggerKind.BlackbaySale, path, "MainScene blackbay.xyz BlackBay_Object on_sell_advance_story, story_name " + key + "; BlackBay_Object.SellIt IL_0114..IL_0143; BlackBay_Item required_item_ID / required_amount")
            { Items = items, Amount = amount };
        }

        internal static IEnumerable<StoryTrigger> Triggers()
        {
            yield return new StoryTrigger("story5", StoryTriggerKind.SellItem, "Inventory.Sell_Item_NewSystem", "Inventory.Sell_Item_NewSystem IL_000c..IL_0028 advance_if_sell_anything") { Contextless = true };
            yield return new StoryTrigger("story5c", StoryTriggerKind.Zone, "AdvanceTrigger", "MadisonSt STORY MARKERS/103/climb/Cube (3) AdvanceTrigger requiredHour 1, hours 15 16, storyDesc story5c; OnTriggerEnter IL_0000..IL_0083")
            { Contextless = true, Regions = new[] { Madison }, Hours = new[] { 15, 16 } };
            yield return new StoryTrigger("story5d", StoryTriggerKind.MarkResident, "AI.DiscoverHabit", "MainScene NPCs/103/NPC AI marked_habits, story_name story5d (prefsHabitName NPC_103_1); AI.DiscoverHabit IL_0000..IL_003f; the shared routine report carries <name>_spot")
            { Contextless = true, Regions = new[] { Madison }, Keys = new[] { "NPC_103_1_spot" } };
            yield return T("story5e", StoryTriggerKind.PlanningMode, "StoryManager.Update/planningActive", "StoryManager.Update IL_000e..IL_0057: PS.planScript.planningActive at a 3 s check");
            yield return new StoryTrigger("story6", StoryTriggerKind.TutorialPc, "Tutorial_PC", "MainScene COMPUTER Tutorial_PC tipsRequiredToGet, jobToAccept Job_2 = residence 102 job 1; Tutorial_PC.Update IL_006a..IL_00b9")
            { Contextless = true, Regions = new[] { Hideout }, Keys = new[] { "102_mission_1" } };
            yield return T("story8", StoryTriggerKind.PoliceEscape, "StoryManager.CheckPoliceEscaped", "Police_Manager.End_Chase -> StoryManager.CheckPoliceEscaped IL_0000 advance_on_police_escape");
            yield return new StoryTrigger("story13", StoryTriggerKind.PracticeLock, "Ogrodzenie/LOCK TUTORIAL LVL1", "MadisonSt DOMY/Dom 102/Ogrodzenie/LOCK TUTORIAL LVL1 Lockpick is_tutorial, on_unlock_advance_story, story_name story13; Lockpick.DoorUnlock IL_0000..IL_004c") { Regions = new[] { Madison } };
            yield return new StoryTrigger("story20", StoryTriggerKind.PracticeLock, "LOCK LVL 2 TUTORIAL/Lock_export/tarcza_low", "PlayerHideout LOCK LVL 2 TUTORIAL/Lock_export/tarcza_low Lockpick is_tutorial, on_unlock_advance_story, story_name story20; MediumLockMaster.Unlocked IL_003b..IL_0082") { Regions = new[] { Hideout } };
            yield return Sale("story26", "OTHERS/Viewport/Content/BRIEFCASE", 1, 128);
            yield return new StoryTrigger("story30", StoryTriggerKind.Zone, "AdvanceStoryTrigger", "PlayerHideout STORY MARKERS/heist/Object/Cube AdvanceStoryTrigger storyDesc story30") { Contextless = true, Regions = new[] { Hideout } };
            yield return new StoryTrigger("story30b", StoryTriggerKind.Heist, "HeistManager.StartHeist", "Heist3 forestside_resort advanceStoryIfStoryName story30b; HeistManager.StartHeist IL_0000..IL_004f story++") { Regions = new[] { Hideout, 94 } };
            yield return Sale("story30c", "VALUABLES/Viewport/Content/EARRINGS", 1, 378);
            yield return new StoryTrigger("story31", StoryTriggerKind.Pickpocket, "Pickpocket_Manager.Success", "MadisonSt SIDEWALK NPCs/Pink Guy Activate/Sidewalk_Pink advance_story_if_pickpocketed, story_name story31; Pickpocket_Manager.Success IL_0027..IL_0060") { Contextless = true, Regions = new[] { Madison } };
            yield return new StoryTrigger("story33", StoryTriggerKind.Heist, "HeistManager.StartHeist", "Heist1 warehouse_401 advanceStoryIfStoryName story33") { Regions = new[] { Hideout, 91 } };
            yield return Sale("story37", "OTHERS/Viewport/Content/BRACELET", 1, 18);
            yield return Sale("story43", "CAR_PARTS/Viewport/Content/STORY CAR", 1, 97, 221);
            yield return Sale("story47", "ELECTRONICS/Viewport/Content/CONF LAPTOP", 1, 230);
            yield return new StoryTrigger("story51", StoryTriggerKind.Repaint, "ColorButton.BuyColor", "ColorButton.BuyColor IL_0091..IL_00ad on_repaint_advance_story") { Contextless = true, Regions = new[] { AutoShop } };
            yield return new StoryTrigger("story54", StoryTriggerKind.SellItem, "Inventory.Sell_Item_NewSystem", "Inventory.Sell_Item_NewSystem IL_023b..IL_027e advance_if_item_sold, item_sell_ID 233 prospect_car (delivered stolen car)") { Contextless = true, Keys = new[] { "prospect_car" } };
            yield return new StoryTrigger("story55", StoryTriggerKind.Atm, "ATM_Object.SpawnMoney", "MadisonSt ATM MADISON/ATM Story/ATM Collider advance_story_on_hack, story_name story55; ATM_Object.SpawnMoney IL_004a..IL_0079") { Contextless = true, Regions = new[] { Madison } };
            yield return new StoryTrigger("story60", StoryTriggerKind.SecurityPanel, "SecurityPanel.PanelDeactivate", "MadisonSt DOMY/3 Domy/Security Panel Gas (7) advance_story, story_name story60; SecurityPanel.PanelDeactivate IL_0040..IL_006f") { Contextless = true, Regions = new[] { Madison } };
            yield return new StoryTrigger("story63", StoryTriggerKind.Slept, "Bed.Stand", "Bed.Stand IL_005d..IL_0079 advance_if_slept") { Contextless = true };
            yield return new StoryTrigger("story66", StoryTriggerKind.Heist, "HeistManager.StartHeist", "Heist2 central_bank advanceStoryIfStoryName story66") { Regions = new[] { Hideout, 92 } };
            yield return Sale("story69", "VALUABLES/Viewport/Content/GOLD BARS", 7, 239);
            yield return new StoryTrigger("story70", StoryTriggerKind.Slept, "Bed.Stand", "Bed.Stand IL_005d..IL_0079 advance_if_slept") { Contextless = true };
        }

        static StageInfo S(int i, string k, StageWay w, string how) { return new StageInfo(i, k, w, how); }
        // Index and key: docs/game-atlas/data/mission_catalog.json (byte-exact decode of StoryManager.story_scripts, 1.27c).
        public static readonly StageInfo[] Stages =
        {
            S(0, "story1_escape", StageWay.Prologue, "host-only prologue"), S(1, "story2_escapeB", StageWay.Prologue, "host-only prologue"), S(2, "story3_escape", StageWay.Prologue, "host-only prologue"),
            S(3, "story4_breakin", StageWay.Shared, "shared XP: the host's RefreshXP levels up"), S(4, "story5", StageWay.Trigger, "sale in the shop"),
            S(5, "story5b", StageWay.Shared, "shared skills"), S(6, "story5c", StageWay.Trigger, "marked spot, region hour 15 or 16"), S(7, "story5d", StageWay.Trigger, "tenant marked"),
            S(8, "story5e", StageWay.Trigger, "planning mode"), S(9, "story6a", StageWay.Watch, "at home"), S(10, "story6", StageWay.Trigger, "computer tutorial, 102 job accepted"),
            S(11, "story7", StageWay.Mission, "102 job 1"), S(12, "story8", StageWay.Trigger, "escaped the police"), S(13, "story9", StageWay.Shared, "shared skills"),
            S(14, "story10", StageWay.Watch, "carries item 1"), S(15, "story11", StageWay.Shared, "shared mission pickup"), S(16, "story12", StageWay.Shared, "drone module bought through the host transaction"),
            S(17, "story13", StageWay.Shared, "shared RobTips (or the practice lock at 102)"), S(18, "story14", StageWay.Shared, "shared camera disable (or note 103)"),
            S(19, "story15", StageWay.Shared, "shared heavy box brought home"), S(20, "story16", StageWay.Trigger, "Blackbay PACKAGE"), S(21, "story17", StageWay.Mission, "110 job 0"),
            S(22, "story18", StageWay.Mission, "105 job 0"), S(23, "story19", StageWay.Watch, "carries 3 x item 2"), S(24, "story20", StageWay.Trigger, "hideout practice lock"),
            S(25, "story21", StageWay.Shared, "shared RobTips"), S(26, "story22", StageWay.Watch, "in jail"), S(27, "story23", StageWay.Trigger, "associate's cell opened"),
            S(28, "story24", StageWay.Watch, "at home"), S(29, "story26", StageWay.Trigger, "Blackbay BRIEFCASE"), S(30, "story27", StageWay.Shared, "shared mission count"),
            S(31, "story28", StageWay.Shared, "shared skills"), S(32, "story29", StageWay.Shared, "shared residence state"), S(33, "story30", StageWay.Trigger, "heist board reached"),
            S(34, "story30b", StageWay.Trigger, "heist started"), S(35, "story30c", StageWay.Trigger, "Blackbay EARRINGS"), S(36, "story31", StageWay.Trigger, "pickpocketed"),
            S(37, "story32", StageWay.Shared, "shared unique pickup key"), S(38, "story33", StageWay.Trigger, "heist started"), S(39, "story34", StageWay.Shared, "delivered stolen vehicle"),
            S(40, "story35", StageWay.Watch, "carries item 19"), S(41, "story36", StageWay.Shared, "shared unique pickup key"), S(42, "story37", StageWay.Trigger, "Blackbay BRACELET"),
            S(43, "story38", StageWay.Mission, "106 job 0"), S(44, "story39", StageWay.Shared, "shared garage purchase"), S(45, "story40", StageWay.Watch, "carries item 23"),
            S(46, "story41", StageWay.Shared, "delivered stolen vehicle"), S(47, "story43", StageWay.Trigger, "Blackbay STORY CAR"), S(48, "story43b", StageWay.Shared, "contract count"),
            S(49, "story44", StageWay.Mission, "204 job 0"), S(50, "story45", StageWay.Shared, "shared skills"), S(51, "story46", StageWay.Shared, "shared mission pickup"),
            S(52, "story47", StageWay.Trigger, "Blackbay CONF LAPTOP"), S(53, "story48", StageWay.Shared, "shared skills"), S(54, "story49", StageWay.Mission, "208 job 0"),
            S(55, "story50", StageWay.Watch, "at home"), S(56, "story51", StageWay.Trigger, "car repainted"), S(57, "story52", StageWay.Shared, "shared skills"),
            S(58, "story53", StageWay.Shared, "delivered stolen vehicle"), S(59, "story54", StageWay.Trigger, "Prospect sold"), S(60, "story55", StageWay.Trigger, "ATM hacked"),
            S(61, "story55_2", StageWay.Shared, "heavy item count"), S(62, "story55_3", StageWay.Shared, "shared residence state"), S(63, "story56", StageWay.Watch, "carries item 26"),
            S(64, "story57", StageWay.Shared, "shared residence state"), S(65, "story60", StageWay.Trigger, "security panel disabled"), S(66, "story61", StageWay.Mission, "113 job 0"),
            S(67, "story62", StageWay.Watch, "at home"), S(68, "story63", StageWay.Trigger, "slept"), S(69, "story63_2", StageWay.Shared, "shared mission count"),
            S(70, "story64", StageWay.Watch, "carries item 11"), S(71, "story65", StageWay.Shared, "shared unique pickup key"), S(72, "story66", StageWay.Trigger, "heist started"),
            S(73, "story67", StageWay.Watch, "gold carried by both players"), S(74, "story68", StageWay.Watch, "at home"), S(75, "story69", StageWay.Trigger, "Blackbay GOLD BARS"),
            S(76, "story70", StageWay.Trigger, "slept"), S(77, "story71", StageWay.Ending, "original ending, host-only"), S(78, "story72_end", StageWay.Shared, "money made"),
            S(79, "story73_end", StageWay.End, "-"), S(80, "story73_freemode", StageWay.End, "-"),
        };

        public static StageInfo Stage(string key) { foreach (var s in Stages) if (string.Equals(s.Key, key, StringComparison.Ordinal)) return s; return null; }
    }
}
