// W11.2 (T2) remote context shared by the NER adapters whose original AI binds ONE PlayerScript (residents / dogs / guards: AI;
// pedestrians: SidewalkAI). While the simulating PC runs an original method of an NPC
// for the OTHER player (the NPC's selected target, NerTargets), the player inputs are swapped (the NPC's `player` GameObject = the
// teammate's avatar, PlayerScript perception bools from the teammate's snapshot / the perceiving PC's flags) and player-side calls
// are queued as NerConsequences for the target's PC, which runs the original method on its own PlayerScript.
// PS.transform: 0.38.1 left the reads `ldfld X::PS ; callvirt Component::get_transform` untouched - the original measured / looked
// at / remembered the position of the simulating PC's own player inside the remote context (AI.Update IL_1050 / IL_108e
// playerAbove, IL_12da ray_look_at.ToLook, IL_14df heardPos, IL_27cf / IL_2a73 RotateTowardsCaught; HeardSound IL_00d5;
// EscapeHomeAndCallCops IL_00cf; SidewalkAI.Update 5). The
// transpiler replaces exactly that call with PsTransform(PS): inside a context the teammate's avatar transform, outside identical
// to the original (ps.transform).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal static class NerContext
    {
        internal static int Depth;           // > 0 while an original method runs for the remote target
        internal static byte Actor;          // that target's player slot
        internal static ulong Key;           // the NER entity
        internal static Transform Avatar;    // the target's avatar on this PC
        internal static long Redirects, Queued, Flushed, Applied;
        static int _sites;

        internal static Transform PsTransform(Component ps)
        {
            if (Depth > 0 && Avatar != null) { Redirects++; return Avatar; }
            return ps.transform;
        }

        static readonly MethodInfo _getTransform = AccessTools.PropertyGetter(typeof(Component), "transform");
        static readonly MethodInfo _redirect = AccessTools.Method(typeof(NerContext), "PsTransform");

        static IEnumerable<CodeInstruction> PsTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            for (int i = 1; i < list.Count; i++)
            {
                var m = list[i].operand as MethodInfo; var f = list[i - 1].operand as FieldInfo;
                if (m == null || f == null || list[i].opcode != OpCodes.Callvirt || m != _getTransform || list[i - 1].opcode != OpCodes.Ldfld || f.Name != "PS") continue;
                list[i].opcode = OpCodes.Call; list[i].operand = _redirect; _sites++;   // labels / blocks of the instruction are kept
            }
            return list;
        }

        // Patches the named methods of t (first declared overload); returns the number of PS.transform reads redirected.
        internal static int Patch(Harmony h, Type t, params string[] methods)
        {
            int before = _sites;
            var tr = new HarmonyMethod(AccessTools.Method(typeof(NerContext), "PsTranspiler"));
            foreach (var n in methods)
            {
                MethodInfo mi = null; foreach (var d in AccessTools.GetDeclaredMethods(t)) if (d.Name == n) { mi = d; break; }
                if (mi != null) h.Patch(mi, transpiler: tr);
            }
            return _sites - before;
        }

        // ---- player-side calls inside a context -> consequences for the target's PC ----
        struct Cons { public ulong Key; public NerConsequenceKind Kind; public byte Target; public int Arg; public ushort Life; public UnityEngine.Object Npc; }
        static readonly List<Cons> _cons = new List<Cons>(4);
        internal static long OwnerRouted, OwnerStale, LocalDeferred;

        // W11.3: stamped with the target's life at the moment the original decided (G1)
        internal static void Queue(NerConsequenceKind k, int arg) { var w = NerWorld.Instance; QueueFor(k, arg, Actor, w != null ? w.Enc.LifeOf(Actor) : (ushort)0, _npc); }

        internal static void QueueFor(NerConsequenceKind k, int arg, byte target, ushort life, object npc)
        {
            foreach (var c in _cons) if (c.Kind == k && c.Key == Key) return;   // once per context run
            _cons.Add(new Cons { Key = Key, Kind = k, Target = target, Arg = arg, Life = life, Npc = npc as UnityEngine.Object }); Queued++;
        }

        // W11.3 (G3, E3): a police call made inside the remote context belongs to the NPC's encounter owner (the offender), not to the
        // context target; an owner whose life ended gets nothing (WantedGate.Resolve); this PC's own player is called after the context
        // is left (the PlayerScript inputs are the teammate's while inside).
        internal static bool QueueCall(int stars, object npc)
        {
            var w = NerWorld.Instance; var ai = npc ?? _npc; byte target; ushort life;
            bool valid = WantedGate.Resolve(ai, Actor, out target, out life);
            if (!valid)
            {
                OwnerStale++; WantedGate.StaleCalls++; WantedGate.MarkRefused(ai);
                if (w != null) w.Log.Info("WANTED call " + stars + " star(s) of " + NerKinds.Name(Key) + " inside P" + Actor + "'s context rejected: its encounter belongs to P" + target + " life " + life + ", which ended (now life " + WantedGate.Life(target) + ")");
                return false;
            }
            if (target != Actor) OwnerRouted++;
            WantedGate.MarkAccepted(ai);
            QueueFor(NerConsequenceKind.PoliceCall, stars, target, life, ai);
            return false;
        }

        static MethodInfo _localStart;
        internal static void Flush(NerWorld w)
        {
            if (Depth > 0) return;   // the outermost exit sends
            foreach (var c in _cons)
            {
                if (c.Target == w.Me)
                {   // the encounter owner is this PC's player: the original call, now outside the context (PursuitGuard decides)
                    if (c.Kind != NerConsequenceKind.PoliceCall || c.Npc == null) continue;
                    if (c.Life != w.Enc.LifeOf(w.Me)) { OwnerStale++; continue; }
                    try { if (_localStart == null) { var ai = AccessTools.TypeByName("AI"); _localStart = AccessTools.Method(AccessTools.TypeByName("PlayerScript"), "StartPoliceChase", new[] { typeof(int), ai }); } var ps = LocalPs(w); if (ps != null && _localStart != null) { _localStart.Invoke(ps, new object[] { c.Arg, c.Npc }); LocalDeferred++; } }
                    catch (Exception ex) { w.Log.Warn("WANTED deferred local call failed (" + ex.Message + ")"); }
                    continue;
                }
                w.SendConsequence(c.Key, c.Kind, c.Target, c.Arg, c.Life); Flushed++;
                if (c.Kind == NerConsequenceKind.PoliceCall || c.Kind == NerConsequenceKind.Tazed)
                    w.Log.Info("NPCACTOR " + c.Kind + "(" + c.Arg + ") of " + NerKinds.Name(c.Key) + " routed to P" + c.Target + " (" + (c.Kind == NerConsequenceKind.PoliceCall ? "the encounter owner, life " + c.Life : "its target") + "; the original call runs on that PC)");
            }
            _cons.Clear();
        }

        // PlayerScript calls without a resident-specific rule (the resident adapter keeps its own StartPoliceChase / GetTazed /
        // PlaySpotted / Detection prefixes, which queue here too)
        static bool _installed;
        // own Harmony id: the prefixes stay while any adapter uses the context (no-ops at Depth 0)
        static Harmony _own;
        internal static void InstallPlayerCalls(Harmony unused)
        {
            if (_installed) return;
            var ps = AccessTools.TypeByName("PlayerScript"); if (ps == null) return;
            var h = _own = new Harmony("com.ts2mp.multiplayer.w112context");
            // the same rule as the resident adapter's prefixes (deduplicated per context run when both are installed)
            var ai = AccessTools.TypeByName("AI");
            var start = ai != null ? AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), ai }) : null;
            var taze = AccessTools.Method(ps, "GetTazed", new[] { typeof(Transform), typeof(int) });
            var spotted = AccessTools.Method(ps, "PlaySpotted", Type.EmptyTypes); var detection = AccessTools.Method(ps, "Detection", Type.EmptyTypes);
            if (start != null) h.Patch(start, new HarmonyMethod(AccessTools.Method(typeof(NerContext), "StartPrefix")));
            if (taze != null) h.Patch(taze, new HarmonyMethod(AccessTools.Method(typeof(NerContext), "TazePrefix")));
            if (spotted != null) h.Patch(spotted, new HarmonyMethod(AccessTools.Method(typeof(NerContext), "SpottedPrefix")));
            if (detection != null) h.Patch(detection, new HarmonyMethod(AccessTools.Method(typeof(NerContext), "DetectionPrefix")));
            _installed = true;
        }
        static bool StartPrefix(int __0, object __1) { if (Depth == 0 || WantedGate.Handling) return true; return QueueCall(__0, __1); }   // W11.3: PursuitGuard decides when installed
        static bool TazePrefix(int __1) { if (Depth == 0) return true; Queue(NerConsequenceKind.Tazed, __1); return false; }
        static bool SpottedPrefix() { if (Depth == 0) return true; Queue(NerConsequenceKind.Spotted, 0); return false; }
        static bool DetectionPrefix() { if (Depth == 0) return true; Queue(NerConsequenceKind.Detection, 0); return false; }

        // ---- PlayerScript perception inputs swapped for the duration of one original call ----
        enum Src : byte { InVehicle, Hiding, Moving, Invisible, Illegal, Pursued, Recognized, Inside, Clear }
        static readonly string[] PsNames = { "is_in_vehicle", "isHiding", "isMoving", "isInvisible", "illegal", "isPoliceChase", "recognized", "isInside", "isSeenByNPC", "wasSeenIllegal", "isActivelyFollowedByCops", "isHitByLight" };
        static readonly Src[] PsSrc = { Src.InVehicle, Src.Hiding, Src.Moving, Src.Invisible, Src.Illegal, Src.Pursued, Src.Recognized, Src.Inside, Src.Clear, Src.Clear, Src.Clear, Src.Clear };
        const int SeenIdx = 8, IllegalSeenIdx = 9;
        static Func<object, bool>[] _get; static Action<object, bool>[] _set; static Func<object, bool> _gmStealth; static Action<object, bool> _gmSetStealth; static Func<object, object> _gmPS;
        // 0.1.2: GameManager.isInJailCell (JailCellTrigger of THIS PC's player) - AI.Player_Is_Seen IL_0000..IL_0021 / AI.Update IL_1d03:
        // a jail guard ignores a player in the closed cell; inside the remote context it is the target's own value
        static Func<object, bool> _gmInCell; static Action<object, bool> _gmSetInCell; static bool _savInCell, _inCellSwapped;
        internal static long CellSwaps;
        static bool _psResolved;

        static void Resolve()
        {
            if (_psResolved) return; _psResolved = true;
            var ps = AccessTools.TypeByName("PlayerScript"); var gm = AccessTools.TypeByName("GameManager");
            _get = new Func<object, bool>[PsNames.Length]; _set = new Action<object, bool>[PsNames.Length];
            if (ps == null || gm == null) return;
            for (int i = 0; i < PsNames.Length; i++) { _get[i] = Fast.Getter<bool>(ps, PsNames[i]); _set[i] = Fast.Setter<bool>(ps, PsNames[i]); }
            _gmStealth = Fast.Getter<bool>(gm, "was_seen_stealth"); _gmSetStealth = Fast.Setter<bool>(gm, "was_seen_stealth"); _gmPS = Fast.Getter<object>(gm, "PS");
            _gmInCell = Fast.Getter<bool>(gm, "isInJailCell"); _gmSetInCell = Fast.Setter<bool>(gm, "isInJailCell");
        }

        internal static object LocalPs(NerWorld w) { Resolve(); var gm = w.World.GameManagerObject; return gm != null && _gmPS != null ? _gmPS(gm) : null; }

        // Perception flags of THIS PC's player for an action / record (NerPerception bits)
        internal static byte LocalFlags(NerWorld w)
        {
            Resolve(); var ps = LocalPs(w); if (ps == null) return 0;
            byte f = 0;
            try
            {
                if (_get[3] != null && _get[3](ps)) f |= NerPerception.Invisible;
                if (_get[4] != null && _get[4](ps)) f |= NerPerception.Illegal;
                if (_get[6] != null && _get[6](ps)) f |= NerPerception.Recognized;
                if (_get[7] != null && _get[7](ps)) f |= NerPerception.Inside;
                f |= LocalPsPossession(ps);   // NPCQA2
            }
            catch { }
            return f;
        }
        internal static bool LocalPursued(NerWorld w) { Resolve(); var ps = LocalPs(w); try { return ps != null && _get[5] != null && _get[5](ps); } catch { return false; } }

        // ---- NPCQA2: the remote player's ORIGINAL noise / possession inputs ----
        // AI.Update's hearing branch reads PlayerScript.MakeNoise (IL_19b4 > 0.7, IL_1a76 > 0.4, regeneration IL_209c), the footstep
        // branch PlayerScript.makeFootsteps / extraNoiseWeight / PlayerMotorBehavior.isCrouching (IL_1ce5..IL_1d2e) and the
        // wasSeenIllegal / possession reaction PlayerScript.isOnPossesion / isInPossesionRange (IL_0938, IL_221b, IL_223b). In alpha.2
        // none was swapped, so a resident reacting to Player 2 heard Player 1's noise (or silence) and judged Player 1's possession
        // triggers. The values come from the remote player's own PlayerScript (PlayerSnapshot noise block, NerPerception Ps bits).
        static Func<object, float> _noiseGet, _extraGet; static Action<object, float> _noiseSet, _extraSet;
        static Func<object, bool> _stepsGet, _psPossGet, _psRangeGet, _crouchGet; static Action<object, bool> _stepsSet, _psPossSet, _psRangeSet, _crouchSet;
        static Func<object, object> _pmbGet; static bool _inputsResolved, _inputsSwapped;
        // NPCPAR: PlayerMotorBehavior.isRunning (hearing drain IL_1f25: 80 instead of 50 per s while running) and the worn shoes
        // (PlayerScript.shoes_itemID.item_amount > 0: footstep weight x 0.6, IL_1efd..IL_1f18) of the remote player; restored only if
        // they were swapped (the shoes amount is the local player's inventory value and is written back exactly)
        static Func<object, bool> _runGet; static Action<object, bool> _runSet; static Func<object, object> _shoesGet; static Func<object, int> _amountGet; static Action<object, int> _amountSet;
        static bool _sRun, _sRunOn, _sShoesOn; static int _sAmount; static object _sShoes;
        static float _sNoise, _sExtra; static bool _sSteps, _sPoss, _sRange, _sCrouch; static object _sPs, _sPmb;
        internal static long InputSwaps;

        static void ResolveInputs()
        {
            if (_inputsResolved) return; _inputsResolved = true;
            var ps = AccessTools.TypeByName("PlayerScript"); var pmb = AccessTools.TypeByName("PlayerMotorBehavior"); if (ps == null) return;
            _noiseGet = Fast.Getter<float>(ps, "MakeNoise"); _noiseSet = Fast.Setter<float>(ps, "MakeNoise");
            _extraGet = Fast.Getter<float>(ps, "extraNoiseWeight"); _extraSet = Fast.Setter<float>(ps, "extraNoiseWeight");
            _stepsGet = Fast.Getter<bool>(ps, "makeFootsteps"); _stepsSet = Fast.Setter<bool>(ps, "makeFootsteps");
            _psPossGet = Fast.Getter<bool>(ps, "isOnPossesion"); _psPossSet = Fast.Setter<bool>(ps, "isOnPossesion");
            _psRangeGet = Fast.Getter<bool>(ps, "isInPossesionRange"); _psRangeSet = Fast.Setter<bool>(ps, "isInPossesionRange");
            _pmbGet = Fast.Getter<object>(ps, "PMB");
            if (pmb != null) { _crouchGet = Fast.Getter<bool>(pmb, "isCrouching"); _crouchSet = Fast.Setter<bool>(pmb, "isCrouching"); _runGet = Fast.Getter<bool>(pmb, "isRunning"); _runSet = Fast.Setter<bool>(pmb, "isRunning"); }
            var item = AccessTools.TypeByName("ItemID");
            _shoesGet = Fast.Getter<object>(ps, "shoes_itemID");
            if (item != null) { _amountGet = Fast.Getter<int>(item, "item_amount"); _amountSet = Fast.Setter<int>(item, "item_amount"); }
        }

        // this PC's player's PlayerScript.isOnPossesion / isInPossesionRange as NerPerception Ps bits (outside any remote context
        // the live values; inside one the saved originals - a sensor callback of this PC's player can fire during the swap)
        internal static byte LocalPsPossession(object ps)
        {
            ResolveInputs(); if (ps == null || _psPossGet == null || _psRangeGet == null) return 0;
            try
            {
                bool poss = _inputsSwapped && ps == _sPs ? _sPoss : _psPossGet(ps), range = _inputsSwapped && ps == _sPs ? _sRange : _psRangeGet(ps);
                return (byte)((poss ? NerPerception.PsOnPossession : 0) | (range ? NerPerception.PsInPossessionRange : 0));
            }
            catch { return 0; }
        }

        internal static void SwapInputs(object ps, TeammateView tv, byte flags)
        {
            ResolveInputs(); if (_inputsSwapped || ps == null) return;
            try
            {
                _sPs = ps;
                if (_noiseGet != null && _noiseSet != null) { _sNoise = _noiseGet(ps); _noiseSet(ps, tv.Noise); }
                if (_extraGet != null && _extraSet != null) { _sExtra = _extraGet(ps); _extraSet(ps, tv.ExtraNoise); }
                if (_stepsGet != null && _stepsSet != null) { _sSteps = _stepsGet(ps); _stepsSet(ps, tv.Footsteps); }
                if (_psPossGet != null && _psPossSet != null) { _sPoss = _psPossGet(ps); _psPossSet(ps, NerPerception.Has(flags, NerPerception.PsOnPossession)); }
                if (_psRangeGet != null && _psRangeSet != null) { _sRange = _psRangeGet(ps); _psRangeSet(ps, NerPerception.Has(flags, NerPerception.PsInPossessionRange)); }
                _sPmb = _pmbGet != null ? _pmbGet(ps) : null;
                if (_sPmb != null && _crouchGet != null && _crouchSet != null) { _sCrouch = _crouchGet(_sPmb); _crouchSet(_sPmb, tv.Crouching); }
                if (_sPmb != null && _runGet != null && _runSet != null) { _sRun = _runGet(_sPmb); _sRunOn = true; _runSet(_sPmb, tv.Running); }
                _sShoes = _shoesGet != null ? _shoesGet(ps) : null;
                if (_sShoes != null && _amountGet != null && _amountSet != null)
                {
                    _sAmount = _amountGet(_sShoes); bool worn = _sAmount > 0;
                    if (worn != tv.Shoes) { _sShoesOn = true; _amountSet(_sShoes, tv.Shoes ? 1 : 0); }
                }
                _inputsSwapped = true; InputSwaps++;
            }
            catch { RestoreInputs(); }
        }

        internal static void RestoreInputs()
        {
            var ps = _sPs; if (ps == null) { _inputsSwapped = false; return; }
            try
            {
                if (_noiseSet != null) _noiseSet(ps, _sNoise);
                if (_extraSet != null) _extraSet(ps, _sExtra);
                if (_stepsSet != null) _stepsSet(ps, _sSteps);
                if (_psPossSet != null) _psPossSet(ps, _sPoss);
                if (_psRangeSet != null) _psRangeSet(ps, _sRange);
                if (_sPmb != null && _crouchSet != null) _crouchSet(_sPmb, _sCrouch);
                if (_sRunOn && _sPmb != null) _runSet(_sPmb, _sRun);
                if (_sShoesOn && _sShoes != null) _amountSet(_sShoes, _sAmount);
            }
            catch { }
            _sPs = null; _sPmb = null; _sShoes = null; _sRunOn = _sShoesOn = false; _inputsSwapped = false;
        }

        // one saved frame (contexts do not nest: Enter refuses while Depth > 0)
        static readonly bool[] _sav = new bool[PsNames.Length]; static bool _savStealth; static object _ps, _gm, _npc; static GameObject _savPlayer; static Action<object, GameObject> _setPlayer;

        // Enter the remote context for an NPC: false = not possible (no avatar / PlayerScript, already inside a context).
        internal static bool Enter(NerWorld w, NerEntity e, byte actor, byte flags, Func<object, GameObject> getPlayer, Action<object, GameObject> setPlayer)
        {
            if (Depth > 0 || e == null || e.Native == null) return false;
            Resolve();
            var avatar = w.Players.AvatarTransform; var gm = w.World.GameManagerObject; var ps = LocalPs(w);
            if (avatar == null || ps == null || gm == null) return false;
            var tv = w.Players.Teammate();
            for (int i = 0; i < PsNames.Length; i++)
            {
                if (_get[i] == null || _set[i] == null) continue;
                _sav[i] = _get[i](ps);
                bool v;
                switch (PsSrc[i])
                {
                    case Src.InVehicle: v = tv.InVehicle; break;
                    case Src.Hiding: v = tv.Hiding; break;
                    case Src.Moving: v = tv.Speed > 0.2f; break;
                    case Src.Invisible: v = NerPerception.Has(flags, NerPerception.Invisible); break;
                    case Src.Illegal: v = NerPerception.Has(flags, NerPerception.Illegal); break;
                    case Src.Pursued: v = tv.Pursued; break;
                    case Src.Recognized: v = NerPerception.Has(flags, NerPerception.Recognized); break;
                    case Src.Inside: v = NerPerception.Has(flags, NerPerception.Inside); break;
                    default: v = false; break;
                }
                _set[i](ps, v);
            }
            if (_gmStealth != null && _gmSetStealth != null) { _savStealth = _gmStealth(gm); _gmSetStealth(gm, false); }
            if (_gmInCell != null && _gmSetInCell != null) { _savInCell = _gmInCell(gm); _gmSetInCell(gm, tv.InJailCell); _inCellSwapped = true; CellSwaps++; }
            _ps = ps; _gm = gm; _npc = e.Native; _setPlayer = null;
            if (getPlayer != null && setPlayer != null) { _savPlayer = getPlayer(e.Native); setPlayer(e.Native, avatar.gameObject); _setPlayer = setPlayer; }
            SwapInputs(ps, tv, flags);   // NPCQA2
            Depth++; Actor = actor; Key = e.Key; Avatar = avatar;
            return true;
        }

        internal static void Exit(NerWorld w)
        {
            if (Depth == 0) return;
            Depth--;
            var ps = _ps; var gm = _gm;
            if (ps != null)
            {
                if (_get[SeenIdx] != null && _get[SeenIdx](ps)) Queue(NerConsequenceKind.SeenByNpc, 0);
                if (_get[IllegalSeenIdx] != null && _get[IllegalSeenIdx](ps)) Queue(NerConsequenceKind.SeenIllegal, 0);
                if (gm != null && _gmStealth != null && _gmStealth(gm)) Queue(NerConsequenceKind.StealthSeen, 0);
                for (int i = 0; i < PsNames.Length; i++) if (_set[i] != null) _set[i](ps, _sav[i]);
                RestoreInputs();
                if (gm != null && _gmSetStealth != null) _gmSetStealth(gm, _savStealth);
            }
            if (_inCellSwapped && gm != null) { try { _gmSetInCell(gm, _savInCell); } catch { } }
            _inCellSwapped = false;
            if (_setPlayer != null && _npc != null) { try { _setPlayer(_npc, _savPlayer); } catch { } }
            _ps = null; _gm = null; _npc = null; _savPlayer = null; _setPlayer = null;
            if (Depth == 0) Avatar = null;
            Flush(w);
        }

        // ---- the target's PC: the original player-side call with this PC's copy of the NPC ----
        static MethodInfo _start, _taze, _spotted, _detection; static bool _callsResolved;
        internal static bool ApplyConsequence(NerWorld w, NerConsequence c, NerEntity e, object startArg)
        {
            Resolve();
            if (!_callsResolved)
            {
                _callsResolved = true; var psT = AccessTools.TypeByName("PlayerScript"); var ai = AccessTools.TypeByName("AI");
                if (psT != null)
                {
                    _start = ai != null ? AccessTools.Method(psT, "StartPoliceChase", new[] { typeof(int), ai }) : null; _taze = AccessTools.Method(psT, "GetTazed", new[] { typeof(Transform), typeof(int) });
                    _spotted = AccessTools.Method(psT, "PlaySpotted", Type.EmptyTypes); _detection = AccessTools.Method(psT, "Detection", Type.EmptyTypes);
                }
            }
            var ps = LocalPs(w); var gm = w.World.GameManagerObject; if (ps == null || e == null || !e.Alive) return false;
            switch (c.Kind)
            {
                case NerConsequenceKind.PoliceCall: if (_start == null) return false; _start.Invoke(ps, new object[] { c.Arg, startArg }); break;
                case NerConsequenceKind.Tazed: if (_taze == null) return false; _taze.Invoke(ps, new object[] { e.T, c.Arg }); break;
                case NerConsequenceKind.Spotted: if (_spotted == null) return false; _spotted.Invoke(ps, null); break;
                case NerConsequenceKind.Detection: if (_detection == null) return false; _detection.Invoke(ps, null); break;
                case NerConsequenceKind.SeenByNpc: if (_set[SeenIdx] == null) return false; _set[SeenIdx](ps, true); break;
                case NerConsequenceKind.SeenIllegal: if (_set[IllegalSeenIdx] == null) return false; _set[IllegalSeenIdx](ps, true); break;
                case NerConsequenceKind.StealthSeen: if (_gmSetStealth == null || gm == null) return false; _gmSetStealth(gm, true); break;
                default: return false;
            }
            Applied++;
            if (c.Kind == NerConsequenceKind.PoliceCall || c.Kind == NerConsequenceKind.Tazed)
                w.Log.Info("NPCACTOR " + c.Kind + "(" + c.Arg + ") by '" + e.Native.name + "' on this PC's player (decided by its simulating PC)");
            return true;
        }
    }
}
