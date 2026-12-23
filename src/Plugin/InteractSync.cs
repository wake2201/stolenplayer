// W11.4 phase 4: shared interactables on the ORIGINAL objects and methods (rules, wire, host book: src/Shared/Interact.cs).
//   Panel and safe results commit before native effects. Postfix capture for instant controls:
//     SecurityPanel.PanelDeactivate (minigame Success + HackingLaptop.Panel_Deactivate), LightSwitch.FlipSwitch,
//     FuseBoxSwitch.PowerOff, Garage_Switch.SwitchGarage (+ SwitchGarageNPC on the region's simulation owner only),
//     GarageDoor.OpenGarage / CloseGarage, SafeCrack.UnlockSafe.
//   Reservation before the original minigame starts (refused / busy -> the original cancel path, nothing else happens):
//     Security_Panel_Minigame.Begin_Minigame (refused -> original Close_Minigame: LockpickDisable + destroy the private rig),
//     SafeCrack.CrackSafe (refused -> the stethoscope minigame never starts). Released by the result, by Failure / Close_Minigame
//     / SafeMaster.StopCracking, and by the host when the holder leaves the region or disconnects.
//   Cable progress: Security_Panel_Minigame.Detach_Cable(slot) -> Progress (aux = detached-slot mask, one bit per original slot).
//     The cables themselves exist only in the hacker's private rig (instantiated at Vector3.zero, Panel Camera): the other PC has
//     no cable objects to show; it keeps the committed mask (log + diagnostics) and the result.
//   Apply (every PC, from the committed pages of the ready region epoch) with the same original methods:
//     PanelDeactivate (client replica: complete_mission / advance_story off - the host's replica runs the story / mission step once),
//     FlipSwitch, PowerOff, Garage_Switch isOpen + OpenGarage(false) + its AudioSource (no NPC alert on the replica),
//     GarageDoor.OpenGarage / CloseGarage, SafeCrack.UnlockSafe. Timed re-arms (panel reenableTime, fuse box timeUp) run on
//     every PC from its own original timer. The regional owner proposes the reset and the host commits it.
// Cost: hooks fire on interactions only; committed pages parsed only when the registry head moves; 1 Hz host re-arm poll over the
// region's panels / fuse boxes. Network: 18 B proposal per interaction, <= 1 KB page per changed kind.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class InteractSync : IDisposable
    {
        public static InteractSync Instance;
        static Harmony _h;
        static int _applying;

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host; readonly byte _me;
        bool _ok;

        // original members
        static MethodInfo _puzzleStart, _puzzleEnd;
        static Func<object, object> _laptop, _laptopPanel, _currentHack;
        Component _puzzlePanel, _activeRig;
        bool _startingPuzzle;
        static MethodInfo _place, _retrieve, _checkMail, _setPref, _hackGarage;
        static Func<object, int> _mailDue;
        static Func<object, string> _mailPref;
        static Func<object, bool> _canPlace, _hacked;
        static Action<object, float> _panelTimer, _fuseTimer;
        static Type _panelT, _miniT, _lightT, _fuseT, _gswT, _gdoorT, _safeT, _masterT;
        static Func<object, bool> _working, _won, _complete, _advance, _fuseOff, _gswOpen, _gdoorOpen;
        static Action<object, bool> _setComplete, _setAdvance, _setGswOpen;
        static Func<object, object> _miniPanel, _lightObj, _masterSc;
        static Type _elockT, _weldT;
        static Func<object, bool> _elocked; static Func<object, object> _elockDoors, _weldDoors, _weldIndicator; static Func<object, float> _weldProgress;
        static MethodInfo _disableLock;
        readonly Dictionary<long, InteractRequest> _owed = new Dictionary<long, InteractRequest>();   // unlocks done here that the host has not accepted yet
        static MethodInfo _beginMini, _closeMini, _panelDeactivate, _flip, _powerOff, _gswOpenGarage, _gdoorOpenM, _gdoorCloseM, _unlockSafe, _crackSafe;

        sealed class Pend { public InteractRequest R; public Action Ok, No; public bool Interrupted; public double At; }
        readonly Dictionary<uint, Pend> _pend = new Dictionary<uint, Pend>();
        readonly HashSet<long> _pendKeys = new HashSet<long>();
        readonly Dictionary<long, Component> _byKey = new Dictionary<long, Component>();
        readonly Dictionary<string, uint> _pages = new Dictionary<string, uint>();
        readonly string[,] _pageNames = new string[32, InteractRules.MaxPages];
        readonly List<InteractEntry> _page = new List<InteractEntry>();
        readonly Dictionary<long, InteractEntry> _committed = new Dictionary<long, InteractEntry>();
        int _region = Regions.None; ushort _epoch; bool _ready; uint _seenHead = uint.MaxValue; double _retryAt = -1, _nextPoll, _nextStats;
        WorldCensus.InteractionMap _map;
        readonly Dictionary<long, uint> _appliedRev = new Dictionary<long, uint>();
        int _mapCount;
        long _captured, _applied, _deferred, _reserved, _refused, _released, _progress, _proposals, _accepted, _localOnly;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        static long Key(ObjectKind k, uint h) { return ((long)(byte)k << 32) | h; }

        public InteractSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host; _me = _host ? (byte)1 : (byte)2;
            try
            {
                foreach (var k in InteractRules.Kinds)
                    for (int p = 0; p < InteractRules.MaxPages; p++) _pageNames[(byte)k, p] = InteractRules.PageKey(k, p);
                _panelT = AccessTools.TypeByName("SecurityPanel"); _miniT = AccessTools.TypeByName("Security_Panel_Minigame"); _lightT = AccessTools.TypeByName("LightSwitch");
                _fuseT = AccessTools.TypeByName("FuseBoxSwitch"); _gswT = AccessTools.TypeByName("Garage_Switch"); _gdoorT = AccessTools.TypeByName("GarageDoor");
                _safeT = AccessTools.TypeByName("SafeCrack"); _masterT = AccessTools.TypeByName("SafeMaster");
                _working = Fast.Getter<bool>(_panelT, "working"); _complete = Fast.Getter<bool>(_panelT, "complete_mission"); _advance = Fast.Getter<bool>(_panelT, "advance_story");
                _setComplete = Fast.Setter<bool>(_panelT, "complete_mission"); _setAdvance = Fast.Setter<bool>(_panelT, "advance_story");
                _won = Fast.Getter<bool>(_miniT, "won"); _miniPanel = Fast.Getter<object>(_miniT, "panelScript");
                _lightObj = Fast.Getter<object>(_lightT, "lightObject"); _fuseOff = Fast.Getter<bool>(_fuseT, "powerTurnedOff");
                _gswOpen = Fast.Getter<bool>(_gswT, "isOpen"); _setGswOpen = Fast.Setter<bool>(_gswT, "isOpen"); _masterSc = Fast.Getter<object>(_masterT, "SC");
                _beginMini = AccessTools.Method(_miniT, "Begin_Minigame"); _closeMini = AccessTools.Method(_miniT, "Close_Minigame");
                _panelDeactivate = AccessTools.Method(_panelT, "PanelDeactivate"); _flip = AccessTools.Method(_lightT, "FlipSwitch"); _powerOff = AccessTools.Method(_fuseT, "PowerOff");
                _gswOpenGarage = AccessTools.Method(_gswT, "OpenGarage", new[] { typeof(bool) });
                _gdoorOpenM = AccessTools.Method(_gdoorT, "OpenGarage"); _gdoorCloseM = AccessTools.Method(_gdoorT, "CloseGarage");
                var isOpenM = AccessTools.Method(_gdoorT, "isGarageOpen"); if (isOpenM != null) _gdoorOpen = o => (bool)isOpenM.Invoke(o, null);
                _unlockSafe = AccessTools.Method(_safeT, "UnlockSafe"); _crackSafe = AccessTools.Method(_safeT, "CrackSafe");
                var player = AccessTools.TypeByName("PlayerScript");
                _laptop = Fast.Getter<object>(player, "laptopScript");
                _currentHack = Fast.Getter<object>(player, "current_hacked_object");
                _laptopPanel = Fast.Getter<object>(AccessTools.TypeByName("HackingLaptop"), "panelScript");
                _puzzleStart = AccessTools.Method(player, "HackingPuzzleEnable");
                _puzzleEnd = AccessTools.Method(player, "HackingPuzzleDisable");
                var mail = AccessTools.TypeByName("MailBox");
                _place = AccessTools.Method(mail, "PlaceCamera"); _retrieve = AccessTools.Method(mail, "RetrieveCamera");
                _checkMail = AccessTools.Method(mail, "CheckIfPlaced");
                _setPref = AccessTools.Method(AccessTools.TypeByName("SPrefs"), "SetInt", new[] { typeof(string), typeof(int) });
                _mailDue = Fast.Getter<int>(mail, "reqTime"); _mailPref = Fast.Getter<string>(mail, "thisPref"); _canPlace = Fast.Getter<bool>(mail, "canPlace");
                _mailNumber = Fast.Getter<int>(mail, "residence_number"); _mailHours = Fast.Getter<int>(player, "totalHoursPassed"); _mailGmPs = Fast.Getter<object>(AccessTools.TypeByName("GameManager"), "PS");
                _getPref = AccessTools.Method(AccessTools.TypeByName("SPrefs"), "GetInt", new[] { typeof(string) });
                _hackGarage = AccessTools.Method(_gswT, "HackedOpen"); _hacked = Fast.Getter<bool>(_gswT, "wasHacked");
                _panelTimer = Fast.Setter<float>(_panelT, "reenableTime"); _fuseTimer = Fast.Setter<float>(_fuseT, "timeUp");
                _elockT = AccessTools.TypeByName("ElectricLock"); _weldT = AccessTools.TypeByName("WeldDoor");
                _elocked = Fast.Getter<bool>(_elockT, "locked"); _elockDoors = Fast.Getter<object>(_elockT, "doorsToUnlock"); _disableLock = AccessTools.Method(_elockT, "DisableLock");
                _weldDoors = Fast.Getter<object>(_weldT, "Doors_To_Unlock"); _weldIndicator = Fast.Getter<object>(_weldT, "indicator"); _weldProgress = Fast.Getter<float>(_weldT, "weld_progress");
                var missing = Missing();
                if (missing != null) { _log.Error("INTERACT original members missing (" + missing + "): shared panels / switches / garages / safes disabled (they stay local)"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.w114interact");
                var targets = new object[][]
                {
                    new object[] { _beginMini, "BeginPre", null },
                    new object[] { AccessTools.Method(_miniT, "Detach_Cable"), null, "CablePost" },
                    new object[] { AccessTools.Method(_miniT, "Failure"), null, "FailurePost" },
                    new object[] { _closeMini, "ClosePre", null },
                    new object[] { _panelDeactivate, "PanelGate", "PanelPost" },
                    new object[] { _puzzleStart, "PuzzlePre", null },
                    new object[] { _puzzleEnd, null, "PuzzleEnd" },
                    new object[] { _place, "MailPre", null },
                    new object[] { _retrieve, "MailPre", null },
                    new object[] { _hackGarage, null, "HackPost" },
                    new object[] { _flip, null, "FlipPost" },
                    new object[] { _powerOff, null, "PowerOffPost" },
                    new object[] { AccessTools.Method(_gswT, "SwitchGarage"), null, "GaragePost" },
                    new object[] { AccessTools.Method(_gswT, "SwitchGarageNPC"), "GarageNpcPre", "GaragePost" },
                    new object[] { _gdoorOpenM, null, "GarageDoorPost" },
                    new object[] { _gdoorCloseM, null, "GarageDoorPost" },
                    new object[] { _crackSafe, "CrackPre", null },
                    new object[] { _unlockSafe, "UnlockPre", null },
                    new object[] { AccessTools.Method(_masterT, "StopCracking"), "StopPre", null },
                    new object[] { _disableLock, null, "LockPost" },
                    new object[] { AccessTools.Method(_elockT, "Start"), null, "LockStarted" },
                    new object[] { AccessTools.Method(_panelT, "Start"), null, "PanelStarted" },
                    new object[] { AccessTools.Method(_weldT, "Update"), "WeldPre", null },
                };
                foreach (var t in targets) if (t[0] == null) throw new Exception("original method missing (index " + Array.IndexOf(targets, t) + ")");
                foreach (var t in targets)
                    _h.Patch((MethodBase)t[0], prefix: t[1] != null ? new HarmonyMethod(typeof(InteractSync), (string)t[1]) : null, postfix: t[2] != null ? new HarmonyMethod(typeof(InteractSync), (string)t[2]) : null);
                if (_host) world.Host.InteractionCatalog = HostLootCatalogs.InteractionKnown;
                MailInit();
                world.ProposalResultHook18 = OnProposalResult;
                node.RemoteDisconnected += OnDisconnected;
                _ok = true; Instance = this;
                _log.Info("INTERACT shared security panels / light switches / fuse boxes / garage switches + doors / safes ready (" + targets.Length + " original hooks, " + (_host ? "host book" : "client proposals") + ")");
            }
            catch (Exception ex)
            {
                _log.Error("INTERACT init failed: shared interactables disabled (rolled back)", ex);
                try { if (_h != null) _h.UnpatchSelf(); } catch { }
                _h = null; _ok = false;
            }
        }

        static string Missing()
        {
            var l = new List<string>();
            if (_panelT == null || _miniT == null || _lightT == null || _fuseT == null || _gswT == null || _gdoorT == null || _safeT == null || _masterT == null) l.Add("types");
            if (_laptop == null || _currentHack == null || _laptopPanel == null) l.Add("HackingLaptop");
            if (_mailDue == null || _mailPref == null || _canPlace == null || _checkMail == null || _setPref == null || _getPref == null || _mailNumber == null || _mailHours == null || _mailGmPs == null) l.Add("MailBox");
            if (_hacked == null || _panelTimer == null || _fuseTimer == null) l.Add("garage and timers");
            if (_working == null || _complete == null || _advance == null || _setComplete == null || _setAdvance == null) l.Add("SecurityPanel fields");
            if (_won == null || _miniPanel == null || _beginMini == null || _closeMini == null || _panelDeactivate == null) l.Add("panel minigame");
            if (_lightObj == null || _flip == null) l.Add("LightSwitch"); if (_fuseOff == null || _powerOff == null) l.Add("FuseBoxSwitch");
            if (_gswOpen == null || _setGswOpen == null || _gswOpenGarage == null) l.Add("Garage_Switch");
            if (_gdoorOpen == null || _gdoorOpenM == null || _gdoorCloseM == null) l.Add("GarageDoor");
            if (_unlockSafe == null || _crackSafe == null || _masterSc == null) l.Add("SafeCrack / SafeMaster");
            if (_elocked == null || _elockDoors == null || _disableLock == null) l.Add("ElectricLock");
            if (_weldDoors == null || _weldIndicator == null || _weldProgress == null) l.Add("WeldDoor");
            return l.Count == 0 ? null : string.Join(", ", l.ToArray());
        }

        // ================================================================ readiness (SELFTEST)
        internal string ReadinessProblem() { return !_ok ? "interactables NOT READY (original members / hooks)" : !_ready ? null : _map == null ? "interaction census missing" : _map.Problem; }

        // ================================================================ identity
        bool TryId(Component c, ObjectKind k, out InteractRequest r)
        {
            r = default(InteractRequest);
            var census = WorldCensus.Instance; WorldObjectId id;
            if (!_ok || !_ready || c == null || census == null || !census.TryObjectId(c, k, out id) || id.Namespace != _region) return false;
            r = new InteractRequest { Ns = _region, Epoch = _epoch, Kind = k, Hash = id.Hash };
            return true;
        }

        // ================================================================ local actions
        // Host: decided at once; client: proposed (the original already ran here for instant actions; a refusal re-applies the
        // committed state). Returns false when the object is not shared (original stays local).
        bool Local(Component c, ObjectKind k, InteractOp op, byte state, byte aux, Action ok, Action no, out bool sync, int due = 0)
        {
            sync = false; InteractRequest r;
            if (!TryId(c, k, out r)) { _localOnly++; return false; }
            r.Op = op; r.State = state; r.Aux = aux; r.Due = due;
            if (op == InteractOp.Set) _captured++;
            return Submit(r, ok, no, out sync);
        }
        bool Submit(InteractRequest r, Action ok, Action no, out bool sync)
        {
            sync = false; var op = r.Op;
            if (_host)
            {
                string why = null; var wh = _world.Host;
                var code = wh != null ? wh.Interact(_me, r, Now, out why) : ProposalCode.Busy; if (wh == null) why = "no host book";
                _world.FlushOutbox(); sync = true;
                if (code == ProposalCode.Accepted || code == ProposalCode.Unchanged) { _accepted++; Note(r, "P1 " + code); if (ok != null) ok(); }
                else { _refused++; _log.Info("INTERACT " + r + " by P1 refused: " + code + " (" + why + ")"); if (no != null) no(); MarkRetry(); }
                return true;
            }
            if (!_node.IsConnected || !_world.Synced) { _localOnly++; return false; }
            uint pid = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.InteractTxn, Value = r.ToBytes() });
            _pend[pid] = new Pend { R = r, Ok = ok, No = no, At = Now }; _pendKeys.Add(Key(r.Kind, r.Hash)); _proposals++;
            if (op != InteractOp.Progress) _log.Info("INTERACT " + r + " proposed #" + pid);
            return true;
        }

        void Note(InteractRequest r, string who) { if (r.Op != InteractOp.Progress) _log.Info("INTERACT " + r + " " + who); }
        void MarkRetry() { _retryAt = Now + 0.2; _seenHead = uint.MaxValue; }

        internal bool OnProposalResult(uint id, ProposalCode code)
        {
            Pend p; if (!_pend.TryGetValue(id, out p)) return false;
            _pend.Remove(id); _pendKeys.Remove(Key(p.R.Kind, p.R.Hash));
            if (!_ready || p.R.Ns != _region || p.R.Epoch != _epoch) return true;
            MarkRetry();
            if (p.R.Op == InteractOp.Reserve && (p.Interrupted || DeathSync.LocalDown))
            {
                if (code == ProposalCode.Accepted) CancelReservation(p.R);
                if (p.No != null) Safe(p.No);
                return true;
            }
            if (code == ProposalCode.Accepted || code == ProposalCode.Unchanged) { _accepted++; Note(p.R, "#" + id + " " + code); if (p.Ok != null) Safe(p.Ok); }
            else { _refused++; _log.Info("INTERACT " + p.R + " #" + id + " refused by the host: " + code); if (p.No != null) Safe(p.No); MarkRetry(); }
            return true;
        }

        void Safe(Action a) { try { a(); } catch (Exception ex) { _log.Error("INTERACT continuation failed", ex); } }

        // Only this player's reservations. In-flight accepts must release instead of starting the rig after respawn.
        internal void Interrupted()
        {
            foreach (var p in _pend.Values) p.Interrupted = true;
            foreach (var e in _committed.Values)
                if (e.Holder == _me)
                    CancelReservation(new InteractRequest { Ns = _region, Epoch = _epoch, Kind = e.Kind, Hash = e.Hash });
        }

        internal bool ClosePanelRig()
        {
            var c = _activeRig; _activeRig = null;
            if (c == null) return false;
            CancelMinigame(c, "arrest");
            return true;
        }

        void OnDisconnected(string why)
        {
            _appliedRev.Clear(); _pages.Clear(); _seenHead = uint.MaxValue; MailReset();
            if (_host && _world.Host != null) { _world.Host.InteractReleaseAbsent(2, false); _world.FlushOutbox(); }
            foreach (var p in _pend.Values) if (p.No != null) Safe(p.No);
            _pend.Clear(); _pendKeys.Clear();
        }

        // ================================================================ hooks
        static bool Applying { get { return _applying > 0; } }

        // PlayerScript.Update 5BE2 / 5C76 already checked the tag, interact key and placement prompt.
        // Reserve before item 51 changes hands. Only the initiating PC runs PlaceCamera / RetrieveCamera.
        static bool MailPre(object __instance, MethodBase __originalMethod)
        {
            var i = Instance; if (i == null || Applying) return true;
            var c = __instance as Component; InteractRequest r;
            if (!i.TryId(c, ObjectKind.MailBox, out r)) return !i._node.IsConnected;
            bool place = __originalMethod.Name == "PlaceCamera";
            if ((place && !_canPlace(c)) || i._pendKeys.Contains(Key(r.Kind, r.Hash))) return false;
            bool sync;
            i.Local(c, r.Kind, InteractOp.Reserve, place ? (byte)1 : (byte)0, 0,
                () => i.MailGranted(c, place), null, out sync, _mailNumber(c));
            return false;
        }

        void MailGranted(Component c, bool place)
        {
            if (c == null) return;
            bool sync; int before = _mailDue(c);
            if (DeathSync.LocalDown || !c.gameObject.activeInHierarchy ||
                (place ? !_canPlace(c) || before != 0 || c.tag != "MailBox" : before <= 0 || c.tag != "MailBox_Retrieve"))
            {
                Local(c, ObjectKind.MailBox, InteractOp.Release, 0, 0, null, null, out sync, _mailNumber(c));
                return;
            }
            _applying++;
            try { (place ? _place : _retrieve).Invoke(c, null); }
            finally { _applying--; }
            int due = _mailDue(c);
            Local(c, ObjectKind.MailBox, due == before ? InteractOp.Release : InteractOp.Set,
                due > 0 ? (byte)1 : (byte)0, due > 0 ? (byte)Mathf.Clamp(due - OwnHours(), 1, MailRules.Hours) : (byte)0, null, null, out sync, _mailNumber(c));
        }

        // ---- security panel ----
        // HackingLaptop.Update stores its own GameObject before asking PlayerScript to load HackingPuzzle.
        // Leave every other original puzzle (ATM, device, etc.) alone.
        static bool PuzzlePre(object __instance)
        {
            var i = Instance; if (i == null || i._startingPuzzle) return true;
            var laptop = _laptop(__instance) as Component;
            if (laptop == null || _currentHack(__instance) as GameObject != laptop.gameObject) return true;
            var panel = _laptopPanel(laptop) as Component;
            InteractRequest r;
            if (!i.TryId(panel, ObjectKind.SecurityPanel, out r)) return !i._node.IsConnected;
            if (i._puzzlePanel != null || i._pendKeys.Contains(Key(r.Kind, r.Hash))) return false;
            bool sync;
            i.Local(panel, r.Kind, InteractOp.Reserve, 0, 0, () =>
            {
                if (DeathSync.LocalDown || laptop == null || !laptop.gameObject.activeInHierarchy || panel == null ||
                    _laptopPanel(laptop) as Component != panel || !_working(panel))
                { i.CancelReservation(r); return; }
                i._puzzlePanel = panel;
                i._startingPuzzle = true;
                try { _puzzleStart.Invoke(__instance, null); }
                finally { i._startingPuzzle = false; }
            }, null, out sync);
            return false;
        }

        static void PuzzleEnd()
        {
            var i = Instance; if (i == null || i._puzzlePanel == null) return;
            var panel = i._puzzlePanel; i._puzzlePanel = null;
            if (_working(panel)) i.ReleasePanel(panel, "laptop puzzle closed");
        }

        void CancelReservation(InteractRequest r)
        {
            if (!_ready || _region != r.Ns || _epoch != r.Epoch) return;
            r.Op = InteractOp.Release; r.State = r.Aux = 0; r.Due = 0;
            if (_host)
            {
                string why; _world.Host.Interact(_me, r, Now, out why); _world.FlushOutbox();
            }
            else if (_node.IsConnected && _world.Synced)
                _world.SendProposal(new StateEntry { Scope = StateScope.Session, Key = WorldKeys.InteractTxn, Value = r.ToBytes() });
        }

        static object _resumeMini;
        static bool BeginPre(object __instance, object __0)
        {
            var i = Instance; if (i == null || ReferenceEquals(_resumeMini, __instance)) { _resumeMini = null; return true; }
            var panel = __0 as Component; var mini = __instance as Component; i._activeRig = mini;
            try
            {
                bool sync; bool started = false;
                bool shared = i.Local(panel, ObjectKind.SecurityPanel, InteractOp.Reserve, 0, 0,
                    () => { started = true; if (!i._host) { i._reserved++; i.Resume(mini, panel); } else i._reserved++; },
                    () => { i.CancelMinigame(mini, "the panel is in use by the other player or already disarmed"); }, out sync);
                if (!shared) return true;            // not shared here: original
                if (sync) return started;            // host: decided now (refusal already closed the rig)
                return false;                        // client: waits for the host
            }
            catch (Exception ex) { i._log.Error("INTERACT panel reservation failed (original minigame)", ex); return true; }
        }

        void Resume(Component mini, Component panel)
        {
            if (panel == null) return;
            if (mini == null) { bool s; if (Local(panel, ObjectKind.SecurityPanel, InteractOp.Release, 0, 0, null, null, out s)) { _released++; _log.Info("INTERACT panel reservation released: the minigame was closed before the host answered"); } return; }
            _resumeMini = mini;
            try { _beginMini.Invoke(mini, new object[] { panel }); }
            finally { _resumeMini = null; }
        }

        void CancelMinigame(Component mini, string why)
        {
            _refused++;
            _log.Info("INTERACT security panel minigame closed: " + why + " (original Close_Minigame)");
            if (_activeRig == mini) _activeRig = null;
            if (mini != null) { _closing = true; try { _closeMini.Invoke(mini, null); } catch (Exception ex) { _log.Error("INTERACT Close_Minigame failed", ex); } finally { _closing = false; } }
        }
        static bool _closing;

        static void CablePost(object __instance, int __0)
        {
            var i = Instance; if (i == null || Applying || __0 < 0 || __0 > 7) return;
            var panel = _miniPanel(__instance) as Component; InteractRequest r;
            if (!i.TryId(panel, ObjectKind.SecurityPanel, out r)) return;
            InteractEntry e; byte aux = (byte)(i._committed.TryGetValue(Key(ObjectKind.SecurityPanel, r.Hash), out e) && e.Holder == i._me ? e.Aux : 0);
            aux |= (byte)(1 << __0); i._progress++;
            bool sync; i.Local(panel, ObjectKind.SecurityPanel, InteractOp.Progress, 0, aux, null, null, out sync);
        }

        static void FailurePost(object __instance) { var i = Instance; if (i != null) i.ReleasePanel(_miniPanel(__instance) as Component, "minigame failed (original police call on the hacker)"); }
        static void ClosePre(object __instance)
        {
            var i = Instance; if (i == null || _closing) return;
            i._activeRig = null;
            bool won; try { won = _won(__instance); } catch { won = false; }
            if (!won) i.ReleasePanel(_miniPanel(__instance) as Component, "minigame closed");
        }
        void ReleasePanel(Component panel, string why)
        {
            InteractRequest r; InteractEntry e;
            if (!TryId(panel, ObjectKind.SecurityPanel, out r) || !_committed.TryGetValue(Key(r.Kind, r.Hash), out e) || e.Holder != _me) return;
            bool sync; if (Local(panel, ObjectKind.SecurityPanel, InteractOp.Release, 0, 0, null, null, out sync)) { _released++; _log.Info("INTERACT panel " + r.Hash.ToString("X8") + " released: " + why); }
        }

        struct PanelFlags { public bool Complete, Advance, Saved; }
        static PanelFlags _flags;
        // Both the laptop and the cable rig reach PanelDeactivate. Commit before the native mission and garage writes.
        static bool PanelGate(object __instance)
        {
            var i = Instance;
            if (i != null && !Applying)
            {
                if (i._puzzlePanel != null && i._puzzlePanel != __instance as Component) return false;
                bool sync;
                if (i.Local(__instance as Component, ObjectKind.SecurityPanel, InteractOp.Set, InteractRules.PanelDisarmed, 0, null, null, out sync)) return false;
            }
            PanelPre(__instance);
            return true;
        }

        static void PanelPre(object __instance)
        {
            var i = Instance; _flags = default(PanelFlags);
            if (i == null) return;
            // client (replica or actor in a shared region): the host's own PanelDeactivate (replica of this result) runs the
            // story / mission step once; the client copy keeps every world effect but not the step
            InteractRequest r;
            if (!i._host && i.TryId(__instance as Component, ObjectKind.SecurityPanel, out r))
            {
                _flags = new PanelFlags { Complete = _complete(__instance), Advance = _advance(__instance), Saved = true };
                _setComplete(__instance, false); _setAdvance(__instance, false);
            }
        }
        static void PanelPost(object __instance)
        {
            var i = Instance; if (i == null) return;
            if (_flags.Saved) { _setComplete(__instance, _flags.Complete); _setAdvance(__instance, _flags.Advance); _flags = default(PanelFlags); }
            // A skipped original also runs the Harmony postfix. Never submit twice.
        }

        // ---- light switch / fuse box ----
        static void FlipPost(object __instance)
        {
            var i = Instance; if (i == null || Applying) return;
            bool sync; i.Local(__instance as Component, ObjectKind.LightSwitch, InteractOp.Set, LightOn(__instance) ? InteractRules.On : InteractRules.Off, 0, null, null, out sync);
        }
        static bool LightOn(object ls) { var go = _lightObj(ls) as GameObject; return go != null && go.activeSelf; }
        static void PowerOffPost(object __instance)
        {
            var i = Instance; if (i == null || Applying) return;
            bool sync; i.Local(__instance as Component, ObjectKind.FuseBox, InteractOp.Set, InteractRules.On, 0, null, null, out sync);
        }

        // ---- garages ----
        static bool GarageNpcPre(object __instance)
        {
            var i = Instance; if (i == null || Applying) return true;
            var w = WorldObjectSync.Instance; int ns = Regions.None; ushort ep = 0; byte owner = 0;
            InteractRequest r;
            if (w == null || !w.TryReadyRegion(out ns, out ep, out owner) || !i.TryId(__instance as Component, InteractRules.GarageSwitch, out r)) return true;
            var ner = NerWorld.Instance;
            if (ner != null && ner.Live) return ner.Role == NerRole.Owner;
            return owner == 0 || owner == i._me;   // NPC garage use belongs to the region's simulation owner (its NPCs act; observed copies do not)
        }
        static void HackPost(object __instance)
        {
            var i = Instance; if (i == null || (Applying && !i._host)) return;
            bool sync; i.Local(__instance as Component, InteractRules.GarageSwitch, InteractOp.Set,
                _gswOpen(__instance) ? (byte)1 : (byte)0, _hacked(__instance) ? (byte)1 : (byte)0, null, null, out sync);
        }
        static void GaragePost(object __instance, bool __runOriginal)
        {
            var i = Instance; if (i == null || Applying || !__runOriginal) return;
            bool sync; i.Local(__instance as Component, InteractRules.GarageSwitch, InteractOp.Set, _gswOpen(__instance) ? InteractRules.On : InteractRules.Off, _hacked(__instance) ? (byte)1 : (byte)0, null, null, out sync);
        }
        static void GarageDoorPost(object __instance)
        {
            var i = Instance; if (i == null || Applying) return;
            bool open; try { open = _gdoorOpen(__instance); } catch { return; }
            InteractEntry e; InteractRequest r;
            if (i.TryId(__instance as Component, InteractRules.GarageDoor, out r) && (i._pendKeys.Contains(Key(r.Kind, r.Hash)) || i._committed.TryGetValue(Key(r.Kind, r.Hash), out e) && e.State == (open ? 1 : 0))) return;   // GarageDoor.Update repeats its call every frame in range
            bool sync; i.Local(__instance as Component, InteractRules.GarageDoor, InteractOp.Set, open ? InteractRules.On : InteractRules.Off, 0, null, null, out sync);
        }

        // ---- safes ----
        static object _resumeSafe;
        static bool CrackPre(object __instance)
        {
            var i = Instance; if (i == null || ReferenceEquals(_resumeSafe, __instance)) { _resumeSafe = null; return true; }
            var c = __instance as Component;
            try
            {
                InteractRequest r; InteractEntry e;
                if (i.TryId(c, ObjectKind.Safe, out r) && i._committed.TryGetValue(Key(r.Kind, r.Hash), out e) && e.Holder == i._me) return true;   // ours already
                if (i._pendKeys.Contains(Key(ObjectKind.Safe, r.Hash))) return false;
                bool sync, go = false;
                bool shared = i.Local(c, ObjectKind.Safe, InteractOp.Reserve, 0, 0,
                    () => { i._reserved++; if (!i._host) { if (c == null) return; _resumeSafe = c; try { _crackSafe.Invoke(c, null); } finally { _resumeSafe = null; } } else go = true; },
                    () => { i._log.Info("INTERACT safe cracking refused: the safe is in use by the other player or already open"); }, out sync);
                if (!shared) return true;
                return sync && go;
            }
            catch (Exception ex) { i._log.Error("INTERACT safe reservation failed (original minigame)", ex); return true; }
        }
        static bool UnlockPre(object __instance)
        {
            var i = Instance; if (i == null || Applying) return true;
            bool sync;
            // Keep the original SafeCrack and collider until the host commits. Apply invokes UnlockSafe once.
            return !i.Local(__instance as Component, ObjectKind.Safe, InteractOp.Set, InteractRules.SafeOpen, 0, null, null, out sync);
        }
        static void StopPre(object __instance)
        {
            var i = Instance; if (i == null) return;
            var sc = _masterSc(__instance) as Component; InteractRequest r; InteractEntry e;
            if (sc == null || !i.TryId(sc, ObjectKind.Safe, out r) || !i._committed.TryGetValue(Key(r.Kind, r.Hash), out e) || e.Holder != i._me || e.State == InteractRules.SafeOpen) return;
            bool sync; if (i.Local(sc, ObjectKind.Safe, InteractOp.Release, 0, 0, null, null, out sync)) { i._released++; i._log.Info("INTERACT safe " + r.Hash.ToString("X8") + " released (cracking stopped)"); }
        }

        // ---- keypad and weld locks (0.1.9) ----
        // Every original way to open a keypad ends in DisableLock. The host also records the locks a replicated panel opened.
        static void LockPost(object __instance)
        {
            var i = Instance; if (i == null || (Applying && !i._host)) return;
            i.Unlocked(__instance as Component, ObjectKind.ElectricLock);
        }
        // WeldDoor.Update destroys the object in the call that sees 100 %: recorded before it.
        static void WeldPre(object __instance)
        {
            if (_weldProgress(__instance) < 100f) return;
            var i = Instance; if (i != null) i.Unlocked(__instance as Component, ObjectKind.WeldDoor);
        }
        void Unlocked(Component c, ObjectKind k)
        {
            InteractRequest r; InteractEntry e;
            if (!TryId(c, k, out r)) { _localOnly++; return; }
            long key = Key(k, r.Hash);
            if (_committed.TryGetValue(key, out e) && e.State == InteractRules.Unlocked || _owed.ContainsKey(key)) return;
            r.Op = InteractOp.Set; r.State = InteractRules.Unlocked; _captured++;
            bool sync; Submit(r, null, null, out sync);
            _owed[key] = r;   // the original cannot be undone here: offered again until the committed state shows it
        }
        int _owedTries;
        void OfferOwed()
        {
            if (_owed.Count == 0) { _owedTries = 0; return; }
            if (_owedTries > 20) return;
            foreach (var kv in _owed)
            {
                InteractEntry e;
                if (_committed.TryGetValue(kv.Key, out e) && e.State == InteractRules.Unlocked) { _owed.Remove(kv.Key); return; }
                if (_pendKeys.Contains(kv.Key)) continue;
                _owedTries++; bool sync; Submit(kv.Value, null, null, out sync); return;
            }
        }
        // The original Start of a late-activated object writes its locked / working default again: the committed state is applied after it.
        static void LockStarted() { var i = Instance; if (i != null) i.Reapply(ObjectKind.ElectricLock); }
        static void PanelStarted() { var i = Instance; if (i != null) i.Reapply(ObjectKind.SecurityPanel); }
        void Reapply(ObjectKind k)
        {
            if (!_ready || _committed.Count == 0) return;
            bool any = false;
            foreach (var kv in _committed) if (kv.Value.Kind == k && _appliedRev.Remove(kv.Key)) any = true;
            if (!any) return;
            for (int p = 0; p < InteractRules.MaxPages; p++) _pages.Remove(_pageNames[(byte)k, p]);
            MarkRetry();
        }
        static bool TaggedElectric(object doors)
        {
            var a = doors as Array; if (a == null) return false;
            foreach (var o in a) { var d = o as Component; if (d != null && d.CompareTag("ElectricDoor")) return true; }
            return false;
        }

        // ================================================================ per frame
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            var w = WorldObjectSync.Instance; int ns = Regions.None; ushort ep = 0; byte owner = 0;
            bool ready = w != null && w.TryReadyRegion(out ns, out ep, out owner) && ObjectStateRules.SupportedNamespace(ns);
            if (!ready) { ns = Regions.None; ep = 0; owner = 0; }
            if (ready != _ready || ns != _region || ep != _epoch)
            {
                _ready = ready; _region = ns; _epoch = ep; _committed.Clear(); _seenHead = uint.MaxValue; _map = null; _appliedRev.Clear(); _pages.Clear(); _byKey.Clear(); _mapCount = 0; _pend.Clear(); _pendKeys.Clear(); _owed.Clear();
                if (ready) _log.Info("INTERACT region " + Regions.Name(ns) + " epoch " + ep + " shared");
            }
            if (now >= _nextPoll) { if (_host) HostReleaseAbsent(); MailTick(); if (!ready) _nextPoll = now + 1; }
            if (!ready) return;
            var census = WorldCensus.Instance;
            var map = census == null ? null : census.Interactions(_region);
            if (map != _map) BuildMap(map);
            foreach (var kv in _pend) if (now - kv.Value.At > 8) { _log.Info("INTERACT " + kv.Value.R + " #" + kv.Key + " timed out"); if (kv.Value.No != null) Safe(kv.Value.No); _pendKeys.Remove(Key(kv.Value.R.Kind, kv.Value.R.Hash)); _pend.Remove(kv.Key); break; }
            var reg = _world.Registry;
            if (reg.HeadRev != _seenHead || (_retryAt > 0 && now >= _retryAt)) { _seenHead = reg.HeadRev; _retryAt = -1; ReadAndApply(); }
            if (now >= _nextPoll)
            {
                _nextPoll = now + 1.0;
                OfferOwed(); MailShow();
                var ner = NerWorld.Instance;
                if (ner == null ? _host : ner.SimulatesLocalRegion) HostRearm();
            }
            if (now >= _nextStats) { _nextStats = now + 60; _log.Info("PERF " + Stats); }
        }

        void BuildMap(WorldCensus.InteractionMap map)
        {
            _byKey.Clear(); _map = map; _mapCount = 0;
            _appliedRev.Clear(); _pages.Clear(); _seenHead = uint.MaxValue;
            if (map == null) return;
            if (_host) _mailHost.Discover();   // another save may have been loaded
            foreach (var o in map.Items) if (InteractRules.Supported(o.Kind) && o.Comp != null) { _byKey[Key(o.Kind, o.Id.Hash)] = o.Comp; _mapCount++; }
            _log.Info("INTERACT " + Regions.Name(_region) + ": " + _mapCount + " shared interactables (panels, light switches, fuse boxes, garages, safes)");
        }

        void ReadAndApply()
        {
            var reg = _world.Registry; int deferred = 0;
            foreach (var k in InteractRules.Kinds)
                for (int p = 0; p < InteractRules.MaxPages; p++)
                {
                    string name = _pageNames[(byte)k, p];
                    var e = reg.Get(StateScope.Region, _region, name); ushort ep; uint previous;
                    if (e == null || (_pages.TryGetValue(name, out previous) && previous >= e.Rev)) continue;
                    int before = deferred;
                    if (!InteractPage.TryRead(e.Value, out ep, _page) || ep != _epoch) continue;
                    foreach (var x in _page)
                    {
                        if (x.Kind != k) continue;
                        long key = Key(x.Kind, x.Hash); uint revision;
                        if (_appliedRev.TryGetValue(key, out revision) && revision >= e.Rev) continue;
                        InteractEntry had; bool known = _committed.TryGetValue(key, out had);
                        _committed[key] = x;
                        if (known && had.Aux != x.Aux && x.Holder != 0 && x.Holder != _me) _log.Info("INTERACT panel " + x.Hash.ToString("X8") + " cables detached by P" + x.Holder + ": mask 0x" + x.Aux.ToString("X2"));
                        if (_pendKeys.Contains(key)) { _appliedRev.Remove(key); deferred++; continue; }
                        Component c; if (!_byKey.TryGetValue(key, out c) || c == null) continue;
                        if (known && had.State == x.State && had.Aux == x.Aux && had.Due == x.Due && _appliedRev.ContainsKey(key)) { _appliedRev[key] = e.Rev; continue; }
                        if (!Apply(x, c)) { _appliedRev.Remove(key); deferred++; }
                        else _appliedRev[key] = e.Rev;
                    }
                    if (deferred == before) _pages[name] = e.Rev;
                }
            if (deferred > 0) { _deferred += deferred; _retryAt = Now + 1.0; }
        }

        // false = could not apply now (retry)
        bool Apply(InteractEntry x, Component c)
        {
            _applying++;
            try
            {
                switch (x.Kind)
                {
                    case ObjectKind.MailBox:
                        return true;   // reservation only; the camera itself is the region independent "wmail" record (MailShow)
                    case ObjectKind.SecurityPanel:
                        if (x.State == InteractRules.PanelArmed && !_working(c) && x.Holder == 0) _panelTimer(c, 0f);
                        if (x.State == InteractRules.PanelDisarmed && _working(c)) { _panelDeactivate.Invoke(c, null); Applied(x, c, "original PanelDeactivate (cameras / alarms / locks / lasers / garages off" + (_host ? "; host story / mission step" : "") + ")"); }
                        return true;
                    case ObjectKind.LightSwitch:
                    {
                        var go = _lightObj(c) as GameObject; if (go == null) return true;
                        bool on = go.activeSelf; if (on == (x.State == InteractRules.On)) return true;
                        var parent = go.transform.parent;
                        if (parent != null && !parent.gameObject.activeInHierarchy) return false;   // culled interior: FlipSwitch reads activeInHierarchy
                        _flip.Invoke(c, null); Applied(x, c, "original FlipSwitch");
                        return true;
                    }
                    case ObjectKind.FuseBox:
                        if (x.State == InteractRules.Off && _fuseOff(c)) _fuseTimer(c, 0f);
                        if (x.State == InteractRules.On && !_fuseOff(c)) { _powerOff.Invoke(c, null); Applied(x, c, "original PowerOff"); }
                        return true;
                    case InteractRules.GarageSwitch:
                    {
                        if ((x.Aux & 1) != 0 && !_hacked(c)) _hackGarage.Invoke(c, null);
                        bool want = x.State == InteractRules.On; if (_gswOpen(c) == want) return true;
                        _setGswOpen(c, want); _gswOpenGarage.Invoke(c, new object[] { false });
                        var a = c.GetComponent<AudioSource>(); if (a != null) a.Play();
                        Applied(x, c, "original isOpen + OpenGarage(false) + switch sound");
                        return true;
                    }
                    case InteractRules.GarageDoor:
                    {
                        bool want = x.State == InteractRules.On; if (_gdoorOpen(c) == want) return true;
                        (want ? _gdoorOpenM : _gdoorCloseM).Invoke(c, null); Applied(x, c, want ? "original OpenGarage" : "original CloseGarage");
                        return true;
                    }
                    case ObjectKind.ElectricLock:
                        // two keypads can share one door: the door tag decides, not only this lock's own flag
                        if (x.State == InteractRules.Unlocked && (_elocked(c) || TaggedElectric(_elockDoors(c)))) { _disableLock.Invoke(c, null); Applied(x, c, "original DisableLock (its doors usable)"); }
                        return true;
                    case ObjectKind.WeldDoor:
                    {
                        if (x.State != InteractRules.Unlocked || _weldProgress(c) >= 100f) return true;
                        // WeldDoor.Update IL without invScript.openedLocks: that statistic belongs to the player who cut it
                        var doors = _weldDoors(c) as Transform[]; if (doors != null) foreach (var d in doors) if (d != null) d.tag = "Door";
                        var ind = _weldIndicator(c) as GameObject; if (ind != null) ind.SetActive(false);
                        Applied(x, c, "doors usable, weld lock removed"); _byKey.Remove(Key(x.Kind, x.Hash));
                        UnityEngine.Object.Destroy(c.gameObject);
                        return true;
                    }
                    case ObjectKind.Safe:
                        if (x.State == InteractRules.SafeOpen && c) { _unlockSafe.Invoke(c, null); Applied(x, c, "original UnlockSafe (safe door usable, its contents are shared world loot)"); _byKey.Remove(Key(x.Kind, x.Hash)); }
                        return true;
                }
                return true;
            }
            catch (Exception ex) { _log.Error("INTERACT apply " + x + " failed", ex); return false; }
            finally { _applying--; }
        }

        void Applied(InteractEntry x, Component c, string how) { _applied++; _log.Info("INTERACT " + x + " '" + c.name + "' applied: " + how); }

        // host: the original timers re-arm panels / restore power on every PC; the host commits it
        void HostRearm()
        {
            foreach (var kv in _committed)
            {
                var x = kv.Value; Component c;
                if (!_appliedRev.ContainsKey(kv.Key) || _pendKeys.Contains(kv.Key)) continue;
                if (!_byKey.TryGetValue(kv.Key, out c) || c == null) continue;
                bool sync;
                if (x.Kind == ObjectKind.SecurityPanel && x.State == InteractRules.PanelDisarmed && _working(c)) { Local(c, x.Kind, InteractOp.Set, InteractRules.PanelArmed, 0, null, null, out sync); return; }
                if (x.Kind == ObjectKind.FuseBox && x.State == InteractRules.On && !_fuseOff(c)) { Local(c, x.Kind, InteractOp.Set, InteractRules.Off, 0, null, null, out sync); return; }
            }
        }

        int _lastHostRegion = Regions.None, _lastClientRegion = Regions.None;
        void HostReleaseAbsent()
        {
            var wh = _world.Host; if (wh == null) return;
            bool conn = _node.IsConnected;
            int p1 = wh.RegionOf(1), p2 = conn ? wh.RegionOf(2) : Regions.None;
            int n = 0;
            if (p1 != _lastHostRegion) n += wh.InteractReleaseAbsent(1, true);
            if (p2 != _lastClientRegion) n += wh.InteractReleaseAbsent(2, conn);
            _lastHostRegion = p1; _lastClientRegion = p2;
            if (n != 0) { _released += n; _world.FlushOutbox(); _log.Info("INTERACT released " + n + " absent reservations"); }
        }

        internal string Stats { get { return "INTERACT_STATS mapped " + _mapCount + " committed " + _committed.Count + " captured " + _captured + " applied " + _applied + " deferred " + _deferred + " reserved " + _reserved + " refused " + _refused + " released " + _released + " cableProgress " + _progress + " proposals " + _proposals + " accepted " + _accepted + " localOnly " + _localOnly + (_host && _world.Host != null ? " | book " + _world.Host.InteractBook.Count + " acc " + _world.Host.InteractBook.Accepted + " ref " + _world.Host.InteractBook.Refused + " expired " + _world.Host.InteractBook.Expired : ""); } }

        public void Dispose()
        {
            if (Instance == this) Instance = null;
            try { _node.RemoteDisconnected -= OnDisconnected; } catch { }
            if (_host && _world.Host != null) { _world.Host.InteractionCatalog = null; _world.Host.Mail = null; }
            if (_world.ProposalResultHook18 == (Func<uint, ProposalCode, bool>)OnProposalResult) _world.ProposalResultHook18 = null;
            try { if (_h != null) _h.UnpatchSelf(); } catch { }
            _h = null; _ok = false;
        }
    }
}
