// W10.3 phase 3: pedestrians (original SidewalkAI) in the regional NPC simulation.
//   Original facts (Cecil, 1.27c): SidewalkSpawner.<Start>d__3 places the scene's npcObjects after 0.2 s on random
//   spawnTransforms (Random.Range IL_004e, Transform.set_position IL_007b) and hands them the SidewalkPoint graph - no
//   Instantiate, so every pedestrian is a scene object with a census identity (WorldCensus.PedestriansOf, region scene).
//   SidewalkAI.OnEnable IL_01b9..IL_01d1 binds its own minimap item (bl_MiniMapItem.Target = own transform, icon
//   GameManager.newNPCicon, Size 8 / 0 in hard mode): the marker follows whatever moves the transform.
//   Authority PC: the original SidewalkAI runs; its pose / dominant clip / flags go out in the NPC state stream (25)
//     with the residents (same snapshot parts, same per-entity model on the receiver).
//   Observer PC: SidewalkAI.Update is skipped for an observed pedestrian (prefix) and its decision entry points (sensor
//     callbacks, surprise / chase / new point / ragdoll) are refused; RichAI is disabled; the transform follows the stream
//     (NpcSync.Present), the same original clip is cross-faded on the original Animation 'anim'. Its random spawn point on
//     this PC is overwritten by the first state (snap). The minimap item stays the original one on the synced transform.
//   Takeover: the agent is restored where the pedestrian stands (RichAI.Teleport) and the original walk continues.
// Not covered (INCOMPLETE, IL evidence): SidewalkAI binds ONE PlayerScript (OnEnable IL_0012 FindGameObjectWithTag("Player"))
// and reads PS.illegal / is_in_vehicle / isPoliceChase / PCB in Update (IL_06af..IL_1120): pedestrians perceive only the
// simulating PC's player; the observer's player is not noticed by them.
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NpcSync
    {
        Func<object, bool> _pEsc, _pSees, _pCall, _pSit, _pSurprised, _pIsCar; Func<object, float> _pPeace; Func<object, object> _pAgent; Func<object, Animation> _pAnim;
        Action<object, bool> _pSetEsc, _pSetSees, _pSetCall, _pSetSurprised; Action<object, float> _pSetPeace;
        bool _pedOk; static long _pedSkipped, _pedRefused; long _pedCars;

        internal static readonly string[] PedestrianRefused = { "IsSeen", "IsNotSeen", "SpotMe", "Surprised", "ChasePlayer", "ChooseNewPoint", "BackToSidewalk", "SetTriggerRange", "PlayAngry", "CheckRecognize" };   // W10.4: ActivateRagdoll is no longer refused - it is routed (NpcSync.PedRagdollPrefix)

        int InstallPedestrians()
        {
            var sw = AccessTools.TypeByName("SidewalkAI");
            if (sw == null) { _log.Warn("NPCSYNC SidewalkAI not found: pedestrians stay per PC"); return 0; }
            _pEsc = Fast.Getter<bool>(sw, "escape"); _pSees = Fast.Getter<bool>(sw, "sees_player"); _pCall = Fast.Getter<bool>(sw, "callCops"); _pSit = Fast.Getter<bool>(sw, "sitting");
            _pSurprised = Fast.Getter<bool>(sw, "surprised"); _pIsCar = Fast.Getter<bool>(sw, "isCar"); _pPeace = Fast.Getter<float>(sw, "peace_amount");
            _pAgent = Fast.Getter<object>(sw, "agent"); _pAnim = Fast.Getter<Animation>(sw, "anim");
            _pSetEsc = Fast.Setter<bool>(sw, "escape"); _pSetSees = Fast.Setter<bool>(sw, "sees_player"); _pSetCall = Fast.Setter<bool>(sw, "callCops");
            _pSetSurprised = Fast.Setter<bool>(sw, "surprised"); _pSetPeace = Fast.Setter<float>(sw, "peace_amount");
            if (_pEsc == null || _pSees == null || _pCall == null || _pSit == null || _pSurprised == null || _pIsCar == null || _pPeace == null || _pAgent == null || _pAnim == null
                || _pSetEsc == null || _pSetSees == null || _pSetCall == null || _pSetSurprised == null || _pSetPeace == null)
            { _log.Warn("NPCSYNC original SidewalkAI fields incomplete: pedestrians stay per PC"); return 0; }
            int n = 0;
            var upd = AccessTools.Method(sw, "Update", Type.EmptyTypes);
            if (upd == null) { _log.Warn("NPCSYNC SidewalkAI.Update not found: pedestrians stay per PC"); return 0; }
            _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "PedUpdatePrefix"))); n++;
            var skip = new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "PedSkip"));
            foreach (var m in PedestrianRefused)
                foreach (var mi in AccessTools.GetDeclaredMethods(sw)) if (mi.Name == m && mi.ReturnType == typeof(void)) { _h.Patch(mi, skip); n++; }
            // W10.4: original ActivateRagdoll(Transform) (IL_0000..IL_0091: onceRagdoll guard, Destroy(gameObject), Instantiate(Ragdoll),
            // AddForce(hitter.forward * 400) per ragdoll rigidbody, Update_Last_Location, StartPoliceChase(starsAmount, null)) runs on the PC
            // where an original caller ran it (car / crowbar / HitPersonTrigger); the other PC replays the same method.
            _pRagdoll = AccessTools.Method(sw, "ActivateRagdoll", new[] { typeof(Transform) }); _pOnce = Fast.Getter<bool>(sw, "onceRagdoll");
            if (_pRagdoll != null && _pOnce != null) { _h.Patch(_pRagdoll, new HarmonyMethod(AccessTools.Method(typeof(NpcSync), "PedRagdollPrefix"))); n++; }
            else _log.Warn("NPCSYNC SidewalkAI.ActivateRagdoll(Transform) / onceRagdoll not found: a pedestrian hit stays on the PC where it happened");
            _pedOk = true;
            return n;
        }

        System.Reflection.MethodInfo _pRagdoll; Func<object, bool> _pOnce; long _pedRagdollSent, _pedRagdollReplayed, _pedRagdollUnknown;

        // A local original call (this PC's car, crowbar or HitPersonTrigger) runs here as the original (this PC's player gets the
        // original police consequence) and the teammate's PC is told. A replay (HitRouter.Replaying) runs with player-side calls skipped.
        static bool PedRagdollPrefix(object __instance, Transform __0)
        {
            var s = Instance; if (s == null || HitRouter.Replaying) return true;
            try { s.OnLocalPedRagdoll(__instance, __0); } catch (Exception ex) { s._log.Warn("NPCSYNC pedestrian ragdoll routing failed: " + ex.Message); }
            return true;
        }

        void OnLocalPedRagdoll(object ped, Transform hitter)
        {
            if (_pOnce(ped)) return;   // the original ignores a second call
            var c = ped as Component; if (c == null) return;
            int iid = c.GetInstanceID(); N found = null;
            foreach (var n in _npcs) if (n.Ped && n.Ai != null && n.Ai.GetInstanceID() == iid) { found = n; break; }
            var hr = HitRouter.Instance; if (found == null || hr == null) return;   // not a census pedestrian of this region: nothing to share
            hr.SendRagdoll(EntityKind.Pedestrian, found.Hash, hitter != null ? hitter.forward : c.transform.forward, c.transform.position, 0);
            _pedRagdollSent++;
            _log.Info("NPCSYNC pedestrian " + found.Hash.ToString("X8") + " hit here (original ActivateRagdoll): ragdoll sent to the teammate");
        }

        // The teammate's PC ran the original ActivateRagdoll on this pedestrian: the same original method here, player-side calls skipped.
        internal bool ReplayPedRagdoll(EntityHit h)
        {
            N n; if (_pRagdoll == null || !_byHash.TryGetValue(h.Id, out n) || n.Ai == null || !n.Ped) { _pedRagdollUnknown++; return false; }
            if (_pOnce(n.Ai)) return true;
            var proxy = HitRouter.Proxy(new Vector3(h.Px, h.Py, h.Pz), new Vector3(h.Ax, h.Ay, h.Az));
            int iid = n.Ai.GetInstanceID();
            HitRouter.Replaying = true;
            try { _pRagdoll.Invoke(n.Ai, new object[] { proxy }); }
            finally { HitRouter.Replaying = false; }
            _observed.Remove(iid); _managed.Remove(iid); n.Observed = false;   // the original destroys it at the end of this frame
            _pedRagdollReplayed++;
            _log.Info("NPCSYNC pedestrian " + h.Id.ToString("X8") + " hit on P" + h.Sender + "'s PC: original ActivateRagdoll replayed here (the police consequence stays with the hitter)");
            return true;
        }

        static bool PedUpdatePrefix(object __instance) { if (_observed.Count == 0 || !Observed(__instance)) return true; _pedSkipped++; return false; }
        static bool PedSkip(object __instance) { if (_observed.Count == 0 || !Observed(__instance)) return true; _pedRefused++; return false; }

        // Rebuild part: the region scene's pedestrians (cars of the traffic system carry SidewalkAI.isCar and belong to TrafficSync).
        int AddPedestrians(WorldCensus census)
        {
            if (!_pedOk || _region == Regions.None) return 0;
            census.PedestriansOf(_region, _census);
            int added = 0;
            foreach (var kv in _census)
            {
                N had; if (_byHash.TryGetValue(kv.Key, out had)) { if (!ReferenceEquals(had.Ai, kv.Value)) _collisions++; continue; }
                if (_pIsCar(kv.Value)) { _pedCars++; continue; }
                var n = new N { Hash = kv.Key, Ns = _region, Ai = kv.Value, T = kv.Value.transform, Go = kv.Value.gameObject, Anim = _pAnim(kv.Value), Agent = _pAgent(kv.Value) as Behaviour, Ped = true };
                CacheClips(n);
                _npcs.Add(n); _byHash[n.Hash] = n; _managed.Add(n.Ai.GetInstanceID()); added++;
                if (_mode == Mode.Observer) Observe(n);
                if (_mode == Mode.Authority) n.Sent = false;
            }
            return added;
        }

        byte PedFlags(object o)
        {
            byte f = 0;
            if (_pEsc(o)) f |= NpcState.EscapeHome; if (_pSees(o)) f |= NpcState.SeesPlayer; if (_pCall(o)) f |= NpcState.CallingCops;
            if (_pSit(o)) f |= NpcState.Sitting; if (_pSurprised(o)) f |= NpcState.CheckItOut;
            return f;
        }

        void PedApplyFlags(N n, NpcState s, bool first)
        {
            var o = n.Ai;
            if (first || n.Rx.Flags != s.Flags)
            {
                _pSetEsc(o, s.Has(NpcState.EscapeHome)); _pSetSees(o, s.Has(NpcState.SeesPlayer)); _pSetCall(o, s.Has(NpcState.CallingCops)); _pSetSurprised(o, s.Has(NpcState.CheckItOut));
                bool active = s.Has(NpcState.Active);
                if (n.Go.activeSelf != active && (active || n.Go.activeInHierarchy)) n.Go.SetActive(active);
            }
            if (first || n.Rx.Peace != s.Peace) _pSetPeace(o, s.Peace);
        }

        int PedCount { get { int k = 0; foreach (var n in _npcs) if (n.Ped) k++; return k; } }
        internal string PedStats { get { return "pedestrians " + PedCount + " (cars skipped " + _pedCars + ") updateSkipped " + _pedSkipped + " refused " + _pedRefused + " ragdollsSent " + _pedRagdollSent + " replayed " + _pedRagdollReplayed + " unknown " + _pedRagdollUnknown; } }

        // ---- W10.3 registry digest + per-category diagnostics ----
        EntityKind KindOf(N n) { if (n.Ped) return EntityKind.Pedestrian; try { return n.Ai != null && _isDog(n.Ai) ? EntityKind.Dog : EntityKind.Resident; } catch { return EntityKind.Resident; } }

        // Authority: the NPCs it simulates; observer: the NPCs it shows (both = census ids of the same scenes).
        internal void Digest(List<KindDigest> into)
        {
            var r = new KindDigest { Kind = EntityKind.Resident }; var d = new KindDigest { Kind = EntityKind.Dog }; var p = new KindDigest { Kind = EntityKind.Pedestrian };
            if (_mode != Mode.Off)
                foreach (var n in _npcs) { if (n.Ai == null) continue; var k = KindOf(n); if (k == EntityKind.Pedestrian) p.Add(n.Hash); else if (k == EntityKind.Dog) d.Add(n.Hash); else r.Add(n.Hash); }
            into.Add(r); into.Add(d); into.Add(p);
        }

        internal void AskResyncNow(byte reason) { var a = NpcAuthoritySync.Instance; if (_mode == Mode.Observer && a != null) AskResync(Now, a, reason); }
        internal bool IsAuthorityMode { get { return _mode == Mode.Authority; } }
        internal bool IsObserverMode { get { return _mode == Mode.Observer; } }
        internal int Region { get { return _region; } }

        // One ENTITY line per category: originals present in the loaded scenes (FindObjectsOfType, every 30 s only), registered,
        // authoritative (simulated here), replicated (observed here), missing (observed without a valid state), duplicates
        // (two registered NPCs on the same original object), states applied.
        internal void CategoryDiag(List<string> lines)
        {
            double now = Now;
            int origAi = 0, origPed = 0;
            try
            {
                var ai = AccessTools.TypeByName("AI"); var sw = AccessTools.TypeByName("SidewalkAI");
                if (ai != null) origAi = UnityEngine.Object.FindObjectsOfType(ai).Length;
                if (sw != null) foreach (var o in UnityEngine.Object.FindObjectsOfType(sw)) { if (_pIsCar == null || !_pIsCar(o)) origPed++; }
            }
            catch { }
            foreach (var kind in new[] { EntityKind.Resident, EntityKind.Dog, EntityKind.Pedestrian })
            {
                int reg = 0, sim = 0, rep = 0, missing = 0; var seen = new HashSet<int>(); int dup = 0;
                foreach (var n in _npcs)
                {
                    if (n.Ai == null || KindOf(n) != kind) continue;
                    reg++; if (!seen.Add(n.Ai.GetInstanceID())) dup++;
                    if (_mode == Mode.Authority) sim++;
                    if (n.Observed) { rep++; if (!n.HasTarget || now - n.RxAt > NpcStateRules.StaleSeconds) missing++; }
                }
                string orig = kind == EntityKind.Pedestrian ? origPed.ToString() : kind == EntityKind.Resident ? origAi + " AI (dogs incl.)" : "-";
                lines.Add("ENTITY " + kind + " mode " + _mode + " region " + Regions.Name(_region) + " originals " + orig + " registered " + reg + " authoritative " + sim + " replicated " + rep
                    + " missing " + missing + " duplicates " + dup + (kind == EntityKind.Pedestrian ? " updateSkipped " + _pedSkipped + " refused " + _pedRefused + " carsSkipped " + _pedCars : ""));
            }
        }
    }
}
