// 0.1.9 G: the measured optimizations keep their results.
using System;
using System.Collections.Generic;
using TS2MP.Shared;

static partial class W119Tests
{
    static partial void RegisterPerf()
    {
        Run("G.01 shop passes: page / region / scene / request act at once, other revisions at most every 10 s, the last one is never lost", ShopGateRules);
        Run("G.02 the logged revision count (2,131): complete passes before and after", ShopGateLog);
    }
    static void ShopGateRules()
    {
        var g = new ShopGate(); var rev = new uint[ShopBook.MaxPages]; Func<int, uint> page = p => rev[p]; object a = new object(), b = new object();
        Expect(g.Due(5, page, 99, a, false, 0), "first"); Expect(!g.Due(5, page, 99, a, false, 100), "nothing changed: no pass, however late");
        Expect(g.Due(6, page, 99, a, false, 101), "self-heal due"); Expect(!g.Due(7, page, 99, a, false, 102) && !g.Due(7, page, 99, a, false, 110.9), "other revision waits"); Expect(g.Due(7, page, 99, a, false, 111), "and is not lost"); Expect(!g.Due(7, page, 99, a, false, 200), "once");
        rev[3] = 8; Expect(g.Due(8, page, 99, a, false, 200) && !g.Due(8, page, 99, a, false, 200), "purchase at once"); rev[0] = 9; Expect(g.Due(9, page, 99, a, false, 200.01), "next purchase at once");
        Expect(g.Due(9, page, 97, a, false, 200.02) && g.Due(9, page, 97, b, false, 200.03) && g.Due(9, page, 97, b, true, 200.04), "region, scene, request");
    }
    static void ShopGateLog()
    {
        var g = new ShopGate(); var rev = new uint[ShopBook.MaxPages]; Func<int, uint> page = p => rev[p]; var o = new object(); var rnd = new Random(19); int passes = 0; uint head = 1; double t = 0;
        for (int i = 0; i < 2131; i++) { t += rnd.NextDouble() * 4; head++; if (i % 100 == 0) rev[0] = head; if (g.Due(head, page, 99, o, false, t)) passes++; }
        Console.WriteLine("      complete passes over " + t.ToString("0") + " s: 2131 -> " + passes); Expect(passes >= 22 && passes < 500, "passes " + passes);
    }
}
