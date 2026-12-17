using System;
using System.Collections.Generic;
using System.Linq;
using TS2MP.Shared;

static partial class W114Tests
{
    static void WorldTransfer()
    {
        for (byte owner = 1; owner <= 2; owner++)
        {
            byte next = (byte)(3 - owner);
            var b = new NerLeaseBook();
            var players = new NerPlayer[3];
            players[1] = players[2] = new NerPlayer { Connected = true, FrozenSince = -1 };
            NerLease first, revoke, last;
            Expect(b.Tick(97, (byte)(1 << owner), players, 0, out first) && first.Holds(owner), "first owner");
            players[owner].FrozenSince = 1;
            Expect(b.Tick(97, 6, players, 90, out revoke) && NerTransfer.Advance(first, revoke), "revoked");
            Expect(NerTransfer.Matches(revoke, first.Epoch, owner, true) && !NerTransfer.Matches(revoke, first.Epoch, owner, false), "release only");
            Expect(b.OnRelease(new NerRelease { Region = 97, Epoch = first.Epoch, Slot = owner }, 91, out last) && last.Holds(next), "takeover");
            Expect(NerTransfer.Advance(revoke, last) && !NerTransfer.Advance(last, revoke) && !NerTransfer.Advance(revoke, first) && !NerTransfer.Matches(last, first.Epoch, owner, true), "stale grant/revoke/release");
            var inbound = new NerInbound(97, owner);
            var records = new List<NerRecord>(); var complete = new List<NerRecord>();
            var h = new NerBaselineHeader { Region = 97, Owner = owner, Id = 3, Epoch = 1, Parts = 1 };
            Expect(inbound.OnBaselinePart(h, records, complete), "empty scene");
            h.Id--; Expect(!inbound.OnBaselinePart(h, records, complete), "old baseline");
            h.Id = 4; h.Parts = 2;
            Expect(!inbound.OnBaselinePart(h, records, complete), "partial");
            h.Part++; h.Epoch++;
            Expect(!inbound.OnBaselinePart(h, records, complete) && inbound.NeedsResync, "mixed epoch");
            Expect(NerTransfer.Restore(NerTransfer.Navigation(true), false) && !NerTransfer.Restore(NerTransfer.Navigation(false), true), "native agent state wins over pre-gate LOD");
        }
        var world = Src("Plugin", "NerWorld.cs");
        Expect(!Method(world, "void Release(").Contains("HostCommit(") && Method(world, "void ChangeRegion(").Contains("a.LeaveRegion()"), "no recursion, native caches invalidated");
        foreach (var adapter in new[] { "Residents", "Pedestrians", "Traffic" })
            Expect(Method(Src("Plugin", "Ner" + adapter + ".cs"), "void LeaveRegion(").Contains("_byIid.Clear()"), "rebind " + adapter);
    }
}
