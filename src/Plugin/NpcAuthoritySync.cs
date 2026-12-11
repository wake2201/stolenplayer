// W10 phase 4: regional NPC simulation authority, Unity side (rules / record: src/Shared/NpcAuthority.cs).
//   Host: every 0.25 s, for every region with an active WOBJ region record (host-committed membership: present = members
//   not away), chooses the owner (W10.3: first active player keeps it, frozen owner hands over, no reclaim, hysteresis 1 s) and commits
//   "w9npcA" (Session, arg = region) with owner + generation + region epoch when it changes. Frozen = the PC's simulation
//   does not advance: LifeBits Paused / Down (caught screen) / Busy (loading, sleeping) - the host's own bits from LifeSync,
//   the client's from its newest player snapshot (a missing / stale snapshot counts as Busy).
//   Both PCs: read the committed record of their own region; IsAuthority / Generation / Accept serve the NPC state stream.
//   Without a session (single player) or before the first record, the local PC is its own authority (original game).
// Cost: host 15 registry reads per 0.25 s; one 6 B record commit per owner change; client one registry read per frame.
using System;
using System.Collections.Generic;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NpcAuthoritySync : IDisposable
    {
        internal static NpcAuthoritySync Instance { get; private set; }
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players; readonly bool _host;
        struct Cand { public byte Slot; public double Since; }
        readonly Dictionary<int, Cand> _cand = new Dictionary<int, Cand>();
        readonly Dictionary<int, double[]> _arrivals = new Dictionary<int, double[]>();   // W10.3: host time each slot entered the region
        double _next;
        NpcAuthorityRecord _rec; bool _recOk; uint _recRev = uint.MaxValue; int _recRegion = Regions.None; bool _wasAuthority = true;
        long _commits, _transfers, _localChanges;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public NpcAuthoritySync(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players)
        {
            _node = node; _log = log; _world = world; _players = players; _host = node.Role == Role.Host;
            Instance = this;
            _log.Info("NPCAUTH regional NPC authority ready (" + (_host ? "host decides" : "client follows") + ": first active player keeps the region, frozen PCs skipped, no reclaim, " + NpcAuthorityRules.HoldSeconds + " s hysteresis, generations)");
        }

        bool Live { get { return _node.IsConnected && _world.Synced; } }

        // The committed authority of THIS PC's region (true without a session / record: the original game simulates).
        internal bool IsAuthority { get { return !Live || !_recOk || _rec.Owner == 0 || _rec.Owner == _world.LocalSlot; } }
        internal bool Known { get { return Live && _recOk && _rec.Owner != 0; } }
        internal byte Owner { get { return _recOk ? _rec.Owner : (byte)0; } }
        internal ushort Generation { get { return _recOk ? _rec.Generation : (ushort)0; } }
        internal int Region { get { return _recRegion; } }
        internal bool Accept(int region, byte sender, ushort generation) { return region == _recRegion && NpcAuthorityRules.Accept(_rec, _recOk, sender, generation); }

        public void Update()
        {
            if (!Live) { if (_recOk) { _recOk = false; _recRev = uint.MaxValue; } _wasAuthority = true; return; }
            double now = Now;
            if (_host && now >= _next) { _next = now + NpcAuthorityRules.PollSeconds; HostDecide(now); }
            ReadLocal();
        }

        void HostDecide(double now)
        {
            var reg = _world.Registry; if (reg == null || _world.Host == null) return;
            if (_world.Host.Objects.NpcOwner == null) _world.Host.Objects.NpcOwner = HostNpcOwner;   // WOBJ NPC relock / close proposals follow the W10 authority
            byte me = _world.LocalSlot, other = (byte)(me == 1 ? 2 : 1);
            byte frozen = 0;
            if (NpcAuthorityRules.Frozen((LifeBits)LifeSync.LocalBits)) frozen |= (byte)(1 << me);
            if (!_players.RemoteFresh || NpcAuthorityRules.Frozen(_players.RemoteLifeBits)) frozen |= (byte)(1 << other);
            bool changed = false;
            foreach (int region in NpcAuthorityRules.KnownRegions)
            {
                var re = reg.Get(StateScope.Region, region, ObjectStateRules.RegionKey);
                RegionObjectRecord rr;
                if (re == null || !RegionObjectRecord.TryParse(re.Value, out rr) || !rr.Active) { _cand.Remove(region); _arrivals.Remove(region); continue; }
                byte present = (byte)(rr.Members & ~rr.Away);
                double[] since; if (!_arrivals.TryGetValue(region, out since)) { since = NpcAuthorityRules.NewArrivals(); _arrivals[region] = since; }
                NpcAuthorityRules.TrackArrivals(present, since, now);
                var ae = reg.Get(StateScope.Session, region, NpcAuthorityRules.Key);
                NpcAuthorityRecord cur = default(NpcAuthorityRecord); bool has = ae != null && NpcAuthorityRecord.TryParse(ae.Value, out cur);
                byte cand = NpcAuthorityRules.Choose(present, frozen, has ? cur.Owner : (byte)0, since);   // a new region epoch keeps a still present running owner too
                Cand c; if (!_cand.TryGetValue(region, out c) || c.Slot != cand) { c = new Cand { Slot = cand, Since = now }; _cand[region] = c; }
                bool curPresent = cur.Owner != 0 && (present & (1 << cur.Owner)) != 0;
                byte owner = (has && cur.RegionEpoch == rr.Epoch && !NpcAuthorityRules.TransferNow(cur.Owner, cand, curPresent, c.Since, now)) ? cur.Owner : cand;
                NpcAuthorityRecord next;
                if (!NpcAuthorityRules.Next(cur, has, rr.Epoch, owner, out next)) continue;
                _world.Host.CommitW9(region, NpcAuthorityRules.Key, next.ToBytes()); changed = true; _commits++;
                if (has && cur.Owner != 0 && cur.Owner != owner) _transfers++;
                _log.Info("NPCAUTH " + Regions.Name(region) + ": " + (has ? cur.ToString() : "none") + " -> " + next
                    + " (present " + Convert.ToString(present, 2) + ", frozen " + Convert.ToString(frozen, 2) + ")");
            }
            if (changed) _world.FlushOutbox();
        }

        byte HostNpcOwner(int ns)
        {
            var e = _world.Registry != null ? _world.Registry.Get(StateScope.Session, ns, NpcAuthorityRules.Key) : null;
            NpcAuthorityRecord r; return e != null && NpcAuthorityRecord.TryParse(e.Value, out r) ? r.Owner : (byte)0;
        }

        void ReadLocal()
        {
            int region = _world.LocalRegion;
            if (region != _recRegion) { _recRegion = region; _recRev = uint.MaxValue; _recOk = false; }
            if (region == Regions.None) return;
            var e = _world.Registry.Get(StateScope.Session, region, NpcAuthorityRules.Key);
            uint rev = e != null ? e.Rev : 0;
            if (rev == _recRev) return;
            _recRev = rev;
            _recOk = e != null && NpcAuthorityRecord.TryParse(e.Value, out _rec);
            bool auth = IsAuthority;
            if (auth != _wasAuthority || _recOk)
            {
                _localChanges++;
                _log.Info("NPCAUTH " + Regions.Name(region) + " " + (_recOk ? _rec.ToString() : "no record") + ": this PC " + (auth ? "SIMULATES" : "FOLLOWS") + " the region's NPCs");
            }
            _wasAuthority = auth;
        }

        public string Stats
        {
            get { return "NPCAUTH_STATS region " + Regions.Name(_recRegion) + " " + (_recOk ? _rec.ToString() : "no record") + " authority " + IsAuthority + " commits " + _commits + " transfers " + _transfers + " localChanges " + _localChanges; }
        }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            _cand.Clear(); _arrivals.Clear();
            if (_host && _world.Host != null) _world.Host.Objects.NpcOwner = null;
        }
    }
}
