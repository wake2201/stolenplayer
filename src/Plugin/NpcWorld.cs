// W10 hub: owns the NPC / police / world-AI systems of the milestone so Plugin.cs wires one object. Each system is optional:
// a failing init or update disables only that system (logged once), the others keep running.
//   MarkDiag          phase 2  original mark_npc gate diagnostics (no behaviour change)
//   PoliceIncidents   phase 3  per-player pursuit incidents, immediate arrest cleanup, incident despawn replication
//   NpcAuthoritySync  phase 4  host-committed regional NPC authority (W10.3: first active player, pause aware, generations)
//   NpcSync           phase 5-6 resident / dog / jail-guard state stream, observer mode, actor perception
//   PoliceReplica     phase 7  the other player's incident officers / cars as original-prefab copies
//   AssociateSync     phase 8  one shared associate (hire once, shared action points, routed commands)
//   TrafficSync       W10.4    civilian street traffic per owner: own original traffic + the teammate's cars as physical copies
//   EntityDiag        W10.3    per-category registry digest (MsgType 33) + ENTITY diagnostics lines
//   HitRouter         W10.4    routed consequences (MsgType 34): impulses on the teammate's car copies, NPC ragdolls
using System;
using TS2MP.Shared;

namespace TS2MP.Plugin
{
    internal sealed class NpcWorld : IDisposable
    {
        readonly InstanceLog _log;
        MarkDiag _mark; PoliceIncidents _police; NpcAuthoritySync _auth; NpcSync _npc; PoliceReplica _copies; TrafficSync _traffic; EntityDiag _entities; HitRouter _hits;
        readonly SessionNode _node; double _nextDiag;
        // W10.1 (0.37.0 QA: no counter was ever logged - they lived only in Debug.PerfStats PERF lines, default off): one
        // SYNC_DIAG line per system every 30 s while connected, always on. Cost: a few string concatenations per 30 s.
        public const double DiagSeconds = 30.0;

        internal static NpcWorld Instance { get; private set; }

        public NpcWorld(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players)
        {
            _log = log; _node = node; Instance = this;
            try { _mark = new MarkDiag(log, world); } catch (Exception ex) { log.Error("MARK init failed", ex); _mark = null; }
            try { _auth = new NpcAuthoritySync(node, log, world, players); } catch (Exception ex) { log.Error("NPCAUTH init failed", ex); _auth = null; }
            try { _npc = new NpcSync(node, log, world, players); if (!_npc.Ready) { _npc.Dispose(); _npc = null; } } catch (Exception ex) { log.Error("NPCSYNC init failed", ex); _npc = null; }
            try { _police = new PoliceIncidents(node, log, world); if (!_police.Ready) { _police.Dispose(); _police = null; } } catch (Exception ex) { log.Error("POLICE incident init failed", ex); _police = null; }
            if (_police != null) { try { _copies = new PoliceReplica(node, log, world, _police); if (!_copies.Ready) { _copies.Dispose(); _copies = null; } } catch (Exception ex) { log.Error("POLICECOPY init failed", ex); _copies = null; } }
            try
            {
                _hits = new HitRouter(node, log, world);
                if (_copies != null) { _hits.PoliceImpulse = _copies.ApplyImpulse; _hits.OfficerId = _copies.OfficerId; _hits.OfficerCopyHit = _copies.CopyRagdoll; }
                var npc = _npc; var copies = _copies;
                _hits.Ragdoll = h => h.Kind == EntityKind.Pedestrian ? (npc != null && npc.ReplayPedRagdoll(h)) : (copies != null && copies.ReplayOfficer(h));
            } catch (Exception ex) { log.Error("HITS init failed (consequences stay local)", ex); _hits = null; }
            try { _traffic = new TrafficSync(node, log, world, players); if (!_traffic.Ready) { _traffic.Dispose(); _traffic = null; } } catch (Exception ex) { log.Error("TRAFFIC init failed", ex); _traffic = null; }
            try { _entities = new EntityDiag(node, log, world, () => _npc, () => _traffic); } catch (Exception ex) { log.Error("ENTITY digest init failed", ex); _entities = null; }
        }

        public void Update()
        {
            if (_mark != null) { try { _mark.Update(); } catch (Exception ex) { _log.Error("MARK update exception (diagnostics off)", ex); _mark = null; } }
            if (_auth != null) { try { _auth.Update(); } catch (Exception ex) { _log.Error("NPCAUTH update exception (authority off: every PC simulates its own NPCs)", ex); _auth.Dispose(); _auth = null; } }
            if (_npc != null && _npcGate.CanRun(UnityEngine.Time.realtimeSinceStartup)) NpcUpdate();
            if (_traffic != null) { try { _traffic.Update(); } catch (Exception ex) { _log.Error("TRAFFIC update exception (street traffic per PC from now on)", ex); _traffic.Dispose(); _traffic = null; } }
            if (_entities != null) { try { _entities.Update(); } catch (Exception ex) { _log.Error("ENTITY digest exception (digest off)", ex); _entities.Dispose(); _entities = null; } }
            if (_copies != null) { try { _copies.Update(); } catch (Exception ex) { _log.Error("POLICECOPY update exception (teammate pursuit invisible)", ex); _copies.Dispose(); _copies = null; } }
            if (_police != null) { try { _police.Update(); } catch (Exception ex) { _log.Error("POLICE incident update exception (incidents off; the respawn still ends the pursuit)", ex); _police.Dispose(); _police = null; } }
            double now = UnityEngine.Time.realtimeSinceStartup;
            if (_node.IsConnected && now >= _nextDiag) { _nextDiag = now + DiagSeconds; LogDiag(); }
            else if (!_node.IsConnected) _nextDiag = now + 10.0;
        }

