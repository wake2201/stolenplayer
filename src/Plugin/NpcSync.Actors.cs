// W10 phase 6: two-player NPC perception + routed consequences (rules / wire: src/Shared/ActorEvents.cs).
//   Observer PC: an original decision entry point refused for an observed AI (sensor callbacks, HeardSoundAction, FallAsleep)
//     is sent to the authority (MsgType 26) with this PC's slot as the actor - nothing is decided here.
//   Authority PC: the same original method runs on its NPC (perception events only while that actor is the engaged one;
//     the first actor stays engaged until the NPC is calm for 5 s - no switching to the closer player). While the engaged
//     actor is the remote player, AI.Update of that NPC runs in the remote context (prefix / finalizer): AI.player = remote
//     avatar, the local PlayerScript's perception inputs is_in_vehicle / isHiding / isMoving from the remote snapshot,
//     isSeenByNPC / wasSeenIllegal / GameManager.was_seen_stealth start false and are restored afterwards; the player-side
//     calls of that update (StartPoliceChase, GetTazed, PlaySpotted, Detection) and the Police_Manager location / house
//     calls are skipped here and sent to the engaged player's PC (MsgType 27), which executes the original method on its
//     own PlayerScript with its copy of the NPC. Local sensor callbacks of the simulating PC's player are ignored while the
//     NPC is engaged with the remote player.
// Not covered (IMPLEMENTED BUT UNVERIFIED / limitations): AI.Update branches that read other PlayerScript fields (illegal,
// closeUp, torch, current vehicle, inventory distances) use the simulating PC's values in the remote context; ThiefRating
// seen / heard counters of the simulating player can count a teammate sighting.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NpcSync
    {
        sealed class Eng { public byte Actor; public double CalmSince = -1; public N N; public byte Perception; }   // W10.6: the engaged player's gate inputs (ActorRules.PackPerception)
        readonly Dictionary<int, Eng> _eng = new Dictionary<int, Eng>();
        readonly Dictionary<long, double> _evAt = new Dictionary<long, double>();
        readonly List<int> _engDrop = new List<int>(4);
        readonly List<ActorConsequence> _cons = new List<ActorConsequence>(4);
        readonly NetDataWriter _wa = new NetDataWriter();
        static int _ctxDepth; static byte _ctxActor; static uint _ctxNpc; static bool _applying, _routing;
        Func<object, object> _gmPS; Func<object, GameObject> _aiPlayer; Action<object, GameObject> _aiSetPlayer;
        Func<object, bool> _psVeh, _psHide, _psMove, _psSeen, _psIllegal, _gmStealth;
        Action<object, bool> _psSetVeh, _psSetHide, _psSetMove, _psSetSeen, _psSetIllegal, _gmSetStealth;
        Action<object> _seenCall, _lostCall, _inHearCall, _outHearCall;
        MethodInfo _heardM, _asleepM, _psStart, _psTaze, _psSpotted, _psDetection;
        bool _actorsOk; TeammateView _rv; double _nextActorPoll;
        // saved local state of the remote context
        GameObject _savPlayer; object _ctxPs, _ctxGm; bool _savVeh, _savHide, _savMove, _savSeen, _savIllegal, _savStealth, _savPoss, _savPossRange, _savInvis, _ctxPerc;
        long _evSent, _evRecv, _evApplied, _evIgnored, _evStale, _ctxRuns, _consSent, _consRecv, _consApplied, _localIgnored, _engaged, _released, _delayedRouted;

        int InstallActors(Type ai, Type ps, MethodInfo upd)
        {
            var gm = AccessTools.TypeByName("GameManager"); var pm = AccessTools.TypeByName("Police_Manager");
            _gmPS = Fast.Getter<object>(gm, "PS"); _aiPlayer = Fast.Getter<GameObject>(ai, "player"); _aiSetPlayer = Fast.Setter<GameObject>(ai, "player");
            _psVeh = Fast.Getter<bool>(ps, "is_in_vehicle"); _psHide = Fast.Getter<bool>(ps, "isHiding"); _psMove = Fast.Getter<bool>(ps, "isMoving");
            _psSeen = Fast.Getter<bool>(ps, "isSeenByNPC"); _psIllegal = Fast.Getter<bool>(ps, "wasSeenIllegal"); _gmStealth = Fast.Getter<bool>(gm, "was_seen_stealth");
            _psSetVeh = Fast.Setter<bool>(ps, "is_in_vehicle"); _psSetHide = Fast.Setter<bool>(ps, "isHiding"); _psSetMove = Fast.Setter<bool>(ps, "isMoving");
            _psSetSeen = Fast.Setter<bool>(ps, "isSeenByNPC"); _psSetIllegal = Fast.Setter<bool>(ps, "wasSeenIllegal"); _gmSetStealth = Fast.Setter<bool>(gm, "was_seen_stealth");
            _seenCall = Fast.Call0(ai, "Player_Is_Seen"); _lostCall = Fast.Call0(ai, "Player_Lost"); _inHearCall = Fast.Call0(ai, "Player_In_Hear_Range"); _outHearCall = Fast.Call0(ai, "Player_Out_Hear_Range");
            _heardM = AccessTools.Method(ai, "HeardSoundAction", new[] { typeof(Vector3), typeof(bool), typeof(float) }); _asleepM = AccessTools.Method(ai, "FallAsleep", new[] { typeof(float), typeof(bool) });   // W10.1: original FallAsleep(float timerr, bool callCops) (0.37.0 looked up (float): the whole layer stayed off)
            _psStart = AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), ai }); _psTaze = AccessTools.Method(ps, "GetTazed", new[] { typeof(Transform), typeof(int) });
            _psSpotted = AccessTools.Method(ps, "PlaySpotted", Type.EmptyTypes); _psDetection = AccessTools.Method(ps, "Detection", Type.EmptyTypes);
            if (_gmPS == null || _aiPlayer == null || _aiSetPlayer == null || _psVeh == null || _psHide == null || _psMove == null || _psSeen == null || _psIllegal == null || _gmStealth == null
                || _psSetVeh == null || _psSetHide == null || _psSetMove == null || _psSetSeen == null || _psSetIllegal == null || _gmSetStealth == null
                || _seenCall == null || _lostCall == null || _inHearCall == null || _outHearCall == null || _heardM == null || _asleepM == null
                || _psStart == null || _psTaze == null || _psSpotted == null || _psDetection == null)
            { _log.Warn("NPCSYNC actor perception API incomplete: observed NPCs perceive only the simulating PC's player"); return 0; }
            _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "UpdatePrefix")), finalizer: new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "UpdateFinalizer")));
            _h.Patch(_psStart, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "ConsPolice")));
            _h.Patch(_psTaze, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "ConsTaze")));
            _h.Patch(_psSpotted, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "ConsSpotted")));
            _h.Patch(_psDetection, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "ConsDetection")));
            int n = 6;
            foreach (var m in new[] { "NewHouseCalled", "Update_Last_Location" })
            {
                var mi = pm != null ? AccessTools.Method(pm, m) : null;
                if (mi != null) { _h.Patch(mi, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "CtxSkip"))); n++; }
            }
            _actorsOk = true;
            return n;
        }

        // ---- observer: forward ----
        void OnRefused(object ai, string method, object[] args)
        {
            var kind = ActorRules.Of(method);
            var c = ai as Component; var auth = NpcAuthoritySync.Instance; var census = WorldCensus.Instance;
            if (!_actorsOk || kind == null || c == null || auth == null || census == null || !_node.IsConnected) return;
            WorldObjectId id; if (!census.TryNpcId(c, out id) || !ActorRules.ForwardNamespace(id.Namespace, _region)) return;   // W10.1: MainScene residents too
            double now = Now; long key = ((long)id.Hash << 8) | (byte)kind.Value; double at;
            if (ActorRules.Perception(kind.Value) && _evAt.TryGetValue(key, out at) && now - at < 0.25) return;   // sensor repeats
            if (_evAt.Count > 256) _evAt.Clear(); _evAt[key] = now;
            var e = new ActorEvent { Region = _region, Generation = auth.Generation, Npc = id.Hash, Kind = kind.Value, Actor = _world.LocalSlot };
            if (kind == ActorEventKind.Heard && args != null && args.Length == 3) { var p = (Vector3)args[0]; e.X = p.x; e.Y = p.y; e.Z = p.z; e.B = (bool)args[1]; e.F = (float)args[2]; }
            else if (kind == ActorEventKind.Asleep && args != null && args.Length == 2) { e.F = (float)args[0]; e.B = (bool)args[1]; }
            else { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) as Component : null; if (ps != null) { var p = ps.transform.position; e.X = p.x; e.Y = p.y; e.Z = p.z; } if (ActorRules.Perception(kind.Value)) e.F = LocalPerception(ai); }   // W10.6: this PC's possession-trigger gates of the NPC (only written for the local player)
            _wa.Reset(); e.Write(_wa); _node.Send(_wa, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); _evSent++;
        }

        // ---- authority: local sensors ignored while engaged with the remote player ----
        bool AuthorityAllows(object ai, string method)
        {
            if (_applying || _eng.Count == 0) return true;
            var k = ActorRules.Of(method); if (k == null || !ActorRules.Perception(k.Value)) return true;
            var u = ai as UnityEngine.Object; Eng e;
            if (u == null || !_eng.TryGetValue(u.GetInstanceID(), out e) || !ActorRules.LocalSensorIgnored(e.Actor, _world.LocalSlot)) return true;
            _localIgnored++;
            return false;
        }

        void OnActorMessage(byte type, NetPacketReader r)
        {
            if (type == (byte)MsgType.ActorEvent)
            {
                _evRecv++;
                ActorEvent e; if (!ActorEvent.TryRead(r, out e)) { _malformed++; return; }
                var auth = NpcAuthoritySync.Instance;
                if (_mode != Mode.Authority || auth == null || e.Region != _region || e.Generation != auth.Generation || e.Actor == _world.LocalSlot) { _evStale++; return; }
                N n; if (!_byHash.TryGetValue(e.Npc, out n) || n.Ai == null || n.Ped) { _unknown++; return; }
                ApplyEvent(n, e);
                return;
            }
            _consRecv++;
            ActorConsequence c; if (!ActorConsequence.TryRead(r, out c)) { _malformed++; return; }
            if (c.Target != _world.LocalSlot || c.Region != _region) { _evStale++; return; }
            N t; if (!_byHash.TryGetValue(c.Npc, out t) || t.Ai == null || t.Ped) { _unknown++; return; }
            ApplyConsequence(t, c);
        }

        void ApplyEvent(N n, ActorEvent e)
        {
            var id = n.Ai.GetInstanceID();
            if (ActorRules.Perception(e.Kind))
            {
                Eng g; bool had = _eng.TryGetValue(id, out g);
                if (had && !ActorRules.Applies(g.Actor, e.Actor)) { _evIgnored++; return; }   // engaged with the other player: no switching
                if (!had)
                {
                    // nothing to lose / end; an NPC already busy with this PC's own player keeps it (no switching)
                    if ((e.Kind != ActorEventKind.Seen && e.Kind != ActorEventKind.InHear) || Busy(n)) { _evIgnored++; return; }
                    g = new Eng { Actor = ActorRules.Engage(0, e.Actor), N = n }; _eng[id] = g; _engaged++;
                    _log.Info("NPCACTOR '" + n.Ai.name + "' engaged with P" + e.Actor + " (" + e.Kind + " on that player's PC)");
                }
                g.Perception = ActorRules.PerceptionFlags(e.F);   // W10.6: Player_Is_Seen / Update gates read the engaged player's triggers
                if (!EnterContext(n, g)) { _evIgnored++; return; }
                _applying = true;
                try
                {
                    if (e.Kind == ActorEventKind.Seen) _seenCall(n.Ai); else if (e.Kind == ActorEventKind.Lost) _lostCall(n.Ai);
                    else if (e.Kind == ActorEventKind.InHear) _inHearCall(n.Ai); else _outHearCall(n.Ai);
                }
                finally { _applying = false; ExitContext(n); }
            }
            else
            {
                _applying = true;
                try
                {
                    if (e.Kind == ActorEventKind.Heard) _heardM.Invoke(n.Ai, new object[] { new Vector3(e.X, e.Y, e.Z), e.B, e.F });   // position-based: shared hearing, one reaction
                    else _asleepM.Invoke(n.Ai, new object[] { e.F, e.B });   // original FallAsleep(timerr, callCops)
                }
                finally { _applying = false; }
            }
            _evApplied++;
        }

        bool Busy(N n) { var o = n.Ai; return _sees(o) || _esc(o) || _calling(o) || _check(o); }

        // ---- remote context around the original AI.Update ----
        static void UpdatePrefix(object __instance, ref bool __state)
        {
            __state = false;
            var s = Instance; if (s == null || s._eng.Count == 0 || _ctxDepth > 0) return;
            var u = __instance as UnityEngine.Object; Eng e;
            if (u == null || !s._eng.TryGetValue(u.GetInstanceID(), out e) || e.Actor == s._world.LocalSlot) return;
            __state = s.EnterContext(e.N, e);
        }

        static void UpdateFinalizer(object __instance, bool __state) { if (__state) { var s = Instance; if (s != null) s.ExitContext(s.CtxNpc(__instance)); } }

        N CtxNpc(object ai) { var u = ai as UnityEngine.Object; Eng e; return u != null && _eng.TryGetValue(u.GetInstanceID(), out e) ? e.N : null; }

        bool EnterContext(N n, Eng e)
        {
            if (e.Actor == _world.LocalSlot) return true;   // local actor: the original context
            var avatar = _players.AvatarTransform; var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null;
            if (avatar == null || ps == null || n == null) return false;
            _ctxPs = ps; _ctxGm = gm;
            _savPlayer = _aiPlayer(n.Ai); _aiSetPlayer(n.Ai, avatar.gameObject);
            _savVeh = _psVeh(ps); _savHide = _psHide(ps); _savMove = _psMove(ps); _savSeen = _psSeen(ps); _savIllegal = _psIllegal(ps); _savStealth = _gmStealth(gm);
            _psSetVeh(ps, _rv.InVehicle); _psSetHide(ps, _rv.Hiding); _psSetMove(ps, _rv.Speed > 0.2f); _psSetSeen(ps, false); _psSetIllegal(ps, false); _gmSetStealth(gm, false);
            _ctxPerc = _obsOk;
            if (_ctxPerc)
            {   // W10.6: isOnPossesion / isOnPossesionRange are set only by OnPossesion triggers for the local player (AI.OnTriggerEnter);
                // the engaged player's own PC reports them with every perception event, PlayerScript.isInvisible likewise
                _savPoss = _aiPoss(n.Ai); _savPossRange = _aiPossRange(n.Ai); _savInvis = _psInvis(ps);
                _aiSetPoss(n.Ai, ActorRules.Has(e.Perception, ActorRules.OnPossession)); _aiSetPossRange(n.Ai, ActorRules.Has(e.Perception, ActorRules.InPossessionRange)); _psSetInvis(ps, ActorRules.Has(e.Perception, ActorRules.Invisible));
            }
            _ctxDepth++; _ctxActor = e.Actor; _ctxNpc = n.Hash; _ctxRuns++;
            return true;
        }

        void ExitContext(N n)
        {
            if (_ctxDepth == 0) return;
            _ctxDepth--;
            var ps = _ctxPs; var gm = _ctxGm;
            if (ps != null)
            {
                if (_psSeen(ps)) Queue(ConsequenceKind.SeenByNpc, 0);
                if (_psIllegal(ps)) Queue(ConsequenceKind.SeenIllegal, 0);
                if (gm != null && _gmStealth(gm)) Queue(ConsequenceKind.StealthSeen, 0);
                _psSetVeh(ps, _savVeh); _psSetHide(ps, _savHide); _psSetMove(ps, _savMove); _psSetSeen(ps, _savSeen); _psSetIllegal(ps, _savIllegal);
                if (gm != null) _gmSetStealth(gm, _savStealth);
            }
            if (n != null && n.Ai != null)
            {
                _aiSetPlayer(n.Ai, _savPlayer);
                if (_ctxPerc) { _aiSetPoss(n.Ai, _savPoss); _aiSetPossRange(n.Ai, _savPossRange); }
            }
            if (_ctxPerc && ps != null) _psSetInvis(ps, _savInvis);
            _ctxPerc = false;
            _ctxPs = null; _ctxGm = null; _savPlayer = null;
            FlushConsequences();
        }

        static bool ConsPolice(int __0, object __1)
        {
            if (_ctxDepth > 0) { Queue(ConsequenceKind.PoliceCall, __0); return false; }
            // W10.6: AI.<Delayed_Police_Call>d__277 resumes outside AI.Update (coroutine) - an NPC engaged with the teammate must not
            // put this PC's player into a chase; the call goes to the engaged player's PC like the in-update calls
            var s = Instance; Eng e;
            if (s == null || !s.EngagedRemote(__1, out e)) return true;
            var c = new ActorConsequence { Region = s._region, Npc = e.N.Hash, Kind = ConsequenceKind.PoliceCall, Target = e.Actor, Arg = __0 };
            if (s._node.IsConnected) { s._wa.Reset(); c.Write(s._wa); s._node.Send(s._wa, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); s._consSent++; }
            s._delayedRouted++;
            s._log.Info("NPCACTOR delayed PoliceCall(" + __0 + ") of '" + e.N.Ai.name + "' routed to P" + e.Actor + " (engaged player; coroutine outside the remote context)");
            return false;
        }

        bool EngagedRemote(object ai, out Eng e)
        {
            e = null; var u = ai as UnityEngine.Object;
            return !_routing && u != null && _eng.TryGetValue(u.GetInstanceID(), out e) && e.N != null && e.N.Ai != null && e.Actor != _world.LocalSlot;
        }

        // PursuitGuard: a call of an NPC engaged with the teammate is routed (not counted against the local repeat gate)
        internal static bool RoutesCall(object ai) { var s = Instance; Eng e; return s != null && _ctxDepth == 0 && s.EngagedRemote(ai, out e); }
        static bool ConsTaze(int __1) { if (_ctxDepth == 0) return true; Queue(ConsequenceKind.Tazed, __1); return false; }
        static bool ConsSpotted() { if (_ctxDepth == 0) return true; Queue(ConsequenceKind.Spotted, 0); return false; }
        static bool ConsDetection() { if (_ctxDepth == 0) return true; Queue(ConsequenceKind.Detection, 0); return false; }
        static bool CtxSkip() { return _ctxDepth == 0; }   // the engaged player's own Police_Manager handles location / house calls

        static void Queue(ConsequenceKind k, int arg)
        {
            var s = Instance; if (s == null) return;
            foreach (var c in s._cons) if (c.Kind == k && c.Npc == _ctxNpc) return;   // once per update
            s._cons.Add(new ActorConsequence { Region = s._region, Npc = _ctxNpc, Kind = k, Target = _ctxActor, Arg = arg });
        }

        void FlushConsequences()
        {
            if (_cons.Count == 0) return;
            foreach (var c in _cons)
            {
                if (!_node.IsConnected) break;
                _wa.Reset(); c.Write(_wa); _node.Send(_wa, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); _consSent++;
                if (c.Kind == ConsequenceKind.PoliceCall || c.Kind == ConsequenceKind.Tazed) _log.Info("NPCACTOR " + c.Kind + "(" + c.Arg + ") of NPC " + c.Npc.ToString("X8") + " routed to P" + c.Target + " (engaged player; original call runs on that PC)");
            }
            _cons.Clear();
        }

        // ---- engaged player's PC: the original player-side call ----
        void ApplyConsequence(N n, ActorConsequence c)
        {
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; if (ps == null) return;
            _routing = true;
            try
            {
                switch (c.Kind)
                {
                    case ConsequenceKind.PoliceCall: _psStart.Invoke(ps, new object[] { c.Arg, n.Ai }); break;
                    case ConsequenceKind.Tazed: _psTaze.Invoke(ps, new object[] { n.T, c.Arg }); break;
                    case ConsequenceKind.Spotted: _psSpotted.Invoke(ps, null); break;
                    case ConsequenceKind.Detection: _psDetection.Invoke(ps, null); break;
                    case ConsequenceKind.SeenByNpc: _psSetSeen(ps, true); break;
                    case ConsequenceKind.SeenIllegal: _psSetIllegal(ps, true); break;
                    case ConsequenceKind.StealthSeen: _gmSetStealth(gm, true); break;
                }
                _consApplied++;
                if (c.Kind == ConsequenceKind.PoliceCall || c.Kind == ConsequenceKind.Tazed) _log.Info("NPCACTOR " + c.Kind + "(" + c.Arg + ") by '" + n.Ai.name + "' on this PC's player (decided by the region's NPC authority)");
            }
            catch (Exception ex) { _log.Warn("NPCACTOR consequence " + c.Kind + " failed (" + ex.Message + ")"); }
            finally { _routing = false; }
        }

        // ---- authority: engagement upkeep (every frame cheap, release check 2 Hz) ----
        void ActorPoll(double now)
        {
            if (_eng.Count == 0) return;
            _rv = _players.Teammate();
            if (now < _nextActorPoll) return;
            _nextActorPoll = now + ActorRules.PollSeconds;
            bool gone = !_rv.Connected || !_rv.HasData || _rv.Down || _players.AvatarTransform == null;
            _engDrop.Clear();
            foreach (var kv in _eng)
            {
                var e = kv.Value;
                if (e.N == null || e.N.Ai == null) { _engDrop.Add(kv.Key); continue; }
                bool calm = !Busy(e.N);
                if (!calm) e.CalmSince = -1; else if (e.CalmSince < 0) e.CalmSince = now;
                if (ActorRules.Release(calm, calm ? now - e.CalmSince : 0, e.Actor != _world.LocalSlot && gone)) { _engDrop.Add(kv.Key); _released++; _log.Info("NPCACTOR '" + e.N.Ai.name + "' released from P" + e.Actor + (gone ? " (player gone / down)" : " (calm " + ActorRules.CalmRelease + " s)")); }
            }
            foreach (var k in _engDrop) _eng.Remove(k);
        }

        void ClearActors() { _eng.Clear(); _evAt.Clear(); _cons.Clear(); }

        string ActorStats
        {
            get
            {
                return "actors engaged " + _eng.Count + " (" + _engaged + " / released " + _released + ") events sent " + _evSent + " recv " + _evRecv + " applied " + _evApplied + " ignored " + _evIgnored + " stale " + _evStale
                    + " ctxRuns " + _ctxRuns + " consequences sent " + _consSent + " recv " + _consRecv + " applied " + _consApplied + " localSensorIgnored " + _localIgnored + " delayedRouted " + _delayedRouted;
            }
        }
    }
}
