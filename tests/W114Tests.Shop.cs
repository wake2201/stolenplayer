// W11.4 phase 7 tests: host-authoritative shop purchases (car engine / traction / brakes / paint, tool upgrades, drone upgrades,
// drone restore, shares) - one charge on the shared cash, campaign values published and applied on the original components.
// 0.38.3: WalletPolicy refused every one of them on Player 2 (P7.03 listed them as REFUSED) - the buttons did nothing.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W114Tests
{
    static void Phase7Shop()
    {
        Run("P7.04 shop rules: next original level only (car + tool incl. the colour wrap), price = the host's original price, shared cash checked, shares at the host market value with the holding checked, a repeated request is Unchanged (never charged twice); 0.38.3 refused all of them (negative control)", ShopRulesTest);
        Run("P7.05 wire + record: ShopRequest / ShopBook round trip, malformed refused, record paged (8 x 1 KB), never truncated", ShopWire);
        Run("P7.06 original IL (Cecil 1.27c): price formula RefreshUpgrades (price x (level + 1), 50 with reward_car_service), UpgradeIt level rule, SaveNewPref keys, share value keys random per PC (SetNewValue), money checks DroneUpgradePanel / RestoreDrone", ShopIl);
        Run("P7.07 production: ShopSync binds verified members, claims the HostTxn rows before WalletSync, client prefix fails closed, original re-run with money netted out (price pre-credited for the original's own check), host decides on its original objects and publishes, client applies through RefreshUpgradesOnCar / SetColorRenderer / SetPricesToZero, client market only from the host", ShopProductionScan);
    }

    static void ShopRulesTest()
    {
        string why;
        var r = new ShopRequest { Kind = ShopKind.CarEngine, Nonce = 1, Pref = "car_engine_up", Value = 2, Price = 3000 };
        var f = new ShopFacts { Found = true, Current = 1, Max = 3, HostPrice = 3000, Cash = 5000 };
        Expect(ShopRules.Decide(r, f, out why) == ProposalCode.Accepted, "next engine level: " + why);
        Expect(ShopRules.CashDelta(r) == -3000 && ShopRules.NewValue(r, f) == 2, "charge once, level 2");
        var f2 = f; f2.Current = 2; Expect(ShopRules.Decide(r, f2, out why) == ProposalCode.Unchanged, "same level again = Unchanged (not charged twice)");
        var r3 = r; r3.Value = 3; Expect(ShopRules.Decide(r3, f, out why) == ProposalCode.Stale, "skipping a level refused");
        var fm = f; fm.Current = 3; var rm = r; rm.Value = 4; Expect(ShopRules.Decide(rm, fm, out why) == ProposalCode.Stale, "beyond max refused: " + why);
        var poor = f; poor.Cash = 2999; Expect(ShopRules.Decide(r, poor, out why) == ProposalCode.Stale, "shared cash below the price");
        var cheap = r; cheap.Price = 10; Expect(ShopRules.Decide(cheap, f, out why) == ProposalCode.Stale, "client price != host price");
        Expect(ShopRules.CarUpgradeCost(1500, 1, false) == 3000 && ShopRules.CarUpgradeCost(1500, 1, true) == 50, "price x (level + 1) / 50 with reward_car_service");
        // tool upgrades (UpgradeIt.BuyUpgrade level rule)
        Expect(ShopRules.ToolNext(0, 3, false) == 1 && ShopRules.ToolNext(2, 3, false) == 3 && ShopRules.ToolNext(3, 3, false) == 3, "capped at upgradesAmount");
        Expect(ShopRules.ToolNext(2, 3, true) == 3 && ShopRules.ToolNext(3, 3, true) == 0, "colour item wraps to 0");
        var t = new ShopRequest { Kind = ShopKind.ToolUpgrade, Pref = "lockpick_up", Value = 0, Price = 0, Nonce = 2 };
        Expect(ShopRules.Decide(t, new ShopFacts { Found = true, Current = 3, Max = 3, ChangeColor = true, HostPrice = 0, Cash = 0 }, out why) == ProposalCode.Accepted, "colour wrap accepted: " + why);
        // drone upgrade
        var d = new ShopRequest { Kind = ShopKind.DroneUpgrade, Pref = "drone_up_1", Value = 1, Price = 2000, Nonce = 3 };
        Expect(ShopRules.Decide(d, new ShopFacts { Found = true, Current = 0, HostPrice = 2000, Cash = 2000 }, out why) == ProposalCode.Accepted, "drone upgrade");
        Expect(ShopRules.Decide(d, new ShopFacts { Found = true, Current = 1, HostPrice = 2000, Cash = 9000 }, out why) == ProposalCode.Unchanged, "bought once");
        // shares at the host's market value
        var sb = new ShopRequest { Kind = ShopKind.SharesBuy, Pref = "Acme_playershares", Amount = 5, Price = 500, Nonce = 4 };
        var sf = new ShopFacts { Found = true, Held = 2, HostPrice = 100, Cash = 600 };
        Expect(ShopRules.Decide(sb, sf, out why) == ProposalCode.Accepted && ShopRules.NewValue(sb, sf) == 7, "buy 5 at 100");
        var sf2 = sf; sf2.HostPrice = 120; Expect(ShopRules.Decide(sb, sf2, out why) == ProposalCode.Stale, "client value differs from the host market -> Stale");
        var ss = new ShopRequest { Kind = ShopKind.SharesSell, Pref = "Acme_playershares", Amount = 3, Price = 300, Nonce = 5 };
        Expect(ShopRules.Decide(ss, sf, out why) == ProposalCode.Stale, "sell 3 with 2 held refused");
        var sf3 = sf; sf3.Held = 4; sf3.Cash = 0; Expect(ShopRules.Decide(ss, sf3, out why) == ProposalCode.Accepted && ShopRules.CashDelta(ss) == 300 && ShopRules.NewValue(ss, sf3) == 1, "sale credits the shared cash");
        // paint: price bounded (ColorButton.priceX lives on the open page only)
        var p = new ShopRequest { Kind = ShopKind.CarPaint, Pref = "car_color", Value = 4, Price = 800, Nonce = 6 };
        Expect(ShopRules.Decide(p, new ShopFacts { Found = true, Max = 10, HostPrice = ShopRules.PaintPriceBound, Cash = 1000 }, out why) == ProposalCode.Accepted, "paint");
        Expect(ShopRules.Decide(p, new ShopFacts { Found = true, Max = 3, HostPrice = ShopRules.PaintPriceBound, Cash = 1000 }, out why) == ProposalCode.Invalid, "unknown colour index");
        Expect(ShopRules.Decide(r, new ShopFacts(), out why) == ProposalCode.Invalid, "no original object on the host");
        Expect(!ShopRules.Publishes(ShopKind.DroneRestore) && ShopRules.Publishes(ShopKind.CarPaint), "restored drone = buyer's item, not a campaign value");
        // NEGATIVE CONTROL: 0.38.3 policy refused these rows; now only the cheat edit is refused
        Expect(WalletPolicy.With(MoneyPolicy.Refuse).Select(w => w.Type + "." + w.Method).SequenceEqual(new[] { "Inventory.EndCheatEdit" }), "only the cheat edit stays refused");
    }

    static void ShopWire()
    {
        var r = new ShopRequest { Kind = ShopKind.SharesSell, Nonce = 77, Price = 1234, Value = 0, Amount = 9, Pref = "Company_playershares" };
        ShopRequest x; Expect(ShopRequest.TryParse(r.ToBytes(), out x) && x.Kind == r.Kind && x.Nonce == 77 && x.Price == 1234 && x.Amount == 9 && x.Pref == r.Pref, "request round trip");
        var bad = r.ToBytes(); bad[1] = 42; Expect(!ShopRequest.TryParse(bad, out x), "unknown kind refused");
        var neg = r; neg.Price = -5; Expect(!ShopRequest.TryParse(neg.ToBytes(), out x), "negative price refused");
        var empty = r; empty.Pref = ""; Expect(!ShopRequest.TryParse(empty.ToBytes(), out x), "empty pref refused");
        Expect(!ShopRequest.TryParse(new byte[5], out x), "short refused");
        var b = new ShopBook();
        for (int i = 0; i < 40; i++) b.Set(i % 2 == 0 ? ShopKind.CarEngine : ShopKind.StockValue, "pref_number_" + i.ToString("00") + "_upgrade", i);
        var pages = b.EncodePages(StateEntry.MaxValueBytes); Expect(pages != null && pages.Count == ShopBook.MaxPages && pages.All(pg => pg.Length <= StateEntry.MaxValueBytes), "40 entries paged within " + StateEntry.MaxValueBytes + " B");
        var all = new ShopBook(); foreach (var pg in pages) Expect(ShopBook.TryDecodeAppend(pg, all), "page decodes"); Expect(all.Count == 40, "all pages = 40 entries (" + all.Count + ")");
        var huge = new ShopBook(); for (int i = 0; i < 400; i++) huge.Set(ShopKind.CarEngine, "a_rather_long_pref_name_for_paging_" + i.ToString("000"), i); Expect(huge.EncodePages(StateEntry.MaxValueBytes) == null, "too many entries -> not published (never truncated)");
        var bytes = b.Encode();
        var back = new ShopBook(); Expect(ShopBook.TryDecode(bytes, back) && back.Count == 40, "record round trip");
        int v; Expect(back.TryGet("pref_number_07_upgrade", out v) && v == 7, "value");
        Expect(!b.Set(ShopKind.StockValue, "pref_number_07_upgrade", 7), "unchanged value not republished");
        Expect(!ShopBook.TryDecode(bytes.Take(bytes.Length - 2).ToArray(), back) && back.Count == 0, "truncated record refused whole");
    }

    static void ShopIl()
    {
        var ru = Body("Whiplist", "RefreshUpgrades");
        Expect(ru.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "reward_car_service") && ru.Any(i => i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == 50), "reward price 50");
        int p = ru.FindIndex(i => IsField(i, "engineUpgradePrice"));
        Expect(p > 0 && ru[p + 1].OpCode == OpCodes.Ldloc_1 && ru[p + 2].OpCode == OpCodes.Ldc_I4_1 && ru[p + 3].OpCode == OpCodes.Add && ru[p + 4].OpCode == OpCodes.Mul, "engineUpgradePrice x (currentEngineUpgrade + 1)");
        var save = Body("CarUpgrades", "SaveNewPref");
        Expect(new[] { "engineUpgradePref", "tractionUpgradePref", "brakeUpgradePref" }.All(f => save.Any(i => IsField(i, f))) && save.Count(i => IsCall(i, "SetInt")) == 3, "upgrade levels = SPrefs keys");
        Expect(Body("CarUpgrades", "Start").Any(i => IsCall(i, "RefreshUpgradesOnCar")), "levels drive the car through RefreshUpgradesOnCar");
        var up = Body("UpgradeIt", "BuyUpgrade");
        Expect(up.Any(i => IsField(i, "changeColor")) && up.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "_cost") && up.Any(i => IsCall(i, "SetPricesToZero")), "tool level rule with the colour wrap");
        Expect(Body("StockCompany", "SetNewValue").Any(i => IsCall(i, "Range")), "share value random per PC (host market published)");
        Expect(Body("StockManager", "BuyShares").Any(i => IsField(i, "playersharespref")), "holding = SPrefs playersharespref");
        var du = Body("DroneUpgradePanel", "BuyUpgrade"); int chk = du.FindIndex(i => IsField(i, "moneyAm"));
        Expect(chk >= 0 && chk < du.FindIndex(i => i.OpCode == OpCodes.Stfld && IsField(i, "moneyAm")), "DroneUpgradePanel checks moneyAm before charging (pre-credit needed on the re-run)");
        Expect(Body("DroneTech", "RestoreDrone").Any(i => IsField(i, "item_amount")), "restored drone = buyer's inventory item");
        Expect(Body("ColorButton", "BuyColor").Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "deductAmountColor")) && Body("Whiplist", "LeaveMechanic").Any(i => IsCall(i, "DeductColorPrice")), "paint charged once on leaving the mechanic");
    }

    static void ShopProductionScan()
    {
        var s = Src("Plugin", "ShopSync.cs"); var missing = new List<string>();
        int n = VerifyMembers(s, new Dictionary<string, string> { { "_whipT", "Whiplist" }, { "_cuT", "CarUpgrades" }, { "_paintT", "CarPaint" }, { "_upItT", "UpgradeIt" }, { "_upItemT", "UpgradeItem" }, { "_dPanelT", "DroneUpgradePanel" }, { "_dUpT", "DroneUpgrade" }, { "_dTechT", "DroneTech" }, { "_dShopT", "DroneShopScript" }, { "_stockT", "StockManager" }, { "_compT", "StockCompany" }, { "gmT", "GameManager" }, { "psT", "PlayerScript" } }, missing);
        Expect(missing.Count == 0 && n >= 50, "members " + n + " missing " + string.Join(", ", missing));
        Expect(Method(s, "static bool ClientPrefix(object __instance, MethodBase __originalMethod)").Contains("if (i == null) return false;"), "fail closed");
        var run = Method(s, "void RunOriginal(Pending p)");
        Expect(run.Contains("_resume = true") && run.Contains("_setMoney(ps, before)") && run.Contains("before + p.Req.Price"), "re-run with money netted out, price pre-credited");
        var hp = Method(s, "ProposalCode HostProposal(byte slot, StateEntry p)");
        Expect(hp.Contains("_answered.TryGetValue(r.Nonce") && hp.Contains("ShopRules.Decide") && hp.Contains("Deliver(r, f, target)"), "host: nonce-idempotent decision on its originals, single delivery");
        var ac = Method(s, "void ApplyClient(ShopBook.Entry x)");
        Expect(ac.Contains("ApplyCar") && ac.Contains("_setColorRenderer.Invoke") && ac.Contains("ApplyTool") && ac.Contains("_setCompValue") && !ac.Contains("_setMoney"), "client applies original components, never money");
        Expect(Method(s, "void ApplyCar(object cu, ShopKind k, int v)").Contains("_refreshOnCar.Invoke"), "RefreshUpgradesOnCar");
        var pl = Src("Plugin", "Plugin.cs");
        int shop = pl.IndexOf("_shop = new ShopSync(node, log, _world)"), wallet = pl.IndexOf("_wallet = new WalletSync(node, log, _world)");
        Expect(shop > 0 && wallet > shop, "ShopSync claims its HostTxn rows before WalletSync installs the client policy");
        Expect(pl.Contains("_shop.Update()") && pl.Contains("Release(ref _shop, \"SHOP\")"), "plugin wiring");
        var t = Src("Shared", "WorldTime.cs");
        Expect(t.Contains("p.Key == WorldKeys.ShopBuy") && t.Contains("p.ScopeArg != senderSlot || senderSlot != 2"), "host routes w114buy only from Player 2 for itself");
        Expect(Src("Plugin", "WorldSync.cs").Contains("ProposalResultHook19(id, code)"), "client answers routed");
    }
}
