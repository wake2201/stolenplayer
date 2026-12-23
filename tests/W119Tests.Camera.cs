// 0.1.9 E: the caught camera left behind by an arrest (car camera without mouse look after the next entry).
using System;
using System.Linq;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W119Tests
{
    static partial void RegisterCamera()
    {
        Run("E.01 IL: an arrest switches the caught camera on every frame; no original code ever switches it off (negative control 0.1.8)", CameraIl);
        Run("E.02 IL: the caught camera detaches itself and rewrites the pose; entering a car turns on the standard script only", CameraDetach);
        Run("E.03 source: undone once per respawn after lookAtEnemy is cleared, no per-frame work", CameraSource);
    }
    static bool Touches(System.Collections.Generic.IEnumerable<Instruction> il, string field) { return il.Any(i => i.Operand is Mono.Cecil.FieldReference && ((Mono.Cecil.FieldReference)i.Operand).Name == field); }
    static void CameraIl()
    {
        var u = M("TPP_Camera_Controller", "Update");
        Expect(Count(u, "lookAtEnemy") == 1 && Count(u, "camCaught") == 2 && Count(u, "set_enabled") >= 3, "Update");
        var users = AllMethods().Where(m => Count(m, "camCaught") > 0).Select(m => m.DeclaringType.Name + "." + m.Name).ToArray();
        Expect(users.Length == 1, "only Update knows the caught camera: " + string.Join(",", users));
        Expect(string.Join(",", Stores("PlayerScript", "lookAtEnemy").ToArray()) == "PlayerScript.GetTazed", "set by the arrest, never cleared by the original");
    }
    static void CameraDetach()
    {
        Expect(Count(M("JCGCameraControl", "OnEnable"), "set_parent") == 1 && Count(M("JCGCameraControl", "updatePosition"), "LookAt") == 1, "caught camera");
        var set = M("TPP_Camera_Controller", "SetNewCar"); Expect(Touches(set.Body.Instructions, "standard_cam_script") && !Touches(set.Body.Instructions, "camCaught"), "SetNewCar");
        Expect(Count(M("TPP_Camera_Controller", "DisableTPP"), "SetActive") == 1, "leaving only deactivates the holder");
    }
    static void CameraSource()
    {
        var src = Source("src/Plugin/DeathSync.cs"); var r = Body(src, "void Restore(object gm, object ps, GameObject caughtObj)");
        Expect(r.IndexOf("_psSetLookAtEnemy(ps, false)") > 0 && r.IndexOf("_psSetLookAtEnemy(ps, false)") < r.IndexOf("RestoreCarCamera(gm)"), "order");
        Expect(src.Split(new[] { "RestoreCarCamera(gm)" }, StringSplitOptions.None).Length == 2, "one call, in the respawn");
        var c = Body(src, "string RestoreCarCamera(object gm)");
        Expect(c.IndexOf("caught.enabled = false") < c.IndexOf("SetParent(holder.transform, true)") && c.Contains("standard.enabled = true") && c.Contains("_jcgSetTarget(caught, null)"), "component off, then back under the holder");
    }
}
