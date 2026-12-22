// W11.6 stage 4: drone / tool upgrades of Player 2 (host NullReferenceException in ShopSync.All).
using System.Linq;
using Mono.Cecil;
using TS2MP.Shared;

static partial class W116Tests
{
    static partial void RegisterShop()
    {
        Run("P4.01 original: DroneUpgrade and UpgradeItem are plain classes (no Unity object, FindObjectsOfTypeAll finds none); their owners are components", PlainClasses);
        Run("P4.02 every type the shop enumerates as a scene object is a Unity component", ShopComponents);
        Run("P4.03 flyby_upgrade3 (300 $): accepted once at the original price, refused when owned, too expensive or at another price", DronePurchase);
        Run("P4.04 the host finishes story12 with the purchase only at that stage; a failed delivery charges nothing; every request gets an answer", ShopGlue);
    }

    static bool IsUnity(string type) { for (var t = T(type); t != null; t = t.BaseType != null && t.BaseType.Scope == t.Module ? t.BaseType.Resolve() : null) if (t.BaseType != null && t.BaseType.FullName.StartsWith("UnityEngine.")) return true; return false; }

    static void PlainClasses()
    {
        Expect(!IsUnity("DroneUpgrade") && !IsUnity("UpgradeItem"), "plain serializable"); Expect(IsUnity("DroneTech") && IsUnity("UpgradeIt"), "owning components");
        Expect(T("DroneShopScript").Fields.Any(f => f.Name == "drone_upgrades") && T("DroneTech").Fields.Any(f => f.Name == "drone_scripts") && T("UpgradeIt").Fields.Any(f => f.Name == "upgradeItems"), "lists");
    }

    static void ShopComponents()
    {
        var s = Src("src", "Plugin", "ShopSync.cs");
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(s, @"\bAll\((_\w+)\)"))
        {
            var b = System.Text.RegularExpressions.Regex.Match(s, m.Groups[1].Value + " = AccessTools\\.TypeByName\\(\"(\\w+)\"\\)"); Expect(b.Success, "binding of " + m.Groups[1].Value);
            Expect(IsUnity(b.Groups[1].Value), b.Groups[1].Value + " is a component");
        }
    }

    static void DronePurchase()
    {
        string why; var r = new ShopRequest { Kind = ShopKind.DroneUpgrade, Pref = "flyby_upgrade3", Value = 1, Price = 300, Nonce = 1 }; var f = new ShopFacts { Found = true, Current = 0, HostPrice = 300, Cash = 2000 };
        Expect(ShopRules.Decide(r, f, out why) == ProposalCode.Accepted && ShopRules.CashDelta(r) == -300, "accepted: " + why);
        f.Current = 1; Expect(ShopRules.Decide(r, f, out why) != ProposalCode.Accepted, "owned"); f.Current = 0; f.Cash = 299; Expect(ShopRules.Decide(r, f, out why) != ProposalCode.Accepted, "cash");
        f.Cash = 2000; f.HostPrice = 500; Expect(ShopRules.Decide(r, f, out why) != ProposalCode.Accepted, "price"); f.Found = false; Expect(ShopRules.Decide(r, f, out why) != ProposalCode.Accepted, "unknown");
    }

    static void ShopGlue()
    {
        var s = Src("src", "Plugin", "ShopSync.cs"); Expect(s.Contains("StorySync.Instance.AdvanceIfStage(_dUpStory(target))"), "story12"); Expect(Calls(Il("DroneUpgradePanel", "BuyUpgrade"), "StoryManager::AdvanceStory"), "original step");
        Expect(s.Contains("_setMoney(ps, before); _refused++;"), "failed delivery restores the cash"); Expect(Src("src", "Plugin", "WorldSync.cs").Contains("failed on the host: answered Invalid"), "always answered");
    }
}
