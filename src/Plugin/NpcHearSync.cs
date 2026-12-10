// W9.1 (WP11) resident hearing bridge, Unity side (rules / codecs: src/Shared/NpcHearing.cs).
//   Capture: postfix on the original AI.HeardSoundAction(Vector3, bool, float) - the resident's real reaction (wakes a
//   sleeper, walks to the noise). Only when the call got past its early returns (outOfHouseAndDisabled / feel_asleep /
//   surprise_moment / Escape_Home / waking_after_knockdown, IL_0000..IL_0028: heardPos == pos afterwards), only for census
//   residents (exact type AI, unambiguous path id), not while replaying, at most one report per resident per 1.5 s near the
//   same spot. Host: appends to "w9hearLog" (Session arg 0) directly; Player 2: proposal "w9hear", the host appends it.
//   Replay: every 0.2 s new log entries of the OTHER player are applied with the same original call on the same resident if
//   that scene is loaded here. Cost: one dictionary lookup per original reaction (rare), one registry read per 0.2 s.
//   W10.1: residents managed by the regional NPC authority (NpcSync.Manages: state stream + forwarded hearing) are neither
//   reported nor replayed - one simulation, one reaction. The bridge stays for NPCs outside that set (no session authority).
using System;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NpcHearSync : IDisposable
    {
        static NpcHearSync _inst; static bool _replaying;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; MethodInfo _heard; Func<object, Vector3> _heardPos;
        uint _seen; bool _seenInit; double _next; Component _lastAi; Vector3 _lastPos; double _lastAt;
        long _reported, _replayed, _missing, _refused;
        public bool Ready { get { return _h != null; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public NpcHearSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                var aiT = AccessTools.TypeByName("AI");
                _heard = aiT != null ? AccessTools.Method(aiT, "HeardSoundAction", new[] { typeof(Vector3), typeof(bool), typeof(float) }) : null;
                _heardPos = Fast.Getter<Vector3>(aiT, "heardPos");
                if (_heard == null || _heardPos == null) { _log.Warn("NPCHEAR AI.HeardSoundAction / heardPos not found: residents stay per PC"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.npchear");
                _h.Patch(_heard, null, new HarmonyMethod(AccessTools.Method(typeof(NpcHearSync), "HeardPostfix")));
                if (_host) LifeSync.NpcHook = HostReport;
                _inst = this;
                _log.Info("NPCHEAR resident reactions shared (original AI.HeardSoundAction replayed on the same census resident on the other PC; positions stay per PC)");
            }
            catch (Exception ex) { _log.Error("NPCHEAR init failed (residents stay per PC)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        static void HeardPostfix(object __instance, Vector3 __0, bool __1, float __2)
        {
            var i = _inst; if (i == null || _replaying) return;
            try { i.OnHeard(__instance as Component, __0, __1, __2); } catch (Exception ex) { i._log.Warn("NPCHEAR report failed (" + ex.Message + ")"); }
        }

        void OnHeard(Component ai, Vector3 pos, bool flag, float time)
        {
            if (ai == null || !_node.IsConnected) return;
            if (NpcSync.Manages(ai)) { _managedSkips++; return; }   // W10.1: the region's NPC authority shares this resident (state stream + forwarded hearing): no second reaction
            if ((_heardPos(ai) - pos).sqrMagnitude > 0.01f) return;   // an early return of the original: no reaction happened
            var census = WorldCensus.Instance; WorldObjectId id;
            if (census == null || !census.TryNpcId(ai, out id)) return;
            double now = Now;
            if (ReferenceEquals(ai, _lastAi) && now - _lastAt < 1.5 && (pos - _lastPos).sqrMagnitude < 1f) return;
            _lastAi = ai; _lastPos = pos; _lastAt = now;
            var h = new NpcHeard { Ns = id.Namespace, Hash = id.Hash, Pos = new Vec3(pos.x, pos.y, pos.z), Flag = flag, Time = Mathf.Clamp(time, 0f, 600f), Origin = _world.LocalSlot };
            if (!NpcHeard.Valid(h)) return;
            _reported++;
            if (_reported <= 20 || _reported % 50 == 0)
                _log.Info("NPCHEAR P" + _world.LocalSlot + " resident '" + ai.name + "' " + id.Hash.ToString("X8") + " reacted to a noise at " + pos + " (original perception here) -> shared");
            if (_host) { if (HostApply(1, h) != ProposalCode.Accepted) _refused++; return; }
            _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.NpcHear, Value = h.ToBytes() });
        }

        ProposalCode HostReport(byte slot, byte[] v)
        {
            NpcHeard h; if (!NpcHeard.TryParse(v, out h) || h.Origin != slot) { _refused++; return ProposalCode.Invalid; }
            return HostApply(slot, h);
        }

        ProposalCode HostApply(byte slot, NpcHeard h)
        {
            NpcHearLog log; if (!TryLog(out log)) log = new NpcHearLog();
            log.Append(h);
            _world.Host.CommitW9(0, WorldKeys.NpcHearLog, log.Encode()); _world.FlushOutbox();
            return ProposalCode.Accepted;
        }

        bool TryLog(out NpcHearLog log)
        {
            log = null;
            var e = _world.Registry.Get(StateScope.Session, 0, WorldKeys.NpcHearLog);
            return e != null && NpcHearLog.TryDecode(e.Value, out log);
        }

        public void Update()
        {
            if (_h == null || Now < _next) return;
            _next = Now + 0.2;
            NpcHearLog log; if (!TryLog(out log)) return;
            if (!_seenInit) { _seenInit = true; _seen = log.Seq; return; }   // joined / started: older reactions are history
            if (log.Seq == _seen) return;
            var census = WorldCensus.Instance;
            for (int k = log.From(_seen); k < log.Items.Count; k++)
            {
                var h = log.Items[k];
                if (h.Origin == _world.LocalSlot || census == null) continue;
                var ai = census.Npc(h.Ns, h.Hash);
                if (ai == null || !ai.gameObject.activeInHierarchy) { _missing++; continue; }   // that scene / resident is not here
                if (NpcSync.Manages(ai)) { _managedSkips++; continue; }   // W10.1: already the one simulation of the NPC authority
                _replaying = true;
                try { _heard.Invoke(ai, new object[] { new Vector3(h.Pos.X, h.Pos.Y, h.Pos.Z), h.Flag, h.Time }); _replayed++; }
                catch (Exception ex) { _log.Warn("NPCHEAR replay failed (" + ex.Message + ")"); }
                finally { _replaying = false; }
                if (_replayed <= 20 || _replayed % 50 == 0)
                    _log.Info("NPCHEAR resident '" + ai.name + "' " + h.Hash.ToString("X8") + " reacts like on Player " + h.Origin + "'s PC: original HeardSoundAction toward " + new Vector3(h.Pos.X, h.Pos.Y, h.Pos.Z));
            }
            _seen = log.Seq;
        }

        long _managedSkips;
        public string Stats { get { return "NPCHEAR_STATS reported " + _reported + " replayed " + _replayed + " notHere " + _missing + " refused " + _refused + " managedByNpcAuthority " + _managedSkips; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (_host && LifeSync.NpcHook == (Func<byte, byte[], ProposalCode>)HostReport) LifeSync.NpcHook = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
