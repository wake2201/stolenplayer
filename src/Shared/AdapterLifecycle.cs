// W11.4 phase 1: explicit adapter lifecycle. 0.38.3 constructed the police adapter, which installed its replication hooks inside
// the constructor and dereferenced its world (W.Enc) before NerWorld.Add attached it: an NRE turned into a one-line warning,
// replication stayed OFF the whole session and the gate patches applied before the NRE stayed installed. The order is now
// explicit and the same for every adapter: construct (no world access) -> attach -> initialize (hooks, subscriptions) ->
// readiness; a failing initialize is rolled back (the adapter disposes everything it installed) and reported with the stack.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    public enum AdapterStage : byte { None, Constructed, Attached, Initialized, Failed, Disposed }

    public sealed class AdapterStart<T> where T : class
    {
        public T Adapter; public AdapterStage Stage; public Exception Error; public string FailedAt;
        public bool Ok { get { return Stage == AdapterStage.Initialized && Adapter != null; } }
    }

    public static class AdapterLifecycle
    {
        // construct -> attach -> initialize. On an initialize failure the adapter is disposed (rollback of every hook it installed)
        // and the result says where it failed; nothing throws out of here.
        public static AdapterStart<T> Start<T>(Func<T> make, Action<T> attach, Action<T> initialize, Action<T> dispose) where T : class
        {
            var r = new AdapterStart<T>();
            try { r.Adapter = make(); }
            catch (Exception ex) { r.Stage = AdapterStage.Failed; r.Error = ex; r.FailedAt = "construct"; return r; }
            if (r.Adapter == null) { r.Stage = AdapterStage.Failed; r.FailedAt = "construct"; return r; }
            r.Stage = AdapterStage.Constructed;
            try { attach(r.Adapter); r.Stage = AdapterStage.Attached; }
            catch (Exception ex) { r.Error = ex; r.FailedAt = "attach"; Rollback(r, dispose); return r; }
            try { if (initialize != null) initialize(r.Adapter); r.Stage = AdapterStage.Initialized; }
            catch (Exception ex) { r.Error = ex; r.FailedAt = "initialize"; Rollback(r, dispose); return r; }
            return r;
        }

        static void Rollback<T>(AdapterStart<T> r, Action<T> dispose) where T : class
        {
            try { if (dispose != null) dispose(r.Adapter); } catch { }
            r.Stage = AdapterStage.Failed;
        }

        // 0.38.3 order (negative control): the constructor itself installed the dependent hooks, attach came afterwards.
        public static AdapterStart<T> Start0383<T>(Func<T> makeAndInstall, Action<T> attach) where T : class
        {
            var r = new AdapterStart<T>();
            try { r.Adapter = makeAndInstall(); attach(r.Adapter); r.Stage = AdapterStage.Initialized; }
            catch (Exception ex) { r.Error = ex; r.FailedAt = "construct"; r.Stage = AdapterStage.Failed; }
            return r;
        }
    }

    // Readiness of one subsystem (a named list of required parts). A part that is not ready is a SELFTEST problem; there is no
    // "degraded but passing" state for a required part.
    public sealed class Readiness
    {
        readonly List<KeyValuePair<string, bool>> _parts = new List<KeyValuePair<string, bool>>(8);
        public readonly string Subsystem; public string Error;
        public Readiness(string subsystem) { Subsystem = subsystem; }
        public Readiness Require(string part, bool ready) { _parts.Add(new KeyValuePair<string, bool>(part, ready)); return this; }
        public bool Ready { get { if (Error != null) return false; foreach (var p in _parts) if (!p.Value) return false; return _parts.Count > 0; } }
        public void Problems(List<string> into)
        {
            if (_parts.Count == 0) into.Add(Subsystem + " reported no readiness parts");
            foreach (var p in _parts) if (!p.Value) into.Add(Subsystem + " " + p.Key + " not ready" + (Error != null ? " (" + Error + ")" : ""));
            if (Error != null && AllPartsReady) into.Add(Subsystem + " failed: " + Error);
        }
        bool AllPartsReady { get { foreach (var p in _parts) if (!p.Value) return false; return true; } }
        public override string ToString()
        {
            var sb = new System.Text.StringBuilder(Subsystem).Append(Ready ? " READY" : " NOT READY");
            foreach (var p in _parts) sb.Append(' ').Append(p.Key).Append('=').Append(p.Value ? "on" : "OFF");
            if (Error != null) sb.Append(" error=").Append(Error);
            return sb.ToString();
        }
    }
}
