using System;
using System.Collections.Generic;
using TS2MP.Shared;

// NPCFIX (0.1.0-alpha.2 QA): Player 2 perception after the QA4WORLD role-layer changes.
static partial class W114Tests
{
    // QA4WORLD coerced "no lease" into an observer of nobody; QA3SEAT kept the original code of this PC.
    static void NpcRoleWithoutLease()
    {
        var world = Src("Plugin", "NerWorld.cs");
        var role = Method(world, "void UpdateRole(");
        Expect(!role.Contains("want == NerRole.Free) want = NerRole.Observer"), "no lease never gates the natives without a simulator");
        Expect(role.Contains("NerTransfer.HandoverReady(") && role.Contains("_gatedNoSimulator++"), "bounded takeover wait, gated-without-simulator counter");
        Expect(role.Contains("else if (want == NerRole.Free && was != NerRole.Free)"), "free branch returns the natives to the original code");

        // a takeover never waits for a key that has no native on the new simulator, and never longer than the bound
        Expect(NerTransfer.HandoverReady(0, 0), "nothing missing");
        Expect(!NerTransfer.HandoverReady(1, 0.5) && !NerTransfer.HandoverReady(5, NerTransfer.HandoverWaitSeconds - 0.01), "existing native waits for its final state");
        Expect(NerTransfer.HandoverReady(1, NerTransfer.HandoverWaitSeconds), "bounded: the region never stays without a simulator");

        // a revoked holder that left the region still releases; the host accepts a release of a slot not present there
        Expect(world.Contains("|| !Present(x.Region, x.Slot)) && _book.OnRelease(x"), "release of a departed holder accepted");
        Expect(world.Contains("var retry = _retryRelease; _retryRelease = default(NerLease);") &&
               !world.Contains("if (Live && _region == _retryRelease.Region && _leases.TryGetValue(_region, out pending)"), "release retry survives the region change");

        // lease book: the revoked holder keeps the region only while both PCs are present and connected (QA4WORLD unchanged)
        for (byte owner = 1; owner <= 2; owner++)
        {
            byte next = (byte)(3 - owner);
            var b = new NerLeaseBook(); var players = new NerPlayer[3];
            players[1] = players[2] = new NerPlayer { Connected = true, FrozenSince = -1 };
            NerLease l;
            Expect(b.Tick(97, 6, players, 0, out l), "granted");
            byte holder = l.Owner, other = (byte)(3 - holder);
            players[holder].FrozenSince = 1;
            Expect(b.TickConnected(97, 6, players, 90, out l) && l.Phase == NerLeasePhase.Revoking, "revoking");
            Expect(b.TickConnected(97, (byte)(1 << other), players, 91, out l) && l.Phase == NerLeasePhase.Granted && l.Holds(other), "departed holder: grant without its release");
        }
    }

    // The steady-state path P1 simulates / P2 observes is unchanged since QA3SEAT; the drop reasons keep the original order.
    static void NpcActionDelivery()
    {
        Expect(NerActionDrop.Classify(true, false, true, true, true, true) == NerActionDrop.None, "teammate action reaches the original AI");
        Expect(NerActionDrop.Classify(false, false, true, true, true, true) == NerActionDrop.OtherRegion, "other region");
        Expect(NerActionDrop.Classify(true, true, true, true, true, true) == NerActionDrop.OwnAction, "own echo");
        Expect(NerActionDrop.Classify(true, false, false, false, false, false) == NerActionDrop.UnknownEntity, "unknown entity");
        Expect(NerActionDrop.Classify(true, false, true, false, true, true) == NerActionDrop.NoNative, "no native");
        Expect(NerActionDrop.Classify(true, false, true, true, false, true) == NerActionDrop.NotSimulatedHere, "observer: the simulator decides");
        Expect(NerActionDrop.Classify(true, false, true, true, true, false) == NerActionDrop.StaleLife, "stale life");
        var counts = new long[NerActionDrop.Count]; counts[NerActionDrop.NotSimulatedHere] = 3; counts[NerActionDrop.StaleLife] = 1;
        Expect(NerActionDrop.Summary(counts) == "4 (not simulated here 3, stale life 1)" && NerActionDrop.Summary(new long[NerActionDrop.Count]) == "0", "summary");

        var world = Src("Plugin", "NerWorld.cs");
        var on = Method(world, "void OnAction(");
        Expect(on.Contains("NerActionDrop.Classify(") && on.Contains("e.A.OnAction(e, a)") && on.Contains("_replaying = true"), "delivery unchanged after the classification");
        Expect(Method(world, "internal void SendAction(").Contains("Life = e.Rx.Life"), "observer stamps the simulator's life");

        // QA4WORLD navigation bits in NerState.Flags never overlap a kind-specific or common bit
        ushort nav = (ushort)(NerTransfer.AgentKnown | NerTransfer.AgentEnabled);
        ushort used = (ushort)(NerFlags.Active | NerFlags.Ragdoll | NerFlags.Knocked | NerFlags.Alert | NerFlags.Moving | NerFlags.Highlight | 0xFF00);
        Expect((nav & used) == 0, "navigation bits are free");

        // the perception chain of the other player on the simulating PC (QA3SEAT) is intact
        var res = Src("Plugin", "NerResidents.cs");
        var act = Method(res, "public override void OnAction(");
        Expect(act.Contains("Record(g, a.Sender, a.Kind, a.Flags, now)") && act.Contains("EnterContext(e, g, a.Sender)") && act.Contains("_seenCall(o)") && act.Contains("_inHearCall(o)"), "original callbacks in the remote context");
        Expect(Method(res, "void Forward(object ai").Contains("W.SendAction(e, kind.Value"), "observer forwards its player's perception");
        Expect(res.Contains("NPCDIAG P\" + W.Other + \" as resident target") && res.Contains("NPCDIAG resident '") && res.Contains("NPCDIAG observer perception"), "diagnostics");
    }
}
