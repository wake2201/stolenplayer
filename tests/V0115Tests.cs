// 0.1.15 tests: shared heist plans and the creature adapter.
// The host rules run on the real P2Book / HeistPlans / LootRules; heist requirements, shop buttons and plan pickups are read from the installed
// scene files; original facts come from the game's IL; the constructors of the patched adapters run inside the game's own Mono runtime.
// Boundary (stated, not hidden): Unity objects only exist inside the game; the board, the shop page and the creatures are verified on two PCs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class V0115Tests
{
    static int _passed, _failed; static string _managed;
    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        string m = _managed;
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { var p = m == null ? null : Path.Combine(m, new AssemblyName(e.Name).Name + ".dll"); return p != null && File.Exists(p) ? Assembly.LoadFrom(p) : null; };
        Run("P1 Player 1 finds the Warehouse plan (reported case): Player 2 gets one unit, nothing is charged, repeated checks add nothing", Found);
        Run("P2 Player 2 finds or buys a plan: Player 1 gets one unit", FoundByP2);
        Run("P3 nobody holds a plan: nothing is given, whatever the story or save flags say", Unearned);
        Run("P4 a plan in the shared storage is never multiplied and still counts as owned", Stored);
        Run("P5 Player 1 buys: one durable entry with the unit and the price", BuyP1);
        Run("P6 both buy at the same moment, either order: one price, one unit each", BuyBoth);
        Run("P7 host quits without saving after the purchase: plan kept, price replayed once; after a save nothing is replayed", QuitUnsaved);
        Run("P8 existing save with only one owner is repaired at load, free of charge, in both directions", Repair);
        Run("P9 reconnect: an unclaimed unit survives the file round trip, a repeated claim adds nothing", Reconnect);
        Run("P10 Player 2 picks the plan up while its unit is still owed: one unit", OwedAndPicked);
        Run("P11 failed durable write: record, owed units and wallet journal unchanged", FailedWrite);
        Run("P12 only the purchase of an owned plan is refused, other reports and retransmissions pass", OnlyDuplicates);
        Run("H1 all seven heists: requirements read from the scene; every shared plan and nothing else is a plan", Heists);
        Run("H2 plan pickups in the real scenes: Player 2 may take them; other story items stay excluded", Pickups);
        Run("H3 original: SelectHeist reads the own backpack, Buy_Item checks no ownership", Originals);
        Run("H4 wiring: host decision, shop guard, open-page refresh, immediate claim", Wiring);
        Run("C1 original: maxSpeed is a field of AIBase, not a property of RichAI; the validation names missing members", MaxSpeed);
        Run("R1 self-test: a sleeping or seated resident with its agent off is normal, any other one still fails", RestingResident);
        Run("C2 creature and heist plan adapters construct completely in the game's Mono runtime (all patches installed)", GameRuntime);
        Console.WriteLine(); Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
    static void Run(string name, Action t) { try { t(); _passed++; Console.WriteLine("PASS  " + name); } catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); } }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // The host as Player2Sync runs it: Player 1's live counts, the book, the live balance, the save on disk.
    sealed class Host
    {
        public P2Book Book = new P2Book(P2Inventory.Initial(false), 0);
        public Dictionary<int, int> P1 = new Dictionary<int, int>(), Store = new Dictionary<int, int>(); public int Money = 10000;
        Dictionary<int, int> _savedP1 = new Dictionary<int, int>(); int _savedMoney = 10000; uint _savedMark;
        public int Of(int id) { int c; return P1.TryGetValue(id, out c) ? c : 0; }
        public int St(int id) { int c; return Store.TryGetValue(id, out c) ? c : 0; }
        public int Frame()
        {
            int steps = 0;
            foreach (int id in HeistPlans.Ids) switch (HeistPlans.Decide(Of(id), Book.Rec.CountOf(id), Book.Owed(id), St(id)))
            {
                case PlanStep.OfferP2: Expect(Book.OfferGrant(id).Id != 0, "offer"); steps++; break;
                case PlanStep.DropOwed: Expect(Book.DropOwed(id), "drop"); steps++; break;
                case PlanStep.GrantP1: P1[id] = Of(id) + 1; steps++; break;
            }
            return steps;
        }
        public bool Owned(int id) { return HeistPlans.Owned(Of(id), Book.Rec.CountOf(id), Book.Owed(id), St(id)); }
        public bool BuyP1(int id, int price)
        {
            if (Owned(id)) return false;
            P1[id] = Of(id) + 1; Money -= price; uint seq; Expect(Book.PlanPurchase(id, price, out seq), "journal"); if (seq != 0) Book.WalletApplied = seq; return true;
        }
        public P2Inventory BuyReport(int id, int price) { var r = Book.Rec.Clone(); r.Set(id, r.CountOf(id) + 1); r.Wallet -= price; r.Spend += price; return r; }
        public ProposalCode Report(P2Inventory r)
        {
            foreach (int id in HeistPlans.Ids) if (HeistPlans.Bought(Book.Rec, r, id) && (Of(id) > 0 || St(id) > 0 || Book.Owed(id))) return ProposalCode.Stale;
            int d; uint s; string why; var c = Book.AcceptReport(r, Money, true, out d, out s, out why);
            if (c == ProposalCode.Accepted && d != 0) { Money = WalletRules.Apply(Money, d); Book.WalletApplied = s; }
            return c;
        }
        public int Claim()
        {
            int n = 0;
            while (Book.Grants.Count > 0) { var g = Book.Grants[0]; Expect(Book.ClaimGrant(Book.Rec.AppliedTxn + 1, g.Id, g.ItemId) == ProposalCode.Accepted, "claim"); n++; }
            return n;
        }
        public void Save() { _savedP1 = new Dictionary<int, int>(P1); _savedMoney = Money; _savedMark = Book.WalletApplied; Book.WalletSaved(_savedMark); }
        public void Reload()
        {
            P2Book b; string err; Expect(P2Book.TryDeserialize(Book.Serialize(3), 3, out b, out err), "file: " + err); Book = b;
            P1 = new Dictionary<int, int>(_savedP1); Money = _savedMoney; uint max;
            foreach (var e in Book.ReplayWallet(_savedMark, out max)) Money = WalletRules.Apply(Money, e.Delta);
            Book.WalletApplied = max;
        }
        public void Both(int id, int money) { Expect(Of(id) == 1 && Book.Rec.CountOf(id) == 1 && Book.Grants.Count == 0 && Money == money, "P1 " + Of(id) + " P2 " + Book.Rec.CountOf(id) + " owed " + Book.Grants.Count + " money " + Money); Expect(Frame() == 0, "settled"); }
    }

    static void Found()
    {
        var h = new Host(); h.P1[184] = 1;
        Expect(h.Frame() == 1 && h.Frame() == 0 && h.Claim() == 1, "one unit offered"); h.Both(184, 10000); Expect(h.Book.WalletLog.Count == 0, "free");
    }
    static void FoundByP2()
    {
        var h = new Host(); Expect(h.Book.ItemTxn(1, 234, +1) == ProposalCode.Accepted, "pickup"); Expect(h.Frame() == 1, "P1 served"); h.Both(234, 10000);
        h = new Host(); Expect(h.Report(h.BuyReport(451, 1500)) == ProposalCode.Accepted && h.Frame() == 1, "purchase"); h.Both(451, 8500);
    }
    static void Unearned()
    {
        Expect(new Host().Frame() == 0, "nothing held, nothing given");
        foreach (int id in HeistPlans.Ids) Expect(HeistPlans.Decide(0, 0, false, 0) == PlanStep.None && !HeistPlans.Owned(0, 0, false, 0), "plan " + id);
        string s = Member(Src("Plugin", "Player2Sync.cs"), "void PlanFrame()"); Expect(!s.Contains("Story") && !s.Contains("_get("), "the decision reads held units only");
        var h = new Host(); h.P1[6] = 1; h.P1[11] = 1; Expect(h.Frame() == 0, "tools stay each player's own");
    }
    static void Stored()
    {
        var h = new Host(); h.Store[407] = 1; Expect(h.Frame() == 0 && h.Owned(407) && !h.BuyP1(407, 2500) && h.Money == 10000, "stored: no copy, no second purchase");
        h.P1[407] = 1; h.Store[407] = 0; Expect(h.Frame() == 1 && h.Claim() == 1, "taken out: shared"); h.Both(407, 10000);
    }
    static void BuyP1()
    {
        var h = new Host(); Expect(h.BuyP1(437, 2000), "bought"); Expect(h.Book.Owed(437) && h.Book.WalletLog.Count == 1 && h.Book.WalletLog[0].Delta == -2000 && h.Money == 8000, "unit + price together");
        Expect(!h.BuyP1(437, 2000) && h.Money == 8000, "second click"); h.Claim(); h.Both(437, 8000);
        uint s; Expect(!h.Book.PlanPurchase(6, 100, out s) && s == 0 && h.Book.WalletLog.Count == 1, "other items never enter this path");
    }
    static void BuyBoth()
    {
        var h = new Host(); var late = h.BuyReport(451, 1500);                      // both pages open, Player 1 processed first
        Expect(h.BuyP1(451, 1500) && h.Report(late) == ProposalCode.Stale && h.Money == 8500 && h.Book.Rec.CountOf(451) == 0, "second purchase refused whole"); h.Claim(); h.Both(451, 8500);
        h = new Host(); Expect(h.Report(h.BuyReport(451, 1500)) == ProposalCode.Accepted && !h.BuyP1(451, 1500), "Player 2 first: Player 1's click is not started"); h.Frame(); h.Both(451, 8500);
    }
    static void QuitUnsaved()
    {
        foreach (bool claimed in new[] { false, true })
        {
            var h = new Host(); h.Save(); h.BuyP1(407, 2500); if (claimed) h.Claim(); h.Reload();
            Expect(h.Money == 7500 && h.Of(407) == 0, "price stays paid: " + h.Money); h.Frame(); h.Claim(); h.Both(407, 7500);
            h.Save(); h.Reload(); h.Both(407, 7500);
        }
    }
    static void Repair()
    {
        foreach (int id in HeistPlans.Ids)
        {
            var h = new Host(); h.P1[id] = 1; h.Save(); h.Reload(); h.Frame(); h.Claim(); h.Both(id, 10000);
            h = new Host(); h.Book.ItemTxn(1, id, +1); h.Save(); h.Reload(); h.Frame(); h.Both(id, 10000);
        }
    }
    static void Reconnect()
    {
        var h = new Host(); h.P1[184] = 1; h.Save(); h.Frame(); h.Reload(); Expect(h.Book.Owed(184) && h.Frame() == 0, "still owed once");
        var g = h.Book.Grants[0]; uint txn = h.Book.Rec.AppliedTxn + 1;
        Expect(h.Book.ClaimGrant(txn, g.Id, 184) == ProposalCode.Accepted && h.Book.ClaimGrant(txn, g.Id, 184) == ProposalCode.Unchanged && h.Book.ClaimGrant(txn + 1, g.Id, 184) == ProposalCode.Stale, "exactly once"); h.Both(184, 10000);
    }
    static void OwedAndPicked()
    {
        var h = new Host(); h.P1[234] = 1; h.Frame(); Expect(h.Book.ItemTxn(1, 234, +1) == ProposalCode.Accepted && h.Frame() == 1, "owed unit dropped"); h.Both(234, 10000);
    }
    static void FailedWrite()
    {
        var h = new Host(); h.BuyP1(451, 1500); var m = h.Book.Mark(); uint s; Expect(h.Book.PlanPurchase(437, 2000, out s), "second plan"); h.Book.Restore(m);
        Expect(h.Book.Grants.Count == 1 && !h.Book.Owed(437) && h.Book.WalletLog.Count == 1 && h.Book.WalletSeq == h.Book.WalletLog[0].Seq, "undone");
    }
    static void OnlyDuplicates()
    {
        var h = new Host(); h.P1[451] = 1; h.Frame(); h.Claim(); var tool = h.BuyReport(6, 300);
        Expect(h.Report(tool) == ProposalCode.Accepted && h.Report(tool) == ProposalCode.Unchanged && h.Money == 9700, "ordinary purchase, retransmitted");
        var late = h.BuyReport(437, 2000); late.Rev--; Expect(!HeistPlans.Bought(h.Book.Rec, late, 437), "an outdated report is judged by the revision rule");
    }

    // ---------------------------------------------------------------------------------------------- real scene files
    static Assembly _asm; static Type T(string n) { if (_asm == null) { Expect(_managed != null, "Managed folder required"); _asm = Assembly.LoadFrom(Path.Combine(_managed, "Assembly-CSharp.dll")); } return _asm.GetType(n, false); }
    static string Data { get { return Path.GetDirectoryName(_managed.TrimEnd('\\', '/')); } }
    static Dictionary<string, object> Fields(SerializedAssetFile f, SerializedAssetFile.ObjInfo o, Type t, params string[] want)
    {
        var m = typeof(SceneCatalogBuilder).GetMethod("ParseBehaviour", BindingFlags.Static | BindingFlags.NonPublic);
        return (Dictionary<string, object>)m.Invoke(null, new object[] { f, o, t, new HashSet<string>(want) });
    }
    static Type Script(SerializedAssetFile f, SerializedAssetFile.ObjInfo o, Dictionary<string, Dictionary<long, Type>> cache)
    {
        var r = f.At(o); AssetRead.Ptr(r); r.ReadByte(); AssetRead.Align4(r); var sp = AssetRead.Ptr(r);
        return (Type)typeof(SceneCatalogBuilder).GetMethod("ScriptType", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { f, sp, cache, Data, (Func<string, Type>)T });
    }
    static readonly Dictionary<int, ItemFacts> _facts = new Dictionary<int, ItemFacts>();
    static void Heists()
    {
        // scene 1 = MainScene of the hideout board: heist location -> required items, page items
        var want = new Dictionary<int, string>
        {
            { HeistRegions.GunRange, "19|437,437,437" }, { HeistRegions.DrugFarm, "1,6|451,451,451" }, { HeistRegions.Museum, "5,19|407,407,407" }, { HeistRegions.Warehouse, "6,184|184,184,184" },
            { HeistRegions.Forestside, "19,377|" }, { HeistRegions.Mansion, "1,3,6|" }, { HeistRegions.Bank, "11,95,234|234,234,234" }
        };
        var cache = new Dictionary<string, Dictionary<long, Type>>(StringComparer.OrdinalIgnoreCase); int n = 0; var used = new HashSet<int>();
        using (var f = new SerializedAssetFile(Path.Combine(Data, "level1")))
        {
            var types = new Dictionary<long, Type>(); var infos = f.Objects.Where(o => o.ClassId == 114).ToList(); foreach (var o in infos) types[o.PathId] = Script(f, o, cache);
            var ids = new Dictionary<long, int>();
            foreach (var o in infos.Where(o => types[o.PathId] == T("ItemID")))
            {
                var v = Fields(f, o, T("ItemID"), "item_ID", "is_heavy", "isCar", "isDrone", "isStoryItem", "isMissionItem", "is_special", "isTool", "cant_sell", "max_amount"); int id = (int)v["item_ID"]; ids[o.PathId] = id;
                if (HeistPlans.Is(id)) { Expect((bool)v["cant_sell"], "plan " + id + " cannot be sold"); _facts[id] = new ItemFacts { Known = true, Heavy = (bool)v["is_heavy"], Drone = (bool)v["isDrone"], Car = (bool)v["isCar"], Mission = (bool)v["isMissionItem"], Special = (bool)v["is_special"], Tool = (bool)v["isTool"], Story = (bool)v["isStoryItem"], MaxAmount = (int)v["max_amount"] }; }
            }
            Func<object, int> item = p => { int id; return ids.TryGetValue(((PPtr)p).PathId, out id) ? id : 0; };
            foreach (var o in infos.Where(o => types[o.PathId] == T("Heist")))
            {
                var v = Fields(f, o, T("Heist"), LocationField(), "requiredItemIDs", "itemID_unlocksTenants", "itemID_unlocksLoot", "itemID_unlocksHints");
                int loc = Convert.ToInt32(v[LocationField()]); var req = ((List<PPtr>)v["requiredItemIDs"]).Select(p => item(p)).OrderBy(x => x).ToList();
                var pages = new[] { "itemID_unlocksTenants", "itemID_unlocksLoot", "itemID_unlocksHints" }.Select(k => item(v[k])).Where(x => x != 0).ToList();
                string got = string.Join(",", req) + "|" + string.Join(",", pages); Expect(want.ContainsKey(loc) && want[loc] == got, "heist " + loc + ": " + got);
                foreach (int id in pages) { Expect(HeistPlans.Is(id), "page item " + id); used.Add(id); } n++;
            }
        }
        Expect(n == 7 && used.SetEquals(HeistPlans.Ids) && _facts.Count == 5, n + " heists, plans " + string.Join(",", used));
    }
    static string LocationField() { return T("Heist").GetFields().Single(x => x.FieldType == typeof(int) && x.Name.ToLowerInvariant().Contains("loc")).Name; }
    static void Pickups()
    {
        Expect(_facts.Count == 5, "item facts from H1"); var found = new Dictionary<int, List<string>>(); int story = 0;
        foreach (var r in SceneCatalogBuilder.BuildAll(Data, T, null))
        {
            Expect(r.Error == null, r.Scene + ": " + r.Error);
            foreach (var e in r.Loot.Entries)
            {
                string why; if (!HeistPlans.Is(e.ItemId)) { if (!HeistRegions.Is(e.Ns) && !MissionItems.IsMission(e) && (e.Flags & (LootRules.Blocking | LootFlags.Money)) == 0) { story++; Expect(LootRules.Classify(e, new ItemFacts { Known = true, Story = true }, out why) == LootClass.Excluded, "story item " + e.ItemId); } continue; }
                var c = LootRules.Classify(e, _facts[e.ItemId], out why); Expect(c == LootClass.LiveOnly || c == LootClass.UniqueValuable || c == LootClass.Valuable, r.Scene + " " + e.Name + ": " + why);
                List<string> l; if (!found.TryGetValue(e.ItemId, out l)) found[e.ItemId] = l = new List<string>(); l.Add(r.Scene + "/" + e.Name);
            }
        }
        Expect(story > 100 && found.ContainsKey(184) && found[184].Any(x => x.EndsWith("/warehousePlan")) && found.ContainsKey(234) && found[234].Any(x => x.EndsWith("/BankPlan1")), "plan pickups: " + string.Join("; ", found.Select(k => k.Key + "=" + string.Join(",", k.Value))));
    }

    // ---------------------------------------------------------------------------------------------- original IL
    static IEnumerable<Instruction> Il(string asm, string type, string method) { return AssemblyDefinition.ReadAssembly(Path.Combine(_managed, asm)).MainModule.GetType(type).Methods.Single(m => m.Name == method).Body.Instructions; }
    static bool Uses(IEnumerable<Instruction> il, string member) { return il.Any(i => i.Operand is MemberReference && ((MemberReference)i.Operand).Name == member); }
    static void Originals()
    {
        var s = Il("Assembly-CSharp.dll", "HeistManager", "SelectHeist").ToList(); Expect(Uses(s, "requiredItemIDs") && Uses(s, "item_amount") && Uses(s, "itemID_unlocksHints") && !Uses(s, "item_amount_locker"), "requirements = own backpack");
        var e = Il("Assembly-CSharp.dll", "HeistManager", "EnableHeistUI").ToList(); Expect(Uses(e, "SelectHeist") && Uses(e, "CheckStory"), "opening refreshes");
        var b = Il("Assembly-CSharp.dll", "Shop_Manager", "Buy_Item").ToList(); Expect(Uses(b, "moneyAm") && Uses(b, "SelectedNew") && !Uses(b, "allow_only_one") && !Uses(b, "item_amount_locker"), "no ownership check in the purchase");
    }
    static void MaxSpeed()
    {
        var a = AssemblyDefinition.ReadAssembly(Path.Combine(_managed, "AstarPathfindingProject.dll")).MainModule; var rich = a.GetType("Pathfinding.RichAI"); bool prop = false, field = false;
        for (var t = rich; t != null; t = t.BaseType != null ? a.GetType(t.BaseType.FullName) : null) { prop |= t.Properties.Any(p => p.Name == "maxSpeed"); field |= t.Fields.Any(x => x.Name == "maxSpeed" && x.IsPublic && x.FieldType.FullName == "System.Single"); }
        Expect(field && !prop, "field " + field + " property " + prop);
        Expect(Il("Assembly-CSharp.dll", "MannequinAI", "Update").Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "maxSpeed"), "the original writes the field");
        string c = Src("Plugin", "NerCreatures.cs"); Expect(c.Contains("Fast.Setter<float>(agentF.FieldType, \"maxSpeed\")") && c.Contains("if (missing != null) throw") && !c.Contains("AccessTools.Property(agentF"), "bound as a field, validation strict");
    }

    // ---------------------------------------------------------------------------------------------- source wiring + runtime
    static string Src(string dir, string file)
    {
        var d = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && d != null; i++) { var p = Path.Combine(d, "src", dir, file); if (File.Exists(p)) return File.ReadAllText(p).Replace("\r\n", "\n"); d = Path.GetDirectoryName(d.TrimEnd('\\', '/')); }
        throw new Exception("source not found: " + file);
    }
    static string Member(string s, string decl)
    {
        int a = s.IndexOf(decl, StringComparison.Ordinal); Expect(a >= 0, "source: " + decl); int line = s.LastIndexOf('\n', a) + 1; string pad = s.Substring(line, a - line); pad = pad.Substring(0, pad.Length - pad.TrimStart().Length);
        int b = s.IndexOf("\n" + pad + "}", a, StringComparison.Ordinal); Expect(b > a, "end of " + decl); return s.Substring(a, b - a);
    }
    static void RestingResident()
    {
        // agentOn, lodOff, outDisabled, sleeping, lyingDown, sitting
        Expect(ResidentResume.StuckAgent(false, false, false, false, false, false), "near, awake, standing, agent off: reported");
        Expect(!ResidentResume.StuckAgent(false, false, false, true, false, false) && !ResidentResume.StuckAgent(false, false, false, false, true, false) && !ResidentResume.StuckAgent(false, false, false, false, false, true), "asleep / lying down / seated");
        Expect(!ResidentResume.StuckAgent(false, true, false, false, false, false) && !ResidentResume.StuckAgent(false, false, true, false, false, false) && !ResidentResume.StuckAgent(true, false, false, false, false, false), "far / out of the house / navigating");
        // the original switches the agent off right after reading each of these states
        var u = Il("Assembly-CSharp.dll", "AI", "Update").ToList(); Func<Instruction, OpCode, string, bool> fld = (i, op, n) => i.OpCode == op && ((FieldReference)i.Operand).Name == n;
        foreach (var f in new[] { "isSleeping", "isSitting", "sitting" })
            Expect(Enumerable.Range(0, u.Count - 8).Any(k => fld(u[k], OpCodes.Ldfld, f) && AgentOff(u, k + 1, 10)), "original: " + f + " -> agent off");
        Expect(Enumerable.Range(0, u.Count - 8).Any(k => fld(u[k], OpCodes.Stfld, "lyingDown") && AgentOff(u, k + 1, 10)), "original: lyingDown -> agent off");
        Expect(Member(Src("Plugin", "NerResidents.cs"), "public override int Check(").Contains("ResidentResume.StuckAgent("), "the self-test uses the rule");
    }
    static bool AgentOff(List<Instruction> il, int from, int n)
    {
        for (int i = Math.Max(from, 2); i < Math.Min(il.Count, from + n); i++) if (il[i].Operand is MethodReference && ((MethodReference)il[i].Operand).Name == "set_enabled" && il[i - 1].OpCode == OpCodes.Ldc_I4_0 && il[i - 2].Operand is FieldReference && ((FieldReference)il[i - 2].Operand).Name == "agent") return true;
        return false;
    }
    static void Wiring()
    {
        var p = Src("Plugin", "Player2Sync.cs"); var rep = Member(p, "ProposalCode HostReport(P2Inventory rep)");
        Expect(rep.IndexOf("DuplicatePlan(rep)") < rep.IndexOf("_book.AcceptReport("), "duplicate check before the commit"); Expect(Member(p, "void HostFrame(object gm)").Contains("PlanFrame()"), "host frame");
        var buy = Member(p, "internal void HostPlanBought(int itemId, int price)"); Expect(buy.IndexOf("WriteNow()") < buy.IndexOf("WalletApplied = seq") && buy.Contains("_book.Restore(mark)"), "durable before it counts");
        var h = Src("Plugin", "HeistPlanSync.cs"); Expect(Member(h, "static bool BuyPrefix(").Contains("PlanOwned(id)") && Member(h, "void Refresh()").Contains("_select.Invoke"), "shop guard + board refresh");
        Expect(Member(Src("Plugin", "WorldLootSync.cs"), "void ClaimGrants(double now)").Contains("ge.Rev != _grantRev"), "a new grant is claimed at once"); Expect(Src("Plugin", "Plugin.cs").Contains("new HeistPlanSync(") && Src("Plugin", "Plugin.cs").Contains("Release(ref _plans"), "installed and released");
    }
    static void GameRuntime()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory, plugin = Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\', '/')), "plugin");
        var psi = new ProcessStartInfo(Path.Combine(dir, "TS2MP.MonoHost.exe"), "\"" + _managed.TrimEnd('\\') + "\" \"" + Path.Combine(dir, "TS2MP.MonoProbe.exe") + "\" \"" + plugin + "\" \"" + dir.TrimEnd('\\') + "\"") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using (var pr = Process.Start(psi))
        {
            var err = pr.StandardError.ReadToEndAsync(); string o = pr.StandardOutput.ReadToEnd(); Expect(pr.WaitForExit(60000), "timeout");
            Expect(pr.ExitCode == 0 && o.Contains("OK NerCreatures PsSites=12 SightSites=1") && o.Contains("OK HeistPlanSync"), "exit " + pr.ExitCode + ": " + o.Trim() + " " + err.Result.Trim());
        }
    }
}
