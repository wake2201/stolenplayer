// W11.6 tests (0.1.3): full campaign mission parity and gameplay integrity from the 0.1.2 two-PC run. Each case reproduces the logged
// defect against the shared rules / WorldHost dispatch and checks the original IL (Mono.Cecil, Assembly-CSharp 1.27c) it is anchored to.
// Boundary (stated, not hidden): the original Unity objects only exist inside the game; gameplay is verified on two PCs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W116Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        RegisterStory();
        RegisterJail();
        RegisterShop();
        RegisterPractice();
        RegisterDig();
        RegisterMissions();
        RegisterCars();
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }

    static partial void RegisterJail();
    static partial void RegisterShop();
    static partial void RegisterPractice();
    static partial void RegisterDig();
    static partial void RegisterMissions();
    static partial void RegisterCars();

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---- original IL (Mono.Cecil) ----
    static TypeDefinition T(string name)
    {
        if (_types == null)
        {
            string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
            if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
            _types = new Dictionary<string, TypeDefinition>();
            foreach (var t in AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes()) _types[t.FullName] = t;
        }
        TypeDefinition d;
        if (!_types.TryGetValue(name, out d)) throw new Exception("original type " + name + " missing");
        return d;
    }
    static MethodDefinition M(string type, string method)
    {
        var m = T(type).Methods.FirstOrDefault(x => x.Name == method && x.HasBody);
        if (m == null) throw new Exception("original method " + type + "." + method + " missing");
        return m;
    }
    static List<Instruction> Il(string type, string method) { return M(type, method).Body.Instructions.ToList(); }
    static bool Calls(List<Instruction> il, string memberContains) { return il.Any(i => i.Operand is MemberReference && ((MemberReference)i.Operand).FullName.Contains(memberContains)); }
    static bool LoadsString(List<Instruction> il, string s) { return il.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == s); }
    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "tools", "build.ps1"))) d = d.Parent;
        return d != null ? d.FullName : Directory.GetCurrentDirectory();
    }
    static string Src(params string[] p) { return File.ReadAllText(Path.Combine(RepoRoot(), Path.Combine(p))).Replace("\r\n", "\n"); }
    internal const int Hideout = 0, AutoShop = 3, Warehouse = 91, JailRegion = 93, Forestside = 94, Hillville = 97, Madison = 99;

    // =============================================================================================================
    // Stage 1: campaign triggers for both players
    // =============================================================================================================
    static void RegisterStory()
    {
        Run("S1.01 stage table: all 81 original stages in order, exactly one way for Player 2 per stage, every Trigger stage has a listed trigger and no other stage has a contextless one", StageTable);
        Run("S1.02 original: every AdvanceStory caller of Assembly-CSharp belongs to a covered class (no unknown trigger)", AdvanceCallers);
        Run("S1.03 the 9 stages rejected in the 0.1.2 log (story5b 5c 5e 6 7 9 13 15 19) are each decided by the host or proposed; none is 'unlisted'", RejectedStages);
        Run("S1.04 Player 2 alone finishes every Trigger stage through the real proposal dispatch, once: accepted, replay cached, second request Stale", AllTriggersOnce);
        Run("S1.05 validation: wrong region, wrong hour, missing campaign key, unseen goods, running / unseen pursuit, invented stage key and arbitrary index never advance the story", Refusals);
        Run("S1.06 marked spot: region clock 15:00-16:59 of Player 2's own region decides; an hour that ended during transport still counts", SpotHours);
        Run("S1.07 watch: Player 2 at home / in jail / with the required backpack item / combined gold finishes the stage without Player 1; the 3 lockpicks are one player's own", Watch);
        Run("S1.08 stage 12 chase: runs on the PC of the player who began the stage; host keeps it when Player 2 is gone; never on both", ChaseOwner);
        Run("S1.09 proposal gate: a repeating original poll (1-3 s) sends one request until answered, then at most one per 5 s", Gate);
        Run("S1.10 plugin glue: contexts, heist story++ switched off for one call, watch once per second, facts hook, no scene search per frame", StoryGlue);
    }

    static void StageTable()
    {
        var json = Src("docs", "game-atlas", "data", "mission_catalog.json"); var keys = new List<string>();
        foreach (Match m in Regex.Matches(json, "\"id\": \"story:(\\d+)\",\\s*\"index\": (\\d+),\\s*\"key\": \"([^\"]+)\"")) { Expect(int.Parse(m.Groups[2].Value) == keys.Count, "order"); keys.Add(m.Groups[3].Value); }
        Expect(keys.Count == 81 && StoryCampaign.Stages.Length == 81, "81 stages (" + keys.Count + ")");
        for (int i = 0; i < 81; i++) Expect(StoryCampaign.Stages[i].Index == i && StoryCampaign.Stages[i].Key == keys[i], "stage " + i + " " + keys[i]);
        foreach (var s in StoryCampaign.Stages)
        {
            bool listed = StoryTriggers.All.Any(t => t.StageKey == s.Key);
            if (s.Way == StageWay.Trigger) Expect(listed, s.Key + " has a trigger");
            else Expect(StoryTriggers.FindContextless(s.Key) == null, s.Key + " needs no contextless trigger");
        }
        foreach (var t in StoryTriggers.All) Expect(StoryCampaign.Stage(t.StageKey) != null && StoryTriggers.Find(t.StageKey, t.Kind, t.Path) == t && t.Path.Length <= StoryAdvanceRequest.MaxPathChars, "trigger " + t.StageKey);
        Expect(StoryTriggers.All.Where(t => t.Contextless).GroupBy(t => t.StageKey).All(g => g.Count() == 1), "one contextless trigger per stage");
    }

    static void AdvanceCallers()
    {
        var callers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var t in T("StoryManager").Module.GetTypes()) foreach (var m in t.Methods)
            if (m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).FullName.Contains("StoryManager::AdvanceStory("))) callers.Add((t.DeclaringType ?? t).Name);
        var known = new[] { "AI", "ATM_Object", "ActivateAssociateJail", "AdvanceStoryTrigger", "AdvanceTrigger", "Bed", "BlackBay_Object", "CarController", "ColorButton", "DroneUpgradePanel", "IntroMap", "Inventory", "Lockpick",
            "MediumLockMaster", "Mission_Item", "Pickpocket_Manager", "Pickupable", "PlayerScript", "ReadNote", "SecurityCamera", "SecurityPanel", "Shop_Manager", "StoryManager", "Tutorial_PC" };
        var unknown = callers.Where(c => !known.Contains(c)).ToList(); var gone = known.Where(c => !callers.Contains(c)).ToList();
        Expect(unknown.Count == 0 && gone.Count == 0, "callers: unknown [" + string.Join(",", unknown) + "] missing [" + string.Join(",", gone) + "]");
        Expect(Il("HeistManager", "StartHeist").Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "story"), "StartHeist moves the index directly (its own hook)");
    }

    static void RejectedStages()
    {
        foreach (var k in new[] { "story5b", "story5c", "story5e", "story6", "story7", "story9", "story13", "story15", "story19" })
        {
            var s = StoryCampaign.Stage(k); Expect(s != null, k);
            Expect(s.Way == StageWay.Trigger ? StoryTriggers.FindContextless(k) != null : s.Way == StageWay.Shared || s.Way == StageWay.Watch || s.Way == StageWay.Mission, k + " covered: " + s.Way);
        }
    }

    // ---- host fixture: the real WorldHost dispatch with a minimal original StoryManager ----
    sealed class Campaign : IStoryHost
    {
        public int Index; public bool Loaded = true; public int Advances;
        public Dictionary<string, int> Keys = new Dictionary<string, int>(); public Dictionary<int, int> Seen = new Dictionary<int, int>(); public bool PursuitSeen, PursuitActive;
        public bool TryCurrent(out int index, out string key, out bool free) { index = Index; key = StoryCampaign.Stages[Index].Key; free = false; return Loaded; }
        public bool Advance(int expected) { if (expected != Index) return false; Index++; Advances++; return true; }
        public StoryFacts Facts(byte slot, StoryTrigger t, StoryFacts f)
        {
            f.Key = k => { int v; return Keys.TryGetValue(k, out v) ? v : 0; }; f.SeenItem = id => { int v; return Seen.TryGetValue(id, out v) ? v : 0; };
            f.PursuitSeen = PursuitSeen; f.PursuitActive = PursuitActive; return f;
        }
    }
    static WorldHost NewHost(out Campaign c, string stage, int p2Region, float hour = 15.5f)
    {
        var wh = new WorldHost(11) { FallbackHours = hour }; wh.SetPlayerRegion(1, p2Region == Hideout ? Madison : Hideout, 0); wh.SetPlayerRegion(2, p2Region, 0);
        c = new Campaign { Index = StoryCampaign.Stage(stage).Index }; wh.StoryHost = c; wh.StoryFactsHook = c.Facts; wh.PublishStory(0); return wh;
    }
    static uint _pid = 100;
    static ProposalCode Send(WorldHost wh, uint pid, StoryAdvanceRequest r, double now)
    {
        uint rev; int sr; float sh;
        return wh.HandleProposal("p2", 2, pid, new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.StoryAdvance, Value = r.ToBytes() }, now, out rev, out sr, out sh);
    }
    static StoryAdvanceRequest Req(StoryTrigger t) { return new StoryAdvanceRequest { FromIndex = StoryCampaign.Stage(t.StageKey).Index, StageKey = t.StageKey, Kind = t.Kind, Path = StoryTriggers.Canonical(t) }; }
    static void Satisfy(Campaign c, StoryTrigger t)
    {
        if (t.Keys != null) foreach (var k in t.Keys) c.Keys[k] = 1;
        if (t.Items != null) foreach (var i in t.Items) c.Seen[i] = t.Amount;
        c.PursuitSeen = true; c.PursuitActive = false;
    }

    static void AllTriggersOnce()
    {
        foreach (var t in StoryTriggers.All)
        {
            Campaign c; var wh = NewHost(out c, t.StageKey, t.Regions != null ? t.Regions[0] : Madison); Satisfy(c, t);
            int from = c.Index; uint pid = ++_pid;
            var code = Send(wh, pid, Req(t), 1); Expect(code == ProposalCode.Accepted && c.Index == from + 1, t.StageKey + " accepted: " + code + " " + wh.LastNote);
            Expect(Send(wh, pid, Req(t), 1.1) == ProposalCode.Accepted && c.Advances == 1, t.StageKey + " retransmission answered from the cache");
            Expect(Send(wh, ++_pid, Req(t), 1.2) == ProposalCode.Stale && c.Advances == 1, t.StageKey + " repeated request is Stale");
            var e = wh.Reg.Get(StateScope.Session, 0, WorldKeys.Story); StoryState s; Expect(e != null && StoryState.TryParse(e.Value, out s) && s.Index == from + 1 && s.By == 2, t.StageKey + " published once with its actor");
        }
    }

    static void Refusals()
    {
        Campaign c; var spot = StoryTriggers.FindContextless("story5c"); var wh = NewHost(out c, "story5c", Hillville); Satisfy(c, spot);
        Expect(Send(wh, ++_pid, Req(spot), 1) == ProposalCode.NotAuthorized, "other region");
        wh = NewHost(out c, "story5c", Madison, 12f); Expect(Send(wh, ++_pid, Req(spot), 1) == ProposalCode.Invalid && c.Advances == 0, "noon");
        var mark = StoryTriggers.FindContextless("story5d"); wh = NewHost(out c, "story5d", Madison);
        Expect(Send(wh, ++_pid, Req(mark), 1) == ProposalCode.Busy, "routine report not there yet: Busy (retried)"); c.Keys["NPC_103_1_spot"] = 1;
        Expect(Send(wh, ++_pid, Req(mark), 4) == ProposalCode.Accepted, "after the report");
        var pc = StoryTriggers.FindContextless("story6"); wh = NewHost(out c, "story6", Hideout); Expect(Send(wh, ++_pid, Req(pc), 1) == ProposalCode.Busy && c.Advances == 0, "job 102 not accepted on the host");
        var gold = StoryTriggers.All.First(t => t.StageKey == "story69"); wh = NewHost(out c, "story69", Hideout); c.Seen[239] = 6; Expect(Send(wh, ++_pid, Req(gold), 1) == ProposalCode.Busy && c.Advances == 0, "6 of 7 bars");
        var car = StoryTriggers.All.First(t => t.StageKey == "story43"); wh = NewHost(out c, "story43", Hideout); c.Seen[97] = 1; Expect(Send(wh, ++_pid, Req(car), 1) == ProposalCode.Busy, "one of two car parts");
        var esc = StoryTriggers.FindContextless("story8"); wh = NewHost(out c, "story8", Madison); Expect(Send(wh, ++_pid, Req(esc), 1) == ProposalCode.Busy, "never pursued");
        c.PursuitSeen = c.PursuitActive = true; Expect(Send(wh, ++_pid, Req(esc), 1) == ProposalCode.Busy, "still pursued"); c.PursuitActive = false; Expect(Send(wh, ++_pid, Req(esc), 1) == ProposalCode.Accepted, "escaped");
        var bad = Req(pc); bad.StageKey = "story40"; Expect(Send(wh, ++_pid, bad, 2) == ProposalCode.Invalid, "stage without that trigger");
        bad = Req(gold); bad.FromIndex = c.Index; Expect(Send(wh, ++_pid, bad, 2) == ProposalCode.Stale, "key of another stage at the live index"); Expect(c.Advances == 1, "only the escape advanced");
    }

    static void SpotHours()
    {
        var t = StoryTriggers.FindContextless("story5c"); string why;
        Func<float, ProposalCode> at = h => StoryRules.Verify(t, new StoryFacts { Region = Madison, Hour = h }, out why);
        Expect(at(14.95f) == ProposalCode.Invalid && at(15f) == ProposalCode.Accepted && at(16.99f) == ProposalCode.Accepted && at(17.05f) == ProposalCode.Accepted && at(17.2f) == ProposalCode.Invalid && at(float.NaN) == ProposalCode.Busy, "hours 15, 16");
        var il = Il("AdvanceTrigger", "OnTriggerEnter"); Expect(il.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "requiredHour") && Calls(il, "GameManager::currentHour"), "original hour gate");
    }

    static void Watch()
    {
        string why; Func<int, int> none = id => 0;
        Expect(new StageWatch { Home = true }.Met(Hideout, none, none, out why) && !new StageWatch { Home = true }.Met(Madison, none, none, out why) && !new StageWatch { Home = true }.Met(Regions.None, none, none, out why), "home (not while loading)");
        Expect(new StageWatch { Jail = true }.Met(JailRegion, none, none, out why) && !new StageWatch { Jail = true }.Met(Hideout, none, none, out why), "jail");
        var picks = new StageWatch { ItemId = 2, ItemAmount = 3 };
        Expect(picks.Met(Hillville, id => id == 2 ? 3 : 0, none, out why) && !picks.Met(Hillville, id => id == 2 ? 2 : 0, id => 1, out why), "3 lockpicks of one player (original per-player count)");
        var gold = new StageWatch { GoldId = 239, GoldValue = 50000, GoldRequired = 350000 };
        Expect(gold.Met(92, id => 3, id => 4, out why) && !gold.Met(92, id => 3, id => 3, out why) && !gold.Met(92, none, id => 7, out why), "7 bars together; Player 1 alone = original poll");
        Expect(!new StageWatch().Any, "nothing to watch");
    }

    static void ChaseOwner()
    {
        Expect(StageChaseRule.RunsHere(true, 0, true) && !StageChaseRule.RunsHere(false, 0, true), "host action: host only");
        Expect(!StageChaseRule.RunsHere(true, 2, true) && StageChaseRule.RunsHere(false, 2, true), "Player 2's action: Player 2 only");
        Expect(StageChaseRule.RunsHere(true, 2, false), "Player 2 gone: the host's stage stays completable");
        Expect(StoryRules.ClientStrippedFlags.Contains(StageChaseRule.Flag), "flag name");
    }

    static void Gate()
    {
        var g = new StoryProposalGate(); Expect(g.Allow(8, StoryTriggerKind.PlanningMode, 0) && !g.Allow(8, StoryTriggerKind.PlanningMode, 3) && !g.Allow(8, StoryTriggerKind.PlanningMode, 30), "one open request");
        g.Closed(30); Expect(!g.Allow(8, StoryTriggerKind.PlanningMode, 33) && g.Allow(8, StoryTriggerKind.PlanningMode, 35.1), "5 s after the answer"); Expect(g.Allow(9, StoryTriggerKind.Slept, 35.2), "another stage at once");
    }

    static void StoryGlue()
    {
        var c = Src("src", "Plugin", "StoryCampaignSync.cs"); var s = Src("src", "Plugin", "StorySync.cs");
        Expect(c.Contains("_setHeistAdvance(heist, false);") && c.Contains("if (__state != null) _setHeistAdvance(__state, true);"), "StartHeist: story++ off for one call, restored");
        Expect(c.Contains("_nextCamp = now + 1.0") && !c.Contains("FindObjects"), "1 Hz, no scene search");
        Expect(c.Contains("_world.Host.StoryFactsHook = Facts") && s.Contains("StoryFactsHook = null"), "facts hook wired and released");
        Expect(s.Contains("if (t == null) t = StoryTriggers.FindContextless(key);"), "contextless triggers"); Expect(s.Contains("ownChase && StoryRules.ClientStrippedFlags[k] == StageChaseRule.Flag"), "Player 2's own chase");
    }
}
