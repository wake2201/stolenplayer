// W11.3 (G3 / G4 / G5) one decision for every police call that can reach a player, and the wanted-level diagnostics.
// Rules: src/Shared/Encounters.cs (NpcEncounter, NpcStarMemory, WantedDiag). Plan: internal W11.3 plan.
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
        // W11.4 (phase 6): keyed by the stable NPC id (NpcIds: NER kind + census id, identical on both PCs) instead of the instance id,
        // so the alarm owner and the escalation memory survive a simulator handover (NpcAlarm export on change / import on arrival)
        static readonly Dictionary<long, Entry> _enc = new Dictionary<long, Entry>(32);
        static readonly List<long> _drop = new List<long>(8);
        static readonly HashSet<long> _dirty = new HashSet<long>();
        static readonly List<NpcAlarmStars> _export = new List<NpcAlarmStars>(8);
        internal static long AlarmsSent, AlarmsRecv, AlarmsImported, AlarmsUnknown;
        internal static readonly NpcStarMemory Stars = new NpcStarMemory();
        static int _refusedIid;
        internal static long Offences, BusyOwned, ArmedEnded, Calmed, StaleCalls, StarReads, StarWrites, StarWritesSkipped;

        static NerEncounters Enc { get { var w = NerWorld.Instance; return w != null ? w.Enc : null; } }
        internal static byte Me { get { var w = NerWorld.Instance; return w != null && w.Me != 0 ? w.Me : (byte)1; } }
        internal static ushort Life(byte p) { var e = Enc; return e != null ? e.LifeOf(p) : (ushort)1; }
        static void Log(string s) { var w = NerWorld.Instance; if (w != null) w.Log.Info(s); }
        static int Iid(object ai) { var u = ai as UnityEngine.Object; return u != null ? u.GetInstanceID() : 0; }
        internal static long Sid(object ai)
        {
            var u = ai as UnityEngine.Object; if (u == null) return 0;
            ulong k = NerResidents.KeyOf(ai); return k != 0 ? NpcIds.Stable(k) : NpcIds.Local(u.GetInstanceID());
        }
        static void Dirty(long id) { if (NpcIds.IsStable(id)) _dirty.Add(id); }
        static Entry Get(object ai, bool make)
        {
            var u = ai as UnityEngine.Object; if (u == null) return null;
            Entry x; long id = Sid(ai);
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
            x.E.Offence(p, life); x.Why = why; Offences++; Dirty(Sid(ai));
            Log("WANTED encounter of '" + x.Ai.name + "' owned by P" + p + " life " + life + " (offence: " + why + (was != 0 ? "; was P" + was + " life " + wasLife : "") + ")");
        }

        internal static void Busy(object ai, byte target)
        {
            if (target == 0) return; ushort life = Life(target); if (life == 0) return;
            var x = Get(ai, true); if (x == null || x.E.Open) return;
            x.E.Busy(target, life); x.Why = "busy with P" + target; BusyOwned++; Dirty(Sid(ai));
        }

        // PursuitGuard.Arm: NPCs still engaged at this PC's respawn without an owner were engaged in the ended life
        internal static void ArmEnded(object ai, byte me, ushort endedLife)
        {
            var x = Get(ai, true); if (x == null || x.E.Open || endedLife == 0) return;
            x.E.Offence(me, endedLife); x.Why = "engaged at the respawn of P" + me; ArmedEnded++; Dirty(Sid(ai));
        }

        internal static NpcEncounter EncounterOf(object ai) { Entry x; return ai != null && _enc.TryGetValue(Sid(ai), out x) ? x.E : null; }   // NPCQA2

        internal static bool OwnedByEnded(object ai)
        {
            Entry x; return ai != null && _enc.TryGetValue(Sid(ai), out x) && x.E.Open && x.E.Stale(Life(x.E.Owner));
        }

        // PursuitGuard.Update (1 Hz): an NPC that is calm again starts its next encounter fresh
        internal static void PollCalm(Func<object, bool> engaged)
        {
            if (_enc.Count == 0) return;
            _drop.Clear();
            foreach (var kv in _enc)
            {
                var o = kv.Value.Ai;
                if (o != null && o && NerWorld.IsObserved(o)) continue;   // shown here, simulated by the other PC: its NpcAlarm says when it is calm
                bool keep; try { keep = o != null && o && engaged(o); } catch { keep = false; } if (!keep) _drop.Add(kv.Key);
            }
            foreach (var k in _drop) { _enc.Remove(k); Calmed++; Dirty(k); }
        }

        // ---- the decision: who a call of this NPC belongs to (false = the owner's life ended) ----
        internal static bool Resolve(object ai, byte fallback, out byte owner, out ushort life)
        {
            Entry x; long id = Sid(ai);
            var enc = id != 0 && _enc.TryGetValue(id, out x) ? x.E : null;
            return CallOwnerRule.Resolve(ResumeOwner, ResumeLife, enc, fallback, Me, _lifeOf, out owner, out life);
        }
        static readonly Func<byte, ushort> _lifeOf = Life;

        internal static string OwnerText(object ai) { Entry x; return ai != null && _enc.TryGetValue(Sid(ai), out x) && x.E.Open ? "P" + x.E.Owner + " life " + x.E.Life + " (" + x.Why + ")" : "none"; }

        internal static void MarkRefused(object ai) { _refusedIid = Iid(ai); }
        internal static void MarkAccepted(object ai) { int id = Iid(ai); if (_refusedIid == id) _refusedIid = 0; }

        static byte Fallback() { return NerContext.Depth > 0 ? NerContext.Actor : NerResidents.CallFallback(); }

        // ---- G4: AI.policeStarsAmount bridge (transpiled ldfld / stfld) ----
        static int StarsRead(object ai)
        {
            byte o; ushort l; Resolve(ai, Fallback(), out o, out l); StarReads++;
            return Stars.Get(Sid(ai), o, l);
        }

        static void StarsWrite(object ai, int v)
        {
            int iid = Iid(ai);
            if (iid != 0 && _refusedIid == iid) { _refusedIid = 0; StarWritesSkipped++; return; }   // the call this gate refused does not escalate
            byte o; ushort l; Resolve(ai, Fallback(), out o, out l); StarWrites++;
            long id = Sid(ai);
            int had = Stars.Get(id, o, l); Stars.Store(id, o, l, v); if (v != had) Dirty(id);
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

        internal static string Stats { get { return "WANTED encounters " + _enc.Count + " offences " + Offences + " busyOwned " + BusyOwned + " armedEnded " + ArmedEnded + " calmed " + Calmed + " staleCalls " + StaleCalls + " | escalation memory " + Stars.Count + " reads " + StarReads + " writes " + StarWrites + " skipped " + StarWritesSkipped + " escalations " + Stars.Escalations + " sites " + Sites + "/" + ExpectedSites + " | alarms sent " + AlarmsSent + " recv " + AlarmsRecv + " imported " + AlarmsImported + " unknown " + AlarmsUnknown; } }

        // ---- W11.4 (phase 6) handover of the alarm owner + escalation memory (MsgType 46 NpcAlarm) ----
        // NerWorld.Update: the simulator of an NPC sends every changed alarm (owner / life / per player-life star level)
        internal static void Flush(NerWorld w)
        {
            if (_dirty.Count == 0) return;
            if (!w.Connected) { _dirty.Clear(); return; }
            foreach (var id in _dirty)
            {
                ulong key = NpcIds.NerKey(id); Entry x; _enc.TryGetValue(id, out x);
                var a = new NpcAlarm { Kind = NerKinds.KindOf(key), Id = NerKinds.IdOf(key), Owner = x != null ? x.E.Owner : (byte)0, Life = x != null ? x.E.Life : (ushort)0 };
                Stars.Export(id, _export); a.Stars = _export;
                if (w.SendReliable(a.Write)) AlarmsSent++;
            }
            _dirty.Clear();
        }

        // the other PC simulated this NPC: adopt its alarm (owner kept while the owner's life is unchanged, star levels never lowered)
        internal static void OnAlarm(NerWorld w, NpcAlarm a)
        {
            AlarmsRecv++;
            long id = NpcIds.Stable(a.Key);
            if (a.Stars != null) foreach (var s in a.Stars) Stars.Import(id, s);
            NerEntity e; UnityEngine.Object ai = w.TryEntity(a.Key, out e) && e.Native != null ? e.Native : null;
            Entry x;
            if (a.Owner == 0) { if (_enc.Remove(id)) Calmed++; return; }
            if (!_enc.TryGetValue(id, out x)) { if (ai == null) { AlarmsUnknown++; return; } if (_enc.Count > 512) _enc.Clear(); x = new Entry { Ai = ai }; _enc[id] = x; }
            if (x.Ai == null) x.Ai = ai;
            if (x.E.Owner == a.Owner && x.E.Life == a.Life) return;
            x.E.Offence(a.Owner, a.Life); x.Why = "alarm of the previous simulator"; AlarmsImported++;
            if (AlarmsImported <= 20 || AlarmsImported % 50 == 0) Log("WANTED encounter of " + NerKinds.Name(a.Key) + " owned by P" + a.Owner + " life " + a.Life + " (from the simulating PC; " + (a.Stars != null ? a.Stars.Count : 0) + " escalation entr(ies))");
        }

        internal static void Reset() { _enc.Clear(); Stars.Clear(); _dirty.Clear(); _refusedIid = 0; Handling = false; ResumeOwner = 0; ResumeLife = 0; Reason = null; }
    }
}
