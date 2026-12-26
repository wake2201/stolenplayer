// 0.1.11 E: residents, guards and dangerous pedestrians go back to their routine after they caught a player (CaptureBook).
// Original (1.27c): AI.Update sets agent.enabled = false, catchedPlayer = true and calls PlayerScript.GetTazed; for an armed
// resident nothing ever clears it (the arrest reloads the scene). SidewalkAI.Update: catch_player likewise. Recorded where the
// capture happens (GetTazed, on the simulating PC only), ended on the caught player's life change. No scene search.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal static class NerCaptures
    {
        static readonly CaptureBook Book = new CaptureBook();
        static readonly Dictionary<int, Component> _npc = new Dictionary<int, Component>(8);
        static Harmony _h; static Type _ai, _side; static double _next; static long _released, _recorded;
        static Action<object, bool> _sideCatch, _sideSurprised, _sideIdling; static Func<object, bool> _sideCaught;
        static readonly Func<byte, ushort> _life = WantedGate.Life;
        internal static string Stats { get { return "captures recorded " + _recorded + " released " + _released + " open " + Book.Count; } }

        internal static void Install(InstanceLog log)
        {
            if (_h != null) return;
            _ai = AccessTools.TypeByName("AI"); _side = AccessTools.TypeByName("SidewalkAI"); var ps = AccessTools.TypeByName("PlayerScript");
            var taze = ps != null ? AccessTools.Method(ps, "GetTazed", new[] { typeof(Transform), typeof(int) }) : null;
            if (_ai == null || taze == null) { log.Warn("NPC capture release: AI / GetTazed not found (a resident that caught a player stays where it is)"); return; }
            _sideCaught = Fast.Getter<bool>(_side, "catch_player"); _sideCatch = Fast.Setter<bool>(_side, "catch_player"); _sideSurprised = Fast.Setter<bool>(_side, "surprised"); _sideIdling = Fast.Setter<bool>(_side, "idling");
            _h = new Harmony("com.ts2mp.multiplayer.captures");
            _h.Patch(taze, new HarmonyMethod(AccessTools.Method(typeof(NerCaptures), "TazePrefix")) { priority = Priority.First });
        }
        internal static void Uninstall() { if (_h != null) { _h.UnpatchSelf(); _h = null; } Reset(); }
        internal static void Reset() { Book.Clear(); _npc.Clear(); }

        // void prefix: runs beside the consequence / stale-officer decisions of the same call
        static void TazePrefix(Transform __0)
        {
            try
            {
                var w = NerWorld.Instance; if (w == null || __0 == null || NerWorld.ApplyingConsequence) return;
                var c = __0.GetComponent(_ai) ?? (_side != null ? __0.GetComponent(_side) : null);
                if (c == null || NerWorld.IsObserved(c)) return;
                byte p = NerContext.Depth > 0 ? NerContext.Actor : w.Me; int id = c.GetInstanceID();
                Book.Record(id, p, WantedGate.Life(p), Time.realtimeSinceStartup); _npc[id] = c; _recorded++;
            }
            catch { }
        }

        // NerWorld.Update; nothing to do without an open capture
        internal static void Poll(NerWorld w, double now)
        {
            if (Book.Count == 0 || now < _next || NerContext.Depth > 0) return; _next = now + 0.25;
            foreach (int id in Book.Due(now, _life))
            {
                byte p = Book.Take(id); Component c; if (!_npc.TryGetValue(id, out c)) continue; _npc.Remove(id);
                if (c == null || !c.gameObject.activeInHierarchy || NerWorld.IsObserved(c)) continue;
                try { if (_ai.IsInstanceOfType(c) ? NerResidents.EndCapture(c, p) : EndSidewalk(c)) { _released++; w.Log.Info("NPCACTOR '" + c.name + "' ends its capture of P" + p + ": back to its original routine"); } }
                catch (Exception ex) { w.Log.Warn("NPCACTOR capture release of '" + c.name + "' failed (" + ex.Message + ")"); }
            }
        }

        // SidewalkAI: the original idling step picks the next sidewalk point and walks on
        static bool EndSidewalk(Component c)
        {
            if (_sideCaught == null || _sideCatch == null || _sideSurprised == null || _sideIdling == null || !_sideCaught(c)) return false;
            _sideCatch(c, false); _sideSurprised(c, false); _sideIdling(c, true); return true;
        }
    }

    internal sealed partial class NerResidents
    {
        static readonly DisturbBook Disturbed = new DisturbBook();
        static long _disturbTurns, _lodHandovers;
        Func<object, bool> _catched; Action<object, bool> _setCaughtSound, _setSpottedSound; MethodInfo _allFalse, _change; bool _captureOk;

        void InstallCaptures(Type ai)
        {
            _catched = Fast.Getter<bool>(ai, "catchedPlayer"); _setCaughtSound = Fast.Setter<bool>(ai, "playedCaughtSound"); _setSpottedSound = Fast.Setter<bool>(ai, "playedSpottedSound");
            _allFalse = AccessTools.Method(ai, "AllBoolsFalse", Type.EmptyTypes); _change = AccessTools.Method(ai, "ChangeBehaviour", Type.EmptyTypes);
            _captureOk = _catched != null && _setCaughtSound != null && _setSpottedSound != null && _allFalse != null && _change != null;
            if (!_captureOk) W.Log.Warn("NPCACTOR AI capture members incomplete: a resident that caught a player stays where it is");
        }

        // The original way out of an alarm (AI.Update: AllBoolsFalse, StartCoroutine(ChangeBehaviour)). A valid contact with the
        // other player is kept and re-applied instead.
        internal static bool EndCapture(Component ai, byte caught)
        {
            var s = _inst; if (s == null || !s._captureOk || !s._catched(ai)) return false;
            Eng g; byte actor = s._eng.TryGetValue(ai.GetInstanceID(), out g) ? g.Actor : (byte)0;
            bool other = ResidentResume.KeepsOther(actor, caught, actor != 0 && g.T.Available(actor));
            s._allFalse.Invoke(ai, null);
            s._setCaughtSound(ai, false); s._setSpottedSound(ai, false);
            if (other) { s.Retrigger(g, actor); return true; }
            s._setSees(ai, false);   // the caught player's body may still lie in sight; the next real sight is a new sensor edge
            X x = g != null ? Xof(g.E) : null; s._setPeace(ai, EncounterLifeEnd.Peace(x != null && x.BaseOk, x != null ? x.BasePeace : 0f));
            ((MonoBehaviour)ai).StartCoroutine((IEnumerator)s._change.Invoke(ai, null));
            return true;
        }

        // DisturbBook: before the original HeardSoundAction / after a target change on the simulating PC
        void DisturbTurn(object ai, byte p)
        {
            if (p == 0 || _disturb == null || _setDisturb == null || _below70 == null || _setBelow70 == null) return;
            int id = ((Component)ai).GetInstanceID(); NerEntity e; X x = _byIid.TryGetValue(id, out e) ? Xof(e) : null;
            float b = _below70(ai); int d = _disturb(ai);
            if (!Disturbed.Turn(id, p, WantedGate.Life(p), EncounterLifeEnd.MaxDisturb(x != null && x.BaseOk, x != null ? x.BaseDisturb : -1), ref b, ref d)) return;
            _setBelow70(ai, b); _setDisturb(ai, d); _disturbTurns++;
        }
        // whose noise is it: the context's player, the forwarding player, the encounter owner for the resident's own wake-up
        // (HeardSoundAction(own position, infoShow false)), else this PC's player
        byte NoiseBy(object ai, object[] args)
        {
            if (NerContext.Depth > 0) return NerContext.Actor;
            if (_applying && _cause != 0) return _cause;
            if (args != null && args.Length > 1 && args[1] is bool && !(bool)args[1]) { var enc = WantedGate.EncounterOf(ai); if (enc != null && enc.Open) return enc.Owner; }
            return W.Me;
        }
    }
}
