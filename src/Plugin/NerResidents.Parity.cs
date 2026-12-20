// NPCPAR (0.1.0-alpha.4, protocol 69): native perception parity of both players for residents and dogs (original AI).
// Investigation (1.27c IL, docs/milestones/NPCPAR_EXECUTION_PLAN.md): the original AI has no player registry. Every resident reads ONE
// player: AI.player / AI.PS (GameManager.PS), ONE hearing flag player_in_hearing_range (Player_In_Hear_Range IL_0000..IL_0017, cleared
// at AI.Update IL_00f8..IL_0102 while the AI is out of that player's possession range), ONE heard-movement timer isMovingTimer
// (IL_1d22..IL_203c), the possession gates isOnPossesion / isOnPossesionRange written by OnPossesion.OnTriggerEnter IL_008f / IL_012b
// for the local player only, and the player-side alerts PlayerScript.AlertNPCs_Landing / AlertNPCs_DistanceBased that lower
// peace_amount and call AI.HeardSound() directly. A second player cannot be registered; the NER remote context (NerContext) is the
// per-player adapter. This file closes the gaps the two-PC logs showed (alpha.3 NPCQA2):
//   1. per-player hearing state: player_in_hearing_range + isMovingTimer are swapped with the context like the other per-player
//      inputs (alpha.3 shared them: Player 2's In_Hear wrote Player 1's flag, Player 1's possession range cleared Player 2's);
//   2. second hearing pass: the original hearing block IL_1954..IL_2041 runs once more per frame in the other player's context when
//      that player is in hearing range (alpha.3: only the selected target was heard, a quiet Player 1 masked a noisy Player 2); the
//      peace regeneration IL_2089..IL_20bb is blocked while the second player is noisy;
//   3. live gate inputs: the observing PC sends its AI possession gates when they change (NerActionKind.Gate; alpha.3 latched them at
//      the last Seen / In_Hear, so Player 2 walking from the sidewalk into the garden stayed "not on the possession" for the hearing
//      branch IL_195f);
//   4. player-side alerts: the observing PC forwards the original decrement of AlertNPCs_Landing / AlertNPCs_DistanceBased
//      (NerActionKind.Alert); the simulator re-checks the original NPC gates and runs peace -= d; HeardSound() in that player's
//      context (alpha.3 dropped them: AI.HeardSound is refused on an observed AI and was never forwarded - jumping and landing in a
//      garden woke nobody for Player 2);
//   5. contact refresh: after this PC's player respawned in place, and when this PC stops simulating an NPC, the sensor contacts that
//      produced no new OnDetected edge are announced again (alpha.3: the old contact was forgotten at the life end / LostGone and the
//      sensor, still holding the player, never sent a new In_Hear).
// No radius, timer, threshold or reaction is invented: all values are the original ones computed on the PC that owns them.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerResidents
    {
        // original members
        Func<object, bool> _hearGet, _sickDay, _aboveGet, _belowGet, _psOnPoss; Action<object, bool> _hearSet, _aboveSet, _belowSet;
        Func<object, float> _moveGet, _minBelow; Action<object, float> _moveSet; Action<object> _heardSoundCall;
        Func<object, object> _psCurPoss, _possAis; static Func<object, float> _psNoiseS;
        bool _parityOk; static bool _hearPassOk; static int _alertHooks;
        // this PC's player's per-player values while a remote context is active
        bool _savHear, _hearSwapped; float _savMoveT; Eng _ctxEng; byte _ctxActor;
        // second hearing pass (main thread, one AI.Update at a time)
        object _hpAi; Eng _hpEng; byte _hpMode, _hpPrimary, _hpSecondary; bool _hpBusyBefore, _hpAbove, _hpBelow; object _hpNoisyAi;
        // observer
        bool _wasDown; double _refreshAt = -1; byte _psPossNow; bool _invisNow;
        readonly List<KeyValuePair<object, float>> _alertBefore = new List<KeyValuePair<object, float>>(8);
        long _gatesSent, _gatesApplied, _gatesIgnored, _rangeLost, _hearCleared, _hearCallbacks, _hearPasses, _passReactions, _regenBlocked,
            _alertsSent, _alertsApplied, _alertsGated, _alertReactions, _refreshHear, _refreshSight, _announces, _passFailed;

        void InstallParity(Type ai, Type ps, MethodInfo upd)
        {
            _hearGet = Fast.Getter<bool>(ai, "player_in_hearing_range"); _hearSet = Fast.Setter<bool>(ai, "player_in_hearing_range");
            _moveGet = Fast.Getter<float>(ai, "isMovingTimer"); _moveSet = Fast.Setter<float>(ai, "isMovingTimer");
            _aboveGet = Fast.Getter<bool>(ai, "playerAbove"); _aboveSet = Fast.Setter<bool>(ai, "playerAbove");
            _belowGet = Fast.Getter<bool>(ai, "playerBelow"); _belowSet = Fast.Setter<bool>(ai, "playerBelow");
            _minBelow = Fast.Getter<float>(ai, "minBelowPos"); _sickDay = Fast.Getter<bool>(ai, "isSickDay");
            _heardSoundCall = Fast.Call0(ai, "HeardSound");
            var op = AccessTools.TypeByName("OnPossesion");
            _psOnPoss = Fast.Getter<bool>(ps, "isOnPossesion"); _psCurPoss = Fast.Getter<object>(ps, "currentPossesion"); _possAis = op != null ? Fast.Getter<object>(op, "ais") : null;
            _psNoiseS = Fast.Getter<float>(ps, "MakeNoise");
            _parityOk = _actorsOk && _obsOk && _hearGet != null && _hearSet != null && _moveGet != null && _moveSet != null && _aboveGet != null && _aboveSet != null && _belowGet != null && _belowSet != null
                && _minBelow != null && _sickDay != null && _heardSoundCall != null && _psOnPoss != null && _psCurPoss != null && _possAis != null && _psNoiseS != null && _sleeping != null && _outDisabled != null;
            if (!_parityOk) return;   // reported in Stats (parity off): alpha.3 behaviour
            _h.Patch(upd, transpiler: new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "HearTranspiler")));
            var pre = new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "AlertPrefix")); var post = new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "AlertPostfix"));
            foreach (var m in new[] { "AlertNPCs_Landing", "AlertNPCs_DistanceBased" })
            {
                var mi = AccessTools.GetDeclaredMethods(ps).Find(x => x.Name == m);
                if (mi != null) { _h.Patch(mi, pre, post); _alertHooks++; }
            }
        }

        string ParityFeatures { get { return _parityOk ? "on (hearPass " + _hearPassOk + ", alertHooks " + _alertHooks + ")" : "off"; } }

        // ---- 1. per-player hearing state of the remote context ----
        void SwapHearing(object npc, Eng e, byte actor)
        {
            _hearSwapped = false; if (!_parityOk || npc == null || e == null || actor == 0 || actor >= NerTargets.Slots) return;
            try
            {
                _savHear = _hearGet(npc); _savMoveT = _moveGet(npc);
                _hearSet(npc, e.HearField[actor]); _moveSet(npc, e.MoveTimer[actor]);
                _ctxEng = e; _ctxActor = actor; _hearSwapped = true;
            }
            catch { }
        }

        void RestoreHearing(object npc)
        {
            if (!_hearSwapped) return; _hearSwapped = false;
            var e = _ctxEng; byte a = _ctxActor; _ctxEng = null; if (npc == null || e == null) return;
            try
            {
                bool h = _hearGet(npc); float t = _moveGet(npc);
                if (e.HearField[a] && !h) { e.T.OutHear(a); _hearCleared++; }   // IL_0102 / Player_Out_Hear_Range ran in that player's context
                e.HearField[a] = h; e.MoveTimer[a] = t;
                _hearSet(npc, _savHear); _moveSet(npc, _savMoveT);
            }
            catch { }
        }

        // a player's perception of an NPC ended (left / down / life ended): its sight / hearing record and hearing state
        static void ForgetPlayer(Eng g, byte p)
        {
            g.T.Forget(p);
            if (p > 0 && p < NerTargets.Slots) { g.HearField[p] = false; g.MoveTimer[p] = 0f; }
        }

        // the original Player_In_Hear_Range / Player_Out_Hear_Range of the sender (they only write that player's hearing flag) runs in
        // the sender's context whether or not it is the selected target, so the second pass and a later switch see the true state
        void HearCallback(NerEntity e, Eng g, byte p, NerActionKind k)
        {
            if (!_parityOk) return;
            var o = e.Native; bool ctx = p != W.Me;
            if (!EnterContext(e, g, p)) { try { g.HearField[p] = k == NerActionKind.InHear && NerParity.HearFlag(true, _asleep(o)); } catch { } return; }
            _applying = true;
            try { if (k == NerActionKind.InHear) _inHearCall(o); else _outHearCall(o); _hearCallbacks++; }
            catch { }
            finally { _applying = false; if (ctx) ExitContext(e); }
        }

        // ---- 2. second hearing pass ----
        // AI.Update: the hearing block IL_1954..IL_2041 (gate ldfld player_in_hearing_range + brfalse to IL_2041, every branch to IL_2041
        // inside the block, verified) is followed by a check that runs it once more in the other player's context; the regeneration read
        // of PlayerScript.MakeNoise right after it (IL_209c) goes through RegenNoise.
        static IEnumerable<CodeInstruction> HearTranspiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var list = new List<CodeInstruction>(instructions);
            _hearPassOk = false;
            Func<int, string, bool> fld = (k, n) => k >= 0 && k < list.Count && list[k].opcode == OpCodes.Ldfld && list[k].operand is FieldInfo && ((FieldInfo)list[k].operand).Name == n;
            int s = -1;
            for (int i = 1; i + 3 < list.Count; i++)
                if (fld(i, "player_in_hearing_range") && list[i - 1].opcode == OpCodes.Ldarg_0 && (list[i + 1].opcode == OpCodes.Brfalse || list[i + 1].opcode == OpCodes.Brfalse_S)
                    && list[i + 2].opcode == OpCodes.Ldarg_0 && fld(i + 3, "isOnPossesion")) { s = i - 1; break; }
            if (s < 0 || !(list[s + 2].operand is Label)) return list;
            var endLabel = (Label)list[s + 2].operand;
            int e = list.FindIndex(ci => ci.labels.Contains(endLabel));
            if (e <= s || list[e].opcode != OpCodes.Ldarg_0 || !fld(e + 1, "peace_amount")) return list;
            for (int i = 0; i < list.Count; i++)
            {
                if (i > s && i < e) continue;
                if (list[i].operand is Label && (Label)list[i].operand == endLabel) return list;
                var ls = list[i].operand as Label[]; if (ls != null && Array.IndexOf(ls, endLabel) >= 0) return list;
            }
            int r = -1; for (int i = e; i < list.Count && i < e + 40; i++) if (fld(i, "MakeNoise")) { r = i; break; }
            if (r < 0) return list;
            list[r].opcode = OpCodes.Call; list[r].operand = AccessTools.Method(typeof(NerResidents), "RegenNoise");
            var start = il.DefineLabel(); list[s].labels.Add(start);
            var check = new CodeInstruction(OpCodes.Ldarg_0); check.labels.AddRange(list[e].labels); list[e].labels.Clear();
            list.InsertRange(e, new[] { check, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NerResidents), "HearPass")), new CodeInstruction(OpCodes.Brtrue, start) });
            _hearPassOk = true;
            return list;
        }

        static bool HearPass(object ai)
        {
            var s = _inst; if (s == null || (s._eng.Count == 0 && s._hpAi == null)) return false;
            try { return s.NextHearing(ai); }
            catch (Exception ex) { s.AbortHearing(ai); if (s._passFailed++ < 3) s.W.Log.Warn("NPCPAR second hearing pass failed (" + ex.Message + ")"); return false; }
        }

        static float RegenNoise(object ps)
        {
            float v = _psNoiseS(ps); var s = _inst;
            return s != null && s._hpNoisyAi != null ? NerParity.RegenNoise(v, true) : v;
        }

        bool NextHearing(object ai)
        {
            if (_hpAi != null)
            {
                if (ReferenceEquals(_hpAi, ai)) EndHearing(ai); else AbortHearing(_hpAi);
                return false;
            }
            if (!W.Live || W.Role != NerRole.Owner) return false;
            var u = ai as UnityEngine.Object; Eng g;
            if (u == null || !_eng.TryGetValue(u.GetInstanceID(), out g) || g.E == null || !g.E.Local || g.E.Native == null) return false;
            byte me = W.Me, other = W.Other;
            if (NerContext.Depth > 0 && !ReferenceEquals(_ctxNpc, ai)) return false;
            byte primary = NerContext.Depth > 0 ? NerContext.Actor : me;
            double now = Now; if (now - _playersAt > TargetPollSeconds || now < _playersAt) Players();
            bool meHears = primary != me && _hearSwapped && _savHear;
            bool otherHears = other > 0 && other < NerTargets.Slots && g.HearField[other];
            byte sec = NerParity.Secondary(primary, me, other, _ownOk, meHears, _mateOk, otherHears);
            if (sec == 0) return false;
            bool busy; try { busy = Busy(ai); } catch { busy = false; }
            _hpBusyBefore = busy; _hpAbove = _aboveGet(ai); _hpBelow = _belowGet(ai);
            if (primary == me) { if (!EnterContext(g.E, g, sec)) return false; _hpMode = 1; }
            else { ExitContext(g.E); _hpMode = 2; }   // this PC's player: the original (native) context
            // playerAbove / playerBelow of the evaluated player (AI.Update IL_104a..IL_10c1)
            Transform pt = sec == me ? (_psObj as Component != null ? ((Component)_psObj).transform : null) : W.Players.AvatarTransform;
            if (pt != null)
            {
                float ny = ((Component)ai).transform.position.y, mb = _minBelow(ai), py = pt.position.y;
                _aboveSet(ai, NerParity.Above(py, ny, mb)); _belowSet(ai, NerParity.Below(py, ny, mb));
            }
            _hpAi = ai; _hpEng = g; _hpPrimary = primary; _hpSecondary = sec; _hearPasses++;
            return true;
        }

        void EndHearing(object ai)
        {
            var g = _hpEng; byte sec = _hpSecondary;
            float t = 0f, noise = 0f; bool after = false;
            try { t = _moveGet(ai); var ps = _psObj; noise = ps != null ? _psNoiseS(ps) : 0f; after = Busy(ai); } catch { }   // the evaluated player's values (still swapped in)
            RestorePrimary(ai);
            if (NerParity.BlocksRegen(t, noise)) { _hpNoisyAi = ai; _regenBlocked++; }
            if (g != null && NerParity.ReactedTo(_hpBusyBefore, after)) { _passReactions++; Reacted(g, sec, "heard P" + sec); }
        }

        void AbortHearing(object ai) { if (_hpAi == null) return; RestorePrimary(_hpAi); }

        void RestorePrimary(object ai)
        {
            var g = _hpEng; byte mode = _hpMode, primary = _hpPrimary;
            _hpAi = null; _hpEng = null; _hpMode = 0;
            if (g == null) return;
            if (mode == 1) ExitContext(g.E);
            else if (mode == 2 && !EnterContext(g.E, g, primary)) W.Log.Warn("NPCPAR '" + ((UnityEngine.Object)ai).name + "' could not re-enter the context of P" + primary + " after the second hearing pass");
            try { _aboveSet(ai, _hpAbove); _belowSet(ai, _hpBelow); } catch { }
        }

        // UpdateFinalizer: a pass cut short (the jail branch returns at IL_1d27, an exception) is restored; the regen block ends
        void HearingFinal(object ai)
        {
            if (_hpAi != null && ReferenceEquals(_hpAi, ai)) AbortHearing(ai);
            _hpNoisyAi = null;
        }

        // A calm NPC that became busy through player p (second pass / alert) reacts to p: the alarm belongs to p (WantedGate first owner),
        // p becomes the target unless the current target is more than a hearing contact.
        void Reacted(Eng g, byte p, string why)
        {
            var o = g.E.Native; WantedGate.Busy(o, p);
            byte cur = g.Actor; double now = Now;
            if (cur == p || !(cur == 0 || NerParity.TakesTarget(g.T.Threat(cur, now)))) return;
            g.T.Force(p, now);
            if (_passReactions + _alertReactions <= 40) W.Log.Info("NPCACTOR '" + o.name + "' target " + (cur == 0 ? "-" : "P" + cur) + " -> P" + p + " (" + why + ": the original hearing reaction of P" + p + ")");
        }

        // ---- 3. live gate inputs (simulator side) ----
        void ApplyGate(NerEntity e, NerAction a)
        {
            if (!_parityOk) return;
            byte p = a.Sender; if (p == 0 || p >= NerTargets.Slots) return;
            Eng g;
            if (!_eng.TryGetValue(e.Iid, out g))
            {
                if ((a.Flags & NerPerception.InPossessionRange) == 0) { _gatesIgnored++; return; }
                g = new Eng { E = e }; _eng[e.Iid] = g;
            }
            byte last = g.Perc[p]; g.Perc[p] = a.Flags; _gatesApplied++;
            double now = Now; var o = e.Native;
            if (NerParity.RangeLost(last, a.Flags)) { g.HearField[p] = false; g.T.OutHear(p); _rangeLost++; }   // AI.Update IL_00f8..IL_0102 for that player
            if (g.T.InSight(p)) { bool ill = Illegal(a.Flags); g.T.Seen(p, ill, now); if (ill) WantedGate.Offence(o, p, "seen in or at a possession"); }
            if (g.Actor != 0 && Busy(o)) WantedGate.Busy(o, g.Actor);
            byte prev = g.Actor, sel = Select(g, now);
            if (sel != prev) Switched(g, prev, sel, "P" + p + " gate", true);
        }

        // ---- 4. player-side alerts ----
        // observer: the original method lowers peace_amount of the observed copies (the stream owns that value) and calls the refused
        // HeardSound(); the decrement goes to the simulator and the copy keeps the streamed value
        static void AlertPrefix(object __instance)
        {
            var s = _inst; if (s == null) return; s._alertBefore.Clear();
            if (!s._parityOk || s.W == null || !s.W.Live) return;
            try
            {
                if (!s._psOnPoss(__instance)) return;
                var poss = s._psCurPoss(__instance); var ais = poss != null ? s._possAis(poss) as IList : null; if (ais == null) return;
                foreach (var ai in ais) if (ai != null && NerWorld.IsObserved(ai)) s._alertBefore.Add(new KeyValuePair<object, float>(ai, s._peace(ai)));
            }
            catch { s._alertBefore.Clear(); }
        }

        static void AlertPostfix(object __instance, MethodBase __originalMethod)
        {
            var s = _inst; if (s == null || s._alertBefore.Count == 0) return;
            int source = __originalMethod.Name == "AlertNPCs_Landing" ? NerAlert.Landing : NerAlert.DistanceBased;
            try { foreach (var kv in s._alertBefore) s.SendAlert(kv.Key, kv.Value, source); }
            finally { s._alertBefore.Clear(); }
        }

        void SendAlert(object ai, float before, int source)
        {
            float d = NerAlert.Decrement(before, _peace(ai)); if (d <= 0f) return;
            _setPeace(ai, before);
            var c = ai as Component; NerEntity e; if (c == null || !_byIid.TryGetValue(c.GetInstanceID(), out e) || !e.HasState) return;
            var ps = _psObj as Component;
            byte flags = (byte)(NerPerception.Pack(_aiPoss(ai), _aiPossRange(ai), ps != null && _psInvis(ps)) | NerContext.LocalPsPossession(ps));
            W.SendAction(e, NerActionKind.Alert, source, d, ps != null ? ps.transform.position : Vector3.zero, flags); _alertsSent++; _actionsSent++;
        }

        // simulator: the original NPC gates on the authoritative state, then the original order peace -= d; HeardSound() in the sender's
        // context (HeardSound IL_000c needs that player's isOnPossesion, IL_00d0 reads its position)
        void ApplyAlert(NerEntity e, NerAction a)
        {
            if (!_parityOk) return;
            var o = e.Native; byte p = a.Sender; if (p == 0 || p >= NerTargets.Slots) return;
            bool ok; try { ok = NerAlert.Applies(a.Arg, _outDisabled(o), _sickDay(o), _sleeping(o), _asleep(o)); } catch { ok = false; }
            if (!ok || !(a.F > 0f)) { _alertsGated++; return; }
            Eng g; if (!_eng.TryGetValue(e.Iid, out g)) { g = new Eng { E = e }; _eng[e.Iid] = g; }
            g.Perc[p] = a.Flags;
            if (!EnterContext(e, g, p)) { _alertsGated++; return; }
            bool before; try { before = Busy(o); } catch { before = false; }
            bool ctx = p != W.Me;
            _applying = true; _cause = p;
            try { _setPeace(o, _peace(o) - a.F); _heardSoundCall(o); _alertsApplied++; }
            catch (Exception ex) { if (_alertsGated++ < 3) W.Log.Warn("NPCPAR alert of P" + p + " on '" + o.name + "' failed (" + ex.Message + ")"); }
            finally { _applying = false; _cause = 0; if (ctx) ExitContext(e); }
            bool after; try { after = Busy(o); } catch { after = false; }
            if (NerParity.ReactedTo(before, after)) { _alertReactions++; Reacted(g, p, (a.Arg == NerAlert.Landing ? "landing" : "noise") + " of P" + p); }
        }

        // ---- 3. / 5. observer: live gates and contact refresh ----
        void ParityFrame(double now, object ps)
        {
            if (!_parityOk) return;
            try { _psPossNow = NerContext.LocalPsPossession(ps); _invisNow = ps != null && _psInvis(ps); } catch { _psPossNow = 0; _invisNow = false; }
            bool down = DeathSync.LocalDown;
            if (_wasDown && !down) _refreshAt = now + NerContactRefresh.Delay;   // this PC's player respawned
            _wasDown = down;
            if (_refreshAt > 0 && now >= _refreshAt)
            {
                _refreshAt = -1;
                foreach (var e in _byIid.Values) { var x = Xof(e); if (x != null && e.Alive && e.Observed) { x.AnnounceAt = now; x.GateSent = 0; } }
            }
        }

        void ObserverParity(NerEntity e, X x, object o, double now)
        {
            if (!_parityOk || !e.HasState || _psObj == null) return;
            byte g; try { g = (byte)(NerPerception.Pack(_aiPoss(o), _aiPossRange(o), _invisNow) | _psPossNow); } catch { return; }
            if (NerParity.GateDue(x.GateSent, g)) { x.GateSent = g; W.SendAction(e, NerActionKind.Gate, 0, 0f, _me, g); _gatesSent++; }
            if (x.AnnounceAt > 0 && now >= x.AnnounceAt) { x.AnnounceAt = 0; Announce(e, x, o); }
        }

        void Announce(NerEntity e, X x, object o)
        {
            if (DeathSync.LocalDown) return;
            byte open = x.Open; bool hear, range; try { hear = _hearGet(o); range = _aiPossRange(o); } catch { return; }
            if (hear) open |= NerContactRefresh.Hear;   // this player's own hearing flag (the original callbacks run on the observer too)
            _announces++;
            if (NerContactRefresh.ResendHear(open, range)) { SendContact(e, x, o, NerActionKind.InHear); _refreshHear++; }
            if (NerContactRefresh.ResendSight(open, Vector3.Distance(e.T.position, _me), _detect)) { SendContact(e, x, o, NerActionKind.Seen); _refreshSight++; }
        }

        void SendContact(NerEntity e, X x, object o, NerActionKind k)
        {
            var ps = _psObj as Component;
            byte flags = (byte)(NerPerception.Pack(_aiPoss(o), _aiPossRange(o), ps != null && _psInvis(ps)) | NerContext.LocalPsPossession(ps));
            W.SendAction(e, k, k == NerActionKind.Seen ? SeenArg(o) : 0, 0f, ps != null ? ps.transform.position : Vector3.zero, flags); _actionsSent++;   // NPCVIS: vertical gates with a Seen
            x.Open = NerContactRefresh.Track(x.Open, k);
        }

        string ParityStats
        {
            get
            {
                return " | parity " + ParityFeatures + " gates sent " + _gatesSent + " applied " + _gatesApplied + " ignored " + _gatesIgnored + " rangeLost " + _rangeLost + " hearCleared " + _hearCleared
                    + " hearCallbacks " + _hearCallbacks + " hearPasses " + _hearPasses + " passReactions " + _passReactions + " regenBlocked " + _regenBlocked + " passFailed " + _passFailed
                    + " alerts sent " + _alertsSent + " applied " + _alertsApplied + " gated " + _alertsGated + " reactions " + _alertReactions
                    + " announces " + _announces + " refreshHear " + _refreshHear + " refreshSight " + _refreshSight;
            }
        }
    }
}
