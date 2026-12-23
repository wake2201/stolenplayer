// 0.1.9 D: the teammate's released gas reaches this PC's player under the original exposure rule of the gas holder.
using System;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W119Tests
{
    static partial void RegisterGas()
    {
        Run("D.01 IL: the holder inhales 2 per second (indoors, no respirator); decay, collapse above 5 and the respirator are in PlayerScript.Update", GasIl);
        Run("D.02 the second player: same time to collapse as the holder, 30 / 60 / 144 fps, no effect outdoors / masked / out of range / in a car / down / stale", GasExposure);
        Run("D.03 repeated state messages add nothing; the inside flag survives the wire", GasWireFlag);
        Run("D.04 source: exposure only for the local player, original collapse, cleared by the respawn", GasSource);
    }
    static void GasIl()
    {
        var u = M("SleepingGas", "Update"); Expect(HasFloat(u, 2f) && Count(u, "respirator_on") == 1 && Count(u, "inhaled_gas") == 5 && Count(u, "isInside") == 1, "holder rule " + Count(u, "inhaled_gas"));
        var p = M("PlayerScript", "Update"); Expect(Count(p, "CollapseFromGas") == 1 && HasFloat(p, 5f), "collapse"); Expect(Count(M("PlayerScript", "CollapseFromGas"), "GotCaught") == 1, "GotCaught");
        Expect(HasFloat(M("SleepGasCloud", "Update"), 3f), "cloud rate");
    }
    // PlayerScript.Update around the addition; returns the seconds until the collapse
    static float Collapse(int fps, Func<float, float> add) { float g = 0, dt = 1f / fps; for (int i = 1; i < fps * 60; i++) { g += add(dt); if (g > 0) g -= dt; if (g > 5) return i * dt; } return -1; }
    static void GasExposure()
    {
        foreach (int fps in new[] { 30, 60, 144 })
        {
            float holder = Collapse(fps, dt => dt * 2f), second = Collapse(fps, dt => GasRules.Inhale(true, 0.1, 9f, 4f, true, true, false, false, false, dt));
            Expect(holder == second && holder > 4.9f && holder < 5.2f, fps + " fps: " + holder + " / " + second);
        }
        Func<bool, double, float, bool, bool, bool, bool, bool, float> f = (rel, age, d, gi, si, mask, car, down) => GasRules.Inhale(rel, age, d, 4f, gi, si, mask, car, down, 0.02f);
        Expect(f(true, 0, 16f, true, true, false, false, false) > 0 && f(true, 0, 16.1f, true, true, false, false, false) == 0, "range edge");
        Expect(f(false, 0, 1, true, true, false, false, false) == 0 && f(true, 1.6, 1, true, true, false, false, false) == 0, "closed / stale");
        Expect(f(true, 0, 1, false, true, false, false, false) == 0 && f(true, 0, 1, true, false, false, false, false) == 0, "outdoors");
        Expect(f(true, 0, 1, true, true, true, false, false) == 0 && f(true, 0, 1, true, true, false, true, false) == 0 && f(true, 0, 1, true, true, false, false, true) == 0, "mask / car / down");
        Expect(GasRules.Inhale(true, 0, 0, 0f, true, true, false, false, false, 0.02f) == 0, "sensor not open yet");
    }
    static void GasWireFlag()
    {
        var m = new GasMessage { Kind = GasMessage.KindState, Slot = 2, Flags = GasMessage.Released | GasMessage.Inside, Region = 99, Seq = 5, Range = 6f };
        var w = new NetDataWriter(); m.Write(w); var r = new NetDataReader(w.CopyData()); r.GetByte(); GasMessage x;
        Expect(w.Length == GasMessage.StateBytes && GasMessage.TryRead(r, out x) && x.IsReleased && (x.Flags & GasMessage.Inside) != 0, "flag, unchanged size");
        Expect(!GasRules.Accept(m, 1, 99, 5, true) && !GasRules.Accept(m, 1, 97, 4, true) && GasRules.Accept(m, 1, 99, 4, true), "duplicate / other region refused");
    }
    static void GasSource()
    {
        var src = Source("src/Plugin/GasSync.cs"); var inhale = Body(src, "void InhaleTeammateGas(");
        Expect(Body(src, "void OnState(").IndexOf("_setInhaled") < 0 && inhale.Contains("DeathSync.LocalDown || _psCaught(ps)") && inhale.Contains("region != _gasRegion"), "time based, own living player, same region");
        Expect(!src.Contains("GotCaught(") && !src.Contains("\"CollapseFromGas\""), "the original decides the collapse");
        Expect(Source("src/Plugin/DeathSync.cs").Contains("inhaled_gas"), "respawn clears it");
    }
}
