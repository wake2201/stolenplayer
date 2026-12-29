// Runs inside the game's Mono runtime (MonoHost): constructs adapters of the BUILT plugin against the installed game assemblies, so every
// member binding and every Harmony patch of their constructors is really made. No scene, no session. Output is read by V0115Tests.
using System;
using System.IO;
using System.Reflection;

static class MonoProbe
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static int Main(string[] a)
    {
        int bad = 0;
        foreach (var n in new[] { "Assembly-CSharp", "AstarPathfindingProject" }) Assembly.LoadFrom(Path.Combine(a[0], n + ".dll"));
        var plugin = Assembly.Load("TS2MP.Plugin");
        bad += Try("NerCreatures", () =>
        {
            var t = plugin.GetType("TS2MP.Plugin.NerCreatures", true); Activator.CreateInstance(t, true);
            return " PsSites=" + t.GetField("PsSites", All).GetValue(null) + " SightSites=" + t.GetField("SightSites", All).GetValue(null);
        });
        bad += Try("HeistPlanSync", () =>
        {
            var t = plugin.GetType("TS2MP.Plugin.HeistPlanSync", true); var o = t.GetConstructors(All)[0].Invoke(new object[] { null, null, true });
            if (!(bool)t.GetProperty("Ready", All).GetValue(o, null)) throw new Exception("not ready"); return "";
        });
        return bad;
    }
    static int Try(string name, Func<string> f)
    {
        try { Console.WriteLine("OK " + name + f()); return 0; }
        catch (Exception ex) { while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException; Console.WriteLine("FAILED " + name + ": " + ex); return 1; }
    }
}
