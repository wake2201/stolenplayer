// W10.3: comparable registry digest + per-category diagnostics (wire / rules: src/Shared/Entities.cs).
//   Authority of the region: every EntityDigests.DigestSeconds a reliable MsgType 33 with one KindDigest per category
//   (Resident, Dog, Pedestrian from NpcSync; TrafficCar from TrafficSync) over the SAME network ids the streams use.
//   Observer: compares with its own registry of the same categories. Mismatch -> ENTITY_DIGEST line (category
//   authority/local); two in a row -> resync of the mismatching subsystem only (W10.4: NPC snapshot and / or traffic set).
// "100/100 residents" alone is no completeness proof any more: every synced category is in the digest.
// Cost: a few hundred id mixes per 5 s on each PC; one ~50 B reliable message per 5 s.
using System;
using System.Collections.Generic;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class EntityDiag : IDisposable
    {
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world;
        readonly Func<NpcSync> _npc; readonly Func<TrafficSync> _traffic;
        readonly List<KindDigest> _mine = new List<KindDigest>(8), _theirs = new List<KindDigest>(8);
        readonly List<string> _diff = new List<string>(8);
        readonly NetDataWriter _w = new NetDataWriter();
        readonly DigestWatch _watch = new DigestWatch();
        double _next; long _sent, _recv, _rejected, _malformed; string _last = "none"; int _mask;

        public EntityDiag(SessionNode node, InstanceLog log, WorldSync world, Func<NpcSync> npc, Func<TrafficSync> traffic)
        {
            _node = node; _log = log; _world = world; _npc = npc; _traffic = traffic;
            _node.MessageReceived += OnMessage;
            _log.Info("ENTITY registry digest ready (MsgType 33 every " + EntityDigests.DigestSeconds + " s from the region's simulation authority; categories Resident / Dog / Pedestrian / TrafficCar; " + EntityDigests.MismatchesForResync + " mismatches in a row -> full resync)");
        }

        void Collect(List<KindDigest> into)
        {
            into.Clear();
            var n = _npc(); if (n != null) n.Digest(into);
        }

        public void Update()
        {
            double now = Time.realtimeSinceStartup;
            if (now < _next) return;
            _next = now + EntityDigests.DigestSeconds;
            var n = _npc(); var auth = NpcAuthoritySync.Instance;
            if (n == null || auth == null || !n.IsAuthorityMode || !_node.IsConnected) return;
            Collect(_mine);
            _w.Reset(); EntityDigests.Write(_w, n.Region, auth.Generation, _world.LocalSlot, _mine);
            if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable)) _sent++;
        }

        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.EntityDigest) return;
            _recv++;
            int region; ushort gen; byte sender;
            if (!EntityDigests.TryRead(r, out region, out gen, out sender, _theirs)) { _malformed++; return; }
            var n = _npc(); var auth = NpcAuthoritySync.Instance;
            if (n == null || auth == null || !n.IsObserverMode || !auth.Accept(region, sender, gen)) { _rejected++; return; }
            Collect(_mine);
            int bad = EntityDigests.Compare(_theirs, _mine, _diff);
            _last = bad == 0 ? "match (" + string.Join(", ", _theirs.ConvertAll(d => d.Kind + " " + d.Count).ToArray()) + ")" : "MISMATCH " + string.Join("; ", _diff.ToArray());
            if (bad > 0 && (_watch.Mismatches < 5 || _watch.Mismatches % 20 == 0)) _log.Warn("ENTITY_DIGEST " + Regions.Name(region) + " P" + sender + " gen " + gen + ": " + _last + " (authority/local)");
            if (bad > 0) _mask |= EntityDigests.MismatchMask(_theirs, _mine);
            if (_watch.OnCompare(bad))
            {
                bool npc = EntityDigests.NpcCategories(_mask); _mask = 0;
                _log.Warn("ENTITY_DIGEST " + EntityDigests.MismatchesForResync + " mismatches in a row: resync of the NPC snapshot requested" + (npc ? "" : " (no NPC category differs: none sent)"));
                if (npc) n.AskResyncNow(NpcResyncCodec.ReasonDigest);   // W10.4: only the subsystem whose category differs
            }
            else if (bad == 0) _mask = 0;
        }

        internal string Stats { get { return "ENTITY_DIGEST sent " + _sent + " recv " + _recv + " rejected " + _rejected + " malformed " + _malformed + " checks " + _watch.Checks + " mismatches " + _watch.Mismatches + " resyncs " + _watch.ResyncsAsked + " last " + _last; } }

        public void Dispose() { _node.MessageReceived -= OnMessage; }
    }
}
