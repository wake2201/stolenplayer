// W11.5 stage 8: hearts / death-penalty audit (verify, no rewrite). Evidence: the 0.1.1 two-PC logs (10 LIFE TRANSACTION lines on
// the host, total $2,573) replayed through the shared ledger (src/Shared/Lives.cs).
using System;
using System.IO;
using System.Linq;
using TS2MP.Shared;

static partial class W115Tests
{
    static partial void RegisterHearts()
    {
        Run("H8.01 log replay: the 10 logged deaths through LifeLedger give the logged hearts / percent / penalty, total $2,573", HeartsLogReplay);
        Run("H8.02 exactly once: a repeated death report / reconnect replay charges nothing again; per-player hearts are independent", HeartsExactlyOnce);
        Run("H8.03 shared wealth base, cash-only charge, independent of the respawn destination; HUD view round trip on both PCs", HeartsWealthAndHud);
        Run("H8.04 no test-money refill in an ordinary campaign (developer test / F8 test campaign only, host only)", HeartsNoTestMoney);
    }

    struct LoggedDeath { public byte Slot; public ulong Id; public int HeartsBefore, HeartsAfter, Pct, Cash, Penalty; public bool RefillBefore; }

    static readonly LoggedDeath[] Log011 =
    {   // LogOutput.log (host) lines 1844 .. 5779; RefillBefore = a "legitimate hideout arrival: hearts refilled" of that player before it
        new LoggedDeath { Slot = 1, Id = 0x4995397C45A35B38, HeartsBefore = 2, HeartsAfter = 1, Pct = 5,  Cash = 784,  Penalty = 39 },
        new LoggedDeath { Slot = 2, Id = 0x4E4A4EC802EED553, HeartsBefore = 2, HeartsAfter = 1, Pct = 5,  Cash = 3513, Penalty = 175 },
        new LoggedDeath { Slot = 2, Id = 0x4FEC12E202EF25D6, HeartsBefore = 2, HeartsAfter = 1, Pct = 5,  Cash = 4588, Penalty = 229, RefillBefore = true },   // 4534
        new LoggedDeath { Slot = 1, Id = 0x410610F12CEE3C63, HeartsBefore = 2, HeartsAfter = 1, Pct = 5,  Cash = 4359, Penalty = 217, RefillBefore = true },   // 2005
        new LoggedDeath { Slot = 1, Id = 0x4BF2932A506342B9, HeartsBefore = 1, HeartsAfter = 0, Pct = 5,  Cash = 4222, Penalty = 211 },
        new LoggedDeath { Slot = 1, Id = 0x456292963D31F2AB, HeartsBefore = 0, HeartsAfter = 0, Pct = 10, Cash = 4011, Penalty = 401 },
        new LoggedDeath { Slot = 1, Id = 0x4657F2F99FED4667, HeartsBefore = 0, HeartsAfter = 0, Pct = 10, Cash = 3610, Penalty = 361 },
        new LoggedDeath { Slot = 1, Id = 0x4D0721A747289602, HeartsBefore = 0, HeartsAfter = 0, Pct = 10, Cash = 3249, Penalty = 324 },
        new LoggedDeath { Slot = 1, Id = 0x4579B451EAEC1C8E, HeartsBefore = 0, HeartsAfter = 0, Pct = 10, Cash = 2925, Penalty = 292 },
        new LoggedDeath { Slot = 1, Id = 0x498A155C1F7AE7DA, HeartsBefore = 0, HeartsAfter = 0, Pct = 10, Cash = 3245, Penalty = 324 },
    };

    static void HeartsLogReplay()
    {
        Expect(LifeRules.MaxHearts == 2 && LifeRules.PctWithHeart == 5 && LifeRules.PctNoHeart == 10, "two hearts, 5 % / 10 %");
        var l = LifeLedger.Fresh(0); l.BindP2(205854842);
        int total = 0;
        foreach (var d in Log011)
        {
            if (d.RefillBefore) l.Refill(d.Slot);
            var o = l.Death(d.Slot, d.Id, d.Cash, 0);
            Expect(!o.Replayed && o.HeartsBefore == d.HeartsBefore && o.HeartsAfter == d.HeartsAfter && o.Pct == d.Pct && o.Penalty == d.Penalty && o.CashAfter == d.Cash - d.Penalty,
                "P" + d.Slot + " " + d.Id.ToString("X16") + ": " + o);
            total += o.Penalty;
        }
        Expect(total == 2573, "total " + total + " = the logged $2,573");
        Expect(l.P1.Deaths == 8 && l.P2.Deaths == 2 && l.P1.Hearts == 0 && l.P2.Hearts == 1, "P1 8 / P2 2 deaths; 6 of P1's are the stage-7 jail recapture loop (each a real arrest, charged once each)");
    }

