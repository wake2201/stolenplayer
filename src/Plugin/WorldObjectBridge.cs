// W4.2B replica bridge: applies an AUTHORIZED door / lock / window state to the local copy of the original objects using
// only their state and presentation paths. It never calls an original method that has gameplay consequences: no
// Lockpick.DoorUnlock / DoorUnlockKey / BreakPadlock, no LockedWindow.UnlockWindow / BrokeWindow / CheckAlarm, no Door.Use /
// SlowFailed / ResetLock, no StartPoliceChase / AlertNPCs / MakeNoise / Mission_Complete / AdvanceStory, no tool wear
// (source-scanned by tests/W42BTests.cs). Originals it does call (all side-effect free, verified IL in
// internal system notes): Door.OpenOnStartt (snap open + Resett), Door.Resett, Door.OpenDestroyed (sound + swing +
// brokeHinge, no player access), Lockpick.RelockDoor (tags / was_locked / collider only).
//
// Mirrored IL:
//   - Swing      = Door.Use IL_0031..IL_0098 + clip (minus PCB/PMB/MakeNoise/noNoise of the local player) - as Phase A.
//   - SnapClosed = Door.Update closing branch end pose (SaveRot / SaveRotVector / SavePos) + Resett.
//   - Unlock     = Lockpick.DoorUnlock IL_004e..IL_00ad (own tag Untagged; per door enabled, was_locked, tag Door,
//                  requires_key = false; Disable_This_Collider) - minus story (IL_0001..0044) and openedLocks (IL_00b3..).
//   - KeyUnlock  = Door.Unlock_Key per door (requires_key = false, tag = set_tag_after_unlock without the 0.5 s delay, unlock clip).
//   - Padlock    = Lockpick.BreakPadlock IL_0001..IL_0079 minus MakeNoise (IL_007c..).
//   - Glass      = LockedWindow.UnlockWindow IL_0010..IL_00b8 / UnlockWindowNoAlarm / BrokeWindow IL_0015..IL_0164 minus
//                  CheckAlarm, AlertNPCsOnPossesion, MakeNoise and Mission_Complete.
//   - Shatter    = DestroyObject.Destroy_Thing IL_000b..IL_00d7 (W2A): destroyed = true, own BoxCollider / MeshCollider
//                  destroyed, destroyed_objects activated (+ detached when detach_destroyed), normal_objects deactivated -
//                  minus the PlayerScript lookup / dust_spawn copy (IL_0012..IL_0029), the NPC alert around the LOCAL
//                  player (IL_005f..IL_0065) and the mission completion (IL_00a3..IL_00b6). Silent (late join / region
//                  ready) additionally stops the AudioSource on each activated destroyed_objects root (playOnAwake).
//   - OpenLocker = ParcelCode.OpenLocker IL_0000..IL_0013 (W2B: wasOpened on the ParcelCode whose lockerTransform is this
//                  locker, and on the ParcelLocker; its Update lerps the door open) + ParcelContainer.openSound like
//                  ParcelMinigame.PressNumberButton IL_0171 - minus Inventory.parcelsOpened++ (the actor's own statistic) and
//                  QuitMinigame. Silent (region ready / late join): no sound.
//   - hasAlarm is cleared before any retag: Lockpick.Update would otherwise start a police chase for THIS player when the
//     lock's own tag becomes "Door" (the actor's original path already consumed that alarm).
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class WorldObjectBridge
    {
        public static bool Applying;   // the hooks ignore calls made while the bridge applies a replica
        public readonly bool Ok;
        public readonly Type DoorT, LockpickT, WindowT, MissionItemT, BreakT;
        public readonly bool BreakOk;   // W2A: DestroyObject members found (doors / locks / windows do not depend on it)
        public readonly Type LockerT, ParcelContainerT; public readonly bool LockerOk;   // W2B parcel lockers
        public readonly Type CamT; public readonly bool CamOk;                            // W6B security cameras
        readonly Func<object, bool> _camPerma; readonly Func<object, object> _camVlb; readonly Action<object, float> _camDisable;

        // Door
        readonly Func<object, bool> _open, _opening, _canUse, _broken, _slowly, _rotateOpen, _useVector, _moveOpen;
        readonly Func<object, bool>[] _special;
        readonly Action<object, bool> _setOpen, _setByPlayer, _setOpening, _setCanUse, _setBroken, _setRequiresKey, _setWasLocked;
        readonly Func<object, bool> _wasLocked;
        readonly Action<object, float> _setSpeed; readonly Func<object, float> _speedMul, _maxVolume, _slowMul;
        readonly Func<object, AudioSource> _sound; readonly Func<object, AudioClip> _clipOpen, _clipClose, _clipSqueak, _clipUnlock;
        readonly Func<object, Quaternion> _saveRot; readonly Func<object, Vector3> _saveRotVec, _savePos;
        readonly Func<object, string> _tagAfterUnlock;
        readonly Action<object> _openOnStart, _resett, _openDestroyed;
        // Lockpick
        readonly Func<object, object> _lpDoors; readonly Func<object, bool> _lpPadlock, _lpDisableCollider, _lpStory, _lpTut; readonly Func<object, string> _lpStoryName;
        readonly Action<object, bool> _lpSetAlarm; readonly Func<object, GameObject> _lpDust; readonly Action<object> _relockDoor;
        // LockedWindow
        readonly Func<object, GameObject[]> _windows; readonly Func<object, bool> _noDoor, _unconvex, _instGlass, _brokeGlass, _lwMission, _lwTut;
        readonly Action<object, bool> _setBrokeGlass, _lwSetAlarm; readonly Func<object, GameObject> _enterables;
        // DestroyObject (W2A)
        readonly Func<object, bool> _doDestroyed, _doDetach, _doMission; readonly Action<object, bool> _doSetDestroyed;
        readonly Func<object, GameObject[]> _doNormal, _doBroken;
        // ParcelLocker / ParcelCode / ParcelStorage / ParcelContainer (W2B)
        readonly Func<object, bool> _plOpened; readonly Action<object, bool> _plSetOpened, _pcSetOpened;
        readonly Func<object, Transform> _pcLocker; readonly Func<object, object> _psCodes; readonly Func<object, AudioSource> _pcoSound;

        public WorldObjectBridge(InstanceLog log)
        {
            DoorT = AccessTools.TypeByName("Door"); LockpickT = AccessTools.TypeByName("Lockpick"); WindowT = AccessTools.TypeByName("LockedWindow"); MissionItemT = AccessTools.TypeByName("Mission_Item");
            var d = DoorT;
            _open = Fast.Getter<bool>(d, "isOpen"); _opening = Fast.Getter<bool>(d, "opening"); _canUse = Fast.Getter<bool>(d, "canUse"); _broken = Fast.Getter<bool>(d, "brokeHinge"); _slowly = Fast.Getter<bool>(d, "openingSlowly");
            _rotateOpen = Fast.Getter<bool>(d, "rotateOpen"); _useVector = Fast.Getter<bool>(d, "useVectorRotation"); _moveOpen = Fast.Getter<bool>(d, "moveOpen");
            // W4.2B.1: gates are entrance doors with the same Door mechanics (lock-gated, crowbar, slow use) and are shared.
            // W4.2C Phase B: furniture leaves (drawers, cupboards, fridges, file / glass cabinets, containers) are shared too
            // (same state machine, DoorTypes); only car doors (M5.0 vdoor) stay on their own path.
            var names = DoorTypes.FlagFields;
            _special = new Func<object, bool>[names.Length];
            bool specialOk = true;
            for (int i = 0; i < names.Length; i++) { _special[i] = Fast.Getter<bool>(d, names[i]); if (_special[i] == null) specialOk = false; }
            _setOpen = Fast.Setter<bool>(d, "isOpen"); _setByPlayer = Fast.Setter<bool>(d, "openedByPlayer"); _setOpening = Fast.Setter<bool>(d, "opening"); _setCanUse = Fast.Setter<bool>(d, "canUse");
            _setBroken = Fast.Setter<bool>(d, "brokeHinge"); _setRequiresKey = Fast.Setter<bool>(d, "requires_key"); _setWasLocked = Fast.Setter<bool>(d, "was_locked"); _wasLocked = Fast.Getter<bool>(d, "was_locked");
            _setSpeed = Fast.Setter<float>(d, "openSpeed"); _speedMul = Fast.Getter<float>(d, "speedMultiplier"); _maxVolume = Fast.Getter<float>(d, "maxVolume"); _slowMul = Fast.Getter<float>(d, "slowOpenSpeedMulti");
            _sound = Fast.Getter<AudioSource>(d, "DoorSound"); _clipOpen = Fast.Getter<AudioClip>(d, "DoorOpen"); _clipClose = Fast.Getter<AudioClip>(d, "DoorClose");
            _clipSqueak = Fast.Getter<AudioClip>(d, "DoorSqueak"); _clipUnlock = Fast.Getter<AudioClip>(d, "unlockSound");
            _saveRot = Fast.Getter<Quaternion>(d, "SaveRot"); _saveRotVec = Fast.Getter<Vector3>(d, "SaveRotVector"); _savePos = Fast.Getter<Vector3>(d, "SavePos");
            _tagAfterUnlock = Fast.Getter<string>(d, "set_tag_after_unlock");
            _openOnStart = Fast.Call0(d, "OpenOnStartt"); _resett = Fast.Call0(d, "Resett"); _openDestroyed = Fast.Call0(d, "OpenDestroyed");
            var lp = LockpickT;
            _lpDoors = Fast.Getter<object>(lp, "unlockDoor"); _lpPadlock = Fast.Getter<bool>(lp, "isPadlock"); _lpDisableCollider = Fast.Getter<bool>(lp, "Disable_This_Collider");
            _lpStory = Fast.Getter<bool>(lp, "on_unlock_advance_story"); _lpStoryName = Fast.Getter<string>(lp, "story_name"); _lpTut = Fast.Getter<bool>(lp, "is_tutorial");
            _lpSetAlarm = Fast.Setter<bool>(lp, "hasAlarm"); _lpDust = Fast.Getter<GameObject>(lp, "SpawnDust"); _relockDoor = Fast.Call0(lp, "RelockDoor");
            var lw = WindowT;
            _windows = Fast.Getter<GameObject[]>(lw, "Windows"); _noDoor = Fast.Getter<bool>(lw, "noDoor"); _unconvex = Fast.Getter<bool>(lw, "unconvexCollider"); _instGlass = Fast.Getter<bool>(lw, "instantiateGlass");
            _brokeGlass = Fast.Getter<bool>(lw, "brokeGlass"); _setBrokeGlass = Fast.Setter<bool>(lw, "brokeGlass"); _lwSetAlarm = Fast.Setter<bool>(lw, "hasAlarm"); _enterables = Fast.Getter<GameObject>(lw, "enterablesEnable");
            _lwMission = Fast.Getter<bool>(lw, "complete_mission"); _lwTut = Fast.Getter<bool>(lw, "isTutorial");
            Ok = specialOk && _open != null && _opening != null && _canUse != null && _broken != null && _slowly != null && _rotateOpen != null && _useVector != null && _moveOpen != null
                && _setOpen != null && _setByPlayer != null && _setOpening != null && _setCanUse != null && _setBroken != null && _setRequiresKey != null && _setWasLocked != null && _wasLocked != null
                && _setSpeed != null && _speedMul != null && _maxVolume != null && _slowMul != null && _sound != null && _clipOpen != null && _clipClose != null && _clipSqueak != null && _clipUnlock != null
                && _saveRot != null && _saveRotVec != null && _savePos != null && _tagAfterUnlock != null && _openOnStart != null && _resett != null && _openDestroyed != null
                && _lpDoors != null && _lpPadlock != null && _lpDisableCollider != null && _lpStory != null && _lpStoryName != null && _lpTut != null && _lpSetAlarm != null && _lpDust != null && _relockDoor != null
                && _windows != null && _noDoor != null && _unconvex != null && _instGlass != null && _brokeGlass != null && _setBrokeGlass != null && _lwSetAlarm != null && _enterables != null
                && _lwMission != null && _lwTut != null;
            if (!Ok) log.Error("WOBJ original Door / Lockpick / LockedWindow members not found: shared doors, locks and windows disabled");
            BreakT = AccessTools.TypeByName("DestroyObject");
            if (BreakT != null)
            {
                _doDestroyed = Fast.Getter<bool>(BreakT, "destroyed"); _doSetDestroyed = Fast.Setter<bool>(BreakT, "destroyed"); _doDetach = Fast.Getter<bool>(BreakT, "detach_destroyed");
                _doMission = Fast.Getter<bool>(BreakT, "activate_mission_completion");
                _doNormal = Fast.Getter<GameObject[]>(BreakT, "normal_objects"); _doBroken = Fast.Getter<GameObject[]>(BreakT, "destroyed_objects");
            }
            BreakOk = BreakT != null && _doDestroyed != null && _doSetDestroyed != null && _doDetach != null && _doMission != null && _doNormal != null && _doBroken != null;
            if (!BreakOk) log.Error("WOBJ original DestroyObject members not found: shared breakables disabled (they stay local)");
            LockerT = AccessTools.TypeByName("ParcelLocker"); ParcelContainerT = AccessTools.TypeByName("ParcelContainer");
            var pcT = AccessTools.TypeByName("ParcelCode"); var psT = AccessTools.TypeByName("ParcelStorage");
            if (LockerT != null && pcT != null && psT != null && ParcelContainerT != null)
            {
                _plOpened = Fast.Getter<bool>(LockerT, "wasOpened"); _plSetOpened = Fast.Setter<bool>(LockerT, "wasOpened");
                _pcSetOpened = Fast.Setter<bool>(pcT, "wasOpened"); _pcLocker = Fast.Getter<Transform>(pcT, "lockerTransform");
                _psCodes = Fast.Getter<object>(psT, "parcelCodes"); _pcoSound = Fast.Getter<AudioSource>(ParcelContainerT, "openSound");
            }
            LockerOk = _plOpened != null && _plSetOpened != null && _pcSetOpened != null && _pcLocker != null && _psCodes != null && _pcoSound != null;
            if (!LockerOk) log.Error("WOBJ original ParcelLocker / ParcelCode members not found: shared parcel lockers disabled (they stay local)");
            CamT = AccessTools.TypeByName("SecurityCamera");
            if (CamT != null) { _camPerma = Fast.Getter<bool>(CamT, "disabledPerma"); _camVlb = Fast.Getter<object>(CamT, "vlb"); _camDisable = Fast.Call<float>(CamT, "DisableCamera"); }
            CamOk = CamT != null && _camPerma != null && _camVlb != null && _camDisable != null;
            if (!CamOk) log.Error("WOBJ original SecurityCamera members not found: shared camera disables off (they stay local)");
        }

        // ---------------- security cameras (W6B) ----------------
        public bool CamDisabled(Component c) { return _camPerma(c); }
        // DisableCamera dereferences vlb (set by the camera's first OnEnable): a camera that was never active here (culled
        // interior) cannot run it yet; the OnEnable postfix re-applies the committed state when it appears.
        public bool CamReady(Component c) { return c.gameObject.activeInHierarchy && _camVlb(c) != null; }
        // Replica / host application: the ORIGINAL SecurityCamera.DisableCamera(999) (= DisablePermamently): visuals, isDisabled,
        // disabledPerma and - on the host while its story step is current - onDisableAdvanceStory -> original AdvanceStory.
        // No actor effects live in it (the drone charge and sound belong to PlayerScript, the caller on the acting PC).
        public void CamDisable(Component c)
        {
            if (_camPerma(c)) return;
            Applying = true;
            try { _camDisable(c, 999f); }
            finally { Applying = false; }
        }

        // ---------------- readers ----------------
        public bool DoorOpen(Component d) { return _open(d); }
        public bool DoorBroken(Component d) { return _broken(d); }
        public bool DoorMoving(Component d) { return _opening(d); }
        public bool DoorSlow(Component d) { return _slowly(d); }
        public static bool DoorUsable(Component d) { return d.CompareTag("Door"); }
        public byte DoorBits(Component d) { return (byte)((_open(d) ? ObjectStateRules.DoorOpen : 0) | (_broken(d) ? ObjectStateRules.DoorBroken | ObjectStateRules.DoorOpen : 0)); }
        // W4.2C Phase B: type of a Door leaf from its original flags (DoorTypes.FlagFields order); shared = not a car door.
        public DoorType TypeOf(Component d) { var t = DoorType.None; for (int i = 0; i < _special.Length; i++) if (_special[i](d)) t |= (DoorType)(1 << i); return t; }
        public bool SharedDoor(Component d) { return !_special[0](d); }   // FlagFields[0] = isCarDoor (DoorTypes.Shared)

        // Lock state readable from the scene (late census / region start): fallen padlock or doors marked was_locked.
        public byte ReadLockState(Component lp)
        {
            if (_lpPadlock(lp)) { var rb = lp.GetComponent<Rigidbody>(); if (rb != null && !rb.isKinematic) return ObjectStateRules.LockPadlock; }
            var doors = _lpDoors(lp) as Array;
            if (doors != null) foreach (var o in doors) { var d = o as Component; if (d != null && _wasLocked(d)) return ObjectStateRules.LockUnlocked; }
            return ObjectStateRules.LockLocked;
        }

        // Story locks / mission windows (fail closed when the metadata is unreadable).
        // W9.3.3: a residence-mission object (no tutorial / story lock): counted through the shared mission step (MissionSync)
        public bool MissionObject(ObjectKind k, Component c)
        {
            if (c == null) return false;
            bool mi = MissionItemT != null && c.GetComponent(MissionItemT) != null;
            if (k == ObjectKind.LockedWindow) return !_lwTut(c) && (_lwMission(c) || mi);
            if (k == ObjectKind.Breakable) return BreakOk && (_doMission(c) || mi);
            return false;
        }

        // 0.1.3: a practice object (tutorial lock / window). Lockpick.DoorUnlock returns at IL_0044 right after its story step and
        // LockedWindow.Unlock* / BrokeWindow at IL_0000: it never changes, so it has no shared state. Every player practises on their
        // own original minigame, any number of times; only the listed story step is shared (StoryTriggers PracticeLock).
        public bool Practice(ObjectKind k, Component c) { return c != null && (k == ObjectKind.Lockpick ? _lpTut(c) : k == ObjectKind.LockedWindow && _lwTut(c)); }

        public bool StoryCritical(ObjectKind k, Component c)
        {
            if (c == null) return true;
            if (k == ObjectKind.Lockpick) return _lpStory(c) || !string.IsNullOrEmpty(_lpStoryName(c)) || _lpTut(c);
            if (k == ObjectKind.LockedWindow) return _lwMission(c) || _lwTut(c) || (MissionItemT != null && c.GetComponent(MissionItemT) != null);
            if (k == ObjectKind.Breakable) return !BreakOk || _doMission(c) || (MissionItemT != null && c.GetComponent(MissionItemT) != null);
            return false;
        }

        // ---------------- doors ----------------
        // Quick swing = Door.Use IL_0031..IL_0098 + clip. Slow swing (W4.2B.1) = the original hold-E motion of Door.Update:
        // the replica keeps openingSlowly FALSE (the slow branch writes the local HUD fill PS.SlowOpen and, with canUse, the
        // LOCAL player's mouse sensitivity / canMove) and instead drives openSpeed every frame with the original profile
        // (SlowTick): openSpeed2 ramps by 45 x slowOpenSpeedMulti per second toward 17 x speedMultiplier; once slowMoving
        // (+0.85 x slowOpenSpeedMulti per second) passes 0.8 the target becomes 70 x speedMultiplier (IL_018e..IL_01f2).
        // Door.Update's own fast ramp (>= 100/s) follows that target within a frame. Squeak = IL_012b..IL_0188.
        public void Swing(Component d, bool open, bool slow)
        {
            float mul = _speedMul(d);
            _setOpen(d, open); _setByPlayer(d, open); _setOpening(d, true);
            _setCanUse(d, false);
            var src = _sound(d);
            if (slow)
            {
                _setSpeed(d, 0.5f * mul);   // SlowTick raises it from the first frame on
                StartSlow(d);
                var sq = _clipSqueak(d);
                if (src != null && sq != null) { src.volume = 0.3f; src.pitch = UnityEngine.Random.Range(0.9f, 1.1f); src.clip = sq; src.Play(); }
                return;
            }
            _setSpeed(d, 150f * mul);
            var clip = open ? _clipOpen(d) : _clipClose(d);
            if (src != null && clip != null) { src.volume = _maxVolume(d); src.pitch = 1f; src.PlayOneShot(clip); }
        }

        // The actor released E while its swing was still slow (original Door.SlowFailed IL_0065..IL_016a, without the
        // actor's HUD / mouse / movement / noise effects): finish at 150 x speedMultiplier with the loud clip.
        public void FinishFast(Component d)
        {
            StopSlow(d);
            _setCanUse(d, false); _setSpeed(d, 150f * _speedMul(d));
            var src = _sound(d);
            if (src == null) return;
            src.volume = _maxVolume(d); src.pitch = 1f; src.Stop();
            var clip = _open(d) ? _clipOpen(d) : _clipClose(d);
            if (clip != null) src.PlayOneShot(clip);
        }

        sealed class SlowSwing { public Component Door; public float T0; }
        readonly List<SlowSwing> _slow = new List<SlowSwing>(4);
        public int SlowCount { get { return _slow.Count; } }
        public bool IsSlowReplica(Component d) { for (int i = 0; i < _slow.Count; i++) if (ReferenceEquals(_slow[i].Door, d)) return true; return false; }
        void StartSlow(Component d)
        {
            StopSlow(d);
            if (_slow.Count >= 8) _slow.RemoveAt(0);   // bounded: older replicas keep their last speed
            _slow.Add(new SlowSwing { Door = d, T0 = Time.time });
        }
        void StopSlow(Component d) { for (int i = _slow.Count - 1; i >= 0; i--) if (ReferenceEquals(_slow[i].Door, d)) _slow.RemoveAt(i); }
        public void ClearSlow() { _slow.Clear(); }

        // Per frame while replica slow swings exist (<= 8): one speed write each; ends when Door.Update finished the swing
        // (Resett: opening = false - also the original 3 s safety, which applies to the actor's door in the same way).
        public void SlowTick()
        {
            float now = Time.time;
            for (int i = _slow.Count - 1; i >= 0; i--)
            {
                var s = _slow[i]; var d = s.Door;
                if ((object)d == null || d == null || !_opening(d)) { _slow.RemoveAt(i); continue; }
                _setSpeed(d, SlowSpeed(now - s.T0, _slowMul(d), _speedMul(d)));
            }
        }

        // Original slow-swing speed target at time t after the slow start (see Swing); pure function, tested offline in spirit.
        public static float SlowSpeed(float t, float slowMul, float mul)
        {
            if (slowMul <= 0f) slowMul = 0.75f;
            float ramp = 45f * slowMul, t1 = 0.8f / (0.85f * slowMul);
            if (t < t1) return Mathf.Max(0.5f * mul, Mathf.Min(17f * mul, ramp * t));
            float v1 = Mathf.Min(17f * mul, ramp * t1);
            return Mathf.Min(70f * mul, v1 + ramp * (t - t1));
        }

        public void Snap(Component d, bool open)
        {
            StopSlow(d);
            Applying = true;
            try
            {
                if (open) { _openOnStart(d); return; }
                _setOpen(d, false); _setByPlayer(d, false);
                var t = d.transform;
                if (_rotateOpen(d)) t.localRotation = _saveRot(d);
                else if (_useVector(d)) { var v = _saveRotVec(d); t.localRotation = Quaternion.Euler(v.x, v.y, v.z); }
                else if (_moveOpen(d)) t.localPosition = _savePos(d);
                _resett(d);
            }
            finally { Applying = false; }
        }

        // W4.2B.1: the original crowbar break-in (PlayerScript.CrowbarBreakin IL_0117..IL_013f) always runs
        // Lockpick.DoorUnlock first, which enables the Door behaviour (IL_006d), then OpenDestroyed. A disabled Door never
        // runs Door.Update, so the replica would show the broken/open state without any swing: enable it like the original.
        public void Break(Component d, bool silent)
        {
            StopSlow(d);
            var b = d as Behaviour; if (b != null && !b.enabled) b.enabled = true;
            Applying = true;
            try
            {
                if (silent) { _openOnStart(d); _setBroken(d, true); }
                else _openDestroyed(d);
            }
            finally { Applying = false; }
        }

        public void Repair(Component d) { _setBroken(d, false); }   // player cell after an arrest only (WorldObjectSync.ApplyDoorBits)

        // ---------------- locks ----------------
        public void Unlock(Component lp, byte state, bool silent)
        {
            _lpSetAlarm(lp, false);
            var doors = _lpDoors(lp) as Array;
            if (state == ObjectStateRules.LockKey)
            {
                if (doors != null) foreach (var o in doors)
                {
                    var d = o as Component; if (d == null) continue;
                    _setRequiresKey(d, false);
                    string tag = _tagAfterUnlock(d); d.transform.tag = string.IsNullOrEmpty(tag) ? "Untagged" : tag;
                    if (!silent) { var src = _sound(d); var clip = _clipUnlock(d); if (src != null && clip != null) src.PlayOneShot(clip); }
                }
                return;
            }
            if (state == ObjectStateRules.LockPadlock)
            {
                var rb = lp.GetComponent<Rigidbody>(); if (rb != null) rb.isKinematic = false;
                var bc = lp.GetComponent<BoxCollider>(); if (bc != null) bc.enabled = false;
                var dust = _lpDust(lp); if (!silent && dust != null) UnityEngine.Object.Instantiate(dust, lp.transform.position, lp.transform.rotation);
                lp.gameObject.tag = "Untagged";
                if (doors != null) foreach (var o in doors) { var d = o as Component; if (d != null) d.transform.tag = "Door"; }
                return;
            }
            lp.transform.tag = "Untagged";
            if (doors != null) foreach (var o in doors)
            {
                var d = o as Component; if (d == null) continue;
                var b = d as Behaviour; if (b != null) b.enabled = true;
                _setWasLocked(d, true); d.transform.tag = "Door"; _setRequiresKey(d, false);
            }
            if (_lpDisableCollider(lp)) { var bc = lp.GetComponent<BoxCollider>(); if (bc != null) bc.enabled = false; }
        }

        public void Relock(Component lp)
        {
            Applying = true;
            try { _relockDoor(lp); }
            finally { Applying = false; }
        }

        // ---------------- windows ----------------
        public void Glass(Component lw, byte glass, bool silent)
        {
            _lwSetAlarm(lw, false);
            var w = _windows(lw);
            var g0 = w != null && w.Length > 0 ? w[0] : null;
            if (glass == ObjectStateRules.GlassBroken)
            {
                if (_brokeGlass(lw)) return;
                _setBrokeGlass(lw, true);
                if (g0 != null) g0.SetActive(false);
                var g1 = w != null && w.Length > 1 ? w[1] : null;
                if (g1 != null)
                {
                    if (_instGlass(lw)) { if (g0 != null) { var shards = UnityEngine.Object.Instantiate(g1, g0.transform.position, g0.transform.rotation); shards.transform.localScale = g0.transform.localScale; } }
                    else g1.SetActive(true);
                }
                OpenSash(lw, false);
                Unconvex(lw);
                if (g0 != null) UnityEngine.Object.Destroy(g0);
                UnityEngine.Object.Destroy(lw);
                return;
            }
            if (g0 != null) g0.SetActive(false);
            OpenSash(lw, true);
            Unconvex(lw);
            if (glass == ObjectStateRules.GlassInside && g0 != null) g0.SetActive(true);   // opened from inside: the glass stays
            UnityEngine.Object.Destroy(lw);
        }

        // ---------------- breakables (W2A) ----------------
        public bool Destroyed(Component o) { return _doDestroyed(o); }

        // Replica of an authorized destruction (see the header: Destroy_Thing minus actor / mission effects). Idempotent: the
        // original one-shot guard (destroyed) is honoured, so an object that is already broken here is left alone.
        public void Shatter(Component o, bool silent)
        {
            if (_doDestroyed(o)) return;
            Applying = true;
            try
            {
                _doSetDestroyed(o, true);
                var box = o.GetComponent<BoxCollider>(); if (box != null) UnityEngine.Object.Destroy(box);
                var mesh = o.GetComponent<MeshCollider>(); if (mesh != null) UnityEngine.Object.Destroy(mesh);
                var broken = _doBroken(o); bool detach = _doDetach(o);
                if (broken != null)
                    foreach (var g in broken)
                    {
                        if (g == null) continue;
                        g.SetActive(true);
                        if (detach) g.transform.parent = null;
                        if (silent) { var a = g.GetComponent<AudioSource>(); if (a != null) a.Stop(); }
                    }
                var normal = _doNormal(o);
                if (normal != null) foreach (var g in normal) if (g != null) g.SetActive(false);
            }
            finally { Applying = false; }
        }

        // ---------------- parcel lockers (W2B) ----------------
        public bool LockerOpened(Component l) { return _plOpened(l); }
        public Transform CodeLocker(object parcelCode) { return _pcLocker(parcelCode); }

        // Replica of an authorized locker opening (header: ParcelCode.OpenLocker + open sound, no statistic). storage = the
        // live GameManager.ParcelStorag (MainScene); the ParcelCode is the one whose lockerTransform is this locker.
        public void OpenLocker(Component l, object storage, bool silent)
        {
            if (_plOpened(l)) return;
            Applying = true;
            try
            {
                var codes = storage != null ? _psCodes(storage) as System.Collections.IList : null;
                if (codes != null) foreach (var c in codes) if (c != null && ReferenceEquals(_pcLocker(c), l.transform)) _pcSetOpened(c, true);
                _plSetOpened(l, true);
                if (!silent)
                {
                    var box = l.transform.root.GetComponentInChildren(ParcelContainerT, true);
                    var snd = box != null ? _pcoSound(box) : null;
                    if (snd != null) snd.Play();
                }
            }
            finally { Applying = false; }
        }

        void OpenSash(Component lw, bool setLayer)
        {
            if (_noDoor(lw)) { var e = _enterables(lw); if (e != null) e.SetActive(true); return; }
            var d = lw.GetComponent(DoorT) as Behaviour;
            if (d == null) return;
            d.enabled = true;
            if (setLayer) lw.gameObject.layer = 13;
            lw.gameObject.tag = "Door";
        }

        void Unconvex(Component lw) { if (_unconvex(lw)) { var mc = lw.GetComponent<MeshCollider>(); if (mc != null) mc.convex = false; } }
    }
}
