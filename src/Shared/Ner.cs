// W11 Native Entity Replication (NER) - wire layer. One replication system for every NPC category (residents, dogs,
// pedestrians, traffic cars + drivers, police officers / cars / helicopter), on the ORIGINAL entities of both PCs.
// Design and evidence: internal W11 plan §3. Model / rules: NerModel.cs. Unity side: src/Plugin/Ner*.cs.
//   Entity channel (SessionNode.ChannelEntity, ReliableOrdered): lease, baseline, events, actions, consequences, resync.
//   State stream (SessionNode.ChannelState, Unreliable): MTU-bounded parts planned on real bytes (SnapshotParts).
// Every message carries the region; owner-sent messages carry the owner slot and the lease / stream epoch so a late packet of
// an older owner or life can never overwrite newer state.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum NerKind : byte { None = 0, Resident = 1, Dog = 2, Pedestrian = 3, TrafficCar = 4, Officer = 5, PoliceCar = 6, Helicopter = 7, Creature = 8 }

    public static class NerKinds
    {
        public const int Count = 9;
        // Region entities follow the region lease; pursuit entities belong to the PC whose original Police_Manager spawned them.
        public static bool Regional(NerKind k) { return k == NerKind.Resident || k == NerKind.Dog || k == NerKind.Pedestrian || k == NerKind.TrafficCar || k == NerKind.Creature; }
        public static bool Police(NerKind k) { return k == NerKind.Officer || k == NerKind.PoliceCar || k == NerKind.Helicopter; }
        public static bool Valid(byte k) { return k >= 1 && k <= 8; }
        public static ulong Key(NerKind k, uint id) { return ((ulong)(byte)k << 32) | id; }
        public static NerKind KindOf(ulong key) { return (NerKind)(byte)(key >> 32); }
        public static uint IdOf(ulong key) { return (uint)key; }
        public static string Name(ulong key) { return KindOf(key) + ":" + IdOf(key).ToString("X8"); }
        // Dynamic ids: owner slot in the top byte, serial below (never collides with the other PC's ids).
        public static uint DynamicId(byte owner, uint serial) { return ((uint)owner << 24) | (serial & 0xFFFFFFu); }
    }

    // Common flag bits of NerState.Flags (kind-specific bits from 0x0100 upward, defined by the adapters).
    public static class NerFlags
    {
        public const ushort Active = 0x0001, Ragdoll = 0x0002, Knocked = 0x0004, Alert = 0x0008, Moving = 0x0010, Highlight = 0x0020;
    }

    // One entity's replicated state (stream entry and the core of a baseline record). 33 B on the wire.
    public struct NerState
    {
        public NerKind Kind; public uint Id; public ushort Life; public ushort Flags;
        public float X, Y, Z; public ushort Yaw;            // yaw: 0..65535 = 0..360 deg
        public uint Clip; public ushort ClipTime;           // dominant original clip (name hash) + normalized time * 1000 (mod 65.536)
        public byte Peace; public ushort Aux; public byte Engaged;   // Aux: kind-specific (concern code, siren, stars); Engaged: player slot the NPC reacts to
        public const int Size = 1 + 4 + 2 + 2 + 12 + 2 + 4 + 2 + 1 + 2 + 1;
        public ulong Key { get { return NerKinds.Key(Kind, Id); } }
        public bool Has(ushort f) { return (Flags & f) != 0; }

        public void Write(NetDataWriter w)
        {
            w.Put((byte)Kind); w.Put(Id); w.Put(Life); w.Put(Flags); w.Put(X); w.Put(Y); w.Put(Z); w.Put(Yaw); w.Put(Clip); w.Put(ClipTime); w.Put(Peace); w.Put(Aux); w.Put(Engaged);
        }
        public static bool TryRead(NetDataReader r, out NerState s)
        {
            s = default(NerState);
            if (r.AvailableBytes < Size) return false;
            byte k = r.GetByte(); s.Kind = (NerKind)k; s.Id = r.GetUInt(); s.Life = r.GetUShort(); s.Flags = r.GetUShort();
            s.X = r.GetFloat(); s.Y = r.GetFloat(); s.Z = r.GetFloat(); s.Yaw = r.GetUShort(); s.Clip = r.GetUInt(); s.ClipTime = r.GetUShort();
            s.Peace = r.GetByte(); s.Aux = r.GetUShort(); s.Engaged = r.GetByte();
            return NerKinds.Valid(k) && Finite(s.X) && Finite(s.Y) && Finite(s.Z) && s.Engaged <= 7;
        }
        static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 1e6f; }
        public override string ToString() { return NerKinds.Name(Key) + " life " + Life + " @" + X.ToString("0.0") + "," + Y.ToString("0.0") + "," + Z.ToString("0.0") + " flags " + Flags.ToString("X4"); }
    }

    // Decision state of an entity (persistent original fields that are not visible in the pose): written into the original
    // object when that PC becomes the simulator, so the original AI continues where the previous simulator left it. 12 B.
    public struct NerDecision
    {
        public short Hour; public ushort Bits; public float Timer; public float Value;
        public const int Size = 2 + 2 + 4 + 4;
        public void Write(NetDataWriter w) { w.Put(Hour); w.Put(Bits); w.Put(Timer); w.Put(Value); }
        public static bool TryRead(NetDataReader r, out NerDecision d)
        {
            d = default(NerDecision); if (r.AvailableBytes < Size) return false;
            d.Hour = r.GetShort(); d.Bits = r.GetUShort(); d.Timer = r.GetFloat(); d.Value = r.GetFloat();
            return !float.IsNaN(d.Timer) && !float.IsNaN(d.Value);
        }
    }

    // Complete record of one entity (baseline entry, spawn event payload): state + variant (prefab name hash for spawned
    // entities, 0 for scene entities) + decision state. 49 B.
    public struct NerRecord
    {
        public NerState State; public uint Variant; public NerDecision Decision;
        public const int Size = NerState.Size + 4 + NerDecision.Size;
        public ulong Key { get { return State.Key; } }
        public void Write(NetDataWriter w) { State.Write(w); w.Put(Variant); Decision.Write(w); }
        public static bool TryRead(NetDataReader r, out NerRecord rec)
        {
            rec = default(NerRecord);
            if (!NerState.TryRead(r, out rec.State) || r.AvailableBytes < 4) return false;
            rec.Variant = r.GetUInt();
            return NerDecision.TryRead(r, out rec.Decision);
        }
    }

    // ---- lease (host -> every peer; release: holder -> host) ----
    public enum NerLeasePhase : byte { None = 0, Granted = 1, Revoking = 2 }

    public struct NerLease
    {
        public int Region; public ushort Epoch; public byte Owner; public NerLeasePhase Phase; public byte Next;   // Next: the slot a revoke hands over to
        public const int Size = 4 + 2 + 1 + 1 + 1;
        public bool Holds(byte slot) { return Phase == NerLeasePhase.Granted && Owner == slot && slot != 0; }
        public void Write(NetDataWriter w) { w.Put((byte)MsgType.NerLease); w.Put(Region); w.Put(Epoch); w.Put(Owner); w.Put((byte)Phase); w.Put(Next); }
        public static bool TryRead(NetDataReader r, out NerLease l)
        {
            l = default(NerLease); if (r.AvailableBytes < Size) return false;
            l.Region = r.GetInt(); l.Epoch = r.GetUShort(); l.Owner = r.GetByte(); byte p = r.GetByte(); l.Phase = (NerLeasePhase)p; l.Next = r.GetByte();
            return p <= 2 && l.Owner <= 7 && l.Next <= 7;
        }
        public override string ToString() { return Regions.Name(Region) + " lease epoch " + Epoch + " " + Phase + (Owner != 0 ? " P" + Owner : "") + (Phase == NerLeasePhase.Revoking ? " -> P" + Next : ""); }
    }

    public struct NerRelease
    {
        public int Region; public ushort Epoch; public byte Slot; public uint BaselineSeq;
        public const int Size = 4 + 2 + 1 + 4;
        public void Write(NetDataWriter w) { w.Put((byte)MsgType.NerRelease); w.Put(Region); w.Put(Epoch); w.Put(Slot); w.Put(BaselineSeq); }
        public static bool TryRead(NetDataReader r, out NerRelease x)
        {
            x = default(NerRelease); if (r.AvailableBytes < Size) return false;
            x.Region = r.GetInt(); x.Epoch = r.GetUShort(); x.Slot = r.GetByte(); x.BaselineSeq = r.GetUInt();
            return x.Slot >= 1 && x.Slot <= 7;
        }
    }

    // ---- baseline (owner -> other PC): every entity the owner simulates in the region, in parts of <= MaxRecords ----
    public struct NerBaselineHeader
    {
        public int Region; public byte Owner; public ushort Epoch; public uint Id; public uint EventSeq, Snapshot; public ushort Part, Parts, Count; public byte Reason;
        public const int Size = 4 + 1 + 2 + 4 + 4 + 4 + 2 + 2 + 2 + 1;
        public const int MaxRecords = 40;   // 40 x 49 B + 26 B ≈ 2 KB per reliable message (fragmented by LiteNetLib)
        public const byte ReasonJoin = 1, ReasonRequest = 2, ReasonGrant = 3, ReasonRelease = 4, ReasonPeriodic = 5;
        public void Write(NetDataWriter w) { w.Put((byte)MsgType.NerBaseline); w.Put(Region); w.Put(Owner); w.Put(Epoch); w.Put(Id); w.Put(EventSeq); w.Put(Snapshot); w.Put(Part); w.Put(Parts); w.Put(Count); w.Put(Reason); }
        public static bool TryRead(NetDataReader r, out NerBaselineHeader h)
        {
            h = default(NerBaselineHeader); if (r.AvailableBytes < Size) return false;
            h.Region = r.GetInt(); h.Owner = r.GetByte(); h.Epoch = r.GetUShort(); h.Id = r.GetUInt(); h.EventSeq = r.GetUInt(); h.Snapshot = r.GetUInt(); h.Part = r.GetUShort(); h.Parts = r.GetUShort(); h.Count = r.GetUShort(); h.Reason = r.GetByte();
            return h.Owner >= 1 && h.Owner <= 7 && h.Parts >= 1 && h.Part < h.Parts && h.Count <= MaxRecords;
        }
    }

    // ---- events (owner -> other PC, ordered per owner + region by Seq) ----
    public enum NerEventKind : byte { Spawn = 1, Despawn = 2, Knockout = 3, Wake = 4, Ragdoll = 5, Alert = 6, Engage = 7, Release = 8, Impulse = 9, Discover = 10, Voice = 11 }   // NPCQA2: Voice = an original voice clip the simulating PC played on the NPC (Arg = clip name hash, F = 1 PlayOneShot / 0 Play)

    public struct NerEvent
    {
        public int Region; public byte Owner; public ushort Epoch; public uint Seq;
        public NerEventKind Kind; public ulong Key; public ushort Life; public int Arg; public float F; public float X, Y, Z;
        public NerRecord Record;   // Spawn only
        public const int HeaderSize = 4 + 1 + 2 + 4;
        public const byte NerEventMax = 11;
        public const int BodySize = 1 + 1 + 4 + 2 + 4 + 4 + 12;
        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.NerEvent); w.Put(Region); w.Put(Owner); w.Put(Epoch); w.Put(Seq);
            w.Put((byte)Kind); w.Put((byte)NerKinds.KindOf(Key)); w.Put(NerKinds.IdOf(Key)); w.Put(Life); w.Put(Arg); w.Put(F); w.Put(X); w.Put(Y); w.Put(Z);
            if (Kind == NerEventKind.Spawn) Record.Write(w);
        }
        public static bool TryRead(NetDataReader r, out NerEvent e)
        {
            e = default(NerEvent); if (r.AvailableBytes < HeaderSize + BodySize) return false;
            e.Region = r.GetInt(); e.Owner = r.GetByte(); e.Epoch = r.GetUShort(); e.Seq = r.GetUInt();
            byte k = r.GetByte(); e.Kind = (NerEventKind)k; byte kind = r.GetByte(); uint id = r.GetUInt(); e.Key = NerKinds.Key((NerKind)kind, id);
            e.Life = r.GetUShort(); e.Arg = r.GetInt(); e.F = r.GetFloat(); e.X = r.GetFloat(); e.Y = r.GetFloat(); e.Z = r.GetFloat();
            if (k < 1 || k > NerEventMax || !NerKinds.Valid(kind) || e.Owner < 1 || e.Owner > 7) return false;
            if (e.Kind == NerEventKind.Spawn && (!NerRecord.TryRead(r, out e.Record) || e.Record.Key != e.Key)) return false;
            return true;
        }
        public override string ToString() { return Kind + " " + NerKinds.Name(Key) + " life " + Life + " seq " + Seq + " P" + Owner; }
    }

    // ---- actions (non-owner -> owner): the owner runs the original method on its native entity ----
    // NPCPAR (protocol 69): Gate = the perceiving PC's CURRENT possession gate inputs of one NPC, sent on change (alpha.3 latched them
    // at the last Seen / InHear); Alert = an original player-side alert (PlayerScript.AlertNPCs_Landing / AlertNPCs_DistanceBased) that
    // lowered the NPC's peace_amount and called AI.HeardSound() on the observing PC: F = the original decrement, Arg = NerAlert source.
    public enum NerActionKind : byte { Seen = 1, Lost = 2, InHear = 3, OutHear = 4, Heard = 5, Knockout = 6, Ragdoll = 7, Impulse = 8, DogMeat = 9, Gate = 10, Alert = 11, Escape = 12 }

    public struct NerAction
    {
        public int Region; public byte Sender; public NerActionKind Kind; public ulong Key; public ushort Life; public int Arg; public float F; public float X, Y, Z; public byte Flags;
        public ushort Attempt;   // 0.1.4: Jail attempt of the sender's scene (0 = other region)
        public const int Size = 4 + 1 + 1 + 1 + 4 + 2 + 4 + 4 + 12 + 1 + 2;
        public static bool Perception(NerActionKind k) { return k == NerActionKind.Seen || k == NerActionKind.Lost || k == NerActionKind.InHear || k == NerActionKind.OutHear; }
        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.NerAction); w.Put(Region); w.Put(Sender); w.Put((byte)Kind); w.Put((byte)NerKinds.KindOf(Key)); w.Put(NerKinds.IdOf(Key)); w.Put(Life); w.Put(Arg); w.Put(F); w.Put(X); w.Put(Y); w.Put(Z); w.Put(Flags); w.Put(Attempt);
        }
        public static bool TryRead(NetDataReader r, out NerAction a)
        {
            a = default(NerAction); if (r.AvailableBytes < Size) return false;
            a.Region = r.GetInt(); a.Sender = r.GetByte(); byte k = r.GetByte(); a.Kind = (NerActionKind)k; byte kind = r.GetByte(); uint id = r.GetUInt(); a.Key = NerKinds.Key((NerKind)kind, id);
            a.Life = r.GetUShort(); a.Arg = r.GetInt(); a.F = r.GetFloat(); a.X = r.GetFloat(); a.Y = r.GetFloat(); a.Z = r.GetFloat(); a.Flags = r.GetByte(); a.Attempt = r.GetUShort();
            return k >= 1 && k <= 12 && NerKinds.Valid(kind) && a.Sender >= 1 && a.Sender <= 7 && !float.IsNaN(a.F) && !float.IsNaN(a.X);
        }
    }

    // ---- consequences (owner -> the engaged player's PC): original PlayerScript methods run there ----
    public enum NerConsequenceKind : byte { PoliceCall = 1, Tazed = 2, Spotted = 3, Detection = 4, SeenByNpc = 5, SeenIllegal = 6, StealthSeen = 7, Marked = 8, CarCompromised = 9, CarUncompromised = 10, Sprayed = 11 }   // W11.2: Marked = the teammate spotted (highlighted) this NPC; CarCompromised / CarUncompromised = a police car recognised / lost the target player's car (PlayerScript methods); Sprayed = a resident's pepper spray (Arg 0 = shown, 1 = hit: original PlayerScript.GotSprayed)

    public struct NerConsequence
    {
        public int Region; public ulong Key; public NerConsequenceKind Kind; public byte Target; public int Arg;
        public ushort Life, Pursuit;   // W11.3: the target's encounter as the deciding PC knew it (EncounterRules.Accept on the target's PC)
        public ushort Attempt;         // 0.1.4: Jail attempt of the deciding PC's scene (0 = other region)
        public const int Size = 4 + 1 + 4 + 1 + 1 + 4 + 2 + 2 + 2;
        public const byte NerConsequenceMax = 11;
        public void Write(NetDataWriter w) { w.Put((byte)MsgType.NerConsequence); w.Put(Region); w.Put((byte)NerKinds.KindOf(Key)); w.Put(NerKinds.IdOf(Key)); w.Put((byte)Kind); w.Put(Target); w.Put(Arg); w.Put(Life); w.Put(Pursuit); w.Put(Attempt); }
        public static bool TryRead(NetDataReader r, out NerConsequence c)
        {
            c = default(NerConsequence); if (r.AvailableBytes < Size) return false;
            c.Region = r.GetInt(); byte kind = r.GetByte(); uint id = r.GetUInt(); c.Key = NerKinds.Key((NerKind)kind, id); byte k = r.GetByte(); c.Kind = (NerConsequenceKind)k; c.Target = r.GetByte(); c.Arg = r.GetInt(); c.Life = r.GetUShort(); c.Pursuit = r.GetUShort(); c.Attempt = r.GetUShort();
            return NerKinds.Valid(kind) && k >= 1 && k <= NerConsequenceMax && c.Target >= 1 && c.Target <= 7;
        }
    }

    // ---- resync (receiver -> owner): send a fresh baseline ----
    public struct NerResync
    {
        public int Region; public byte Owner; public byte Requester; public byte Reason;
        public const int Size = 4 + 1 + 1 + 1;
        public const byte ReasonJoin = 1, ReasonGap = 2, ReasonStarved = 3, ReasonUnknown = 4, ReasonAudit = 5;
        public void Write(NetDataWriter w) { w.Put((byte)MsgType.NerResync); w.Put(Region); w.Put(Owner); w.Put(Requester); w.Put(Reason); }
        public static bool TryRead(NetDataReader r, out NerResync x)
        {
            x = default(NerResync); if (r.AvailableBytes < Size) return false;
            x.Region = r.GetInt(); x.Owner = r.GetByte(); x.Requester = r.GetByte(); x.Reason = r.GetByte();
            return x.Owner >= 1 && x.Owner <= 7 && x.Requester >= 1 && x.Requester <= 7;
        }
    }

    // ---- state stream (unreliable parts): SnapshotParts header (generation = epoch) + owner time + entries ----
    public static class NerStateCodec
    {
        public const int TimeSize = 4;
        public static readonly SnapshotParts.Put<NerState> Put = (w, s) => s.Write(w);

        // Reader positioned after the type byte.
        public static bool TryReadHeader(NetDataReader r, out SnapshotHeader h, out float ownerTime)
        {
            ownerTime = 0f;
            if (!SnapshotParts.ReadHeader(r, out h) || r.AvailableBytes < TimeSize) return false;
            ownerTime = r.GetFloat();
            return !float.IsNaN(ownerTime) && h.Count <= SnapshotParts.MaxEntriesPerPart;
        }

        // Plans and sends one stream tick as MTU-bounded parts (the planner measures real bytes; TimeSize is reserved).
        public static int Send(NetDataWriter w, NetDataWriter scratch, List<int> ends, int region, ushort epoch, byte owner, uint snapshot, float ownerTime,
            List<NerState> list, int maxPacket, Func<NetDataWriter, bool> send, ref int largest, ref int refused)
        {
            if (list.Count == 0) return 0;
            if (!SnapshotParts.Plan(scratch, list, Put, maxPacket - TimeSize, ends)) return -1;
            int sent = 0, from = 0;
            for (int p = 0; p < ends.Count; p++)
            {
                int to = ends[p];
                w.Reset(); SnapshotParts.WriteHeader(w, MsgType.NerState, region, epoch, owner, snapshot, (byte)p, (byte)ends.Count, (byte)(to - from)); w.Put(ownerTime);
                for (int i = from; i < to; i++) list[i].Write(w);
                if (w.Length > largest) largest = w.Length;
                if (send(w)) sent++; else refused++;
                from = to;
            }
            return sent;
        }
    }
}