    static void HeartsExactlyOnce()
    {
        var l = LifeLedger.Fresh(0); l.BindP2(1);
        var a = l.Death(2, 0xA1, 1000, 0);
        var again = l.Death(2, 0xA1, 950, 0);   // the same report after a reconnect / repeated callback
        Expect(again.EventId == a.EventId && again.Penalty == a.Penalty && l.P2.Deaths == 1 && l.Replays == 1, "replay answered from the ledger, nothing charged again");
        Expect(l.P1.Hearts == 2, "the other player's hearts untouched");
        // durable across a host reload (ledger encode / decode): the window still knows the event
        LifeLedger back; string why;
        Expect(LifeLedger.TryDecode(l.Encode(), 0, out back, out why), "ledger round trip " + why);
        DeathOutcome k; Expect(back.Known(2, 0xA1, out k) && back.Death(2, 0xA1, 900, 0).Penalty == a.Penalty && back.P2.Deaths == 1, "after a reload the replay is still recognised");
    }

    static void HeartsWealthAndHud()
    {
        int due; int pen = LifeRules.CashPenalty(1000, 3000, 5, out due);
        Expect(due == 200 && pen == 200, "wealth = cash + bank, charged to the cash");
        pen = LifeRules.CashPenalty(100, 3000, 10, out due);
        Expect(due == 310 && pen == 100, "capped at the available cash, the bank is never charged");
        var m = typeof(LifeLedger).GetMethod("Death");
        Expect(m.GetParameters().Length == 4 && m.GetParameters().All(p => p.Name != "region" && p.Name != "destination"), "the penalty has no respawn-destination input (own vehicle / hideout / jail respawn charge alike)");
        var l = LifeLedger.Fresh(0); l.Death(1, 0xB1, 500, 0);
        var v = LifeView.Of(l.P1, true); LifeView vb;
        Expect(LifeView.TryParse(v.ToBytes(), out vb) && vb.Hearts == 1 && vb.Pct == 5 && HeartHudRules.PctText(vb) == HeartHudRules.Pct5 && HeartHudRules.ShowProgress(vb), "HUD view of the host record (both PCs render the same bytes)");
        l.Death(1, 0xB2, 500, 0); v = LifeView.Of(l.P1, true);
        Expect(LifeView.TryParse(v.ToBytes(), out vb) && vb.Hearts == 0 && HeartHudRules.PctText(vb) == HeartHudRules.Pct10, "no heart left -> -10% shown");
        var anchors = new System.Collections.Generic.List<RespawnAnchor>();
        var mate = new TeammateView { Connected = true, HasData = true, SameScene = true, Present = true, Feet = new Vec3(5, 0, 5) };
        RespawnRules.Anchors(true, new Vec3(1, 0, 1), mate, new Vec3[0], new Vec3[0], false, default(Vec3), anchors);
        Expect(anchors.Count > 0 && anchors[0].Kind == AnchorKind.OwnVehicle, "own-vehicle-first respawn kept (first anchor " + (anchors.Count > 0 ? anchors[0].Kind.ToString() : "-") + ")");
    }

    static void HeartsNoTestMoney()
    {
        string root = RepoRoot();
        var dev = File.ReadAllText(Path.Combine(root, "src", "Plugin", "DevTestMode.cs"));
        var plugin = File.ReadAllText(Path.Combine(root, "src", "Plugin", "Plugin.cs"));
        Expect(dev.Contains("static bool Isolated() { return SaveGuard.Armed && SaveGuard.RuntimeCheck(); }") && dev.Contains("if (!Isolated()) return;"), "refill only inside an isolated test save");
        Expect(dev.Contains("bool TopUpActive { get { return !_client && Options.AutoRefill; } }") && dev.Contains("if (_client || (wal != null && wal.IsClient)) return;"), "host only (Player 2 grants nothing)");
        Expect(plugin.Contains("if (args.DevTest) { try { _devTest = new DevTestMode(log); }") && plugin.Contains("_devTest = new DevTestMode(_log, \"F8 multiplayer test campaign, \" + who"), "constructed only for the developer test / F8 test campaign");
        Expect(System.Text.RegularExpressions.Regex.Matches(plugin, "new DevTestMode\\(").Count == 2, "no other construction");
    }
}
