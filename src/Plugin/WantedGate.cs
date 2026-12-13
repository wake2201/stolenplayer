// W11.3 (G3 / G4 / G5) one decision for every police call that can reach a player, and the wanted-level diagnostics.
// Rules: src/Shared/Encounters.cs (NpcEncounter, NpcStarMemory, WantedDiag). Plan: docs/milestones/W11.3_EXECUTION_PLAN.md.
//   NPC encounter owner (G3): an NPC's alarm belongs to the player that caused it - an offence the simulator perceived (seen in a
//     possession / in its range, knocked out, a heard action of that player) re-owns it at once; an NPC that becomes busy without an
//     owner belongs to its target at that moment; NPCs still engaged when this PC's player respawns belong to the ended life
//     (PursuitGuard.Arm). Owner + life are kept until the NPC is calm again (PursuitGuard 1 Hz poll) - no timer (0.38.2: 180 s).
//     A call whose owner life ended is rejected (E3 / E4); a call for the teammate is routed with the owner's life as the stamp.
//   Escalation memory (G4): AI.policeStarsAmount reads / the increment (AI.Update IL_2ef1 / IL_3622, <Delayed_Police_Call>
//     MoveNext IL_0081 / IL_0094 / IL_009e / IL_00a5) go to NpcStarMemory per NPC, owner and life; a call this gate refused does
//     not escalate (0.38.2: the skipped stale call and the misrouted P2 call each raised the same field, E4).
//   Every origin (G5): local calls, calls of the remote context (NerContext.QueueCall), resumed delayed calls, replicated calls
//     (consequences, validated by their stamp on arrival) - per-NPC repeat gate on this PC's player, WANTED lines.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal static class WantedGate
    {
        internal static bool Handling;                                    // PursuitGuard's decision runs for the current StartPoliceChase
        internal static byte ResumeOwner; internal static ushort ResumeLife;   // a resumed Delayed_Police_Call's captured encounter
        internal static string Reason;                                    // the cause of the wanted change in progress (diagnostics)
        sealed class Entry { public readonly NpcEncounter E = new NpcEncounter(); public UnityEngine.Object Ai; public string Why; }
        static readonly Dictionary<int, Entry> _enc = new Dictionary<int, Entry>(32);
        static readonly List<int> _drop = new List<int>(8);
        internal static readonly NpcStarMemory Stars = new NpcStarMemory();
        static int _refusedIid;
        internal static long Offences, BusyOwned, ArmedEnded, Calmed, StaleCalls, StarReads, StarWrites, StarWritesSkipped;

        static NerEncounters Enc { get { var w = NerWorld.Instance; return w != null ? w.Enc : null; } }
        internal static byte Me { get { var w = NerWorld.Instance; return w != null && w.Me != 0 ? w.Me : (byte)1; } }
        internal static ushort Life(byte p) { var e = Enc; return e != null ? e.LifeOf(p) : (ushort)1; }
        static void Log(string s) { var w = NerWorld.Instance; if (w != null) w.Log.Info(s); }
        static int Iid(object ai) { var u = ai as UnityEngine.Object; return u != null ? u.GetInstanceID() : 0; }
        static Entry Get(object ai, bool make)
        {
            var u = ai as UnityEngine.Object; if (u == null) return null;
            Entry x; int id = u.GetInstanceID();
            if (!_enc.TryGetValue(id, out x) && make) { if (_enc.Count > 512) _enc.Clear(); x = new Entry { Ai = u }; _enc[id] = x; }
            return x;
        }

        // ---- owner bookkeeping ----
        internal static void Offence(object ai, byte p, string why)
        {
            if (p == 0) return; ushort life = Life(p); if (life == 0) return;
            var x = Get(ai, true); if (x == null) return;
            if (x.E.Owner == p && x.E.Life == life) return;
            byte was = x.E.Owner; ushort wasLife = x.E.Life;
            x.E.Offence(p, life); x.Why = why; Offences++;
            Log("WANTED encounter of '" + x.Ai.name + "' owned by P" + p + " life " + life + " (offence: " + why + (was != 0 ? "; was P" + was + " life " + wasLife : "") + ")");
        }

        internal static void Busy(object ai, byte target)
        {
            if (target == 0) return; ushort life = Life(target); if (life == 0) return;
            var x = Get(ai, true); if (x == null || x.E.Open) return;
            x.E.Busy(target, life); x.Why = "busy with P" + target; BusyOwned++;
        }

        // PursuitGuard.Arm: NPCs still engaged at this PC's respawn without an owner were engaged in the ended life
        internal static void ArmEnded(object ai, byte me, ushort endedLife)
        {
            var x = Get(ai, true); if (x == null || x.E.Open || endedLife == 0) return;
            x.E.Offence(me, endedLife); x.Why = "engaged at the respawn of P" + me; ArmedEnded++;
        }

        internal static bool OwnedByEnded(object ai)
        {
            Entry x; return ai != null && _enc.TryGetValue(Iid(ai), out x) && x.E.Open && x.E.Stale(Life(x.E.Owner));
        }

        // PursuitGuard.Update (1 Hz): an NPC that is calm again starts its next encounter fresh
        internal static void PollCalm(Func<object, bool> engaged)
        {
            if (_enc.Count == 0) return;
            _drop.Clear();
            foreach (var kv in _enc) { var o = kv.Value.Ai; bool keep; try { keep = o != null && o && engaged(o); } catch { keep = false; } if (!keep) _drop.Add(kv.Key); }
            foreach (var k in _drop) { _enc.Remove(k); Calmed++; }
        }

        // ---- the decision: who a call of this NPC belongs to (false = the owner's life ended) ----
        internal static bool Resolve(object ai, byte fallback, out byte owner, out ushort life)
        {
            Entry x; int id = Iid(ai);
            var enc = id != 0 && _enc.TryGetValue(id, out x) ? x.E : null;
            return CallOwnerRule.Resolve(ResumeOwner, ResumeLife, enc, fallback, Me, _lifeOf, out owner, out life);
        }
        static readonly Func<byte, ushort> _lifeOf = Life;

        internal static string OwnerText(object ai) { Entry x; return ai != null && _enc.TryGetValue(Iid(ai), out x) && x.E.Open ? "P" + x.E.Owner + " life " + x.E.Life + " (" + x.Why + ")" : "none"; }

        internal static void MarkRefused(object ai) { _refusedIid = Iid(ai); }
        internal static void MarkAccepted(object ai) { int id = Iid(ai); if (_refusedIid == id) _refusedIid = 0; }

        static byte Fallback() { return NerContext.Depth > 0 ? NerContext.Actor : NerResidents.CallFallback(); }

        // ---- G4: AI.policeStarsAmount bridge (transpiled ldfld / stfld) ----
        static int StarsRead(object ai)
        {
            byte o; ushort l; Resolve(ai, Fallback(), out o, out l); StarReads++;
            return Stars.Get(Iid(ai), o, l);
        }

        static void StarsWrite(object ai, int v)
        {
            int id = Iid(ai);
            if (id != 0 && _refusedIid == id) { _refusedIid = 0; StarWritesSkipped++; return; }   // the call this gate refused does not escalate
            byte o; ushort l; Resolve(ai, Fallback(), out o, out l); StarWrites++;
            int had = Stars.Get(id, o, l); Stars.Store(id, o, l, v);
            if (v != had) Log("WANTED escalation memory of '" + ((UnityEngine.Object)ai).name + "' for P" + o + " life " + l + ": " + had + " -> " + v + " star(s) for its next call (original policeStarsAmount rule, per player and life)");
        }

        static readonly FieldInfo _field = AccessTools.Field(AccessTools.TypeByName("AI"), "policeStarsAmount");
        internal static int Sites;
        static IEnumerable<CodeInstruction> StarsTranspiler(IEnumerable<CodeInstruction> code)
        {
            var read = AccessTools.Method(typeof(WantedGate), "StarsRead"); var write = AccessTools.Method(typeof(WantedGate), "StarsWrite");
            foreach (var c in code)
            {
                if (_field != null && c.operand is FieldInfo && (FieldInfo)c.operand == _field)
                {
                    if (c.opcode == OpCodes.Ldfld) { c.opcode = OpCodes.Call; c.operand = read; Sites++; }
                    else if (c.opcode == OpCodes.Stfld) { c.opcode = OpCodes.Call; c.operand = write; Sites++; }
                }
                yield return c;
            }
        }

        // 1.27c: AI.Update 2 reads, Delayed_Police_Call.MoveNext 3 reads + 1 write (verified, W113Tests 03)
        public const int ExpectedSites = 6;
        internal static void InstallStars(Harmony h, InstanceLog log)
        {
            var ai = AccessTools.TypeByName("AI"); if (ai == null || _field == null) { log.Warn("WANTED escalation memory: AI.policeStarsAmount not found (one memory per NPC object as in 0.38.2)"); return; }
            Type it = null; foreach (var n in ai.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)) if (n.Name.StartsWith("<Delayed_Police_Call>", StringComparison.Ordinal)) it = n;
            var tr = new HarmonyMethod(AccessTools.Method(typeof(WantedGate), "StarsTranspiler"));
            Sites = 0;
            h.Patch(AccessTools.Method(ai, "Update", Type.EmptyTypes), transpiler: tr);
            if (it != null) h.Patch(AccessTools.Method(it, "MoveNext"), transpiler: tr);
            log.Info("WANTED escalation memory per NPC, player and life installed (" + Sites + "/" + ExpectedSites + " policeStarsAmount sites: AI.Update reads, Delayed_Police_Call read / increment)");
        }

        internal static string Stats { get { return "WANTED encounters " + _enc.Count + " offences " + Offences + " busyOwned " + BusyOwned + " armedEnded " + ArmedEnded + " calmed " + Calmed + " staleCalls " + StaleCalls + " | escalation memory " + Stars.Count + " reads " + StarReads + " writes " + StarWrites + " skipped " + StarWritesSkipped + " escalations " + Stars.Escalations + " sites " + Sites + "/" + ExpectedSites; } }

        internal static void Reset() { _enc.Clear(); Stars.Clear(); _refusedIid = 0; Handling = false; ResumeOwner = 0; ResumeLife = 0; Reason = null; }
    }
}
