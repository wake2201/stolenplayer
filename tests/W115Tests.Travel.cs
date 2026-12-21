// W11.5 stage 2: first hideout journey. Evidence (0.1.1 run): P1 reached the hideout on foot at story6a (TRAVEL P1 #2
// "no car") because the starter Ranger was missing (stage 1); P2's log contains no refused or blocked travel, and its later
// on-foot request (#278) was granted exactly like P1's. These cases pin the original on-foot openers and the host's
// symmetric decision so a later change cannot give Player 2 fewer travel permissions than Player 1.
using System;
using System.Linq;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W115Tests
{
    static partial void RegisterTravel()
    {
        Run("T2.01 original on-foot travel openers: MapBorder.OnTriggerEnter and the ExitMapDoor interaction open the menu with no story / car gate (only drone + caughtUp + delivery)", OnFootOpenersIl);
        Run("T2.02 town selection hides the home button only for block_home_button of the CURRENT stage (followed from the host on both PCs)", HomeButtonIl);
        Run("T2.03 host decides an on-foot hideout trip identically for P1 and P2 (grant None, destination Hideout, no car moved)", SymmetricOnFoot);
        Run("T2.04 after the prologue handover P2 travels with the starter car when P1 is elsewhere, and joins on foot when P1 stays with it", StarterCarForP2);
    }

    static void OnFootOpenersIl()
    {
        var mb = Il("MapBorder", "OnTriggerEnter");
        Expect(LoadsString(mb, "Player") && LoadsString(mb, "PlayerMapTrigger") && Calls(mb, "PlayerScript::OpenTownSelectionNoDelay"), "MapBorder opens the menu for the player's collider");
        Expect(!mb.Any(i => i.Operand is Mono.Cecil.FieldReference && ((Mono.Cecil.FieldReference)i.Operand).FullName.Contains("Story")), "no story gate in MapBorder");
        var upd = Il("PlayerScript", "Update");
        int door = upd.FindIndex(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "ExitMapDoor");
        Expect(door > 0 && upd.Skip(door).Take(30).Any(i => i.Operand is Mono.Cecil.MethodReference && ((Mono.Cecil.MethodReference)i.Operand).Name == "OpenTownSelectionNoDelay"), "ExitMapDoor + interact opens the menu");
        var open = Il("PlayerScript", "OpenTownSelectionNoDelay");
        Expect(open.Any(i => i.Operand is Mono.Cecil.FieldReference && ((Mono.Cecil.FieldReference)i.Operand).Name == "caughtUp"), "caughtUp is the only player gate on foot");
    }

    static void HomeButtonIl()
    {
        var t = T("PlayerScript").NestedTypes.First(n => n.Name.StartsWith("<ShowTownSelection>"));
        var il = t.Methods.First(m => m.Name == "MoveNext").Body.Instructions.ToList();
        int i = il.FindIndex(x => x.Operand is Mono.Cecil.FieldReference && ((Mono.Cecil.FieldReference)x.Operand).Name == "block_home_button");
        Expect(i > 2 && il[i - 1].Operand is Mono.Cecil.FieldReference && ((Mono.Cecil.FieldReference)il[i - 1].Operand).Name == "currentStoryScript", "home button gate reads StoryManager.currentStoryScript (the followed stage)");
        Expect(!StoryRules.ClientStrippedFlags.Contains("block_home_button") && !StoryRules.ClientStrippedFlags.Contains("unlock_hillville"), "travel gates are never stripped from Player 2's stage");
    }

    static TravelGrant Client(WorldHost wh, uint id, int dest, ushort car)
    {
        uint rev; int sr; float sh;
        var p = new StateEntry { Scope = StateScope.Player, ScopeArg = 2, Key = WorldKeys.Travel, Value = new TravelRequest { Dest = dest, Car = car, Pose = new ParkRecord { Region = Regions.None, Fuel = -1 } }.ToBytes() };
        Expect(wh.HandleProposal("client-1", 2, id, p, 0, out rev, out sr, out sh) == ProposalCode.Accepted, "client travel accepted");
        TravelGrant g; var e = wh.Reg.Get(StateScope.Player, 2, WorldKeys.TravelGrant);
        Expect(e != null && TravelGrant.TryParse(e.Value, out g), "client grant committed");
        TravelGrant.TryParse(e.Value, out g);
        return g;
    }

    static void SymmetricOnFoot()
    {
        var a = Fleet(Madison, Hideout, Madison, Madison);
        var g1 = HostTravel(a, Hideout, VehicleIds.None);
        var b = Fleet(Madison, Hideout, Madison, Madison);
        var g2 = Client(b, 278, Hideout, VehicleIds.None);
        Expect(g1.Outcome == g2.Outcome && g1.Dest == Hideout && g2.Dest == Hideout && g2.Outcome == TravelOutcome.None, "same decision for both slots: " + g1 + " / " + g2);
        Expect(R(a, Ranger).Region == Madison && R(b, Ranger).Region == Madison, "on foot: no car moves");
    }

    static void StarterCarForP2()
    {
        var wh = Fleet(Hideout, Hideout, Intro, Regions.None);
        HostTravel(wh, Madison, Ranger); Arrive(wh, 1, Madison);
        wh.SetPlayerRegion(2, Madison, 3);
        wh.Fleet.ReassignHolders(s => RegionDirectory.RegionOf(wh.Reg, s), wh.Outbox);
        var stay = Client(wh, 300, Hideout, Ranger);
        Expect(stay.Outcome == TravelOutcome.None && R(wh, Ranger).Region == Madison, "P1 stays in MadisonSt: the region car stays with P1 (P2 walks): " + stay);
        Arrive(wh, 1, Hillville);
        wh.Fleet.ReassignHolders(s => RegionDirectory.RegionOf(wh.Reg, s), wh.Outbox);
        var take = Client(wh, 301, Hideout, Ranger);
        Expect(take.Outcome == TravelOutcome.Carry && take.Car == Ranger, "P1 gone: P2 may take the starter car to the hideout: " + take);
    }
}
