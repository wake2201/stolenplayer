// W10 phase 5: resident / dog / jail-guard state sync + observer mode (wire / rules: src/Shared/NpcState.cs; authority:
// NpcAuthoritySync). Census-identified AI only (WorldCensus.NpcsOf: scene + path hash, ambiguous duplicates never synced).
//   Authority PC: the ORIGINAL AI runs unchanged. Every 0.1 s the changed NPCs (all every 1 s) are sent: position, yaw, the
//     dominant playing clip of the original legacy Animation NPCAnim, flags (active, Escape_Home, sees_player, calling_cops,
//     feel_asleep, sitting, checkItOut, isDog) and peace_amount.
//   Observer PC: AI.Update is transpiled: for an observed AI it jumps straight to the ORIGINAL per-player presentation block
//     (IL_257c..IL_278c: distance to the LOCAL player, spotted / highlight / PlaySpotted, minimap arrow size 8 / 0, exclamation
//     sprite) and returns after it - the behaviour part (routines, chase, calls, dog logic, footsteps) never runs there.
//     RichAI agent disabled; the transform approaches the streamed pose (frame-rate independent, snap > 4 m); the same clip
//     is cross-faded on the same original Animation; the streamed flags are written into the original fields.
//     Event entry points that would make the observer's copy decide (sensors, hearing, break-in discovery, police calls,
//     alerts, falling asleep, dog meat) are refused for observed AIs (counted; phase 6 routes the relevant ones to the
//     authority). Kept: OnTriggerEnter / Exit (original NPC door opening / lights on this PC as the NPC walks through;
//     ResetLock stays authority-only through WorldObjectSync.AllowReset), SpotNPC / DiscoverHabit (personal marking).
//   Handover: observer -> authority restores the agent where the NPC stands (original RichAI.Teleport) and the original AI
//     continues from there with the last streamed peace / flags.
// Cost: authority 10 Hz field reads per NPC (+ clip weights of cached AnimationStates); observer one dictionary lookup per
// AI.Update, pose blend per observed NPC per frame. Traffic 13 + 24 B per changed NPC per 0.1 s, full set 1 Hz.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NpcSync : IDisposable
    {
        internal static NpcSync Instance { get; private set; }
        static readonly HashSet<int> _observed = new HashSet<int>();
        internal static bool TranspileOk;
        static long _skipped, _refused;

        enum Mode : byte { Off, Authority, Observer }
        sealed class N
        {
            public uint Hash; public int Ns; public Component Ai; public Transform T; public GameObject Go; public Animation Anim; public Behaviour Agent; public bool AgentWas;
            public AnimationState[] St; public string[] Names; public uint[] Hashes;
            public bool Observed, Sent, HasTarget; public NpcState Last, Rx; public Vector3 Target; public float Yaw; public uint Clip; public double SentAt, RxAt;
            public float RayT, HearT; public string Collapse; public int IndicatorKey;   // W10.6 observer: original sensor pulse timers, knockdown clip, alert indicator inputs
            public NpcBehaviour Beh; public bool HasBeh; public double BehAt; public bool Ped;   // W10.3: Ped = original SidewalkAI   // W10.1: last decision state of the simulating PC (applied at a takeover)
        }
        static readonly HashSet<int> _managed = new HashSet<int>();   // W10.1: census AIs whose simulation this sync decides (NpcHearSync stays off for them)
        static bool _active;   // mode Authority or Observer
        internal static bool Manages(object ai) { var u = ai as UnityEngine.Object; return _active && (object)u != null && _managed.Count != 0 && _managed.Contains(u.GetInstanceID()); }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players;
        Harmony _h; bool _ok;
        Func<object, bool> _esc, _sees, _calling, _asleep, _sitting, _check, _isDog; Func<object, float> _peace; Func<object, object> _agent; Func<object, Animation> _anim;
        Action<object, bool> _setEsc, _setSees, _setCalling, _setAsleep, _setCheck; Action<object, float> _setPeace;
        readonly List<N> _npcs = new List<N>();
        readonly Dictionary<uint, N> _byHash = new Dictionary<uint, N>();
        readonly List<KeyValuePair<uint, Component>> _census = new List<KeyValuePair<uint, Component>>();
        readonly List<NpcState> _out = new List<NpcState>(64), _rx = new List<NpcState>(64);
        // W10.1.2: size-bounded snapshot parts + per-NPC receive model (src/Shared/SnapshotParts.cs)
        readonly SnapshotModel<NpcState> _model = new SnapshotModel<NpcState>(s => s.Hash);
        readonly SnapshotModel<NpcBehaviour> _behModel = new SnapshotModel<NpcBehaviour>(b => b.Hash);
        readonly List<NpcState> _fresh = new List<NpcState>(64); readonly List<NpcBehaviour> _behFresh = new List<NpcBehaviour>(64);
        readonly List<int> _ends = new List<int>(8); readonly NetDataWriter _scratch = new NetDataWriter(); Func<NetDataWriter, bool> _sendFn; Func<SnapshotHeader, bool> _authFn;
        long _parts, _partRefused, _planFailed, _resyncAsked, _resyncServed, _starvedReleases; int _largest, _lastLimit, _lastParts; bool _streamLogged, _starved; double _observingSince, _lastAsk;
        readonly NetDataWriter _w = new NetDataWriter();
        int _region = Regions.None; Mode _mode = Mode.Off; uint _seq, _behSeq; double _nextSend, _nextBeat, _nextRebuild, _lastRx, _nextBeh, _firstApplyLogged = -1;
        long _sent, _sentBytes, _recv, _applied, _unknown, _malformed, _notAuthority, _handovers, _crossfades;
        // W10.1 behaviour snapshot + diagnostics
        Func<object, int> _hourBhv; Func<object, bool> _sleeping, _isSitting, _outHouse, _outDisabled, _explore, _located; Func<object, float> _sleepTimer;
        Action<object, int> _setHour; Action<object, bool> _setSleeping, _setIsSitting, _setSitting, _setOutHouse, _setOutDisabled, _setExplore, _setLocated; Action<object, float> _setSleepTimer;
        bool _behOk; readonly List<NpcBehaviour> _behOut = new List<NpcBehaviour>(64), _behRx = new List<NpcBehaviour>(64);
        readonly NpcDeviation _dev = new NpcDeviation();
        readonly List<uint> _unknownSeen = new List<uint>(8);
        long _behSent, _behRecv, _behApplied, _behStaleAtTakeover, _lost, _collisions, _rebuildAdds, _mainSceneNpcs, _regionNpcs;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public NpcSync(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players)
        {
            _node = node; _log = log; _world = world; _players = players;
            var ai = AccessTools.TypeByName("AI"); var ps = AccessTools.TypeByName("PlayerScript");
            if (ai == null || ps == null) { _log.Warn("NPCSYNC AI not found: every PC simulates its own NPCs (pre-W10)"); return; }
            _esc = Fast.Getter<bool>(ai, "Escape_Home"); _sees = Fast.Getter<bool>(ai, "sees_player"); _calling = Fast.Getter<bool>(ai, "calling_cops");
            _asleep = Fast.Getter<bool>(ai, "feel_asleep"); _sitting = Fast.Getter<bool>(ai, "sitting"); _check = Fast.Getter<bool>(ai, "checkItOut"); _isDog = Fast.Getter<bool>(ai, "isDog");
            _peace = Fast.Getter<float>(ai, "peace_amount"); _agent = Fast.Getter<object>(ai, "agent"); _anim = Fast.Getter<Animation>(ai, "NPCAnim");
            _setEsc = Fast.Setter<bool>(ai, "Escape_Home"); _setSees = Fast.Setter<bool>(ai, "sees_player"); _setCalling = Fast.Setter<bool>(ai, "calling_cops");
            _setAsleep = Fast.Setter<bool>(ai, "feel_asleep"); _setCheck = Fast.Setter<bool>(ai, "checkItOut"); _setPeace = Fast.Setter<float>(ai, "peace_amount");
            if (_esc == null || _sees == null || _calling == null || _asleep == null || _sitting == null || _check == null || _isDog == null || _peace == null || _agent == null || _anim == null
                || _setEsc == null || _setSees == null || _setCalling == null || _setAsleep == null || _setCheck == null || _setPeace == null)
            { _log.Warn("NPCSYNC original AI fields incomplete: every PC simulates its own NPCs (pre-W10)"); return; }
            // W10.1: decision state handed over at an authority change (verified AI fields, 1.27c)
            _hourBhv = Fast.Getter<int>(ai, "hourBhv"); _sleeping = Fast.Getter<bool>(ai, "isSleeping"); _isSitting = Fast.Getter<bool>(ai, "isSitting");
            _outHouse = Fast.Getter<bool>(ai, "OutOfHouse"); _outDisabled = Fast.Getter<bool>(ai, "outOfHouseAndDisabled"); _explore = Fast.Getter<bool>(ai, "explore_home");
            _located = Fast.Getter<bool>(ai, "player_was_located"); _sleepTimer = Fast.Getter<float>(ai, "sleeping_timer");
            _setHour = Fast.Setter<int>(ai, "hourBhv"); _setSleeping = Fast.Setter<bool>(ai, "isSleeping"); _setIsSitting = Fast.Setter<bool>(ai, "isSitting"); _setSitting = Fast.Setter<bool>(ai, "sitting");
            _setOutHouse = Fast.Setter<bool>(ai, "OutOfHouse"); _setOutDisabled = Fast.Setter<bool>(ai, "outOfHouseAndDisabled"); _setExplore = Fast.Setter<bool>(ai, "explore_home");
            _setLocated = Fast.Setter<bool>(ai, "player_was_located"); _setSleepTimer = Fast.Setter<float>(ai, "sleeping_timer");
            _behOk = _hourBhv != null && _sleeping != null && _isSitting != null && _outHouse != null && _outDisabled != null && _explore != null && _located != null && _sleepTimer != null
                && _setHour != null && _setSleeping != null && _setIsSitting != null && _setSitting != null && _setOutHouse != null && _setOutDisabled != null && _setExplore != null && _setLocated != null && _setSleepTimer != null;
            if (!_behOk) _log.Warn("NPCSYNC original AI decision fields incomplete: an authority handover continues from the new PC's own (stale) NPC state");
            try
            {
                _h = new Harmony("com.ts2mp.multiplayer.w10npc");
                var upd = AccessTools.Method(ai, "Update", Type.EmptyTypes);
                _h.Patch(upd, transpiler: new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "UpdateTranspiler")));
                if (!TranspileOk) { _log.Warn("NPCSYNC AI.Update layout not as verified (1.27c IL_257c / IL_278c): observer mode OFF, every PC simulates its own NPCs"); _h.UnpatchSelf(); _h = null; return; }
                var skip = new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "ObservedSkip"));
                int n = 0;
                foreach (var m in ObserverRefused)
                {
                    foreach (var mi in AccessTools.GetDeclaredMethods(ai)) if (mi.Name == m && mi.ReturnType == typeof(void)) { _h.Patch(mi, skip); n++; }
                }
                var call = AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), ai });
                if (call != null) { _h.Patch(call, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "CallPrefix"))); n++; }
                n += InstallActors(ai, ps, upd);
                n += InstallObserver(ai, ps);   // W10.6
                int pn = InstallPedestrians(); n += pn;   // W10.3
                _node.MessageReceived += OnMessage;
                Instance = this; _ok = true;
                _log.Info("NPCSYNC ready: authority streams census AI state (MsgType 25), observer runs only the original presentation block of AI.Update (" + n + " decision entry points refused for observed AIs)");
            }
            catch (Exception ex) { _log.Error("NPCSYNC hooks failed (every PC simulates its own NPCs)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } TranspileOk = false; }
        }

        // Original AI entry points (void) that decide / call police / alert; refused for an observed AI.
        internal static readonly string[] ObserverRefused =
        {
            "Player_Is_Seen", "Player_Lost", "Player_In_Hear_Range", "Player_Out_Hear_Range", "HeardSoundAction", "HeardSound", "Discover_Breakin",
            "BrokenWindowCallCops", "EscapeHomeAndCallCops", "GuardAlert", "SurpriseMotherfucka", "Spawn_Warning", "FallAsleep", "DogsRange", "DogSmellMeat"
        };

        public bool Ready { get { return _ok; } }
        internal static bool Observed(object ai) { var u = ai as UnityEngine.Object; return (object)u != null && _observed.Count != 0 && _observed.Contains(u.GetInstanceID()); }
        internal bool IsObserver { get { return _mode == Mode.Observer; } }
        internal int ObservedCount { get { return _observed.Count; } }

        // ---- transpiler: observed AI -> original presentation block only ----
        static bool SkipToPresentation(object ai) { if (_observed.Count == 0) return false; bool o = Observed(ai); if (o) _skipped++; return o; }
        static bool AfterPresentation(object ai) { return _observed.Count != 0 && Observed(ai); }

        static IEnumerable<CodeInstruction> UpdateTranspiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var list = new List<CodeInstruction>(instructions);
            TranspileOk = false;
            int det = list.FindIndex(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo && ((FieldInfo)i.operand).Name == "detectNPCDistance");
            int size = list.FindLastIndex(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo && ((FieldInfo)i.operand).Name == "Size" && ((FieldInfo)i.operand).DeclaringType.Name == "bl_MiniMapItem");
            int start = det - 13, end = size + 5;
            if (det < 13 || size < 0 || end + 1 >= list.Count) return list;
            Func<int, string, bool> fld = (k, name) => list[k].operand is FieldInfo && ((FieldInfo)list[k].operand).Name == name;
            if (list[start].opcode != OpCodes.Ldarg_0 || !fld(start + 4, "player") || list[end].opcode != OpCodes.Ldarg_0 || !fld(end + 1, "catchedPlayer") || !fld(end - 3, "exclamation_sprite")) return list;
            var present = il.DefineLabel(); list[start].labels.Add(present);
            var cont = il.DefineLabel();
            var check = new CodeInstruction(OpCodes.Ldarg_0); check.labels.AddRange(list[end].labels); list[end].labels.Clear(); list[end].labels.Add(cont);
            list.InsertRange(end, new[] { check, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NpcSync), "AfterPresentation")), new CodeInstruction(OpCodes.Brfalse, cont), new CodeInstruction(OpCodes.Ret) });
            list.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NpcSync), "SkipToPresentation")), new CodeInstruction(OpCodes.Brtrue, present) });
            TranspileOk = true;
            return list;
        }

        static bool ObservedSkip(object __instance, MethodBase __originalMethod, object[] __args)
        {
            var s = Instance;
            if (!Observed(__instance)) return s == null || s.AuthorityAllows(__instance, __originalMethod.Name);
            _refused++; if (s != null) s.OnRefused(__instance, __originalMethod.Name, __args);
            return false;
        }
        static bool CallPrefix(object __1) { if (_routing || __1 == null || !Observed(__1)) return true; _refused++; return false; }


        // ---- per frame ----
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region) { SetMode(Mode.Off, "region change"); Clear(); _region = region; _nextRebuild = now + 1.0; _model.Reset(); _behModel.Reset(); }
            if (region == Regions.None) return;
            if (_npcs.Count > 0 && _npcs[0].Ai == null) { SetMode(Mode.Off, "scene reloaded"); Clear(); _nextRebuild = now + 1.0; }
            if (now >= _nextRebuild) Rebuild(now);
            var auth = NpcAuthoritySync.Instance;
            bool live = _node.IsConnected && _world.Synced && auth != null && auth.Known && auth.Region == region && _npcs.Count > 0;
            SetMode(!live ? Mode.Off : auth.IsAuthority ? Mode.Authority : Mode.Observer, live ? "committed regional authority" : "no session / authority record");
            if (_mode == Mode.Authority) ActorPoll(now);
            if (_mode == Mode.Authority && now >= _nextSend) { _nextSend = now + NpcStateRules.SendSeconds; Stream(now, auth); }
            else if (_mode == Mode.Observer) { Starvation(now, auth); Present(Time.deltaTime); ObserverFrame(Time.deltaTime); }
            if (_mode == Mode.Authority && _behOk && now >= _nextBeh) { _nextBeh = now + NpcBehaviourRules.SendSeconds; StreamBehaviour(auth); }
        }

        // W10.1 (0.37.0 QA: no NPC was ever synchronized): the region's NPCs are the census AIs of MainScene (all residents:
        // WORLD_CENSUS_KINDS MainScene Resident=100, the region scenes hold none) PLUS those of the region's additive scene
        // (dogs / jail guards / region residents). Census of the additive scene may finish later: re-checked every 3 s (one
        // pass over the census NPC table, ~100 entries; new NPCs only). Ids: census path hash, unique per namespace; a hash
        // present in both namespaces is skipped (logged) instead of mixing two NPCs.
        void Rebuild(double now)
        {
            _nextRebuild = now + 3.0;
            var census = WorldCensus.Instance; if (census == null) return;
            int added = 0, main = 0, reg = 0;
            foreach (var ns in new[] { IdentityNamespace.MainScene, _region })
            {
                census.NpcsOf(ns, _census);
                foreach (var kv in _census)
                {
                    N had;
                    if (_byHash.TryGetValue(kv.Key, out had)) { if (had.Ns != ns && ReferenceEquals(had.Ai, kv.Value) == false) { _collisions++; } continue; }
                    var n = new N { Hash = kv.Key, Ns = ns, Ai = kv.Value, T = kv.Value.transform, Go = kv.Value.gameObject, Anim = _anim(kv.Value), Agent = _agent(kv.Value) as Behaviour };
                    CacheClips(n);
                    _npcs.Add(n); _byHash[n.Hash] = n; _managed.Add(n.Ai.GetInstanceID()); added++;
                    if (_mode == Mode.Observer) Observe(n);
                    if (_mode == Mode.Authority) n.Sent = false;
                }
            }
            added += AddPedestrians(census);   // W10.3: the region scene's pedestrians (SidewalkAI)
            if (added == 0) return;
            foreach (var n in _npcs) { if (n.Ns == IdentityNamespace.MainScene) main++; else reg++; }
            _mainSceneNpcs = main; _regionNpcs = reg; _rebuildAdds += added;
            _log.Info("NPCSYNC " + Regions.Name(_region) + ": " + _npcs.Count + " census NPC(s) (+" + added + "; MainScene " + main + ", " + Regions.Name(_region) + " scene " + reg + " incl. " + PedCount + " pedestrian(s)" + (_collisions > 0 ? ", " + _collisions + " id collision(s) skipped" : "") + "), mode " + _mode);
        }

        static void CacheClips(N n)
        {
            var st = new List<AnimationState>(); if (n.Anim != null) foreach (AnimationState s in n.Anim) st.Add(s);
            n.St = st.ToArray(); n.Names = new string[n.St.Length]; n.Hashes = new uint[n.St.Length];
            for (int i = 0; i < n.St.Length; i++) { n.Names[i] = n.St[i] != null ? n.St[i].name : null; n.Hashes[i] = NpcStateRules.ClipHash(n.Names[i]); }
        }

        void Clear() { foreach (var n in _npcs) Release(n, false); _npcs.Clear(); _byHash.Clear(); _observed.Clear(); _managed.Clear(); ClearActors(); _firstApplyLogged = -1; }

        void SetMode(Mode m, string why)
        {
            if (m == _mode) return;
            var was = _mode; _mode = m; _active = m != Mode.Off;
            if (was == Mode.Observer)
            {
                // W10.1: this PC takes over (or the session ends): continue from the previous simulating PC's decision state
                int took = 0, stale = 0; double now = Now;
                if (m == Mode.Authority && _behOk)
                    foreach (var n in _npcs) { if (n.Ped) continue; if (TakeOver(n, now)) took++; else stale++; }
                foreach (var n in _npcs) Release(n, true);
                _handovers++;
                if (m == Mode.Authority) _log.Info("NPCSYNC takeover: " + took + " NPC(s) continue from the previous simulating PC's routine / sleep / escape state, " + stale + " without a fresh snapshot (own state + shared clock)");
            }
            ClearActors();   // engagements belong to one authority period
            if (m == Mode.Observer) { foreach (var n in _npcs) Observe(n); var ja = NpcAuthoritySync.Instance; if (ja != null && _node.IsConnected) AskResync(Now, ja, NpcResyncCodec.ReasonJoin); }   // W10.3: the existing world state at once (late join / new authority)
            if (m == Mode.Authority) { foreach (var n in _npcs) n.Sent = false; _nextBeat = 0; _nextBeh = 0; _streamLogged = false; }
            _model.Reset(); _behModel.Reset(); _observingSince = Now; _lastAsk = 0; _starved = false;
            _log.Info("NPCSYNC " + Regions.Name(_region) + ": " + was + " -> " + m + " (" + _npcs.Count + " NPCs; " + why + ")");
        }

        void Observe(N n)
        {
            if (n.Ai == null || n.Observed) return;
            n.Observed = true; n.HasTarget = false; _observed.Add(n.Ai.GetInstanceID());
            if (n.Agent != null) { n.AgentWas = n.Agent.enabled; n.Agent.enabled = false; }
        }

        void Release(N n, bool handover)
        {
            if (!n.Observed) return;
            n.Observed = false;
            if (n.Ai != null) _observed.Remove(n.Ai.GetInstanceID());
            if (n.Agent == null || !handover) return;
            n.Agent.enabled = n.AgentWas;
            try
            {
                var tp = AccessTools.Method(n.Agent.GetType(), "Teleport", new[] { typeof(Vector3), typeof(bool) });
                if (tp != null && n.Agent.enabled) tp.Invoke(n.Agent, new object[] { n.T.position, true });   // original A* RichAI.Teleport: path restarts where the NPC stands
            }
            catch { }
        }

        // ---- authority ----
        void Stream(double now, NpcAuthoritySync auth)
        {
            bool beat = now >= _nextBeat; if (beat) _nextBeat = now + NpcStateRules.HeartbeatSeconds;
            _out.Clear();
            foreach (var n in _npcs)
            {
                if (n.Ai == null) continue;
                var s = Read(n);
                if (!beat && n.Sent && !NpcStateRules.Changed(n.Last, s)) continue;
                n.Last = s; n.Sent = true; n.SentAt = now; _out.Add(s);
            }
            if (_out.Count == 0) return;
            SendParts(MsgType.NpcState, auth.Generation, ++_seq, _out, NpcStateCodec.PutEntry, beat);
        }

        // W10.1.2: one snapshot number per tick, parts bounded by the connection's real limit (asked every tick). A refused or
        // unplannable part forces the next tick to a full snapshot (all NPCs) instead of throwing.
        void SendParts<T>(MsgType type, ushort gen, uint snap, List<T> list, SnapshotParts.Put<T> put, bool full)
        {
            if (_sendFn == null) _sendFn = w => _node.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
            var res = SnapshotStream.Send(_node, _w, _scratch, _ends, type, _region, gen, _world.LocalSlot, snap, list, put, _sendFn, null);
            int limit = res.Limit; _lastLimit = limit;
            if (!res.Planned)
            {
                if (_planFailed++ < 5) _log.Error("NPCSYNC " + type + " snapshot " + snap + " not sent: " + list.Count + " entries do not fit " + limit + " B parts (Unreliable)");
                _nextBeat = 0; return;
            }
            int refused = res.Refused, largest = res.Largest, ok = res.Sent;
            if (largest > _largest) _largest = largest;
            _parts += ok; _lastParts = _ends.Count;
            if (type == MsgType.NpcState) { _sent += ok; } else _behSent += ok;
            _sentBytes += (long)ok * largest;   // upper bound (parts are <= largest)
            if (refused > 0) { _partRefused += refused; _nextBeat = 0; _nextBeh = 0; }
            if (!_streamLogged && type == MsgType.NpcState && full)
            {
                _streamLogged = true;
                _log.Info("NPCSYNC stream: full snapshot " + snap + " of " + list.Count + " NPC(s) in " + _ends.Count + " part(s), largest " + largest + " B (limit " + limit + " B = GetMaxSinglePacketSize(Unreliable), mtu-bound), " + refused + " refused");
            }
        }

        NpcState Read(N n)
        {
            var p = n.T.position; var o = n.Ai;
            byte f = 0;
            if (n.Go.activeInHierarchy) f |= NpcState.Active;
            if (n.Ped) f |= PedFlags(o);   // W10.3
            else
            {
                if (_esc(o)) f |= NpcState.EscapeHome; if (_sees(o)) f |= NpcState.SeesPlayer; if (_calling(o)) f |= NpcState.CallingCops;
                if (_asleep(o)) f |= NpcState.Asleep; if (_sitting(o)) f |= NpcState.Sitting; if (_check(o)) f |= NpcState.CheckItOut; if (_isDog(o)) f |= NpcState.Dog;
            }
            uint clip = 0; float best = 0f;
            for (int i = 0; i < n.St.Length; i++) { var st = n.St[i]; if (st == null || !st.enabled) continue; if (st.weight > best) { best = st.weight; clip = n.Hashes[i]; } }
            return new NpcState { Hash = n.Hash, X = p.x, Y = p.y, Z = p.z, Yaw = NpcStateRules.Yaw(n.T.eulerAngles.y), Clip = clip, Flags = f, Peace = NpcStateRules.Peace(n.Ped ? _pPeace(o) : _peace(o)) };
        }

        // ---- W10.1 decision state (authority 1 Hz) / takeover ----
        void StreamBehaviour(NpcAuthoritySync auth)
        {
            _behOut.Clear();
            foreach (var n in _npcs)
            {
                if (n.Ai == null || n.Ped) continue;   // W10.3: the decision snapshot is the resident AI's
                var o = n.Ai; ushort b = 0;
                if (_sleeping(o)) b |= NpcBehaviour.Sleeping; if (_isSitting(o)) b |= NpcBehaviour.IsSitting; if (_sitting(o)) b |= NpcBehaviour.Sitting;
                if (_outHouse(o)) b |= NpcBehaviour.OutOfHouse; if (_outDisabled(o)) b |= NpcBehaviour.OutDisabled; if (_explore(o)) b |= NpcBehaviour.ExploreHome;
                if (_asleep(o)) b |= NpcBehaviour.FeelAsleep; if (_esc(o)) b |= NpcBehaviour.EscapeHome; if (_check(o)) b |= NpcBehaviour.CheckItOut;
                if (_sees(o)) b |= NpcBehaviour.SeesPlayer; if (_located(o)) b |= NpcBehaviour.PlayerLocated; if (_calling(o)) b |= NpcBehaviour.CallingCops;
                float st = _sleepTimer(o); if (float.IsNaN(st) || float.IsInfinity(st)) st = 0f;
                float peace = _peace(o); if (float.IsNaN(peace) || float.IsInfinity(peace)) peace = 0f;
                var e = new NpcBehaviour { Hash = n.Hash, Hour = (short)Mathf.Clamp(_hourBhv(o), -1, 48), Bits = b, SleepTimer = Mathf.Clamp(st, -1f, 100000f), Peace = peace };
                if (e.Valid) _behOut.Add(e);
            }
            if (_behOut.Count == 0) return;
            SendParts(MsgType.NpcBehaviour, auth.Generation, ++_behSeq, _behOut, NpcBehaviourCodec.PutEntry, true);
        }

        bool TakeOver(N n, double now)
        {
            if (n.Ai == null || !NpcBehaviourRules.ApplyAtTakeover(n.HasBeh, now - n.BehAt)) { _behStaleAtTakeover++; return false; }
            var o = n.Ai; var b = n.Beh;
            try
            {
                _setHour(o, b.Hour); _setSleeping(o, b.Has(NpcBehaviour.Sleeping)); _setIsSitting(o, b.Has(NpcBehaviour.IsSitting)); _setSitting(o, b.Has(NpcBehaviour.Sitting));
                _setOutHouse(o, b.Has(NpcBehaviour.OutOfHouse)); _setOutDisabled(o, b.Has(NpcBehaviour.OutDisabled)); _setExplore(o, b.Has(NpcBehaviour.ExploreHome));
                _setAsleep(o, b.Has(NpcBehaviour.FeelAsleep)); _setEsc(o, b.Has(NpcBehaviour.EscapeHome)); _setCheck(o, b.Has(NpcBehaviour.CheckItOut));
                _setSees(o, b.Has(NpcBehaviour.SeesPlayer)); _setLocated(o, b.Has(NpcBehaviour.PlayerLocated)); _setCalling(o, b.Has(NpcBehaviour.CallingCops));
                _setSleepTimer(o, b.SleepTimer); _setPeace(o, b.Peace);
                _behApplied++;
                return true;
            }
            catch (Exception ex) { _behStaleAtTakeover++; _log.Warn("NPCSYNC takeover state of '" + o.name + "' not written (" + ex.Message + ")"); return false; }
        }

        // ---- observer ----
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (!_ok) return;
            if (type == (byte)MsgType.ActorEvent || type == (byte)MsgType.ActorConsequence) { OnActorMessage(type, r); return; }
            if (type == (byte)MsgType.NpcBehaviour) { OnBehaviour(r); return; }
            if (type == (byte)MsgType.NpcResync) { OnResync(r); return; }
            if (type != (byte)MsgType.NpcState) return;
            _recv++;
            SnapshotHeader h;
            if (_authFn == null) _authFn = x => { var a = NpcAuthoritySync.Instance; return _mode == Mode.Observer && a != null && a.Accept(x.Region, x.Sender, x.Generation); };   // outdated authority / generation never overrides
            var rxr = SnapshotStream.ReceiveStates(r, _authFn, _model, _rx, _fresh, out h);
            if (rxr == SnapshotRx.Malformed) { _malformed++; return; }
            if (rxr == SnapshotRx.NotAuthority) { _notAuthority++; return; }
            if (rxr == SnapshotRx.Stale) return;   // every entry older than what each NPC already shows
            ushort gen = h.Generation; byte sender = h.Sender;
            double now = Now; _lastRx = now; int applied = 0;
            if (_starved) { _starved = false; int k = 0; foreach (var n in _npcs) if (!n.Observed) { Observe(n); k++; } _log.Info("NPCSYNC states of P" + sender + " arrive again: " + k + " NPC(s) observed again (generation " + gen + ")"); }
            foreach (var s in _fresh)
            {
                N n;
                if (!_byHash.TryGetValue(s.Hash, out n) || n.Ai == null)
                {
                    _unknown++;
                    if (_unknownSeen.Count < 8 && !_unknownSeen.Contains(s.Hash)) { _unknownSeen.Add(s.Hash); _log.Warn("NPCSYNC state for NPC " + s.Hash.ToString("X8") + " has no census NPC on this PC (unmapped; " + _npcs.Count + " NPCs known here)"); }
                    continue;
                }
                ApplyFlags(n, s);
                n.Rx = s; n.Target = new Vector3(s.X, s.Y, s.Z); n.Yaw = NpcStateRules.Degrees(s.Yaw); n.RxAt = now;
                float d = Vector3.Distance(n.T.position, n.Target);
                if (!n.HasTarget) { n.T.position = n.Target; n.T.rotation = Quaternion.Euler(0f, n.Yaw, 0f); n.HasTarget = true; }
                else _dev.Add(d, d > NpcStateRules.SnapDistance);
                _applied++; applied++;
            }
            if (applied > 0 && _firstApplyLogged < 0)
            {
                _firstApplyLogged = now;
                _log.Info("NPCSYNC " + Regions.Name(_region) + ": first states of P" + sender + " applied to " + applied + " NPC(s) (generation " + gen + "): this PC shows the region's NPCs as simulated there");
            }
        }

        void OnBehaviour(NetPacketReader r)
        {
            _behRecv++;
            SnapshotHeader h;
            if (_authFn == null) _authFn = x => { var a = NpcAuthoritySync.Instance; return _mode == Mode.Observer && a != null && a.Accept(x.Region, x.Sender, x.Generation); };
            var rxr = SnapshotStream.ReceiveBehaviour(r, _authFn, _behModel, _behRx, _behFresh, out h);   // a late part of an older snapshot never overwrites a newer decision state
            if (rxr == SnapshotRx.Malformed) { _malformed++; return; }
            if (rxr == SnapshotRx.NotAuthority) { _notAuthority++; return; }
            double now = Now;
            foreach (var b in _behFresh) { N n; if (_byHash.TryGetValue(b.Hash, out n)) { n.Beh = b; n.HasBeh = true; n.BehAt = now; } else _unknown++; }
        }

        // ---- W10.1.2 resync / starvation / recovery ----
        // Authority: an observer asks for a full snapshot (initial state, missing NPCs, after its own recovery).
        void OnResync(NetPacketReader r)
        {
            int region; ushort gen; byte who, why;
            if (!NpcResyncCodec.TryRead(r, out region, out gen, out who, out why)) { _malformed++; return; }
            var auth = NpcAuthoritySync.Instance;
            if (_mode != Mode.Authority || auth == null || region != _region || gen != auth.Generation) return;
            _nextBeat = 0; _nextSend = 0; _nextBeh = 0; _resyncServed++;
            if (_resyncServed <= 5 || _resyncServed % 50 == 0) _log.Info("NPCSYNC resync request of P" + who + " (reason " + why + ", generation " + gen + "): full state + behaviour snapshot on the next tick (#" + _resyncServed + ")");
        }

        // Observer: NPCs without a valid state ask for a full snapshot (every 2 s); no accepted state at all for 8 s hands the
        // NPCs back to this PC's original AI (logged, degraded) instead of leaving them frozen; the next packet observes again.
        void Starvation(double now, NpcAuthoritySync auth)
        {
            if (_starved) { if (now - _lastAsk >= ObserverRules.ResyncEverySeconds) AskResync(now, auth, NpcResyncCodec.ReasonNoState); return; }
            double observing = now - _observingSince;
            int missing = 0;
            if (observing >= ObserverRules.ResyncAfterSeconds && now - _lastAsk >= ObserverRules.ResyncEverySeconds)   // one pass at most every 2 s
                foreach (var n in _npcs) if (n.Observed && (!n.HasTarget || now - n.RxAt > NpcStateRules.StaleSeconds)) missing++;
            if (ObserverRules.AskResync(observing, missing, now - _lastAsk)) AskResync(now, auth, _lastRx > _observingSince ? NpcResyncCodec.ReasonStale : NpcResyncCodec.ReasonNoState);
            double sinceRx = _lastRx > _observingSince ? now - _lastRx : observing;
            if (ObserverRules.Release(sinceRx, observing))
            {
                _starved = true; _starvedReleases++; int k = 0;
                foreach (var n in _npcs) if (n.Observed) { Release(n, true); k++; }
                _log.Warn("NPCSYNC no NPC state of the authority for " + sinceRx.ToString("0.0") + " s (generation " + auth.Generation + "): " + k + " NPC(s) handed back to this PC's original AI until states arrive (resync requested every " + ObserverRules.ResyncEverySeconds + " s)");
            }
        }

        void AskResync(double now, NpcAuthoritySync auth, byte reason)
        {
            _lastAsk = now; _resyncAsked++;
            _w.Reset(); NpcResyncCodec.Write(_w, _region, auth.Generation, _world.LocalSlot, reason);
            _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            if (_resyncAsked <= 5 || _resyncAsked % 50 == 0) _log.Info("NPCSYNC resync requested from the authority (generation " + auth.Generation + ", reason " + reason + ", " + _model.Count + " NPC state(s) held, #" + _resyncAsked + ")");
        }

        // NpcWorld after an exception: every NPC back to this PC's original AI, state dropped, rebuilt after the backoff.
        internal void Recover(string why)
        {
            try { foreach (var n in _npcs) Release(n, true); } catch { }
            _mode = Mode.Off; _active = false; Clear(); _model.Reset(); _behModel.Reset(); _starved = false; _streamLogged = false;
            _nextRebuild = Now + RecoveryGate.BackoffSeconds;
            _log.Warn("NPCSYNC recovering (" + why + "): NPCs back to this PC's original AI, census rebuilt in " + RecoveryGate.BackoffSeconds + " s, then a full snapshot / resync");
        }

        internal string StreamStats { get { return "parts " + _parts + " lastParts " + _lastParts + " largest " + _largest + " B limit " + _lastLimit + " B refused " + _partRefused + " planFailed " + _planFailed + " model " + _model.Count + " (periods " + _model.PeriodResets + ") resync asked " + _resyncAsked + " served " + _resyncServed + " starvedReleases " + _starvedReleases + (_starved ? " STARVED" : ""); } }

        // W10.1 losses: observed NPCs without a state for 3 s while the authority streams (heartbeat 1 s) - counted per diagnosis window
        int CountLost(double now)
        {
            if (_mode != Mode.Observer || now - _lastRx > NpcStateRules.StaleSeconds) return 0;
            int k = 0; foreach (var n in _npcs) if (n.Observed && (!n.HasTarget || now - n.RxAt > NpcStateRules.StaleSeconds)) k++;
            return k;
        }

        // W10.1 always-on diagnosis line (NpcWorld, every 30 s while connected; independent of Debug.PerfStats)
        internal string Diag()
        {
            double now = Now; int lost = CountLost(now); _lost += lost;
            var s = "NPCSYNC mode " + _mode + " region " + Regions.Name(_region) + " npcs " + _npcs.Count + " (MainScene " + _mainSceneNpcs + ", region scene " + _regionNpcs + ") observed " + _observed.Count
                + " sent " + _sent + " recv " + _recv + " applied " + _applied + " unmapped " + _unknown + " notAuthority " + _notAuthority + " stale " + _model.Stale + " malformed " + _malformed
                + " lostNow " + lost + " " + _dev + " | behaviour sent " + _behSent + " recv " + _behRecv + " takeovers " + _behApplied + " takeoverWithoutState " + _behStaleAtTakeover
                + " handovers " + _handovers + " refused " + _refused + " | " + PedStats + " | stream " + StreamStats + " | " + ActorStats + " | " + ObserverStats;
            _dev.Reset();
            return s;
        }

        void ApplyFlags(N n, NpcState s)
        {
            var o = n.Ai; var old = n.Rx;
            bool first = !n.HasTarget;
            if (n.Ped) { PedApplyFlags(n, s, first); return; }   // W10.3
            if (first || old.Flags != s.Flags)
            {
                _setEsc(o, s.Has(NpcState.EscapeHome)); _setSees(o, s.Has(NpcState.SeesPlayer)); _setCalling(o, s.Has(NpcState.CallingCops));
                _setAsleep(o, s.Has(NpcState.Asleep)); _setCheck(o, s.Has(NpcState.CheckItOut));
                bool active = s.Has(NpcState.Active);
                if (n.Go.activeSelf != active && (active || n.Go.activeInHierarchy)) n.Go.SetActive(active);
            }
            if (first || old.Peace != s.Peace) _setPeace(o, s.Peace);
        }

        void Present(float dt)
        {
            foreach (var n in _npcs)
            {
                if (!n.Observed || !n.HasTarget || n.T == null) continue;
                var p = n.T.position; float d = Vector3.Distance(p, n.Target);
                float k = NpcStateRules.Blend(dt, d);
                if (d > 0.001f) n.T.position = k >= 1f ? n.Target : Vector3.Lerp(p, n.Target, k);
                n.T.rotation = Quaternion.Slerp(n.T.rotation, Quaternion.Euler(0f, n.Yaw, 0f), k);
                if (n.Rx.Clip != n.Clip && n.Anim != null)
                {
                    for (int i = 0; i < n.Hashes.Length; i++)
                        if (n.Hashes[i] == n.Rx.Clip) { n.Anim.CrossFade(n.Names[i], 0.2f); _crossfades++; break; }
                    n.Clip = n.Rx.Clip;
                }
            }
        }

        public string Stats
        {
            get
            {
                return "NPCSYNC_STATS mode " + _mode + " npcs " + _npcs.Count + " observed " + _observed.Count + " sent " + _sent + " (" + _sentBytes + " B) recv " + _recv + " applied " + _applied
                    + " unknown " + _unknown + " notAuthority " + _notAuthority + " stale " + _model.Stale + " malformed " + _malformed + " updateSkipped " + _skipped + " refused " + _refused
                    + " crossfades " + _crossfades + " handovers " + _handovers + " | " + ActorStats + " | " + ObserverStats + (_mode == Mode.Observer ? " lastRx " + (Now - _lastRx).ToString("0.0") + " s" : "");
            }
        }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_ok) { _node.MessageReceived -= OnMessage; foreach (var n in _npcs) Release(n, true); }
            _npcs.Clear(); _byHash.Clear(); _observed.Clear(); _managed.Clear(); _ok = false;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
