// W11 NER adapter: residents, dogs and jail guards (original AI, census-identified: WorldCensus.NpcsOf of MainScene + the
// region's additive scene). Mechanics verified in 0.37.6 (IL 1.27c) and kept; transport, ownership and engagement are NER:
//   Simulating PC: the ORIGINAL AI runs unchanged. Read() = pose, dominant clip of the original legacy Animation NPCAnim +
//     normalized time, flags (active, feel_asleep = Knocked, Escape_Home, sees_player, calling_cops, sitting, checkItOut, isDog),
//     peace_amount, Engaged = the player this NPC reacts to (local OR remote - persisted, so a takeover keeps it: 0.37.6 A2).
//     Decision() = hourBhv, isSleeping, isSitting, sitting, OutOfHouse, outOfHouseAndDisabled, explore_home, feel_asleep,
//     Escape_Home, checkItOut, sees_player, player_was_located, calling_cops, sleeping_timer, peace_amount.
//   Observing PC: AI.Update is transpiled: an observed AI jumps to the ORIGINAL per-player presentation block (IL_257c..IL_278c:
//     distance to the LOCAL player, spotted / highlight / PlaySpotted, minimap size, exclamation sprite) and returns after it.
//     RichAI agent disabled; pose from the interpolated stream; the owner's clip cross-faded on the same original Animation;
//     flags written into the original fields; knockdown clip frozen at 0.8 (IL_2f40..IL_2f8f); alert icon / colour from the
//     state (IL_000b..IL_008b, IL_205a..IL_2188); the original sensors pulsed for THIS PC's player (IL_0091..IL_00c8,
//     IL_01a3..IL_0201) - their callbacks and the other decision entry points are refused here and sent to the simulating
//     PC as NerActions (with this PC's possession / invisibility gate inputs).
//   Simulating PC, perception of both players (W11.2 T1): every Seen / Lost / InHear / OutHear / knockout of EITHER player
//     (own sensor callbacks and the other PC's actions) is recorded per player (NerTargets); the NPC reacts to the selected
//     target (threat class, no oscillation, unavailable players excluded) and switches without restarting. While the target is
//     the remote player AI.Update / the callbacks run in the remote context (NerContext: AI.player = remote avatar, PS.transform
//     reads -> the avatar, PlayerScript perception inputs from the remote snapshot / the action's gate flags); player-side calls
//     (StartPoliceChase, GetTazed, PlaySpotted, Detection, isSeenByNPC / wasSeenIllegal / was_seen_stealth) are not run here but
//     sent as NerConsequences to the target's PC, which runs the original method on its own PlayerScript. A delayed police call
//     (AI.<Delayed_Police_Call>) belongs to the player it was started for (captured at coroutine creation, D6).
//   Takeover: the new simulator writes the previous simulator's decision record + flags + engagement into its own AI and
//     restarts the A* path where the NPC stands (original RichAI.Teleport).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerResidents : NerAdapter
    {
        static NerResidents _inst;
        internal static bool TranspileOk;
        static long _skipped, _refused;

        sealed class X
        {
            public Animation Anim; public Behaviour Agent; public bool AgentWas, Dog;
            public AnimationState[] St; public string[] Names; public uint[] Hashes; public uint Clip;
            public float RayT, HearT; public string Collapse; public int IndicatorKey; public ushort DecBits;
            // W11.1 R1: observer visibility (original LOD / at-work rule on THIS PC); VisKey -1 = never written since observed
            public float LodT; public bool LodOff; public int VisKey = -1; public bool RegateLogged; public CapsuleCollider Capsule; public bool CapsuleLooked;
            // NPCQA2: the scene values of the alarm memory captured at registration (calm NPC), restored when the life that raised them ends
            public bool BaseOk; public float BasePeace; public int BaseDisturb;
            // NPCPAR: last gate inputs sent (observer), contacts this PC forwarded (NerContactRefresh bits), due time of a contact refresh
            public byte GateSent, Open; public double AnnounceAt;
            // NPCVIS: checkIfAbove of this PC's player on an observed AI (AI.Update IL_101d..IL_103a)
            public float AboveT;
        }
        // W11.2 (T1): per NPC an independent perception record per player + the selected target (NerTargets); Perc = the perceiving
        // PC's gate flags of each player's last Seen / InHear (possession / invisibility, NerPerception)
        sealed class Eng
        {
            public NerEntity E; public readonly NerTargets T = new NerTargets(); public readonly byte[] Perc = new byte[NerTargets.Slots];
            public byte Actor { get { return T.Target; } }
            public readonly ushort[] ContactLife = new ushort[NerTargets.Slots];   // NPCQA2: life of each player at its last recorded contact
            public bool Resel;   // NPCQA2: an own-sensor contact recorded inside the remote context, selection re-run after the exit
            // NPCPAR: each REMOTE player's original hearing state (player_in_hearing_range, isMovingTimer); this PC's player keeps the native fields
            public readonly bool[] HearField = new bool[NerTargets.Slots]; public readonly float[] MoveTimer = new float[NerTargets.Slots];
            // NPCVIS: each REMOTE player's original playerAbove / playerBelow (NerSight arg bits); this PC's player keeps the native fields
            public readonly byte[] Vert = new byte[NerTargets.Slots];
        }
        readonly Dictionary<object, uint> _delay = new Dictionary<object, uint>();   // D6 / W11.3: Delayed_Police_Call enumerator -> encounter owner (bits 16-23) + life (bits 0-15) at creation
        bool _mateOk, _ownOk; Vector3 _matePos, _ownPos;
        long _switches, _recorded, _retriggers, _lostGone, _delayCaptured, _delayDropped;
        static int _psSites; bool _delayOk;

        Harmony _h;
        readonly List<KeyValuePair<uint, Component>> _census = new List<KeyValuePair<uint, Component>>();
        readonly Dictionary<int, NerEntity> _byIid = new Dictionary<int, NerEntity>();
        readonly Dictionary<int, Eng> _eng = new Dictionary<int, Eng>();
        readonly Dictionary<long, double> _evAt = new Dictionary<long, double>();
        readonly List<int> _engDrop = new List<int>(4);
        // original members
        Func<object, bool> _esc, _sees, _calling, _asleep, _sitting, _check, _isDog; Func<object, float> _peace; Func<object, object> _agent; Func<object, Animation> _anim;
        Action<object, bool> _setEsc, _setSees, _setCalling, _setAsleep, _setCheck; Action<object, float> _setPeace;
        Func<object, int> _hourBhv; Func<object, bool> _sleeping, _lyingDown, _isSitting, _outHouse, _outDisabled, _explore, _located; Func<object, float> _sleepTimer;
        Action<object, int> _setHour; Action<object, bool> _setSleeping, _setIsSitting, _setSitting, _setOutHouse, _setOutDisabled, _setExplore, _setLocated; Action<object, float> _setSleepTimer;
        bool _decOk;
        // actors (remote context)
        static bool _applying, _routing; static byte _cause, _resumeActor;   // W11.2: context statics in NerContext; _cause = player of a replayed non-perception action, _resumeActor = player a resumed delayed police call belongs to
        Func<object, object> _gmPS; Func<object, GameObject> _aiPlayer; Action<object, GameObject> _aiSetPlayer;
        Func<object, bool> _psVeh, _psHide, _psMove, _psSeen, _psIllegal, _gmStealth;
        Action<object, bool> _psSetVeh, _psSetHide, _psSetMove, _psSetSeen, _psSetIllegal, _gmSetStealth;
        Action<object> _seenCall, _lostCall, _inHearCall, _outHearCall;
        MethodInfo _escapeM, _heardM, _asleepM, _psStart, _psTaze, _psSpotted, _psDetection;
        bool _actorsOk; TeammateView _rv; double _nextActorPoll;
        Func<object, float> _below70; Action<object, float> _setBelow70; Func<object, int> _disturb; Action<object, int> _setDisturb; Func<object, bool> _calledCops; Action<object, bool> _setCalledCops; static string W0Warn;   // NPCQA2
        GameObject _savPlayer; object _ctxPs, _ctxGm; bool _savVeh, _savHide, _savMove, _savSeen, _savIllegal, _savStealth, _savPoss, _savPossRange, _savInvis, _ctxPerc; object _ctxNpc; long _ctxDeferred, _lifeEndResets;   // NPCQA2
        // observer presentation / perception
        Func<object, object> _aiHearSensor, _aiRaySensor, _aiExcl, _aiMini, _psGm, _gmExIcon, _gmExQuestion; Func<object, string> _aiCollapse;
        Func<object, bool> _aiPoss, _aiPossRange, _aiSpotted, _psInvis; Func<object, float> _psDetect, _aiRgbA;
        Action<object, bool> _aiSetPoss, _aiSetPossRange, _psSetInvis; FieldInfo _miniColor; Action<object> _pulse; MethodInfo _teleport;
        bool _obsOk, _exclOk;
        Vector3 _me; float _detect; bool _pulseOn; object _gmObj;
        long _registered, _actionsSent, _actionsApplied, _actionsIgnored, _ctxRuns, _consQueued, _consApplied, _localIgnored, _engaged, _released, _delayedRouted, _takeovers, _takeoverFailed,
            _pulsesHear, _pulsesRay, _pulseFailed, _exclWrites, _knockFrozen, _crossfades, _snaps;
        // W11.1 R1 / R2: original visibility + navigation gate
        Func<object, SkinnedMeshRenderer[]> _allRend; Func<object, MeshRenderer[]> _extraRend; Func<object, float> _disableDist;
        Func<object, bool> _lodOff, _surprise, _waking, _psCloseUp; Action<object, bool> _setLodOff;
        static FieldInfo _startThis, _changeThis;
        bool _visOk; static bool _lodOk;
        Vector3 _mate; bool _mateFor;   // simulator: the teammate's avatar position while this PC simulates for both
        static long _coroutineGates, _lodForMate; long _regates, _visWrites, _lodEvals;

        internal static readonly string[] Refused =
        {
            "Player_Is_Seen", "Player_Lost", "Player_In_Hear_Range", "Player_Out_Hear_Range", "HeardSoundAction", "HeardSound", "Discover_Breakin",
            "BrokenWindowCallCops", "EscapeHomeAndCallCops", "GuardAlert", "SurpriseMotherfucka", "Spawn_Warning", "FallAsleep", "DogsRange", "DogSmellMeat"
        };

        public override string Name { get { return "residents"; } }
        public override NerKind[] Kinds { get { return new[] { NerKind.Resident, NerKind.Dog }; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public NerResidents()
        {
            var ai = AccessTools.TypeByName("AI"); var ps = AccessTools.TypeByName("PlayerScript"); var gm = AccessTools.TypeByName("GameManager");
            if (ai == null || ps == null || gm == null) throw new Exception("AI / PlayerScript / GameManager not found");
            _esc = Fast.Getter<bool>(ai, "Escape_Home"); _sees = Fast.Getter<bool>(ai, "sees_player"); _calling = Fast.Getter<bool>(ai, "calling_cops");
            _asleep = Fast.Getter<bool>(ai, "feel_asleep"); _sitting = Fast.Getter<bool>(ai, "sitting"); _check = Fast.Getter<bool>(ai, "checkItOut"); _isDog = Fast.Getter<bool>(ai, "isDog");
            _peace = Fast.Getter<float>(ai, "peace_amount"); _agent = Fast.Getter<object>(ai, "agent"); _anim = Fast.Getter<Animation>(ai, "NPCAnim");
            _setEsc = Fast.Setter<bool>(ai, "Escape_Home"); _setSees = Fast.Setter<bool>(ai, "sees_player"); _setCalling = Fast.Setter<bool>(ai, "calling_cops");
            _setAsleep = Fast.Setter<bool>(ai, "feel_asleep"); _setCheck = Fast.Setter<bool>(ai, "checkItOut"); _setPeace = Fast.Setter<float>(ai, "peace_amount");
            if (_esc == null || _sees == null || _calling == null || _asleep == null || _sitting == null || _check == null || _isDog == null || _peace == null || _agent == null || _anim == null
                || _setEsc == null || _setSees == null || _setCalling == null || _setAsleep == null || _setCheck == null || _setPeace == null)
                throw new Exception("original AI state fields incomplete");
            _hourBhv = Fast.Getter<int>(ai, "hourBhv"); _sleeping = Fast.Getter<bool>(ai, "isSleeping"); _isSitting = Fast.Getter<bool>(ai, "isSitting"); _lyingDown = Fast.Getter<bool>(ai, "lyingDown");
            _armedWeapon = Fast.Getter<GameObject>(ai, "armed_weapon");   // W11.4 phase 5 (optional: missing -> no armed bit)
            _below70 = Fast.Getter<float>(ai, "peaceBelow70SecondsTime"); _setBelow70 = Fast.Setter<float>(ai, "peaceBelow70SecondsTime");   // NPCQA2 (optional: life-end reset)
            _disturb = Fast.Getter<int>(ai, "maxTimesDisturb"); _setDisturb = Fast.Setter<int>(ai, "maxTimesDisturb"); _calledCops = Fast.Getter<bool>(ai, "calledCops"); _setCalledCops = Fast.Setter<bool>(ai, "calledCops");
            if (_below70 == null || _setBelow70 == null || _disturb == null || _setDisturb == null || _calledCops == null || _setCalledCops == null) W0Warn = "AI peaceBelow70SecondsTime / maxTimesDisturb / calledCops not found: no alarm-memory reset at a life end";
            _outHouse = Fast.Getter<bool>(ai, "OutOfHouse"); _outDisabled = Fast.Getter<bool>(ai, "outOfHouseAndDisabled"); _explore = Fast.Getter<bool>(ai, "explore_home");
            _located = Fast.Getter<bool>(ai, "player_was_located"); _sleepTimer = Fast.Getter<float>(ai, "sleeping_timer");
            _setHour = Fast.Setter<int>(ai, "hourBhv"); _setSleeping = Fast.Setter<bool>(ai, "isSleeping"); _setIsSitting = Fast.Setter<bool>(ai, "isSitting"); _setSitting = Fast.Setter<bool>(ai, "sitting");
            _setOutHouse = Fast.Setter<bool>(ai, "OutOfHouse"); _setOutDisabled = Fast.Setter<bool>(ai, "outOfHouseAndDisabled"); _setExplore = Fast.Setter<bool>(ai, "explore_home");
            _setLocated = Fast.Setter<bool>(ai, "player_was_located"); _setSleepTimer = Fast.Setter<float>(ai, "sleeping_timer");
            _decOk = _hourBhv != null && _sleeping != null && _isSitting != null && _outHouse != null && _outDisabled != null && _explore != null && _located != null && _sleepTimer != null
                && _setHour != null && _setSleeping != null && _setIsSitting != null && _setSitting != null && _setOutHouse != null && _setOutDisabled != null && _setExplore != null && _setLocated != null && _setSleepTimer != null;
            _h = new Harmony("com.ts2mp.multiplayer.w11residents");
            try
            {
                var upd = AccessTools.Method(ai, "Update", Type.EmptyTypes);
                _h.Patch(upd, transpiler: new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "UpdateTranspiler")));
                if (!TranspileOk) throw new Exception("AI.Update layout not as verified (1.27c IL_257c / IL_278c)");
                var skip = new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "DecisionPrefix"));
                int n = 0;
                foreach (var m in Refused) foreach (var mi in AccessTools.GetDeclaredMethods(ai)) if (mi.Name == m && mi.ReturnType == typeof(void)) { _h.Patch(mi, skip); n++; }
                InstallActors(ai, ps, gm, upd); InstallObserver(ai, ps, gm);
                InstallVisibility(ai, ps, upd); InstallSpray(ai, ps);
                InstallMarking(ai); InstallVoice(ai);
                InstallParity(ai, ps, upd);   // NPCPAR
                InstallSight(ai, ps);         // NPCVIS (needs parity)
                _inst = this;
            }
            catch { _h.UnpatchSelf(); _h = null; TranspileOk = false; throw; }
        }

        void InstallActors(Type ai, Type ps, Type gm, MethodInfo upd)
        {
            var pm = AccessTools.TypeByName("Police_Manager");
            _gmPS = Fast.Getter<object>(gm, "PS"); _aiPlayer = Fast.Getter<GameObject>(ai, "player"); _aiSetPlayer = Fast.Setter<GameObject>(ai, "player");
            _psVeh = Fast.Getter<bool>(ps, "is_in_vehicle"); _psHide = Fast.Getter<bool>(ps, "isHiding"); _psMove = Fast.Getter<bool>(ps, "isMoving");
            _psSeen = Fast.Getter<bool>(ps, "isSeenByNPC"); _psIllegal = Fast.Getter<bool>(ps, "wasSeenIllegal"); _gmStealth = Fast.Getter<bool>(gm, "was_seen_stealth");
            _psSetVeh = Fast.Setter<bool>(ps, "is_in_vehicle"); _psSetHide = Fast.Setter<bool>(ps, "isHiding"); _psSetMove = Fast.Setter<bool>(ps, "isMoving");
            _psSetSeen = Fast.Setter<bool>(ps, "isSeenByNPC"); _psSetIllegal = Fast.Setter<bool>(ps, "wasSeenIllegal"); _gmSetStealth = Fast.Setter<bool>(gm, "was_seen_stealth");
            _seenCall = Fast.Call0(ai, "Player_Is_Seen"); _lostCall = Fast.Call0(ai, "Player_Lost"); _inHearCall = Fast.Call0(ai, "Player_In_Hear_Range"); _outHearCall = Fast.Call0(ai, "Player_Out_Hear_Range");
            _escapeM = AccessTools.Method(ai, "EscapeHomeAndCallCops", Type.EmptyTypes); InstallCaptures(ai);
            _heardM = AccessTools.Method(ai, "HeardSoundAction", new[] { typeof(Vector3), typeof(bool), typeof(float) }); _asleepM = AccessTools.Method(ai, "FallAsleep", new[] { typeof(float), typeof(bool) });
            _psStart = AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), ai }); _psTaze = AccessTools.Method(ps, "GetTazed", new[] { typeof(Transform), typeof(int) });
            _psSpotted = AccessTools.Method(ps, "PlaySpotted", Type.EmptyTypes); _psDetection = AccessTools.Method(ps, "Detection", Type.EmptyTypes);
            if (_gmPS == null || _aiPlayer == null || _aiSetPlayer == null || _psVeh == null || _psHide == null || _psMove == null || _psSeen == null || _psIllegal == null || _gmStealth == null
                || _psSetVeh == null || _psSetHide == null || _psSetMove == null || _psSetSeen == null || _psSetIllegal == null || _gmSetStealth == null
                || _seenCall == null || _lostCall == null || _inHearCall == null || _outHearCall == null || _heardM == null || _asleepM == null
                || _psStart == null || _psTaze == null || _psSpotted == null || _psDetection == null)
                return;   // logged in Stats: actors off -> NPCs perceive only the simulating PC's player
            _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "UpdatePrefix")), finalizer: new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "UpdateFinalizer")));
            _h.Patch(_psStart, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "ConsPolice")));
            _h.Patch(_psTaze, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "ConsTaze")));
            _h.Patch(_psSpotted, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "ConsSpotted")));
            _h.Patch(_psDetection, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "ConsDetection")));
            foreach (var m in new[] { "NewHouseCalled", "Update_Last_Location" })
            {
                var mi = pm != null ? AccessTools.Method(pm, m) : null;
                if (mi != null) _h.Patch(mi, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "CtxSkip")));
            }
            // W11.2 (T2): PS.transform reads of the context methods follow the target (IL: Update 6, HeardSound 1, EscapeHomeAndCallCops 1)
            _psSites = NerContext.Patch(_h, ai, "Update", "HeardSound", "EscapeHomeAndCallCops");
            // W11.2 (D6): AI.Delayed_Police_Call(float) (callers SurpriseMotherfucka IL_00e7, Discover_Breakin IL_0089, HeardSoundAction
            // IL_015b, BrokenWindowCallCops IL_0014, Update IL_3196) returns the iterator; its MoveNext calls PS.StartPoliceChase at
            // IL_0087 after the delay - attributed to the player the call was started for, not the target at resume time
            var dpc = AccessTools.Method(ai, "Delayed_Police_Call", new[] { typeof(float) });
            Type dIt = null; foreach (var n in ai.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)) if (n.Name.StartsWith("<Delayed_Police_Call>", StringComparison.Ordinal)) dIt = n;
            var dMove = dIt != null ? AccessTools.Method(dIt, "MoveNext") : null;
            if (dpc != null && dMove != null)
            {
                _h.Patch(dpc, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "DelayCreated")));
                _h.Patch(dMove, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "DelayResume")), new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "DelayStep")),
                    finalizer: new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "DelayEnd")));
                _delayOk = true;
            }
            _actorsOk = true;
        }

        void InstallObserver(Type ai, Type ps, Type gm)
        {
            var mini = AccessTools.TypeByName("bl_MiniMapItem"); var sensor = AccessTools.TypeByName("SensorToolkit.Sensor");
            _aiHearSensor = Fast.Getter<object>(ai, "hearingSensor"); _aiRaySensor = Fast.Getter<object>(ai, "ray_sensor");
            _aiPoss = Fast.Getter<bool>(ai, "isOnPossesion"); _aiPossRange = Fast.Getter<bool>(ai, "isOnPossesionRange");
            _aiSetPoss = Fast.Setter<bool>(ai, "isOnPossesion"); _aiSetPossRange = Fast.Setter<bool>(ai, "isOnPossesionRange");
            _psDetect = Fast.Getter<float>(ps, "detectDistance"); _psInvis = Fast.Getter<bool>(ps, "isInvisible"); _psSetInvis = Fast.Setter<bool>(ps, "isInvisible");
            _pulse = sensor != null ? Fast.Call0(sensor, "Pulse") : null;
            _obsOk = _aiHearSensor != null && _aiRaySensor != null && _aiPoss != null && _aiPossRange != null && _aiSetPoss != null && _aiSetPossRange != null
                && _psDetect != null && _psInvis != null && _psSetInvis != null && _pulse != null;
            _aiExcl = Fast.Getter<object>(ai, "exclamation_sprite"); _aiMini = Fast.Getter<object>(ai, "minimapItem"); _aiSpotted = Fast.Getter<bool>(ai, "spotted");
            _aiRgbA = Fast.Getter<float>(ai, "rgbA_color"); _aiCollapse = Fast.Getter<string>(ai, "gasCollapseAnim");
            _psGm = Fast.Getter<object>(ps, "GM"); _gmExIcon = Fast.Getter<object>(gm, "exclamationIcon"); _gmExQuestion = Fast.Getter<object>(gm, "exclamationQuestion");
            _miniColor = mini != null ? AccessTools.Field(mini, "IconColor") : null;
            _exclOk = _aiExcl != null && _aiMini != null && _aiSpotted != null && _aiRgbA != null && _psGm != null && _gmExIcon != null && _gmExQuestion != null && _miniColor != null;
        }

        // W11.1 R1: the coroutines that enable the A* agent (Startt IL_018d via AI.OnEnable IL_005b, ChangeBehaviour IL_0104 / IL_020a
        // via Startt / AI.ApplyEvent IL_0413) leave an observed AI's agent disabled after every step; the original LOD / at-work
        // visibility fields. R2: the LOD distance of AI.Update IL_0e9c covers the teammate on the simulator.
        void InstallVisibility(Type ai, Type ps, MethodInfo upd)
        {
            _allRend = Fast.Getter<SkinnedMeshRenderer[]>(ai, "allRenderers"); _extraRend = Fast.Getter<MeshRenderer[]>(ai, "extraRenderers"); _disableDist = Fast.Getter<float>(ai, "disableDist");
            _lodOff = Fast.Getter<bool>(ai, "disabledOnDistance"); _setLodOff = Fast.Setter<bool>(ai, "disabledOnDistance");
            _surprise = Fast.Getter<bool>(ai, "surprise_moment"); _waking = Fast.Getter<bool>(ai, "waking_after_knockdown"); _psCloseUp = Fast.Getter<bool>(ps, "closeUp");
            _visOk = _allRend != null && _extraRend != null && _disableDist != null && _lodOff != null && _setLodOff != null && _surprise != null && _waking != null && _psCloseUp != null && _outDisabled != null && _setOutDisabled != null;
            var post = new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "CoroutineGate"));
            foreach (var n in ai.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            {
                bool start = n.Name.StartsWith("<Startt>", StringComparison.Ordinal), change = n.Name.StartsWith("<ChangeBehaviour>", StringComparison.Ordinal);
                if (!start && !change) continue;
                var mn = AccessTools.Method(n, "MoveNext"); var self = AccessTools.Field(n, "<>4__this");
                if (mn == null || self == null) continue;
                if (start) _startThis = self; else _changeThis = self;
                _h.Patch(mn, postfix: post);
            }
            _lodOk = false;
            _h.Patch(upd, transpiler: new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "LodTranspiler")));
        }

        // W11.2 (D2) shared NPC marking: AI.SpotNPC(bool) (IL_0000..IL_0048: !spotted && !isHardMode && !current_vehicle_running ->
        // spotted = true, PlaySpotted if asked, highlight.highlighted = true) runs for the player who looked at the NPC
        // (PlayerScript.Update IL_3f30). A new spot goes to the teammate as a Marked consequence; its PC runs the same original
        // SpotNPC(false) on its copy (its own hard-mode / vehicle gates, no sound). Session-only like the original (OnEnable IL_0002).
        MethodInfo _spotM; static bool _markApplying; long _marksSent, _marksApplied;
        void InstallMarking(Type ai)
        {
            _spotM = AccessTools.Method(ai, "SpotNPC", new[] { typeof(bool) });
            if (_spotM == null || _aiSpotted == null) return;
            _h.Patch(_spotM, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "SpotPrefix")), new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "SpotPostfix")));
        }
        static void SpotPrefix(object __instance, out bool __state) { __state = true; var s = _inst; if (s == null) return; try { __state = s._aiSpotted(__instance); } catch { } }
        static void SpotPostfix(object __instance, bool __state)
        {
            var s = _inst; if (s == null || __state || _markApplying) return;
            try
            {
                if (!s._aiSpotted(__instance) || !s.W.Live || !s.W.TeammateHere) return;
                var c = __instance as Component; NerEntity e; if (c == null || !s._byIid.TryGetValue(c.GetInstanceID(), out e)) return;
                s.W.SendConsequence(e.Key, NerConsequenceKind.Marked, s.W.Other, 0); s._marksSent++;
            }
            catch { }
        }
        void ApplyMark(NerEntity e)
        {
            if (_spotM == null || _aiSpotted(e.Native)) return;
            _markApplying = true;
            try { _spotM.Invoke(e.Native, new object[] { false }); if (_aiSpotted(e.Native)) _marksApplied++; }
            finally { _markApplying = false; }
        }

        static void CoroutineGate(object __instance)
        {
            var s = _inst; if (s == null || __instance == null) return;
            var f = _startThis != null && _startThis.DeclaringType == __instance.GetType() ? _startThis : _changeThis;
            if (f == null || f.DeclaringType != __instance.GetType()) return;
            object ai; try { ai = f.GetValue(__instance); } catch { return; }
            if (!NerWorld.IsObserved(ai)) return;
            var ag = s._agent(ai) as Behaviour;
            if (ag != null && ag.enabled) { ag.enabled = false; _coroutineGates++; }
        }

        // IL_0e9c ldloc.0 (distance to AI.player) ; IL_0e9d ldarg.0 ; IL_0e9e ldfld disableDist  ->  LodDistance(this, loc.0)
        static IEnumerable<CodeInstruction> LodTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            for (int i = 2; i < list.Count; i++)
            {
                var f = list[i].operand as FieldInfo;
                if (list[i].opcode != OpCodes.Ldfld || f == null || f.Name != "disableDist") continue;
                if (list[i - 1].opcode != OpCodes.Ldarg_0 || list[i - 2].opcode != OpCodes.Ldloc_0) continue;
                var ld = list[i - 2];
                var a0 = new CodeInstruction(OpCodes.Ldarg_0); a0.labels.AddRange(ld.labels); ld.labels.Clear();
                list.Insert(i - 2, a0);                                                                              // this
                list.Insert(i, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NerResidents), "LodDistance")));   // after ldloc.0
                _lodOk = true;
                break;
            }
            return list;
        }

        static float LodDistance(object ai, float own)
        {
            var s = _inst; if (s == null || !s._mateFor) return own;
            var c = ai as Component; if (c == null) return own;
            float mate = Vector3.Distance(c.transform.position, s._mate);
            if (mate < own) _lodForMate++;
            return NerVisibility.LodDistance(own, mate, true);
        }

        string Features { get { return "decision " + _decOk + " actors " + _actorsOk + " observerSensors " + _obsOk + " indicator " + _exclOk + " collapse " + (_aiCollapse != null) + " visibility " + _visOk + " lodBoth " + _lodOk + " coroutineGate " + (_startThis != null && _changeThis != null) + " psTransformSites " + _psSites + " delayedAttribution " + _delayOk + " spray " + _sprayOk; } }

        // ---- transpiler: observed AI -> original presentation block only ----
        static bool SkipToPresentation(object ai) { if (!NerWorld.IsObserved(ai)) return false; _skipped++; return true; }
        static bool AfterPresentation(object ai) { return NerWorld.IsObserved(ai); }

        // ---- NPCQA2: original NPC voice on the observing PC ----
        // The voice an NPC speaks when it reacts is played by its decision code on the simulating PC only: HeardSound IL_00c9 /
        // HeardSoundAction IL_00c4 huh_sounds (PlayOneShot), SurpriseMotherfucka IL_00af surprise_sounds, EscapeHomeAndCallCops
        // IL_003f scream_sounds (Play), Update IL_172e spotted_sounds_armed, IL_18c7 caught_sounds_armed, IL_2fe6 wake_scared_sounds.
        // The observer runs only the presentation block of AI.Update (UpdateTranspiler) and refuses those methods, so in alpha.2 the
        // NPCs on the observing PC reacted in silence (part of "lifeless"). The VoiceSource calls of these methods are routed through
        // VoiceOneShot / VoicePlay: the original call runs unchanged, and when the NPC is simulated here and shown on the other PC the
        // exact clip (name hash) goes out as an ordered Voice event; the observer plays that same clip from the same NPC's own arrays
        // on its own VoiceSource. No clip is chosen, timed or invented on the observer.
        static readonly string[] VoiceMethods = { "Update", "HeardSound", "HeardSoundAction", "SurpriseMotherfucka", "EscapeHomeAndCallCops" };
        static readonly string[] VoiceArrays = { "huh_sounds", "surprise_sounds", "scream_sounds", "spotted_sounds_armed", "caught_sounds_armed", "wake_scared_sounds" };
        static MethodInfo _oneShotM, _playM; static FieldInfo _voiceF; static int _voiceSites; static long _voicesSent, _voicesPlayed, _voicesMissing;
        Func<object, AudioClip[]>[] _voiceArr; readonly Dictionary<int, NerEntity> _bySource = new Dictionary<int, NerEntity>();

        void InstallVoice(Type ai)
        {
            _voiceF = AccessTools.Field(ai, "VoiceSource");
            _oneShotM = AccessTools.Method(typeof(AudioSource), "PlayOneShot", new[] { typeof(AudioClip) }); _playM = AccessTools.Method(typeof(AudioSource), "Play", Type.EmptyTypes);
            var list = new List<Func<object, AudioClip[]>>(); foreach (var n in VoiceArrays) { var g = Fast.Getter<AudioClip[]>(ai, n); if (g != null) list.Add(g); }
            _voiceArr = list.ToArray();
            if (_voiceF == null || _oneShotM == null || _playM == null || _voiceArr.Length == 0) { _voiceF = null; return; }   // reported in Stats (voices off)
            var tr = new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "VoiceTranspiler"));
            foreach (var m in VoiceMethods) { var mi = AccessTools.Method(ai, m, m == "HeardSoundAction" ? null : Type.EmptyTypes); if (mi != null) _h.Patch(mi, transpiler: tr); }

        }

        static IEnumerable<CodeInstruction> VoiceTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            var oneShot = AccessTools.Method(typeof(NerResidents), "VoiceOneShot"); var play = AccessTools.Method(typeof(NerResidents), "VoicePlay");
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].opcode != OpCodes.Callvirt || !(list[i].Calls(_oneShotM) || list[i].Calls(_playM))) continue;
                bool voice = false;   // only a VoiceSource call (the AudioSource loaded from AI.VoiceSource within the last 12 instructions)
                for (int k = i - 1; k >= 0 && k >= i - 12; k--) if (list[k].opcode == OpCodes.Ldfld && Equals(list[k].operand, _voiceF)) { voice = true; break; }
                if (!voice) continue;
                list[i].opcode = OpCodes.Call; list[i].operand = list[i].Calls(_oneShotM) ? oneShot : play; _voiceSites++;
            }
            return list;
        }

        static void VoiceOneShot(AudioSource src, AudioClip clip) { src.PlayOneShot(clip); Voice(src, clip, true); }
        static void VoicePlay(AudioSource src) { src.Play(); Voice(src, src != null ? src.clip : null, false); }

        static void Voice(AudioSource src, AudioClip clip, bool oneShot)
        {
            var s = _inst; if (s == null || src == null || clip == null || s.W == null || !s.W.Live) return;
            NerEntity e; if (!s._bySource.TryGetValue(src.GetInstanceID(), out e) || !e.Alive || !e.Local) return;
            s.W.Emit(e, NerEventKind.Voice, (int)NerHash.Of(clip.name), oneShot ? 1f : 0f, e.T.position); _voicesSent++;
        }

        void BindVoice(NerEntity e)
        {
            if (_voiceF == null || e == null || e.Native == null) return;
            try { var src = _voiceF.GetValue(e.Native) as AudioSource; if (src != null) _bySource[src.GetInstanceID()] = e; } catch { }
        }

        public override void OnEvent(NerEntity e, NerEvent ev) { if (ev.Kind == NerEventKind.Voice && _voiceF != null) { try { PlayVoice(e, ev); } catch { _voicesMissing++; } } }

        void PlayVoice(NerEntity e, NerEvent ev)
        {
            if (!e.Observed || _voiceArr == null) return;
            var src = _voiceF.GetValue(e.Native) as AudioSource; if (src == null) return;
            uint h = (uint)ev.Arg; AudioClip clip = null;
            foreach (var g in _voiceArr)
            {
                AudioClip[] arr; try { arr = g(e.Native); } catch { arr = null; } if (arr == null) continue;
                for (int i = 0; i < arr.Length && clip == null; i++) if (arr[i] != null && NerHash.Of(arr[i].name) == h) clip = arr[i];
                if (clip != null) break;
            }
            if (clip == null) { _voicesMissing++; return; }
            if (ev.F > 0.5f) src.PlayOneShot(clip); else { src.clip = clip; src.Play(); }
            _voicesPlayed++;
        }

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
            list.InsertRange(end, new[] { check, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NerResidents), "AfterPresentation")), new CodeInstruction(OpCodes.Brfalse, cont), new CodeInstruction(OpCodes.Ret) });
            list.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NerResidents), "SkipToPresentation")), new CodeInstruction(OpCodes.Brtrue, present) });
            TranspileOk = true;
            return list;
        }

        // Decision entry points: refused on an observed AI (perception / hearing / knockout forwarded to the simulator);
        // on the simulator a local sensor callback is ignored while the NPC is engaged with the remote player.
        static bool DecisionPrefix(object __instance, MethodBase __originalMethod, object[] __args)
        {
            var s = _inst; if (s == null) return true;
            if (NerWorld.IsObserved(__instance))
            {
                _refused++; try { s.Forward(__instance, __originalMethod.Name, __args); } catch { }
                // NPCPAR: Player_In_Hear_Range / Player_Out_Hear_Range only write this PC's player's hearing flag (IL_0000..IL_0017 /
                // IL_0000..IL_0007): they run on the observer too, so a takeover and the contact refresh start from the true state
                return s._parityOk && (__originalMethod.Name == "Player_In_Hear_Range" || __originalMethod.Name == "Player_Out_Hear_Range");
            }
            if (s._actorsOk && s.W.Live && s.W.Role == NerRole.Owner && __originalMethod.Name == "HeardSoundAction") try { s.DisturbTurn(__instance, s.NoiseBy(__instance, __args)); } catch { }   // 0.1.11 C
            return s.SimulatorAllows(__instance, __originalMethod.Name);
        }

        // ---- scan / registry ----
        public override void LeaveRegion()
        {
            _byIid.Clear(); _eng.Clear(); _bySource.Clear(); NpcVis.Reset(); Disturbed.Clear(); NerCaptures.Reset();
        }

        public override void Scan(int region, double now)
        {
            var census = WorldCensus.Instance; if (census == null) return;
            foreach (var ns in new[] { IdentityNamespace.MainScene, region })
            {
                census.NpcsOf(ns, _census);
                foreach (var kv in _census)
                {
                    var c = kv.Value; if (c == null) continue;
                    NerEntity e; int iid = c.GetInstanceID();
                    if (_byIid.TryGetValue(iid, out e) && e.Alive) continue;
                    bool dog; try { dog = _isDog(c); } catch { dog = false; }
                    e = W.Register(this, dog ? NerKind.Dog : NerKind.Resident, kv.Key, c);
                    if (e == null) continue;
                    if (e.Ext == null) e.Ext = MakeX(c, dog);
                    _byIid[iid] = e; _registered++; BindVoice(e);   // NPCQA2
                }
            }
        }

        X MakeX(Component c, bool dog)
        {
            var x = new X { Anim = _anim(c), Agent = _agent(c) as Behaviour, Dog = dog };
            CaptureBase(x, c);   // NPCQA2
            var st = new List<AnimationState>(); if (x.Anim != null) foreach (AnimationState s in x.Anim) st.Add(s);
            x.St = st.ToArray(); x.Names = new string[x.St.Length]; x.Hashes = new uint[x.St.Length];
            for (int i = 0; i < x.St.Length; i++) { x.Names[i] = x.St[i] != null ? x.St[i].name : null; x.Hashes[i] = NerHash.Of(x.Names[i]); }
            return x;
        }

        static X Xof(NerEntity e) { return e.Ext as X; }

        // ---- simulator ----
        public override bool Read(NerEntity e, out NerState s)
        {
            s = default(NerState);
            var o = e.Native; var x = Xof(e); if (x == null) return false;
            var p = e.T.position;
            ushort f = 0;
            if (e.Go.activeInHierarchy) f |= NerFlags.Active;
            if (_asleep(o)) f |= NerFlags.Knocked;
            bool esc = _esc(o), sees = _sees(o), call = _calling(o), chk = _check(o);
            if (esc) f |= NerResidentBits.EscapeHome; if (sees) f |= NerResidentBits.SeesPlayer; if (call) f |= NerResidentBits.CallingCops;
            if (_sitting(o)) f |= NerResidentBits.Sitting; if (chk) f |= NerResidentBits.CheckItOut; if (x.Dog) f |= NerResidentBits.Dog;
            if (_outDisabled != null && _outDisabled(o)) f |= NerResidentBits.OutDisabled;
            if (_armedWeapon != null) { var aw = _armedWeapon(o); if (aw != null && aw.activeSelf) f |= NerResidentBits.Armed; }
            if (esc || sees || call) f |= NerFlags.Alert;
            uint clip = 0; float best = 0f, nt = 0f;
            for (int i = 0; i < x.St.Length; i++) { var st = x.St[i]; if (st == null || !st.enabled) continue; if (st.weight > best) { best = st.weight; clip = x.Hashes[i]; nt = st.normalizedTime; } }
            Eng g; byte engaged = _eng.TryGetValue(e.Iid, out g) ? g.Actor : (byte)0;
            s = new NerState { Kind = e.Kind, Id = NerKinds.IdOf(e.Key), Flags = (ushort)(f | (x.Agent == null ? 0 : NerTransfer.Navigation(x.Agent.enabled))), X = p.x, Y = p.y, Z = p.z, Yaw = NerInterp.PackYaw(e.T.eulerAngles.y), Clip = clip, ClipTime = NerConvert.ClipTime(nt), Peace = NerConvert.Peace(_peace(o)), Engaged = engaged };
            return true;
        }

        public override NerDecision Decision(NerEntity e)
        {
            if (!_decOk) return default(NerDecision);
            var o = e.Native; ushort b = 0;
            if (_sleeping(o)) b |= NerDecisionBits.Sleeping; if (_isSitting(o)) b |= NerDecisionBits.IsSitting; if (_sitting(o)) b |= NerDecisionBits.Sitting;
            if (_outHouse(o)) b |= NerDecisionBits.OutOfHouse; if (_outDisabled(o)) b |= NerDecisionBits.OutDisabled; if (_explore(o)) b |= NerDecisionBits.ExploreHome;
            if (_asleep(o)) b |= NerDecisionBits.FeelAsleep; if (_esc(o)) b |= NerDecisionBits.EscapeHome; if (_check(o)) b |= NerDecisionBits.CheckItOut;
            if (_sees(o)) b |= NerDecisionBits.SeesPlayer; if (_located(o)) b |= NerDecisionBits.PlayerLocated; if (_calling(o)) b |= NerDecisionBits.CallingCops;
            return new NerDecision { Hour = (short)Mathf.Clamp(_hourBhv(o), -1, 48), Bits = b, Timer = NerConvert.Finite(_sleepTimer(o), -1f, 100000f), Value = NerConvert.Finite(_peace(o), 0f, 1000f) };
        }

        public override void SetObserved(NerEntity e, bool observed)
        {
            var x = Xof(e); if (x == null) { e.Ext = x = MakeX(e.Native, e.Kind == NerKind.Dog); }
            if (observed)
            {
                if (x.Agent != null) { x.AgentWas = x.Agent.enabled; x.Agent.enabled = false; }
                x.Clip = 0; x.IndicatorKey = 0; x.VisKey = -1; x.LodT = 0f; x.RegateLogged = false;
                // NPCPAR: the new simulator learns this player's contacts that produce no new sensor edge (own sight from the record)
                Eng og; if (_eng.TryGetValue(e.Iid, out og) && og.T.InSight(W.Me)) x.Open |= NerContactRefresh.Sight;
                x.GateSent = 0; x.AnnounceAt = Time.realtimeSinceStartup + NerContactRefresh.Delay;
                return;
            }
            x.VisKey = -1;
            if (x.Agent == null) return;
            x.Agent.enabled = NerTransfer.Restore(e.HasState ? e.Rx.Flags : (ushort)0, x.AgentWas || x.Agent.enabled);
            // 0.1.11 E: an agent the previous simulator had off for a reason that does not exist here restarts through the original LOD exit
            if (_visOk && _decOk && e.HasState && ResidentResume.HandToLod(x.Agent.enabled, _lodOff(e.Native), _sleeping(e.Native), _isSitting(e.Native) || _sitting(e.Native), _outDisabled(e.Native) || _outHouse(e.Native), _asleep(e.Native)))
            { _setLodOff(e.Native, true); x.LodOff = true; _lodHandovers++; }
            try
            {
                if (_teleport == null) _teleport = AccessTools.Method(x.Agent.GetType(), "Teleport", new[] { typeof(Vector3), typeof(bool) });
                if (_teleport != null && x.Agent.enabled) _teleport.Invoke(x.Agent, new object[] { e.T.position, true });   // original A* RichAI.Teleport: path restarts where the NPC stands
            }
            catch { }
            var st = x.Collapse != null && x.Anim != null && x.Collapse.Length > 0 ? x.Anim[x.Collapse] : null; if (st != null) st.speed = 1f;
        }

        public override void TakeOver(NerEntity e, NerRecord rec)
        {
            var o = e.Native; var s = rec.State; var d = rec.Decision;
            try
            {
                e.T.position = new Vector3(s.X, s.Y, s.Z); e.T.rotation = Quaternion.Euler(0f, NerInterp.UnpackYaw(s.Yaw), 0f);
                if (_decOk && (d.Bits != 0 || d.Hour != 0 || d.Timer != 0f))
                {
                    _setHour(o, d.Hour); _setSleeping(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.Sleeping)); _setIsSitting(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.IsSitting)); _setSitting(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.Sitting));
                    _setOutHouse(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.OutOfHouse)); _setOutDisabled(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.OutDisabled)); _setExplore(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.ExploreHome));
                    _setLocated(o, NerDecisionBits.Has(d.Bits, NerDecisionBits.PlayerLocated)); _setSleepTimer(o, d.Timer);
                }
                // current flags from the newest state (newer than the decision record of the last baseline)
                _setEsc(o, s.Has(NerResidentBits.EscapeHome)); _setSees(o, s.Has(NerResidentBits.SeesPlayer)); _setCalling(o, s.Has(NerResidentBits.CallingCops));
                _setAsleep(o, s.Has(NerFlags.Knocked)); _setCheck(o, s.Has(NerResidentBits.CheckItOut)); _setPeace(o, s.Peace);
                bool active = s.Has(NerFlags.Active); if (e.Go.activeSelf != active && (active || e.Go.activeInHierarchy)) e.Go.SetActive(active);
                // the engagement continues on this PC (0.37.6 A2: it was cleared here and the call went to the wrong player)
                // W11.2: the previous simulator's selected target continues (remembered sight contact; new contacts arrive as actions)
                _eng.Remove(e.Iid);
                if (s.Engaged != 0) { var g = new Eng { E = e }; double now = Now; g.T.Seen(s.Engaged, false, now); g.T.Lost(s.Engaged, now); g.T.Force(s.Engaged, now); _eng[e.Iid] = g; _engaged++; }
                _takeovers++;
            }
            catch (Exception ex) { _takeoverFailed++; W.Log.Warn("NER resident takeover of " + e + " incomplete (" + ex.Message + ")"); }
        }

        // ---- observer ----
        public override void Apply(NerEntity e, NerState s, NerDecision d, bool first)
        {
            var o = e.Native; var x = Xof(e); if (x == null) return;
            _setEsc(o, s.Has(NerResidentBits.EscapeHome)); _setSees(o, s.Has(NerResidentBits.SeesPlayer)); _setCalling(o, s.Has(NerResidentBits.CallingCops));
            _setAsleep(o, s.Has(NerFlags.Knocked)); _setCheck(o, s.Has(NerResidentBits.CheckItOut)); _setPeace(o, s.Peace);
            if (first) x.DecBits = d.Bits;
            if (_visOk) { bool od = s.Has(NerResidentBits.OutDisabled); if (_outDisabled(o) != od) _setOutDisabled(o, od); }   // presentation block IL_20c9 reads it
            if (_armedWeapon != null) { var aw = _armedWeapon(o); bool armed = s.Has(NerResidentBits.Armed); if (aw != null && aw.activeSelf != armed) { aw.SetActive(armed); _armedShown++; } }   // W11.4: original bat in hand on the copy
            bool active = s.Has(NerFlags.Active);
            if (e.Go.activeSelf != active && (active || e.Go.activeInHierarchy)) e.Go.SetActive(active);
            if (first) { e.T.position = new Vector3(s.X, s.Y, s.Z); e.T.rotation = Quaternion.Euler(0f, NerInterp.UnpackYaw(s.Yaw), 0f); _snaps++; Crossfade(x, s.Clip, s.ClipTime, true); }
        }

        void Crossfade(X x, uint clip, ushort time, bool snap)
        {
            if ((!snap && clip == x.Clip) || x.Anim == null || clip == 0) return;
            for (int i = 0; i < x.Hashes.Length; i++)
                if (x.Hashes[i] == clip)
                {
                    if (snap) { x.Anim.Play(x.Names[i]); var st = x.St[i]; if (st != null) st.normalizedTime = NerConvert.ClipTime(time) % 1f; }
                    else
                    {
                        x.Anim.CrossFade(x.Names[i], 0.2f);
                        if (x.St[i] != null) x.St[i].normalizedTime = NerConvert.ClipTime(time) % 1f;
                    }
                    _crossfades++; break;
                }
            x.Clip = clip;
        }

        public override void Frame(double now, float dt)
        {
            _pulseOn = false; _gmObj = null;
            var gm = W.World.GameManagerObject; var ps = gm != null && _gmPS != null ? _gmPS(gm) as Component : null;
            if (ps != null && _obsOk) { _me = ps.transform.position; _detect = _psDetect(ps); _pulseOn = !DeathSync.LocalDown; }
            if (ps != null && _exclOk) _gmObj = _psGm(ps);
            _psObj = ps; _closeUp = ps != null && _visOk && _psCloseUp(ps);
            if (ps != null && !_obsOk) _me = ps.transform.position;
            // R2: while this PC simulates the region for both players, the LOD distance also covers the teammate
            _mateFor = false;
            if (W.Role == NerRole.Owner && W.TeammateHere) { var av = W.Players.AvatarTransform; if (av != null) { _mate = av.position; _mateFor = true; } }
            if (W.Role == NerRole.Owner && _eng.Count > 0) TargetPoll(now);
            ParityFrame(now, ps);   // NPCPAR
        }
        object _psObj; bool _closeUp;

        // R1: an observed AI never navigates (any original writer of agent.enabled is undone at once, counted) and shows the original
        // visibility of THIS PC: LOD IL_0e81..IL_0fda against this PC's player (1 s cadence, flags from the simulator's state), at work
        // IL_3641..IL_37ca / IL_23db..IL_24ba from the simulator's outOfHouseAndDisabled. Written on change only.
        void Visibility(NerEntity e, X x, float dt)
        {
            var o = e.Native;
            if (x.Agent != null && x.Agent.enabled)
            {
                x.Agent.enabled = false; _regates++;
                if (!x.RegateLogged) { x.RegateLogged = true; if (_regates <= 10) W.Log.Info("NER resident " + e + ": RichAI agent re-enabled by original code while observed - disabled again (navigation is the simulator's)"); }
            }
            if (!_visOk || _psObj == null) return;
            bool outDis = e.Rx.Has(NerResidentBits.OutDisabled);
            x.LodT += dt;
            if (x.LodT > NerVisibility.LodSeconds || x.VisKey < 0)
            {
                x.LodT = 0f; _lodEvals++;
                float dist = Vector3.Distance(e.T.position, _me);
                bool lod = NerVisibility.LodDisabled(dist, _disableDist(o), _closeUp, _surprise(o), e.Rx.Has(NerResidentBits.EscapeHome), e.Rx.Has(NerFlags.Knocked), _waking(o), e.Rx.Has(NerResidentBits.CheckItOut));
                x.LodOff = lod; if (_lodOff(o) != lod) _setLodOff(o, lod);
            }
            bool rend = NerVisibility.RenderersOn(x.LodOff, outDis), col = NerVisibility.ColliderOn(outDis);
            int key = (rend ? 1 : 0) | (col ? 2 : 0);
            if (key == x.VisKey) return;
            var all = _allRend(o); if (all == null) return;   // Startt (IL_0054..IL_009a) has not collected them yet
            x.VisKey = key; _visWrites++;
            foreach (var r in all) if (r != null && r.enabled != rend) r.enabled = rend;
            var ex = _extraRend(o); if (ex != null) foreach (var r in ex) if (r != null && r.enabled != rend) r.enabled = rend;
            if (!x.CapsuleLooked) { x.CapsuleLooked = true; x.Capsule = e.Go.GetComponent<CapsuleCollider>(); }
            if (x.Capsule != null && x.Capsule.enabled != col) x.Capsule.enabled = col;
            string tag = col ? "NPC" : "Untagged"; if (!e.T.CompareTag(tag)) e.T.tag = tag;
        }

        // Renderers the original rule wants on this PC (self-test).
        internal bool ExpectedVisible(NerEntity e)
        {
            var x = Xof(e); if (x == null || !e.Observed || !_visOk) return true;
            return NerVisibility.RenderersOn(x.LodOff, e.Rx.Has(NerResidentBits.OutDisabled));
        }

        public override void Present(NerEntity e, Vector3 pos, float yawDeg, float dt)
        {
            var x = Xof(e); if (x == null) return;
            var t = e.T; var o = e.Native;
            if (e.Go.activeInHierarchy)
            {
                t.position = pos;
                t.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            }
            Crossfade(x, e.Rx.Clip, e.Rx.ClipTime, false);
            if (e.Go.activeInHierarchy) Visibility(e, x, dt);
            Knockdown(e, x);
            if (_exclOk && _gmObj != null) Indicator(e, x);
            if (_pulseOn && e.Kind == NerKind.Resident && e.Go.activeInHierarchy)
            {
                try
                {
                    if (NerPerception.PulseRay(Vector3.Distance(t.position, _me), _detect, ref x.RayT, dt)) { var s = _aiRaySensor(o); if (s != null) { _pulse(s); _pulsesRay++; } }
                    if (NerPerception.PulseHearing(_aiPossRange(o), ref x.HearT, dt)) { var s = _aiHearSensor(o); if (s != null) { _pulse(s); _pulsesHear++; } }
                }
                catch (Exception ex) { if (_pulseFailed++ < 3) W.Log.Warn("NER observer sensor pulse failed on '" + o.name + "': " + ex.Message); }
                ObserverSight(e, x, o, dt);   // NPCVIS: the original aim of the ray at this PC's player (IL_0fe3..IL_1391)
            }
            if (_pulseOn && e.Go.activeInHierarchy) ObserverParity(e, x, o, Now);   // NPCPAR: live gates, contact refresh
        }

        // R6: original IL_2f40..IL_2f8f on this PC's own clip state.
        void Knockdown(NerEntity e, X x)
        {
            if (_aiCollapse == null || x.Anim == null || !e.Rx.Has(NerFlags.Knocked)) return;
            if (x.Collapse == null) { try { x.Collapse = _aiCollapse(e.Native) ?? ""; } catch { x.Collapse = ""; } }
            if (x.Collapse.Length == 0) return;
            var st = x.Anim[x.Collapse]; if (st == null || !st.enabled) return;
            float sp = NerPresentation.CollapseSpeed(st.normalizedTime);
            if (st.speed != sp) { st.speed = sp; if (sp == 0f) _knockFrozen++; }
        }

        // R5a: original icon + colour from the state (written only on change).
        void Indicator(NerEntity e, X x)
        {
            var o = e.Native; bool spotted;
            try { spotted = _aiSpotted(o); } catch { return; }
            bool outDis = e.Rx.Has(NerResidentBits.OutDisabled) || NerDecisionBits.Has(x.DecBits, NerDecisionBits.OutDisabled) && !_visOk;   // W11.1: streamed, not the 15 s baseline
            int key = NerPresentation.IndicatorKey(e.Rx.Peace, e.Rx.Flags, spotted, outDis);
            if (key == x.IndicatorKey) return;
            x.IndicatorKey = key;
            var sr = _aiExcl(o) as SpriteRenderer; var mini = _aiMini(o);
            byte a = (byte)_aiRgbA(o);
            var ind = NerPresentation.Indicator(e.Rx.Peace, e.Rx.Has(NerResidentBits.EscapeHome), e.Rx.Has(NerResidentBits.SeesPlayer), e.Rx.Has(NerResidentBits.CheckItOut), spotted, outDis);
            if (sr != null)
            {
                var icon = (ind.Alert ? _gmExIcon(_gmObj) : _gmExQuestion(_gmObj)) as Sprite; if (icon != null && sr.sprite != icon) sr.sprite = icon;
                sr.enabled = ind.SpriteOn;
                if (ind.Colored) sr.color = new Color32(204, ind.Green, 0, a);
            }
            if (mini != null) _miniColor.SetValue(mini, (Color)(ind.Colored ? new Color32(204, ind.Green, 0, a) : new Color32(255, 255, 255, a)));
            _exclWrites++;
        }

        // An original decision entry point of an observed AI ran here: the simulator runs it (perception with this PC's gates).
        void Forward(object ai, string method, object[] args)
        {
            var kind = NerPerception.ActionOf(method);
            var c = ai as Component; if (kind == null || c == null || !_actorsOk) return;
            NerEntity e; if (!_byIid.TryGetValue(c.GetInstanceID(), out e) || !e.HasState) { if (_fwdDropped++ < 5 || _fwdDropped % 100 == 0) W.Log.Info("NPCDIAG observer perception " + kind.Value + " of this PC's player on '" + c.name + "' not forwarded: " + (e == null ? "native not registered" : "no state from the simulator yet") + " (#" + _fwdDropped + ")"); return; }
            double now = Now; long key = ((long)e.Iid << 8) | (byte)kind.Value; double at;
            if (NerAction.Perception(kind.Value) && _evAt.TryGetValue(key, out at) && now - at < 0.25) return;   // sensor repeats
            if (_evAt.Count > 256) _evAt.Clear(); _evAt[key] = now;
            Vector3 p = Vector3.zero; float f = 0f; byte flags = 0;
            if (kind == NerActionKind.Heard && args != null && args.Length == 3) { p = (Vector3)args[0]; flags = (byte)((bool)args[1] ? 1 : 0); f = (float)args[2]; }
            else if (kind == NerActionKind.Knockout && args != null && args.Length == 2) { f = (float)args[0]; flags = (byte)((bool)args[1] ? 1 : 0); }
            else
            {
                var gm = W.World.GameManagerObject; var ps = gm != null ? _gmPS(gm) as Component : null;
                if (ps != null) p = ps.transform.position;
                if (_obsOk) { try { flags = NerPerception.Pack(_aiPoss(ai), _aiPossRange(ai), ps != null && _psInvis(ps)); } catch { flags = 0; } }
                flags |= NerContext.LocalPsPossession(ps);   // NPCQA2: this player's own possession triggers (AI.Update IL_0938 / IL_221b)
            }
            int arg = kind == NerActionKind.Seen ? SeenArg(ai) : 0;   // NPCVIS: this PC's original playerAbove / playerBelow (Player_Is_Seen IL_0047..IL_0055)
            W.SendAction(e, kind.Value, arg, f, p, flags); _actionsSent++;
            var fx = Xof(e); if (fx != null) fx.Open = NerContactRefresh.Track(fx.Open, kind.Value);   // NPCPAR
            if (kind == NerActionKind.Seen || kind == NerActionKind.InHear)   // NPCVIS timeline: first contacts this observing PC reported
            {
                byte me = W.Me; ushort life = WantedGate.Life(me);
                NpcVis.Mark(e.Key, c.name, me, life, kind == NerActionKind.Seen ? NerVisStage.Sight : NerVisStage.Hear, "observer sensor, forwarded to the simulating PC" + (kind == NerActionKind.Seen ? (NerPerception.Has(flags, NerPerception.OnPossession) || NerPerception.Has(flags, NerPerception.InPossessionRange) ? " (in / at a possession)" : "") + (NerSight.Above(arg) ? " above" : "") + (NerSight.Below(arg) ? " below" : "") : ""));
            }
        }

        // Simulator: a local sensor callback of THIS PC's player (W11.2 T1). The stimulus is always recorded for this PC's player;
        // the original callback runs when this player is (or becomes) the NPC's selected target. While the NPC reacts to the remote
        // player the callback is recorded only - when this player becomes the target later its contact is re-applied (Retrigger).
        bool SimulatorAllows(object ai, string method)
        {
            if (_applying || !W.Live || W.Role != NerRole.Owner || !_actorsOk) return true;
            var k = NerPerception.ActionOf(method); if (k == null || k.Value == NerActionKind.Escape) return true;
            var u = ai as Component; if (u == null) return true;
            Eng g; int iid = u.GetInstanceID(); double now = Now;
            if (!_eng.TryGetValue(iid, out g))
            {
                if (k.Value != NerActionKind.Seen && k.Value != NerActionKind.InHear && k.Value != NerActionKind.Knockout) return true;
                NerEntity e; if (!_byIid.TryGetValue(iid, out e)) return true;
                g = new Eng { E = e }; _eng[iid] = g;
            }
            byte me = W.Me;
            if (NerContext.Depth > 0 && NerContext.Actor != me && NerAction.Perception(k.Value))
            {
                // NPCQA2: AI.Update pulses its ray / hearing sensors (IL_01fb / IL_00c8) while it runs in the REMOTE player's context,
                // so a contact of THIS PC's player fires with the remote player's possession / invisibility inputs swapped in. alpha.2
                // recorded it with those inputs (P1 offence "seen in or at a possession" judged on P2's triggers) and ran the original
                // callback inside the wrong context. Now: record with this player's true inputs, never run it here; the selection is
                // re-run after the context exit and a switch to this player re-applies the contact in the original context (Retrigger).
                Record(g, me, k.Value, TruePerception(ai), now);
                g.Resel = true; _ctxDeferred++;
                // NPCPAR: the hearing flag of THIS PC's player is saved while the remote player's is swapped in: the callback writes the saved slot
                if (_hearSwapped && ReferenceEquals(ai, _ctxNpc) && (k.Value == NerActionKind.InHear || k.Value == NerActionKind.OutHear))
                { try { _savHear = k.Value == NerActionKind.InHear && NerParity.HearFlag(true, _asleep(ai)); } catch { } }
                return false;
            }
            Record(g, me, k.Value, LocalPerception(ai), now);
            if (!NerAction.Perception(k.Value)) return true;   // knockout / heard sound: the original runs (this PC's player caused it)
            if (g.Actor != 0 && Busy(g.E.Native)) WantedGate.Busy(g.E.Native, g.Actor);   // W11.3 (G3)
            byte prev = g.Actor, sel = Select(g, now);
            if (sel != prev) Switched(g, prev, sel, "own sensor " + k.Value, false);
            if (sel == me || sel == 0) return true;
            if (_parityOk && (k.Value == NerActionKind.InHear || k.Value == NerActionKind.OutHear)) return true;   // NPCPAR: only this player's own hearing flag
            _localIgnored++;   // recorded; the NPC keeps reacting to the selected (remote) player
            return false;
        }

        static bool Illegal(byte flags) { return NerPerception.Has(flags, NerPerception.OnPossession) || NerPerception.Has(flags, NerPerception.InPossessionRange); }

        // NPCQA2: this PC's player's perception inputs while a remote context is active (the saved originals of the context NPC)
        byte TruePerception(object ai)
        {
            if (!_obsOk) return 0;
            try
            {
                var ps = _psObj; bool ctxNpc = _ctxPerc && ai == _ctxNpc;
                bool poss = ctxNpc ? _savPoss : _aiPoss(ai), range = ctxNpc ? _savPossRange : _aiPossRange(ai), invis = _ctxPerc ? _savInvis : ps != null && _psInvis(ps);
                return (byte)(NerPerception.Pack(poss, range, invis) | NerContext.LocalPsPossession(ps));
            }
            catch { return 0; }
        }

        // NPCQA2: scene values of the alarm memory (prefab / scene serialized, else the AI constructor's), captured while calm
        void CaptureBase(X x, Component c)
        {
            if (_disturb == null) return;
            try
            {
                bool calm = !_esc(c) && !_sees(c) && !_calling(c) && !_check(c);
                x.BaseOk = calm; x.BasePeace = _peace(c); x.BaseDisturb = _disturb(c);
            }
            catch { x.BaseOk = false; }
        }

        // NPCQA2: a player's life ended (own: NerEncounters.LifeEnded at GotCaught; teammate: its encounter message with the next
        // life). On THIS PC only the NPCs it simulates: a single-player arrest reloads the scene, here the NPC object survives the
        // in-place respawn, so the memory the ended encounter produced is restored to the scene values (EncounterLifeEnd): the
        // alarm stays bound to the ended life (its calls stay stale - never relabelled), an NPC still running to its escape point
        // gets calledCops (original return path IL_3174 / IL_31b4, as PursuitGuard.Arm), peace_amount / peaceBelow70SecondsTime /
        // maxTimesDisturb back to the scene values, the ended player's contact is forgotten.
        internal static void PlayerLifeEnded(byte player, ushort ended) { var s = _inst; if (s == null || s.W == null) return; try { s.OnPlayerLifeEnded(player, ended); } catch (Exception ex) { s.W.Log.Warn("NPCACTOR life-end reset failed (" + ex.Message + ")"); } }

        internal void OnPlayerLifeEnded(byte player, ushort ended)
        {
            if (W0Warn != null) { W.Log.Warn("NPCACTOR " + W0Warn); W0Warn = null; }
            if (player == 0 || ended == 0 || _disturb == null || player >= NerTargets.Slots) return;
            int reset = 0, bound = 0, escaping = 0; double now = Now;
            foreach (var g in _eng.Values)
            {
                var e = g.E; if (e == null || !e.Alive || !e.Local || e.Native == null) continue;
                var o = e.Native; bool busy; try { busy = Busy(o); } catch { busy = false; }
                if (!EncounterLifeEnd.Bound(WantedGate.EncounterOf(o), player, ended, g.Actor, busy, g.ContactLife[player])) continue;
                try
                {
                    if (busy) { WantedGate.ArmEnded(o, player, ended); bound++; }
                    if (_esc(o) && !_calledCops(o)) { _setCalledCops(o, true); escaping++; }
                    var x = Xof(e);
                    _setPeace(o, EncounterLifeEnd.Peace(x != null && x.BaseOk, x != null ? x.BasePeace : 0f));
                    _setBelow70(o, 0f);
                    _setDisturb(o, EncounterLifeEnd.MaxDisturb(x != null && x.BaseOk, x != null ? x.BaseDisturb : -1));
                    g.ContactLife[player] = 0;
                    byte prev = g.Actor; ForgetPlayer(g, player);
                    if (prev == player) { byte sel = Select(g, now); if (sel != prev) Switched(g, prev, sel, "life " + ended + " of P" + player + " ended", false); }
                    reset++; _lifeEndResets++;
                }
                catch (Exception ex) { W.Log.Warn("NPCACTOR life-end reset of '" + o.name + "' failed (" + ex.Message + ")"); }
            }
            // NPCPAR: every contact of the ended life is stale (the player was caught and respawns in place); valid contacts of the new
            // life arrive as fresh perception (the observer's contact refresh after its respawn). Alarm memory above: bound NPCs only.
            int forgotten = 0;
            if (_parityOk)
                foreach (var g in _eng.Values)
                {
                    if (g.E == null || !g.E.Alive || !g.E.Local || (g.T.Threat(player, now) == NerThreat.None && !g.HearField[player])) continue;
                    byte was = g.Actor; ForgetPlayer(g, player); forgotten++;
                    if (was == player) { byte sel = Select(g, now); if (sel != was) Switched(g, was, sel, "life " + ended + " of P" + player + " ended", false); }
                }
            W.Log.Info("NPCACTOR life " + ended + " of P" + player + " ended (" + forgotten + " further contact(s) of that life forgotten): " + reset + " simulated NPC(s) back to their scene alarm memory (" + bound + " alarms stay bound to the ended life, " + escaping + " escaping NPC(s) return home without calling)");
        }

        // NPCQA2: after the remote context of an NPC ended, a contact of this PC's player recorded inside it takes part in the
        // ordinary selection (same stable rule as SimulatorAllows); a switch to this player re-applies its contact (Retrigger).
        void Reselect(Eng g)
        {
            g.Resel = false;
            if (g.E == null || !g.E.Alive || !g.E.Local) return;
            double now = Now; byte prev = g.Actor, sel = Select(g, now);
            if (sel != prev) Switched(g, prev, sel, "own sensor (after remote context)", true);
        }

        byte LocalPerception(object ai)
        {
            if (!_obsOk) return 0;
            try { var ps = _psObj; return (byte)(NerPerception.Pack(_aiPoss(ai), _aiPossRange(ai), ps != null && _psInvis(ps)) | NerContext.LocalPsPossession(ps)); } catch { return 0; }
        }

        void Record(Eng g, byte p, NerActionKind k, byte flags, double now)
        {
            if (p > 0 && p < NerTargets.Slots && k != NerActionKind.Lost && k != NerActionKind.OutHear) g.ContactLife[p] = WantedGate.Life(p);   // NPCQA2
            switch (k)
            {
                case NerActionKind.Seen: g.T.Seen(p, Illegal(flags), now); g.Perc[p] = flags; if (Illegal(flags)) WantedGate.Offence(g.E.Native, p, "seen in or at a possession"); break;
                case NerActionKind.Lost: g.T.Lost(p, now); break;
                case NerActionKind.InHear: g.T.InHear(p); g.Perc[p] = flags; break;
                case NerActionKind.OutHear: g.T.OutHear(p); break;
                case NerActionKind.Knockout: g.T.Attacked(p, now); WantedGate.Offence(g.E.Native, p, "knockout"); break;
            }
            // NPCVIS timeline on the simulating PC (first hearing / sight / illegal recognition of that player life)
            if (k == NerActionKind.Seen || k == NerActionKind.InHear)
            {
                string src = p == W.Me ? "own sensor" : "P" + p + "'s PC";
                ushort life = WantedGate.Life(p); string nm = g.E.Native != null ? g.E.Native.name : "?";
                NpcVis.Mark(g.E.Key, nm, p, life, k == NerActionKind.Seen ? NerVisStage.Sight : NerVisStage.Hear, src);
                if (k == NerActionKind.Seen && Illegal(flags)) NpcVis.Mark(g.E.Key, nm, p, life, NerVisStage.Illegal, src + ", seen in or at a possession");
            }
        }

        // availability / distance of both players (cached per poll) -> the arbiter
        byte Select(Eng g, double now)
        {
            if (now - _playersAt > TargetPollSeconds || now < _playersAt) Players();
            var pos = g.E.T.position; byte me = W.Me, other = W.Other;
            g.T.SetAvailable(me, _ownOk); if (_ownOk) g.T.SetDistance(me, Vector3.Distance(pos, _ownPos));
            if (other != me) { g.T.SetAvailable(other, _mateOk); if (_mateOk) g.T.SetDistance(other, Vector3.Distance(pos, _matePos)); }
            bool busy; try { busy = Busy(g.E.Native); } catch { busy = false; }
            return g.T.Select(now, busy);
        }

        double _playersAt = -1;
        void Players()
        {
            _playersAt = Now; var ps = _psObj as Component;
            _ownOk = ps != null && !DeathSync.LocalDown; if (ps != null) _ownPos = ps.transform.position;
            var tv = W.Players.Teammate(); var av = W.Players.AvatarTransform;
            _mateOk = tv.Connected && tv.HasData && !tv.Down && av != null && W.TeammateHere; if (_mateOk) _matePos = av.position;
            // NPCFIX diagnostics: the teammate's availability as an NPC target, logged on change only
            byte why = _mateOk ? (byte)0 : !tv.Connected ? (byte)1 : !tv.HasData ? (byte)2 : tv.Down ? (byte)3 : av == null ? (byte)4 : (byte)5;
            if (why != _mateWhy)
            {
                _mateWhy = why; _mateChanges++;
                if (_mateChanges <= 40 || _mateChanges % 100 == 0)
                    W.Log.Info("NPCDIAG P" + W.Other + " as resident target on this simulating PC: " + (why == 0 ? "available" : "unavailable (" + MateWhy(why) + ")") + " (#" + _mateChanges + ")");
            }
        }
        byte _mateWhy = 255; long _mateChanges, _ctxDenied, _fwdDropped;
        static string MateWhy(byte w) { switch (w) { case 1: return "not connected"; case 2: return "no snapshot"; case 3: return "down"; case 4: return "no avatar"; case 5: return "not in this region (host membership)"; default: return "-"; } }

        // The selected target changed. A target that became unavailable (left / down / disconnected) while the NPC saw it ends like
        // the original Player_Lost; the new target's open contact is re-applied with the original callback in its context.
        void Switched(Eng g, byte prev, byte sel, string why, bool retrigger)
        {
            double now = Now; byte me = W.Me; var o = g.E.Native;
            if (prev != 0 && prev != me && !g.T.Available(prev)) LostGone(g, prev);
            if (prev != 0 && sel != 0) _switches++; else if (prev == 0) _engaged++;
            if (prev != me || sel != me)
                W.Log.Info("NPCACTOR '" + o.name + "' target " + (prev == 0 ? "-" : "P" + prev) + " -> " + (sel == 0 ? "-" : "P" + sel) + " (" + why + "; threat "
                    + (prev == 0 ? "-" : g.T.Threat(prev, now).ToString()) + " / " + (sel == 0 ? "-" : g.T.Threat(sel, now).ToString()) + ")");
            if (sel != 0) NpcVis.Mark(g.E.Key, o != null ? o.name : "?", sel, WantedGate.Life(sel), NerVisStage.Target, "target " + (prev == 0 ? "-" : "P" + prev) + " -> P" + sel + " (" + why + ", threat " + g.T.Threat(sel, now) + ")");   // NPCVIS
            if (sel != 0) try { DisturbTurn(o, sel); } catch { }   // 0.1.11 C: disturbance memory per player and life
            if (retrigger && sel != 0) Retrigger(g, sel);
        }

        void Retrigger(Eng g, byte p)
        {
            Action<object> call = g.T.InSight(p) ? _seenCall : (g.T.Threat(p, Now) == NerThreat.InHear ? _inHearCall : null);
            if (call == null) return;   // remembered / attack-only contact: the NPC continues its original state against the new target
            if (!EnterContext(g.E, g, p)) return;
            bool ctx = p != W.Me;
            _applying = true;
            try { call(g.E.Native); _retriggers++; }
            catch (Exception ex) { W.Log.Warn("NPCACTOR re-apply of P" + p + " contact failed (" + ex.Message + ")"); }
            finally { _applying = false; if (ctx) ExitContext(g.E); }
        }

        void LostGone(Eng g, byte p)
        {
            var o = g.E.Native; bool sees; try { sees = _sees(o); } catch { sees = false; }
            ForgetPlayer(g, p);
            if (!sees) return;
            _lostGone++;
            if (W.Players.AvatarTransform != null && EnterContext(g.E, g, p))
            {
                _applying = true;
                try { _lostCall(o); } catch { } finally { _applying = false; ExitContext(g.E); }
            }
            else _setSees(o, false);   // no avatar to run the original Player_Lost against: the sight contact ends
        }

        // ---- simulator: actions of the other player ----
        public override void OnAction(NerEntity e, NerAction a)
        {
            if (!_actorsOk) return;
            var o = e.Native;
            double now = Now;
            if (NerAction.Perception(a.Kind))
            {
                // W11.2 (T1): the sender's stimulus is recorded independently of the current target (0.38.1: ignored while engaged
                // with the other player or while the NPC was busy, D3); the original callback runs when the sender is the target
                Eng g;
                if (!_eng.TryGetValue(e.Iid, out g))
                {
                    if (a.Kind != NerActionKind.Seen && a.Kind != NerActionKind.InHear) { _actionsIgnored++; return; }
                    g = new Eng { E = e }; _eng[e.Iid] = g;
                }
                if (a.Kind == NerActionKind.Seen && NerSight.Known(a.Arg) && a.Sender > 0 && a.Sender < NerTargets.Slots && a.Sender != W.Me) { g.Vert[a.Sender] = (byte)a.Arg; _seenVert++; }   // NPCVIS
                Record(g, a.Sender, a.Kind, a.Flags, now);
                if (g.Actor != 0 && Busy(g.E.Native)) WantedGate.Busy(g.E.Native, g.Actor);   // W11.3 (G3): an alarm without an offence belongs to the target it started with (before any switch)
                byte prev = g.Actor, sel = Select(g, now);
                if (sel != a.Sender)
                {
                    _recorded++; if (sel != prev) Switched(g, prev, sel, "P" + a.Sender + " " + a.Kind, true);
                    if (a.Kind == NerActionKind.InHear || a.Kind == NerActionKind.OutHear) HearCallback(e, g, a.Sender, a.Kind);   // NPCPAR
                    return;
                }
                if (sel != prev) Switched(g, prev, sel, "P" + a.Sender + " " + a.Kind + " on that player's PC", false);
                bool ctx = a.Sender != W.Me;
                if (!EnterContext(e, g, a.Sender))
                {
                    _actionsIgnored++; _ctxDenied++;
                    if (_ctxDenied <= 5 || _ctxDenied % 100 == 0)
                        W.Log.Info("NPCDIAG resident '" + o.name + "' could not run " + a.Kind + " of P" + a.Sender + " in its context (" + (NerContext.Depth > 0 ? "another context active" : W.Players.AvatarTransform == null ? "no avatar" : "no PlayerScript") + ", #" + _ctxDenied + ")");
                    return;
                }
                _applying = true;
                try
                {
                    if (a.Kind == NerActionKind.Seen) _seenCall(o); else if (a.Kind == NerActionKind.Lost) _lostCall(o);
                    else if (a.Kind == NerActionKind.InHear) _inHearCall(o); else _outHearCall(o);
                }
                finally { _applying = false; if (ctx) ExitContext(e); }
            }
            else if (a.Kind == NerActionKind.Gate) { ApplyGate(e, a); return; }     // NPCPAR
            else if (a.Kind == NerActionKind.Alert) { ApplyAlert(e, a); return; }   // NPCPAR
            else
            {
                // position-based hearing / knockout: one shared original reaction; a police call it starts belongs to the sender (D6)
                _applying = true; _cause = a.Sender;
                try
                {
                    if (a.Kind == NerActionKind.Heard) { WantedGate.Busy(o, a.Sender); _heardM.Invoke(o, new object[] { new Vector3(a.X, a.Y, a.Z), (a.Flags & 1) != 0, a.F }); }
                    else if (a.Kind == NerActionKind.Knockout)
                    {
                        Eng g; if (!_eng.TryGetValue(e.Iid, out g)) { g = new Eng { E = e }; _eng[e.Iid] = g; }
                        g.T.Attacked(a.Sender, now);   // the attacker becomes the highest threat for this NPC (after it wakes up)
                        WantedGate.Offence(o, a.Sender, "knockout");   // W11.3 (G3): the alarm after waking up is the attacker's
                        _asleepM.Invoke(o, new object[] { a.F, (a.Flags & 1) != 0 });   // original FallAsleep(timerr, callCops)
                    }
                    else if (a.Kind == NerActionKind.Escape)
                    {
                        // 0.1.11 B: laser / gas detector / explosion / pickpocket alarm of the other player (both PCs may run the same trigger: once)
                        if (_esc(o) || _escapeM == null) return;
                        WantedGate.Offence(o, a.Sender, "alarm triggered"); _escapeM.Invoke(o, null);
                    }
                    else return;
                }
                finally { _applying = false; _cause = 0; }
            }
            _actionsApplied++;
        }

        bool Busy(object o) { return _sees(o) || _esc(o) || _calling(o) || _check(o); }

        // ---- remote context around the original AI.Update ----
        static void UpdatePrefix(object __instance, ref bool __state)
        {
            __state = false;
            var s = _inst; if (s == null || s._eng.Count == 0 || NerContext.Depth > 0) return;
            var u = __instance as UnityEngine.Object; Eng e;
            if (u == null || !s._eng.TryGetValue(u.GetInstanceID(), out e) || e.Actor == s.W.Me || e.E == null || !e.E.Local) return;
            __state = s.EnterContext(e.E, e, e.Actor);
        }

        static void UpdateFinalizer(object __instance, bool __state)
        {
            var s0 = _inst; if (s0 != null && (s0._hpAi != null || s0._hpNoisyAi != null)) s0.HearingFinal(__instance);   // NPCPAR
            if (!__state) return; var s = _inst; if (s == null) return;
            var u = __instance as UnityEngine.Object; Eng e = null;
            bool known = u != null && s._eng.TryGetValue(u.GetInstanceID(), out e);
            s.ExitContext(known ? e.E : null);
            s.AimOwn(__instance);   // NPCVIS: the context aimed this PC's ray at the remote avatar (IL_12da); it serves this PC's player only
            if (known && e.Resel && NerContext.Depth == 0) { try { s.Reselect(e); } catch (Exception ex) { e.Resel = false; s.W.Log.Warn("NPCACTOR deferred own-sensor selection failed (" + ex.Message + ")"); } }
        }

        bool EnterContext(NerEntity n, Eng e, byte actor)
        {
            if (actor == W.Me || actor == 0) return true;   // this PC's player: the original context
            if (NerContext.Depth > 0) return false;           // one remote context at a time (the saved originals are single)
            var avatar = W.Players.AvatarTransform; var gm = W.World.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null;
            if (avatar == null || ps == null || n == null || n.Native == null) return false;
            _rv = W.Players.Teammate();
            _ctxPs = ps; _ctxGm = gm;
            _savPlayer = _aiPlayer(n.Native); _aiSetPlayer(n.Native, avatar.gameObject);
            _savVeh = _psVeh(ps); _savHide = _psHide(ps); _savMove = _psMove(ps); _savSeen = _psSeen(ps); _savIllegal = _psIllegal(ps); _savStealth = _gmStealth(gm);
            _psSetVeh(ps, _rv.InVehicle); _psSetHide(ps, _rv.Hiding); _psSetMove(ps, _rv.Speed > 0.2f); _psSetSeen(ps, false); _psSetIllegal(ps, false); _gmSetStealth(gm, false);
            _ctxPerc = _obsOk; _ctxNpc = n.Native;
            if (_ctxPerc)
            {   // isOnPossesion / isOnPossesionRange are written only by OnPossesion triggers for the local player; the engaged
                // player's own PC reports them with every perception action, PlayerScript.isInvisible likewise
                _savPoss = _aiPoss(n.Native); _savPossRange = _aiPossRange(n.Native); _savInvis = _psInvis(ps);
                _aiSetPoss(n.Native, NerPerception.Has(e.Perc[actor], NerPerception.OnPossession)); _aiSetPossRange(n.Native, NerPerception.Has(e.Perc[actor], NerPerception.InPossessionRange)); _psSetInvis(ps, NerPerception.Has(e.Perc[actor], NerPerception.Invisible));
            }
            NerContext.SwapInputs(ps, _rv, e.Perc[actor]);   // NPCQA2: the remote player's noise / footsteps / crouch / possession triggers
            SwapHearing(n.Native, e, actor);                  // NPCPAR: that player's own hearing flag / heard-movement timer
            SwapVert(n.Native, e, actor, avatar);             // NPCVIS: that player's own playerAbove / playerBelow
            NerContext.Depth++; NerContext.Actor = actor; NerContext.Key = n.Key; NerContext.Avatar = avatar; _ctxRuns++;
            return true;
        }

        void ExitContext(NerEntity n)
        {
            if (NerContext.Depth == 0) return;
            NerContext.Depth--; if (NerContext.Depth == 0) NerContext.Avatar = null;
            var ps = _ctxPs; var gm = _ctxGm;
            if (ps != null)
            {
                if (_psSeen(ps)) Queue(NerConsequenceKind.SeenByNpc, 0);
                if (_psIllegal(ps)) Queue(NerConsequenceKind.SeenIllegal, 0);
                if (gm != null && _gmStealth(gm)) Queue(NerConsequenceKind.StealthSeen, 0);
                _psSetVeh(ps, _savVeh); _psSetHide(ps, _savHide); _psSetMove(ps, _savMove); _psSetSeen(ps, _savSeen); _psSetIllegal(ps, _savIllegal);
                if (gm != null) _gmSetStealth(gm, _savStealth);
            }
            if (n != null && n.Native != null)
            {
                _aiSetPlayer(n.Native, _savPlayer);
                if (_ctxPerc) { _aiSetPoss(n.Native, _savPoss); _aiSetPossRange(n.Native, _savPossRange); }
            }
            if (_ctxPerc && ps != null) _psSetInvis(ps, _savInvis);
            RestoreVert();             // NPCVIS
            RestoreHearing(_ctxNpc);   // NPCPAR
            NerContext.RestoreInputs();
            _ctxPerc = false; _ctxPs = null; _ctxGm = null; _savPlayer = null; _ctxNpc = null;
            Flush();
        }

        static bool ConsPolice(int __0, object __1)
        {
            if (WantedGate.Handling) return true;   // W11.3: PursuitGuard (Priority.First) decided this call for every origin
            if (NerContext.Depth > 0) return NerContext.QueueCall(__0, __1);
            if (_routing) return true;
            // fallback without the PursuitGuard decision: an observed NPC never calls the police on this PC
            if (NerWorld.IsObserved(__1)) { _refused++; return false; }
            byte owner; ushort life;
            if (!WantedGate.Resolve(__1, CallFallback(), out owner, out life)) { WantedGate.MarkRefused(__1); return false; }
            var s = _inst; if (s == null || owner == s.W.Me) return true;
            RouteCall(__0, __1, owner, life, _resumeActor != 0 ? "delayed call" : "call");
            return false;
        }

        // W11.2 (D6) / W11.3 (G3): the player a call belongs to when no encounter owner is known - a resumed AI.<Delayed_Police_Call>
        // (captured when the coroutine was created) or a replayed hearing / knockout of the other player (_cause); 0 = this PC's player
        internal static byte CallFallback() { return NerCallAttribution.AtCall(_resumeActor, _applying ? _cause : (byte)0); }
        // W11.4 (phase 6): the stable NER key (kind + census id, the same on both PCs) of a registered resident / dog, 0 = not registered
        internal static ulong KeyOf(object ai) { var s = _inst; var c = ai as Component; NerEntity e; return s != null && c != null && s._byIid.TryGetValue(c.GetInstanceID(), out e) ? e.Key : 0UL; }
        static byte CallActor() { return CallFallback(); }

        // W11.3: a call of this PC's NPC whose encounter belongs to the teammate -> the teammate's PC runs the original call, stamped
        // with the encounter's life (the teammate's PC rejects it when that life ended in the meantime)
        internal static bool RouteCall(int stars, object ai, byte owner, ushort life, string how)
        {
            var s = _inst; var c = ai as Component; NerEntity e;
            if (s == null) return false;
            if (c == null || !s._byIid.TryGetValue(c.GetInstanceID(), out e) || !e.Alive || !s.W.TeammateHere)
            {
                s._delayDropped++;
                s.W.Log.Info("WANTED " + how + " " + stars + " star(s) of '" + (c != null ? c.name : "?") + "' for P" + owner + " dropped (that player is not in this region any more; never charged to this PC's player)");
                return false;
            }
            s.W.SendConsequence(e.Key, NerConsequenceKind.PoliceCall, owner, stars, life);
            s._delayedRouted++;
            NpcVis.Mark(e.Key, c.name, owner, life, NerVisStage.CallExecuted, how + " PoliceCall(" + stars + ") routed to P" + owner + "'s PC");   // NPCVIS
            s.W.Log.Info("NPCACTOR " + how + " PoliceCall(" + stars + ") of '" + c.name + "' routed to P" + owner + " (its encounter owner, life " + life + ": " + WantedGate.OwnerText(ai) + "; the original call runs on that PC)");
            return true;
        }

        // PursuitGuard (0.38.2): a call this PC routes to the teammate is not a local call (not counted against the local repeat gate).
        internal static bool RoutesCall(object ai) { var s = _inst; if (s == null || NerContext.Depth > 0 || _routing) return false; byte o; ushort l; WantedGate.Resolve(ai, CallFallback(), out o, out l); return o != 0 && o != s.W.Me; }

        // D6 / G3: a delayed police call belongs to the encounter it was created in (owner + life at creation), not to the target at
        // resume time; resumed after that life ended it is rejected (E3: 0.38.2 charged P1's alarm to the innocent P2)
        static void DelayCreated(object __instance, object __result)
        {
            var s = _inst; if (s == null || __result == null) return;
            byte fb = NerCallAttribution.AtCreation(NerContext.Depth > 0, NerContext.Actor, _applying ? _cause : (byte)0);
            byte owner; ushort life; WantedGate.Resolve(__instance, fb, out owner, out life);
            if (owner == 0 || life == 0) return;
            if (s._delay.Count > 256) s._delay.Clear();
            s._delay[__result] = (uint)owner << 16 | life; s._delayCaptured++;
            var dc = __instance as Component; NpcVis.Mark(KeyOf(__instance), dc != null ? dc.name : "?", owner, life, NerVisStage.CallScheduled, "original Delayed_Police_Call coroutine created");   // NPCVIS
        }
        static void DelayResume(object __instance)
        {
            var s = _inst; uint v;
            if (s != null && s._delay.TryGetValue(__instance, out v)) { WantedGate.ResumeOwner = (byte)(v >> 16); WantedGate.ResumeLife = (ushort)v; _resumeActor = s.W.Me != WantedGate.ResumeOwner ? WantedGate.ResumeOwner : (byte)0; }
            else { WantedGate.ResumeOwner = 0; _resumeActor = 0; }
        }
        static void DelayStep(object __instance, bool __result) { _resumeActor = 0; WantedGate.ResumeOwner = 0; var s = _inst; if (!__result && s != null) s._delay.Remove(__instance); }
        static void DelayEnd() { _resumeActor = 0; WantedGate.ResumeOwner = 0; }
        static bool ConsTaze(int __1) { if (NerContext.Depth == 0) return true; Queue(NerConsequenceKind.Tazed, __1); return false; }
        static bool ConsSpotted() { if (NerContext.Depth == 0) return true; Queue(NerConsequenceKind.Spotted, 0); return false; }
        static bool ConsDetection() { if (NerContext.Depth == 0) return true; Queue(NerConsequenceKind.Detection, 0); return false; }
        static bool CtxSkip() { return NerContext.Depth == 0; }   // the engaged player's own Police_Manager handles location / house calls

        static void Queue(NerConsequenceKind k, int arg) { var s = _inst; if (s != null) s._consQueued++; NerContext.Queue(k, arg); }   // shared queue: any context (resident / pedestrian / police)
        void Flush() { NerContext.Flush(W); }


        // ---- engaged player's PC: the original player-side call with this PC's copy of the NPC ----
        public override void OnConsequence(NerConsequence c)
        {
            var gm = W.World.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; if (ps == null) return;
            NerEntity e; if (!W.TryEntity(c.Key, out e) || !e.Alive) return;
            _routing = true;
            try
            {
                switch (c.Kind)
                {
                    case NerConsequenceKind.PoliceCall: _psStart.Invoke(ps, new object[] { c.Arg, e.Native }); break;
                    case NerConsequenceKind.Tazed: _psTaze.Invoke(ps, new object[] { e.T, c.Arg }); break;
                    case NerConsequenceKind.Spotted: _psSpotted.Invoke(ps, null); break;
                    case NerConsequenceKind.Detection: _psDetection.Invoke(ps, null); break;
                    case NerConsequenceKind.SeenByNpc: _psSetSeen(ps, true); break;
                    case NerConsequenceKind.SeenIllegal: _psSetIllegal(ps, true); break;
                    case NerConsequenceKind.StealthSeen: _gmSetStealth(gm, true); break;
                    case NerConsequenceKind.Marked: ApplyMark(e); break;
                    case NerConsequenceKind.Sprayed: ApplySpray(e, ps, c.Arg); break;
                }
                _consApplied++;
                if (c.Kind == NerConsequenceKind.PoliceCall || c.Kind == NerConsequenceKind.Tazed) W.Log.Info("NPCACTOR " + c.Kind + "(" + c.Arg + ") by '" + e.Native.name + "' on this PC's player (decided by the region's simulator)");
            }
            finally { _routing = false; }
        }

        // ---- simulator: target upkeep (10 Hz): availability / distances, expiry, switches, release ----
        public const double TargetPollSeconds = 0.1;
        void TargetPoll(double now)
        {
            if (now < _nextActorPoll) return;
            _nextActorPoll = now + TargetPollSeconds;
            Players();
            _engDrop.Clear();
            foreach (var kv in _eng)
            {
                var g = kv.Value;
                if (g.E == null || !g.E.Alive || !g.E.Local) { _engDrop.Add(kv.Key); continue; }
                if (g.Actor != 0 && Busy(g.E.Native)) WantedGate.Busy(g.E.Native, g.Actor);   // W11.3 (G3): an alarm without an offence belongs to the target it started with (before any switch)
                byte prev = g.Actor, sel = Select(g, now);
                if (sel != prev) Switched(g, prev, sel, prev != 0 && !g.T.Available(prev) ? "P" + prev + " gone / down / left the region" : "threat expired or higher threat", true);
                if (sel == 0 && !g.T.Any(now)) { _engDrop.Add(kv.Key); _released++; }
            }
            foreach (var k in _engDrop) _eng.Remove(k);
        }

        public override bool ExpectVisible(NerEntity e) { return ExpectedVisible(e); }

        static bool Is(Func<object, bool> f, object o) { return f != null && f(o); }
        public override int Check(NerEntity e, List<string> problems)
        {
            var x = Xof(e); if (x == null) { problems.Add(e + " has no adapter data"); return 1; }
            if (e.Observed && x.Agent != null && x.Agent.enabled) problems.Add(e + " observed but its RichAI agent is enabled (two simulations)");
            // the original disables the agent of a far, sleeping or seated NPC on the simulator: only an NPC with none of these reasons must navigate
            if (e.Local && !e.Observed && x.Agent != null && x.AgentWas && _lodOff != null && ResidentResume.StuckAgent(x.Agent.enabled, _lodOff(e.Native), Is(_outDisabled, e.Native), Is(_sleeping, e.Native), Is(_lyingDown, e.Native), Is(_isSitting, e.Native) || Is(_sitting, e.Native))) problems.Add(e + " simulated here but its agent is disabled");
            if (e.Observed && e.HasState && _visOk && e.Go.activeInHierarchy && x.VisKey >= 0)
            {
                var all = _allRend(e.Native); bool want = ExpectedVisible(e);
                if (all != null && all.Length > 0 && all[0] != null && all[0].enabled != want) problems.Add(e + " renderers " + (all[0].enabled ? "on" : "off") + " but the original visibility rule says " + (want ? "on" : "off"));
            }
            return 1;
        }

        public override string Stats
        {
            get
            {
                return "registered " + _registered + " updateSkipped " + _skipped + " refused " + _refused + " (" + Features + ") actions sent " + _actionsSent + " applied " + _actionsApplied + " ignored " + _actionsIgnored
                    + " targets " + _eng.Count + " (engaged " + _engaged + " / switches " + _switches + " / released " + _released + " / recordedOnly " + _recorded + " / reapplied " + _retriggers + " / lostGone " + _lostGone + ") ctxRuns " + _ctxRuns + " psRedirects " + NerContext.Redirects + " consequences queued " + _consQueued + " applied " + _consApplied + " callsRouted " + _delayedRouted + " delayedCaptured " + _delayCaptured + " callsDropped " + _delayDropped + " ownSensorRecordedOnly " + _localIgnored + " ownSensorInRemoteCtx " + _ctxDeferred + " voices " + (_voiceF == null ? "off" : "sites " + _voiceSites + " sent " + _voicesSent + " played " + _voicesPlayed + " missing " + _voicesMissing) + " lifeEndResets " + _lifeEndResets + " " + NerCaptures.Stats + " disturbTurns " + _disturbTurns + " lodHandovers " + _lodHandovers + " inputSwaps " + NerContext.InputSwaps + " ctxDenied " + _ctxDenied + " fwdDropped " + _fwdDropped + " mateWhy " + (_mateWhy == 255 ? "-" : MateWhy(_mateWhy)) + " mateChanges " + _mateChanges
                    + " takeovers " + _takeovers + " failed " + _takeoverFailed + " snaps " + _snaps + " crossfades " + _crossfades + " pulses ray " + _pulsesRay + " hear " + _pulsesHear + " failed " + _pulseFailed + " indicatorWrites " + _exclWrites + " knockdownFrozen " + _knockFrozen
                    + " marks sent " + _marksSent + " applied " + _marksApplied + " | agentGate coroutine " + _coroutineGates + " frame " + _regates + " visibility evals " + _lodEvals + " writes " + _visWrites + " simulatorLodForTeammate " + _lodForMate + SprayStats + ParityStats + SightStats;
            }
        }

        public override void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            _eng.Clear(); _byIid.Clear(); _delay.Clear(); NerContext.Depth = 0; NerContext.Avatar = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
            TranspileOk = false;
        }
    }
}
