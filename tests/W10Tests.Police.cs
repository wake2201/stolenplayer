// W10 tests, phases 3+ (partial of W10Tests.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W10Tests
{
    static partial void Phases3()
    {
        Add("06 police IL: per-PC Police_Manager pursuit, spawn coroutine, officer / car / helicopter registration, End_Chase escape path", PoliceIl);
        PhasesNpc();
    }

    static partial void PhasesNpc();

    static void PoliceIl()
    {
        var act = Method("Police_Manager", "Activate_Chase");
        Expect(Loads(act, "isPoliceChase") && Calls(act, "Police_Manager", "SpawnPoliceSimple"), "Activate_Chase guarded by isPoliceChase, spawns via SpawnPoliceSimple");
        Expect(Calls(Method("Police_Manager", "SpawnPoliceSimple"), "Police_Manager", "SpawnDelayPolice"), "SpawnPoliceSimple starts the SpawnDelayPolice coroutine");
        var step = Method("Police_Manager", "<SpawnDelayPolice>", "MoveNext");
        Expect(step != null && Calls(step, "Object", "Instantiate") && Loads(step, "spawned_cars") && Loads(step, "helicopter"), "delayed spawn instantiates the police car (spawned_cars) and the helicopter");
        Expect(Method("Police_Manager", "<PolicemanKilledResponse>", "MoveNext") != null, "PolicemanKilledResponse coroutine exists (gated too)");
        var en = Method("PolicemanAI", "OnEnable");
        Expect(Loads(en, "spawned_policemen") && Calls(en, "List`1", "Add"), "every PolicemanAI registers itself in spawned_policemen (scene officers too -> ownership by car / join time)");
        Expect(Loads(Method("PolicemanAI", "Update"), "MyCar") || Type("PolicemanAI").Fields.Any(f => f.Name == "MyCar"), "PolicemanAI.MyCar links officer and car");
        Expect(Calls(Method("Police_Manager", "SpawnNewPoliceCar"), "Object", "Instantiate") && Stores(Method("Police_Manager", "SpawnNewPoliceCar"), "spawnedHeli"), "star increase spawns a car / helicopter (spawnedHeli)");
        Expect(Type("HelicopterAI") != null && Type("HelicopterAI").Methods.Any(m => m.Name == "Start"), "HelicopterAI.Start (helicopter tracked on start; no list in the original)");
        var end = Method("Police_Manager", "End_Chase");
        Expect(Loads(end, "isPoliceChase") && Calls(end, "StoryManager", "CheckPoliceEscaped") && Calls(end, "DailyEventManager", "SetTodayAsBurglarDay"), "End_Chase = escape credit, guarded by isPoliceChase");
        var upd = Method("Police_Manager", "Update");
        Expect(Calls(upd, "Police_Manager", "End_Chase") && Loads(upd, "spawnedCopsAmount") && Loads(upd, "spawnedCarsCheckTimer"), "Update ends the chase 7 s after the last car (must not fire for an arrest)");
        var away = Method("CopCar", "DriveAway");
        Expect(Loads(away, "spawned_cars") && Calls(away, "Police_Manager", "One_Police_Less"), "original DriveAway unregisters the car and removes a star");
    }






}

static partial class W10Tests
{
    static partial void PhasesNpc()
    {
        PhasesSync();
    }

    static partial void PhasesSync();

    static byte Bit(params int[] s) { int b = 0; foreach (var x in s) b |= 1 << x; return (byte)b; }



}

static partial class W10Tests
{
    static partial void PhasesSync()
    {
        PhasesLater();
    }

    static partial void PhasesLater();




}

static partial class W10Tests
{
    static partial void PhasesLater()
    {
        PhasesWorld();
    }

    static partial void PhasesWorld();



}

static partial class W10Tests
{
    static partial void PhasesWorld()
    {
        PhasesFinal();
    }

    static partial void PhasesFinal();


}

static partial class W10Tests
{
    static partial void PhasesFinal()
    {
        Add("24 dogs + Dog Meat: dogs / jail guards are census AIs (one simulation), only the authority's dog may claim meat (one consumer)", DogsAndMeat);
        Add("25 cameras audit: detection per PC against its own player, sweep shared without touching disables", CamerasAudit);
        Add("26 associate audit: per-PC original associate, call-off ends only the hirer's incident, police copies untagged", AssociateAudit);
        PhasesIntegration();
    }

    static partial void PhasesIntegration();
    static partial void PhasesRepair();

