// 0.1.8 tests: crouched heavy carry, personal menus without a pause, cooperative vehicle theft, workshop lift, jewelry and electronics.
// Shared rules run directly, host paths run through the real WorldHost, original facts are read from the game's IL (Mono.Cecil).
// Boundary (stated, not hidden): the original Unity objects only exist inside the game; gameplay is verified on two PCs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W118Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("F.01 crouched carry: crouch clip below, carry pose above, standing up returns to the full carry clip", CarryPose);
        Run("F.02 all other poses are the 0.1.7 ones (20,000 samples against the old rule)", OldPoses);
        Run("G.01 session: a menu store never pauses, inputs read paused, closing restores them", GateSession);
        Run("G.02 single player: every store passes unchanged", GateSingle);
        Run("G.03 session end inside a menu pauses again; travel menu flag never outlives its menu", GateEnd);
        Run("G.04 IL: every timeScale = 0 store of the game is a listed menu or a known loading / caught / demo store", StoresCovered);
        Run("G.05 IL: every listed menu has its store, every listed input reader has its check", SitesExist);
        Run("G.06 IL: walking and car input methods read the inputs that are neutralized; gravity stays outside", InputSites);
        RegisterTheft(); RegisterWorkshop();
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
    static partial void RegisterTheft();
    static partial void RegisterWorkshop();
    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    static TypeDefinition T(string name)
    {
        if (_types == null)
        {
            string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
            if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
            _types = new Dictionary<string, TypeDefinition>();
            foreach (var t in AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes()) _types[t.FullName] = t;
        }
        TypeDefinition d; if (!_types.TryGetValue(name, out d)) throw new Exception("original type " + name + " missing");
        return d;
    }
    static MethodDefinition M(string path)
    {
        int d = path.LastIndexOf('.'); var t = T(path.Substring(0, d)); string name = path.Substring(d + 1);
        if (name == "ShowTownSelection") return t.NestedTypes.First(n => n.Name.StartsWith("<ShowTownSelection>")).Methods.First(m => m.Name == "MoveNext");
        var r = t.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        if (r == null) throw new Exception("original method " + path + " missing");
        return r;
    }
    static int Count(MethodDefinition m, string member) { return m.Body.Instructions.Count(i => i.Operand is MemberReference && ((MemberReference)i.Operand).FullName.Contains(member)); }

    // ---- F ----
    const float W = 1.6f, R = 4f, C = 1f;
    static AvatarPose Pose(float sp, bool crouch, bool run, bool carry, bool upper) { return AvatarPose.Decide(sp, crouch, run, carry, true, true, upper, W, R, C); }
    static void CarryPose()
    {
        var still = Pose(0f, true, false, true, true);
        Expect(still.Base == AvatarClip.Crouch && still.CarryUpper && still.Speed == 0f && still.UpperSpeed == 0f, "crouched, standing still");
        var walk = Pose(0.8f, true, false, true, true);
        Expect(walk.Base == AvatarClip.Crouch && walk.CarryUpper && walk.Speed > 0f && walk.UpperSpeed > 0f, "crouched, walking");
        var up = Pose(0.8f, false, false, true, true);
        Expect(up.Base == AvatarClip.Carry && !up.CarryUpper, "stood up again");
        Expect(Pose(0.8f, true, false, false, true).CarryUpper == false, "put down while crouched");
        var none = Pose(0f, true, false, true, false);
        Expect(none.Base == AvatarClip.Carry, "model without the spine bone keeps the 0.1.7 carry");
    }
    static void OldPoses()
    {
        var rnd = new Random(8);
        for (int i = 0; i < 20000; i++)
        {
            float sp = (float)rnd.NextDouble() * 6f; bool crouch = rnd.Next(2) == 0, run = rnd.Next(2) == 0, carry = rnd.Next(2) == 0;
            if (crouch && carry) continue;
            AvatarClip clip; float speed = 1f;
            if (carry) { clip = AvatarClip.Carry; speed = sp < 0.2f ? 0f : Clamp(sp / W, 0.5f, 1.4f); }
            else if (crouch) { clip = AvatarClip.Crouch; speed = sp < 0.15f ? 0f : Clamp(sp / C, 0.5f, 1.5f); }
            else if (sp < 0.2f) clip = AvatarClip.Idle;
            else if ((run && sp > W * 1.15f) || sp > (W + R) * 0.5f) { clip = AvatarClip.Run; speed = Clamp(sp / R, 0.6f, 1.5f); }
            else { clip = AvatarClip.Walk; speed = Clamp(sp / W, 0.5f, 1.6f); }
            var p = Pose(sp, crouch, run, carry, true);
            Expect(p.Base == clip && p.Speed == speed && !p.CarryUpper, "sample " + i + ": " + p.Base + " instead of " + clip);
        }
    }
    static float Clamp(float v, float a, float b) { return Math.Max(a, Math.Min(b, v)); }

    // ---- G ----
    static void GateSession()
    {
        var g = new MenuGate(); g.Begin();
        for (int k = 0; k < 50; k++)
        {
            Expect(!g.Store(0f, false) && g.Open && g.InputScale(1f) == 0f, "open " + k);
            Expect(!g.Store(0f, false), "second store while open");   // storage opened from the inventory
            Expect(g.Store(1f, false) && !g.Open && g.InputScale(1f) == 1f, "close " + k);
        }
        Expect(g.Opened == 50 && g.Closed == 50, "counted once per menu: " + g.Opened + "/" + g.Closed);
        Expect(g.InputScale(0f) == 0f, "a real pause (loading, caught, Jail hold) still blocks input");
    }
    static void GateSingle()
    {
        var g = new MenuGate();
        Expect(g.Store(0f, false) && !g.Open && g.InputScale(0f) == 0f, "pause"); Expect(g.Store(1f, false) && g.InputScale(1f) == 1f, "resume"); Expect(!g.End(), "nothing to restore");
    }
    static void GateEnd()
    {
        var g = new MenuGate(); g.Begin(); g.Store(0f, true); Expect(g.Travel, "travel menu");
        g.Close(); Expect(!g.Travel && !g.Open, "closed by a scene change"); g.Store(0f, false); Expect(!g.Travel, "inventory afterwards");
        Expect(g.End() && !g.Live && !g.Open, "pause again"); Expect(g.Store(0f, false), "single player afterwards");
    }
    static void StoresCovered()
    {
        T("PlayerScript");
        var known = new HashSet<string>(MenuGate.Writers);
        // original full stops that stay: scene loading, caught screen, checkpoint / menu loads; the rest are unused asset demos
        var keep = new[] { "GameManager.Start", "GameManager.<Start>", "GameManager.LoadCheckpoint", "GameManager.<LoadCheckpoint", "GameManager.<LoadMenu", "GameManager.<LoadWait", "GameManager.LoadWait", "GameManager.GotCaught", "GameMenuController.", "Cooldhands.", "UltimateRadialMenuExample." };
        var bad = new List<string>(); int menus = 0;
        foreach (var t in _types.Values)
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue; var il = m.Body.Instructions;
                for (int i = 1; i < il.Count; i++)
                {
                    var o = il[i].Operand as MethodReference;
                    if (o == null || o.Name != "set_timeScale" || il[i - 1].OpCode != OpCodes.Ldc_R4 || (float)il[i - 1].Operand != 0f) continue;
                    var top = t; while (top.DeclaringType != null) top = top.DeclaringType;
                    string n = top.FullName + "." + (t.DeclaringType != null ? t.Name : m.Name);
                    if (t.Name.StartsWith("<ShowTownSelection>")) n = "PlayerScript.ShowTownSelection";
                    if (known.Contains(n)) menus++; else if (!keep.Any(k => n.StartsWith(k))) bad.Add(n);
                }
            }
        Expect(bad.Count == 0, "unlisted: " + string.Join(", ", bad.ToArray())); Expect(menus == 9, "menu stores " + menus);
    }
    static void SitesExist()
    {
        foreach (var n in MenuGate.Writers) Expect(Count(M(n), "Time::set_timeScale") > 0, n + " has no store");
        foreach (var n in MenuGate.Readers) Expect(Count(M(n), "Time::get_timeScale") > 0, n + " has no check");
    }
    static void InputSites()
    {
        var f = M("EVP.VehicleStandardInput.FixedUpdate"); Expect(Count(f, "Rewired.Player::GetAxis") == 4, "car axes " + Count(f, "Rewired.Player::GetAxis"));
        Expect(f.Body.Instructions.Any(i => (i.Operand as string) == "handbrake_axis"), "handbrake axis name");
        Expect(Count(M("EVP.VehicleStandardInput.Update"), "Input::GetKeyDown") == 1, "car reset key");
        var move = M("PlayerMotorBehavior.CalculateMovement"); Expect(Count(move, "Rewired.Player::GetAxisRaw") == 2 && Count(move, "CharacterController::Move") > 0, "movement");
        Expect(!MenuGate.Readers.Contains("PlayerMotorBehavior.Update"), "the motor keeps running (gravity) in a menu");
    }
}
