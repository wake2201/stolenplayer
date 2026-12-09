// W9.3.2 security-camera sweep: wire batch + pure rules. Original (1.27c IL) SecurityCamera.Update IL_0242..IL_0391: while
// !isDisabled && actually_rotate: addTime += dt unless rotatingTowards; addTime > rotateTime -> addTime = 0, rot1 = !rot1,
// rotatingTowards = true; RotateObj.localRotation = RotateTowards(local, rot1 ? Euler(0, RotateSecond, 0) : SaveRot,
// dt * RotateSpeed) until reached. Every PC ran that on its own clock, so the two sweeps drifted apart. The region's
// simulation owner sends its ORIGINAL calculated state (local rotation, rot1, rotatingTowards, addTime) for every census-
// identified camera of the region: on a direction change (polled 10 Hz) and as a 2 s heartbeat. The other PC writes those
// original fields; its original Update keeps running between batches (same deterministic rule), so no per-frame transform
// stream is needed. Disables are not part of this (W6B WOBJ shares the original permanent DisableCamera).
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct CameraState
    {
        public uint Hash; public Quat16 Rot; public bool Rot1, Towards, Disabled; public float AddTime;
        public const int WireSize = 15;
    }

    public static class CameraSweepCodec
    {
        public const int MaxEntries = 64, HeaderSize = 10;   // type + region + seq + count; 64 x 15 B + 10 = 970 B < one UDP MTU

        public static void Write(NetDataWriter w, int region, uint seq, List<CameraState> cams)
        {
            int n = cams.Count < MaxEntries ? cams.Count : MaxEntries;
            w.Put((byte)MsgType.CameraSweep); w.Put(region); w.Put(seq); w.Put((byte)n);
            for (int i = 0; i < n; i++)
            {
                var c = cams[i];
                w.Put(c.Hash); c.Rot.Write(w);
                w.Put((byte)((c.Rot1 ? 1 : 0) | (c.Towards ? 2 : 0) | (c.Disabled ? 4 : 0)));
                float t = c.AddTime * 100f; w.Put((ushort)(t <= 0f ? 0 : t >= 65535f ? 65535 : (int)t));
            }
        }

        // Reader positioned after the message type byte; fills `into` (cleared first).
        public static bool TryRead(NetDataReader r, out int region, out uint seq, List<CameraState> into)
        {
            region = 0; seq = 0; into.Clear();
            if (r.AvailableBytes < HeaderSize - 1) return false;
            region = r.GetInt(); seq = r.GetUInt(); int n = r.GetByte();
            if (n > MaxEntries || r.AvailableBytes != n * CameraState.WireSize) return false;
            for (int i = 0; i < n; i++)
            {
                var c = new CameraState { Hash = r.GetUInt(), Rot = Quat16.Read(r) };
                byte f = r.GetByte(); c.Rot1 = (f & 1) != 0; c.Towards = (f & 2) != 0; c.Disabled = (f & 4) != 0;
                c.AddTime = r.GetUShort() / 100f;
                float q = c.Rot.Fx * c.Rot.Fx + c.Rot.Fy * c.Rot.Fy + c.Rot.Fz * c.Rot.Fz + c.Rot.Fw * c.Rot.Fw;
                if (f > 7 || c.Hash == 0 || q < 0.9f || q > 1.1f) { into.Clear(); return false; }
                into.Add(c);
            }
            return true;
        }
    }

    public static class CameraRules
    {
        public const double PollSeconds = 0.1, HeartbeatSeconds = 2.0, RebuildSeconds = 5.0;

        // The region's simulation owner (WOBJ region record, W4.2B: lowest present member) supplies the sweep; without a
        // ready record the host does.
        public static bool IsOwner(bool host, bool recordKnown, byte recordOwner, byte mySlot) { return recordKnown ? recordOwner == mySlot : host; }

        // A batch is sent on a direction change (rot1 / rotatingTowards flipped) or as the heartbeat.
        public static bool Changed(bool prevRot1, bool prevTowards, bool rot1, bool towards) { return prevRot1 != rot1 || prevTowards != towards; }

        // Observer: only a rotating camera that is not disabled on either side takes the owner's state; an outdated batch
        // can never resume a camera that is disabled here.
        public static bool Apply(bool localOwner, bool localDisabled, bool localRotates, bool entryDisabled)
        {
            return !localOwner && !localDisabled && localRotates && !entryDisabled;
        }
    }

    // Observer acceptance: same region, newer sequence; a region change starts fresh. Pure.
    public sealed class CameraSweepFilter
    {
        int _region = int.MinValue; uint _seq; bool _has;
        public long Stale, WrongRegion;

        public bool Accept(int localRegion, int region, uint seq)
        {
            if (localRegion == Regions.None || region != localRegion) { WrongRegion++; return false; }
            if (region != _region) { _region = region; _has = false; }
            if (_has && !SnapshotValidation.IsNewer(seq, _seq)) { Stale++; return false; }
            _seq = seq; _has = true; return true;
        }
        public void Reset() { _region = int.MinValue; _has = false; }
    }
}
