// W9 (WP8): no police return after a respawn from callbacks of the encounter that ended with the death (rule and IL:
// src/Shared/Lives.cs PursuitRules). Session only, local player only (the teammate's pursuit runs on the teammate's PC).
//   Arm (DeathSync.Restore, respawn in place): every AI of the scene engaged at that moment (Escape_Home / calling_cops /
//     sees_player / checkItOut) is marked. A marked AI still running to its escape point gets calledCops = true: on arrival
//     the original then skips the call (IL_3174 brtrue) and, without a pursuit, sends it home with calledCops reset (IL_31b4..
//     IL_31e5) - the original return path, nothing invented.
//   PlayerScript.StartPoliceChase(int, AI) prefix (W11.3: Priority.First, the one decision for every origin - WantedGate): a call
//     of an NPC whose encounter belongs to an ended life is skipped (logged); the encounter ends when the NPC is calm (1 s poll) or
//     a new offence re-owns it - a later sighting by it is a new, legitimate pursuit. (0.38.2 used a 180 s window: PursuitRules.)
//   No End_Chase / escape credit / autosave is produced: a refused call simply never starts a chase.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class PursuitGuard : IDisposable
    {
        static PursuitGuard _inst;
        readonly InstanceLog _log; Harmony _h; Type _aiT;
        Func<object, bool> _esc, _calling, _sees, _check, _called; Action<object, bool> _setCalled;

        readonly List<int> _drop = new List<int>(8);
        double _armedAt = -1, _nextPoll; long _refused, _armed;
        readonly PoliceCallGate _calls = new PoliceCallGate();   // W10.6 (R3)
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _h != null; } }

        public PursuitGuard(InstanceLog log)
        {
            _log = log;
            try
            {
                var ps = AccessTools.TypeByName("PlayerScript"); _aiT = AccessTools.TypeByName("AI");
                var start = ps != null && _aiT != null ? AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), _aiT }) : null;
                _esc = Fast.Getter<bool>(_aiT, "Escape_Home"); _calling = Fast.Getter<bool>(_aiT, "calling_cops"); _sees = Fast.Getter<bool>(_aiT, "sees_player");
                _check = Fast.Getter<bool>(_aiT, "checkItOut"); _called = Fast.Getter<bool>(_aiT, "calledCops"); _setCalled = Fast.Setter<bool>(_aiT, "calledCops");
                if (start == null || _esc == null || _calling == null || _sees == null || _check == null || _called == null || _setCalled == null)
                { _log.Warn("PURSUIT guard API incomplete: stale police calls after a respawn are not filtered"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.pursuit");
                _h.Patch(start, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "StartPrefix")) { priority = Priority.First }, finalizer: new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "StartFinalizer")));
                InstallWriters();
                WantedGate.InstallStars(_h, _log);
                InstallCopGuard(ps);
                _inst = this;
            }
            catch (Exception ex) { _log.Error("PURSUIT guard init failed (original police calls unfiltered)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        bool Engaged(object ai) { return PursuitRules.Engaged(_esc(ai), _calling(ai), _sees(ai), _check(ai)); }

        // ---- W9.1 (WP8): stale officers of the ended pursuit ----
        // 0.34.0 log: episodes #11..#16 were caught with 0 stars and chase False by the SAME officer each time (respawn log "1
        // policemen back to their car (1 released from the taser pose)"). SendBackToCar (AllBoolsFalse, destination
        // goBackToCarPos, backToCar = true) is the original return, but the officer keeps its sensors: Player_Is_Seen ->
        // sees_player -> Update chases again -> IL_1139 PS.GetTazed(transform, 0). In single player that officer never
        // meets the player again (GotCaught reloads the scene). The officers of the ended pursuit are marked STALE: their
        // sight / hearing / alert callbacks on the LOCAL player do nothing and their taser call is refused, until the
        // original return path removes them (Update IL_0c8d..IL_0cdc: within 3 m of the car -> List.Remove, Destroy,
        // CopCar.DriveAway). New pursuits spawn new officers (Police_Manager) that are not marked: no immunity.
        // W10: the officers / cars / helicopter of the caught player's incident are removed AT the arrest (PoliceIncidents);
        // the W9.3.3 timed retirement (6 s out of sight / 30 s) is gone. Only officers that are NOT part of the incident (present
        // before it opened) can still be stale here; they are never despawned by the mod.
        readonly Dictionary<int, UnityEngine.Object> _stale = new Dictionary<int, UnityEngine.Object>(8);
        Type _copT; Func<object, bool> _copBack; Action<object, bool> _copSetSees; Action<object> _copSendBack;
        double _staleAt; long _staleMarked, _staleBlocked, _staleTaseRefused, _staleGone, _staleResent, _chaseCleared;
        Func<object, bool> _copSeesChase, _copTry; Action<object, bool> _copSetSeesChase, _copSetTry;

        void InstallCopGuard(Type ps)
        {
            _copT = AccessTools.TypeByName("PolicemanAI");
            if (_copT == null) { _log.Warn("PURSUIT stale-officer guard: PolicemanAI not found (old officers can still re-engage)"); return; }
            _copBack = Fast.Getter<bool>(_copT, "backToCar"); _copSetSees = Fast.Setter<bool>(_copT, "sees_player");
            _copSeesChase = Fast.Getter<bool>(_copT, "seesPlayerChase"); _copSetSeesChase = Fast.Setter<bool>(_copT, "seesPlayerChase");
            _copTry = Fast.Getter<bool>(_copT, "tryShooting"); _copSetTry = Fast.Setter<bool>(_copT, "tryShooting");
            var upd = AccessTools.Method(_copT, "Update", Type.EmptyTypes);
            if (upd != null && _copSetSeesChase != null && _copSetTry != null) _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "StaleUpdatePrefix")));
            else _log.Warn("PURSUIT PolicemanAI.Update / seesPlayerChase / tryShooting not found: stale officers keep their own chase state");
            var sb = AccessTools.Method(_copT, "SendBackToCar", Type.EmptyTypes);
            if (sb != null) _copSendBack = o => sb.Invoke(o, null);
            var pre = new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "CopSensePrefix"));
            int n = 0;
            foreach (var m in new[] { "Player_Is_Seen", "Player_Is_SeenChase", "WasAlerted", "Player_In_Hear_Range" })
            {
                var mi = AccessTools.Method(_copT, m, Type.EmptyTypes); if (mi != null) { _h.Patch(mi, pre); n++; }
            }
            var seen = AccessTools.Method(_copT, "SeenPlayer", new[] { typeof(int) }); if (seen != null) { _h.Patch(seen, pre); n++; }
            var taze = AccessTools.Method(ps, "GetTazed", new[] { typeof(Transform), typeof(int) });
            if (taze != null) { _h.Patch(taze, new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "TazePrefix"))); n++; }
            _log.Info("PURSUIT stale-officer guard installed (" + n + "/6 hooks: PolicemanAI sight / hearing / alert, PlayerScript.GetTazed)");
        }

        // DeathSync.EndPersonalPursuit: the officers it just sent back to their car (original SendBackToCar).
        internal void MarkStaleCops(IEnumerable<object> cops)
        {
            if (_copT == null || cops == null) return;
            int n = 0;
            foreach (var c in cops)
            {
                var u = c as UnityEngine.Object; if (u == null || !u) continue;
                if (!_stale.ContainsKey(u.GetInstanceID())) { _stale[u.GetInstanceID()] = u; n++; }
                try { if (_copSetSees != null) _copSetSees(c, false); } catch { }
            }
            if (n == 0) return;
            _staleAt = Now; _staleMarked += n;
            _log.Info("PURSUIT " + n + " officer(s) of the ended pursuit marked stale (" + _stale.Count + " total): no sight / taser on the respawned player until the original return-to-car removes them");
        }

        static bool CopSensePrefix(object __instance)
        {
            var g = _inst; var u = __instance as UnityEngine.Object;
            if (g == null || u == null || g._stale.Count == 0 || !g._stale.ContainsKey(u.GetInstanceID())) return true;
            try { if (g._copSetSees != null) g._copSetSees(__instance, false); } catch { }
            g._staleBlocked++;
            return false;
        }

        // W9.3.3: the taser branch (Update IL_100b..IL_1139) writes the player's taze fields BEFORE GetTazed - a stale officer must
        // never enter it: its chase sight and shooting state are cleared before every original Update (dictionary check only).
        static void StaleUpdatePrefix(object __instance)
        {
            var g = _inst; if (g == null || g._stale.Count == 0) return;
            var u = __instance as UnityEngine.Object; if (u == null || !g._stale.ContainsKey(u.GetInstanceID())) return;
            if (g._copSeesChase(__instance) || g._copTry(__instance)) { g._copSetSeesChase(__instance, false); g._copSetTry(__instance, false); g._chaseCleared++; }
        }

        static bool TazePrefix(Transform __0)
        {
            var g = _inst; if (g == null || g._stale.Count == 0 || __0 == null) return true;
            var cop = g._copT != null ? __0.GetComponent(g._copT) : null;
            if (cop == null || !g._stale.ContainsKey(cop.GetInstanceID())) return true;
            g._staleTaseRefused++;
            g._log.Info("PURSUIT taser of stale officer '" + __0.name + "' (ended pursuit) on the respawned player refused; officer sent back to its car again");
            try { if (g._copSendBack != null) g._copSendBack(cop); } catch { }
            return false;
        }

        void PollStale()
        {
            if (_stale.Count == 0) return;
            _drop.Clear();
            foreach (var kv in _stale)
            {
                var o = kv.Value;
                if (o == null || !o || !((Behaviour)o).isActiveAndEnabled) { _drop.Add(kv.Key); continue; }
                // something original (Police_Manager re-alert) cleared the return: send it back again (original SendBackToCar)
                try { if (_copBack != null && !_copBack(o) && _copSendBack != null) { _copSendBack(o); _staleResent++; } } catch { }
            }
            foreach (var k in _drop) { _stale.Remove(k); _staleGone++; }
            if (_stale.Count == 0) _log.Info("PURSUIT all stale officers gone (original return-to-car / despawn) " + (Now - _staleAt).ToString("0") + " s after the respawn");
        }

        // DeathSync: right after the respawn restored the player (isPoliceChase already false).
        // W11.3 (G3): NPCs still engaged now belong to the encounter that ended with the arrest unless an offence already gave them
        // an owner - their calls are stale until they are calm again or a new offence re-owns them (WantedGate; 0.38.2: a 180 s window).
        internal void Arm()
        {
            if (_h == null) return;
            int marked = 0, escaping = 0; byte me = WantedGate.Me; var w = NerWorld.Instance; ushort ended = w != null ? w.Enc.EndedLife : (ushort)0;
            try
            {
                foreach (var o in UnityEngine.Object.FindObjectsOfType(_aiT))
                {
                    var c = o as Behaviour; if (c == null || !c.isActiveAndEnabled || !Engaged(o)) continue;
                    if (NerWorld.IsObserved(o)) continue;   // the teammate's simulator owns its calls
                    WantedGate.ArmEnded(o, me, ended);
                    if (!WantedGate.OwnedByEnded(o)) continue;   // a valid encounter of the teammate keeps its escape / call
                    marked++;
                    if (_esc(o) && !_called(o)) { _setCalled(o, true); escaping++; }
                }
            }
            catch (Exception ex) { _log.Warn("PURSUIT guard arm incomplete (" + ex.Message + ")"); }
            _armedAt = Now; _nextPoll = Now + 1.0; _armed++;
            if (marked > 0) _log.Info("PURSUIT " + marked + " NPC(s) engaged in the ended encounter (life " + ended + ") stay bound to it (" + escaping + " still escaping: original call skipped on arrival, they return home); their calls are stale until they are calm or a new offence re-owns them");
        }

        // W11.3 (G5): the ONE decision for every StartPoliceChase on this PC (Priority.First; Harmony runs every prefix, the others
        // see WantedGate.Handling and leave the call to this one). Origins: the remote context (queued for the encounter owner), a
        // replicated call (stamp validated on arrival), a hit replay (the hitter's PC called), a local / resumed / replayed call.
        static bool StartPrefix(int __0, object __1)
        {
            var g = _inst; if (g == null) return true;
            WantedGate.Handling = true;
            try { return g.Decide(__0, __1); }
            catch (Exception ex) { g._log.Warn("WANTED call decision failed (" + ex.Message + "): original call"); return true; }
        }
        static void StartFinalizer() { WantedGate.Handling = false; WantedGate.Reason = null; }

        // 0.1.11 C: a call without an NPC names its original source (camera, laser, lockpick, story stage) - police calls only, never per frame
        static string Origin()
        {
            try
            {
                var f = new System.Diagnostics.StackTrace(1, false).GetFrames(); if (f == null) return "";
                foreach (var x in f)
                {
                    var m = x.GetMethod(); if (m == null) continue; var t = m.DeclaringType; string n = (t != null ? t.Name + "." : "") + m.Name;
                    if (t != null ? t.Assembly != PlayerAssembly : !n.StartsWith("DMD<", StringComparison.Ordinal)) continue;
                    if (n.IndexOf("StartPoliceChase", StringComparison.Ordinal) < 0) return " (" + n + ")";
                }
            }
            catch { }
            return "";
        }
        static readonly Assembly PlayerAssembly = AccessTools.TypeByName("PlayerScript") != null ? AccessTools.TypeByName("PlayerScript").Assembly : null;

        bool Decide(int stars, object ai)
        {
            var u = ai as UnityEngine.Object; string src = u != null ? "'" + u.name + "'" : "a non-NPC caller" + (NerContext.Depth > 0 ? "" : Origin());
            var w = NerWorld.Instance; byte me = WantedGate.Me;
            if (NerContext.Depth > 0) { NerContext.QueueCall(stars, ai); return false; }   // the encounter owner's PC runs it (or this PC after the context)
            if (NerHits.Active) { NerHits.Skipped++; return false; }                        // replayed ragdoll: the hitter's PC made its call
            if (NerWorld.ApplyingConsequence)
            {
                // the teammate's simulator decided for this PC's player; NerWorld.OnConsequence already validated life / pursuit
                if (u != null && !_calls.Accept(u.GetInstanceID(), stars, Now)) { Repeated(u, stars, WantedOrigin.Replicated); return false; }
                WantedGate.Reason = "replicated call by " + src;
                _log.Info("WANTED call " + stars + " star(s) by " + src + " for P" + me + " accepted (origin Replicated, life " + WantedGate.Life(me) + ", decided by the region's simulator): original StartPoliceChase");
                NpcVis.Call(NerResidents.KeyOf(ai), u != null ? u.name : "?", me, WantedGate.Life(me), NerVisStage.CallReceived, "replicated PoliceCall(" + stars + ") accepted: original StartPoliceChase");   // NPCVIS
                return true;
            }
            if (u != null && w != null && NerWorld.IsObserved(ai)) { _observedRefused++; return false; }   // an observed NPC's simulator decides
            byte owner; ushort life;
            bool valid = WantedGate.Resolve(ai, NerResidents.CallFallback(), out owner, out life);
            string how = WantedGate.ResumeOwner != 0 ? "delayed call" : NerWorld.Replaying ? "replayed action" : "call";
            if (!valid)
            {
                _refused++; WantedGate.StaleCalls++; WantedGate.MarkRefused(ai);
                _log.Info("WANTED " + how + " " + stars + " star(s) by " + src + " rejected: its encounter belongs to P" + owner + " life " + life + ", which ended (now life " + WantedGate.Life(owner) + "); no chase, no escalation, no escape credit");
                return false;
            }
            if (owner != me)
            {
                if (u == null || w == null) { WantedGate.MarkRefused(ai); return false; }
                if (!NerResidents.RouteCall(stars, ai, owner, life, how)) WantedGate.MarkRefused(ai); else WantedGate.MarkAccepted(ai);
                return false;
            }
            if (u != null && !_calls.Accept(u.GetInstanceID(), stars, Now)) { Repeated(u, stars, WantedOrigin.Original); WantedGate.MarkRefused(ai); return false; }
            WantedGate.MarkAccepted(ai); WantedGate.Reason = how + " by " + src;
            _log.Info("WANTED " + how + " " + stars + " star(s) by " + src + " for P" + me + " accepted (origin Original, encounter " + WantedGate.OwnerText(ai) + ", life " + life + (_armedAt >= 0 ? ", " + (Now - _armedAt).ToString("0") + " s after the last respawn" : "") + "): original StartPoliceChase");
            NpcVis.Call(NerResidents.KeyOf(ai), u != null ? u.name : "?", me, life, NerVisStage.CallExecuted, how + " PoliceCall(" + stars + ") on this PC: original StartPoliceChase");   // NPCVIS
            return true;
        }

        void Repeated(UnityEngine.Object u, int stars, WantedOrigin origin)
        {
            long d = _calls.Duplicates;
            if (d <= 3 || d % 25 == 0) _log.Info("WANTED repeated call by '" + u.name + "' (" + stars + " star(s), origin " + origin + ") within " + PoliceCallGate.MinSeconds + " s skipped (one call per NPC per 2 s like the original surprise cool-down; " + d + " skipped so far)");
        }

        // ---- W11.3 (G5): every original writer of the wanted level - structured diagnostics; never inside a remote context ----
        Func<object, int> _pmStars; long _ctxWritersRefused, _observedRefused, _changes;
        void InstallWriters()
        {
            var pm = AccessTools.TypeByName("Police_Manager"); if (pm == null) return;
            _pmStars = Fast.Getter<int>(pm, "current_stars"); if (_pmStars == null) return;
            var pre = new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "WriterPrefix")); var post = new HarmonyMethod(AccessTools.Method(typeof(PursuitGuard), "WriterPostfix"));
            int n = 0;
            foreach (var m in new[] { "Activate_Chase", "AddNewStar", "One_Police_Less", "SpawnPoliceSimple", "PolicemanKilled" })
            {
                var mi = AccessTools.Method(pm, m); if (mi != null) { _h.Patch(mi, pre, post); n++; }
            }
            _log.Info("WANTED diagnostics on " + n + "/5 original writers (Police_Manager Activate_Chase / AddNewStar / One_Police_Less / SpawnPoliceSimple / PolicemanKilled)");
        }

        static bool WriterPrefix(object __instance, MethodBase __originalMethod, ref int __state)
        {
            var g = _inst; __state = -1; if (g == null) return true;
            if (NerContext.Depth > 0)
            {   // a remote context never writes this PC's wanted state (the encounter owner's PC does)
                g._ctxWritersRefused++;
                if (g._ctxWritersRefused <= 5 || g._ctxWritersRefused % 50 == 0) g._log.Info("WANTED " + __originalMethod.Name + " inside the remote context of P" + NerContext.Actor + " refused (" + g._ctxWritersRefused + "): never leaks into P" + WantedGate.Me + "'s Police_Manager");
                return false;
            }
            try { __state = g._pmStars(__instance); } catch { __state = -1; }
            return true;
        }

        static void WriterPostfix(object __instance, MethodBase __originalMethod, int __state, bool __runOriginal)
        {
            var g = _inst; if (g == null || !__runOriginal || __state < 0) return;
            int now; try { now = g._pmStars(__instance); } catch { return; }
            string name = __originalMethod.Name;
            if (now == __state && name != "Activate_Chase" && name != "PolicemanKilled") return;
            g._changes++;
            var w = NerWorld.Instance; byte me = WantedGate.Me; var e = w != null ? w.Enc.Own : default(EncounterState);
            string reason = WantedGate.Reason ?? (name == "PolicemanKilled" ? "officer down (PolicemanKilledResponse: 3 stars after 1 s)" : name == "One_Police_Less" ? "officer removed" : "original pursuit logic");
            g._log.Info(WantedDiag.Line(me, __state, now, "Police_Manager." + name, WantedGate.Reason != null ? "call" : "-", reason, NerWorld.ApplyingConsequence ? WantedOrigin.Replicated : WantedOrigin.Original, e.Life, e.Pursuit));
        }

        public void Update()
        {
            if (_h == null || Now < _nextPoll) return;
            _nextPoll = Now + 1.0;
            PollStale();
            WantedGate.PollCalm(o => Engaged(o));
        }

        public string Stats { get { return "PURSUIT_STATS calls " + _calls.Accepted + " repeatedSkipped " + _calls.Duplicates + " armed " + _armed + " staleRefused " + _refused + " observedRefused " + _observedRefused + " contextWritersRefused " + _ctxWritersRefused + " wantedChanges " + _changes + " staleCops " + _stale.Count + " marked " + _staleMarked + " blocked " + _staleBlocked + " taseRefused " + _staleTaseRefused + " gone " + _staleGone + " resent " + _staleResent + " chaseCleared " + _chaseCleared + " | " + WantedGate.Stats; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            _stale.Clear(); WantedGate.Reset();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