        // W10.1.2 (0.37.1: one TooBigPacketException disposed the NPC sync for the whole session): an exception now recovers -
        // NPCs back to this PC's original AI, state dropped, retried after RecoveryGate.BackoffSeconds with a fresh census and
        // a full snapshot / resync. Disabled only after RecoveryGate.MaxFailures exceptions within WindowSeconds.
        readonly RecoveryGate _npcGate = new RecoveryGate();
        void NpcUpdate()
        {
            double now = UnityEngine.Time.realtimeSinceStartup;
            try
            {
                _npc.Update();
                if (_npcGate.OnSuccess()) _log.Info("NPCSYNC recovered after " + _npcGate.Failures + " exception(s) this session (recovery #" + _npcGate.Recoveries + ")");
            }
            catch (Exception ex)
            {
                bool retry = _npcGate.OnFailure(now);
                _log.Error("NPCSYNC update exception #" + _npcGate.Failures + (retry ? " - controlled recovery, retry in " + RecoveryGate.BackoffSeconds + " s" : " - " + RecoveryGate.MaxFailures + " failures within " + RecoveryGate.WindowSeconds + " s: NPC sync OFF for this session (every PC simulates its own NPCs)"), ex);
                try { _npc.Recover(ex.GetType().Name); } catch (Exception rex) { _log.Error("NPCSYNC recovery failed", rex); retry = false; }
                if (!retry) { _npc.Dispose(); _npc = null; }
            }
        }

        public void LateUpdate() { }

        // W10.4: copies move in the physics step (kinematic MovePosition)
        public void FixedUpdate()
        {
            if (_traffic != null) { try { _traffic.FixedStep(); } catch (Exception ex) { _log.Error("TRAFFIC fixed step exception (street traffic per PC from now on)", ex); _traffic.Dispose(); _traffic = null; } }
            if (_copies != null) { try { _copies.FixedStep(); } catch (Exception ex) { _log.Error("POLICECOPY fixed step exception (teammate pursuit invisible)", ex); _copies.Dispose(); _copies = null; } }
        }

        void LogDiag()
        {
            try
            {
                _log.Info("SYNC_DIAG " + (_auth != null ? _auth.Stats : "NPCAUTH off"));
                _log.Info("SYNC_DIAG " + (_npc != null ? _npc.Diag() : "NPCSYNC off (init failed or AI layout not as verified)"));
                _log.Info("SYNC_DIAG " + (_police != null ? _police.Stats : "POLICE off") + " | " + (_copies != null ? _copies.Stats : "POLICECOPY off"));
                if (_mark != null) _log.Info("SYNC_DIAG " + _mark.Stats);
                // W10.3: one line per entity category + the registry digest result
                var lines = new System.Collections.Generic.List<string>(4);
                if (_npc != null) _npc.CategoryDiag(lines);
                foreach (var l in lines) _log.Info("SYNC_DIAG " + l);
                _log.Info("SYNC_DIAG " + (_traffic != null ? _traffic.Diag() : "ENTITY TrafficCar off (no AITrafficController API)"));
                if (_entities != null) _log.Info("SYNC_DIAG " + _entities.Stats);
                if (_hits != null) _log.Info("SYNC_DIAG " + _hits.Stats);
                SelfTest("periodic");
            }
            catch (Exception ex) { _log.Warn("SYNC_DIAG failed (" + ex.Message + ")"); }
        }

        public string Stats
        {
            get { return (_mark != null ? _mark.Stats : "MARK_STATS off") + " | " + (_police != null ? _police.Stats : "POLICE_STATS off") + " | " + (_auth != null ? _auth.Stats : "NPCAUTH_STATS off") + " | " + (_npc != null ? _npc.Stats : "NPCSYNC_STATS off") + " | " + (_copies != null ? _copies.Stats : "POLICECOPY_STATS off"); }
        }

        // W10.5 in-game self-test (runs in the real game on the original / copy objects, not on packets): traffic copies visible and
        // no double fleet, police copies visible, passenger HUD stars = vehicle level. Every 30 s with SYNC_DIAG and on demand
        // (F10 developer menu "Sync-Selbsttest"). Log only: "SELFTEST PASS|FAIL <trigger> | ...".
        internal bool SelfTest(string trigger)
        {
            bool all = true, ok; var parts = new System.Collections.Generic.List<string>(3);
            if (_traffic != null) { parts.Add(_traffic.SelfTest(out ok)); all &= ok; } else parts.Add("traffic off");
            if (_copies != null) { parts.Add(_copies.SelfTest(out ok)); all &= ok; } else parts.Add("policeCopies off");
            var w = WantedShare.Instance; if (w != null) { parts.Add(w.SelfTest(out ok)); all &= ok; } else parts.Add("wanted off");
            string line = "SELFTEST " + (all ? "PASS " : "FAIL ") + trigger + " | " + string.Join(" | ", parts.ToArray());
            if (all) _log.Info(line); else _log.Warn(line);
            return all;
        }

        public void Dispose() { if (ReferenceEquals(Instance, this)) Instance = null; _mark = null; if (_hits != null) { _hits.Dispose(); _hits = null; } if (_entities != null) { _entities.Dispose(); _entities = null; } if (_traffic != null) { _traffic.Dispose(); _traffic = null; } if (_copies != null) { _copies.Dispose(); _copies = null; } if (_npc != null) { _npc.Dispose(); _npc = null; } if (_auth != null) { _auth.Dispose(); _auth = null; } if (_police != null) { _police.Dispose(); _police = null; } }
    }
}