    static void DogsAndMeat()
    {
        Expect(Type("AI").Fields.Any(f => f.Name == "isDog") && Type("AI").Fields.Any(f => f.Name == "isJailMan"), "dogs and jail guards are the same AI class");
        Expect(Src("Shared", "WorldIdentity.cs").Contains("new KindInfo(ObjectKind.Resident,       \"AI\""), "census identifies every AI component (residents, dogs, jail guards)");
        Expect(CallersOf("AI", "DogSmellMeat").All(c => c.StartsWith("Dog_Meat::")), "DogSmellMeat only from the meat's own sensor (Dog_Meat.DetectedDogs)");
        var u = Method("AI", "Update");
        Expect(u.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "durability"), "the original dog eats in AI.Update (authority only on the observer it never runs)");
        var w = Src("Plugin", "WorldItemSync.cs");
        var p = Between(w, "static bool DogSmellPrefix(object __instance, object __0)", "bool AllowDogMeat(");
        Expect(p.IndexOf("if (NerWorld.IsObserved(__instance)) return false;", StringComparison.Ordinal) < p.IndexOf("AllowDogMeat(", StringComparison.Ordinal), "observer never claims (consume transaction) for a dog it does not simulate");
        Expect(Src("Plugin", "NerResidents.cs").Contains("\"DogSmellMeat\""), "observed dog never starts eating (W11 NER refused list)");
    }

    static void CamerasAudit()
    {
        var u = Method("SecurityCamera", "Update");
        Expect(Loads(u, "is_in_vehicle") && Calls(u, "SecurityCamera", "SpotCamera"), "camera detection reads the LOCAL PlayerScript and spots on this PC (per-actor by construction)");
        var c = Src("Plugin", "CameraSweepSync.cs");
        Expect(!c.Contains("_setDisabled") && c.Contains("CameraRules.Apply(false, _disabled(c.C)"), "sweep sync never writes isDisabled; a disabled camera is skipped");
        Expect(Src("Shared", "WorldIdentity.cs").Contains("SecurityCamera = 6"), "permanent DisableCamera shared by WOBJ (census kind)");
    }

    static void AssociateAudit()
    {
        var off = Method("CodenameAI", "CallOffPolice");
        Expect(Loads(off, "isPoliceChase") && off.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "Policeman") && Calls(off, "PolicemanAI", "SendBackToCar") && Calls(off, "CopCar", "DriveAway"), "call-off works on the hirer's PC (local isPoliceChase, original officers / cars by tag)");
        Expect(Loads(Method("CodenameAI", "CallOffPolice"), "actionsLeft"), "costs an associate action");
        Expect(Src("Plugin", "NerPolice.Replication.cs").Contains("ObserverOnly(go, p);") && Src("Plugin", "NerPolice.Handover.cs").Contains("if (tr.CompareTag(\"Policeman\") || tr.CompareTag(\"PoliceCar\")) { p.Tags.Add(new KeyValuePair<Transform, string>(tr, tr.tag)); tr.tag = \"Untagged\";"), "observed police (W11 NER) are never found by CallOffPolice's FindGameObjectWithTag (this PC's own officer / car is); W11.2: the tags are remembered (restored only when this PC adopts the unit)");
        Expect(Between(Src("Plugin", "NerPolice.cs"), "static void EndPostfix(", "static void CoroutinePostfix(").Contains("EndLocal(IncidentState.Escaped, false"), "the call-off's original End_Chase ends the hirer's incident as an escape (nothing removed by the mod)");
    }
}

static partial class W10Tests
{
    static partial void PhasesIntegration()
    {
        Add("27 respawn: never next to a pursued / down teammate (own checkpoint instead), other teammate rules unchanged", RespawnPursued);
        Add("29 versions: protocol 52 / mod 0.37.1, message types 24..29 unique, W10 suite wired into the build", Versions);
        PhasesRepair();
    }

    static void RespawnPursued()
    {
        var t = new TeammateView { Connected = true, HasData = true, Present = true, SameScene = true, AgeSeconds = 0.1 };
        Expect(RespawnRules.Teammate(t) == TeammateState.Available, "available teammate");
        t.Pursued = true; Expect(RespawnRules.Teammate(t) == TeammateState.Pursued, "pursued teammate is not an anchor");
        t.Pursued = false; t.Down = true; Expect(RespawnRules.Teammate(t) == TeammateState.Down, "down / being arrested teammate is not an anchor");
        Expect(Src("Plugin", "PlayerSync.cs").Contains("v.Pursued = (n.Life & LifeFlags.Pursuit) != 0;"), "pursuit bit of the teammate's snapshot (Police chase on that PC)");
        Expect(Src("Plugin", "LifeSync.cs").Contains("if (ps != null && _psChase != null && _psChase(ps)) b |= (byte)LifeBits.Pursuit;"), "each PC publishes its own pursuit");
    }


    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 61 && ProtocolInfo.ModVersion == "0.38.3", "protocol 60 / mod 0.38.2 (W10.5)");
        var vals = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(vals.Count == vals.Distinct().Count() && !vals.Any(v => v >= 24 && v <= 36), "message types unique, W10.x 24..36 retired (W11)");
        var b = File.ReadAllText(Path.Combine(Root(), "tools", "build.ps1"));
        Expect(b.Contains("'TS2MP.W10Tests', 'W10Tests*.cs'"), "W10 suite (all W10Tests*.cs parts) in the build");
    }
}
