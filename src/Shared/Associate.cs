// 0.1.3: the original associate (CodenameAI "Codename" of MainScene, freed in the Jail in story23 or invited by phone) as ONE entity.
// Original: every PC has its own PlayerScript.codenameAI that follows that PC's player. ActivateAssociateJail.Update runs on both PCs
// (shared cell door), so two copies followed two different players. Rule: the host commits one owner per region (registry, Region scope,
// WorldKeys.Associate = owner slot + generation). The owner's PC runs the original CodenameAI unchanged (path finding, following, actions,
// voice); the other PC shows that calculated state on ITS original Codename object, whose own Update stays off. Freed in the Jail: the
// owner is the player who opened her cell (committed lock state), not the PC whose Update happened to run first.
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum AssociateOp : byte { Freed = 1, Invited = 2, Gone = 3 }

    public struct AssociateRequest
    {
        public AssociateOp Op; public int Region;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put((byte)Op); w.Put(Region); return w.CopyData(); }
        public static bool TryParse(byte[] b, out AssociateRequest r)
        {
            r = default(AssociateRequest); if (b == null || b.Length != 5 || b[0] < 1 || b[0] > 3) return false;
            r.Op = (AssociateOp)b[0]; r.Region = System.BitConverter.ToInt32(b, 1); return r.Region != Regions.None;
        }
    }

    public struct AssociateRecord
    {
        public byte Owner; public ushort Gen;
        public byte[] ToBytes() { return new[] { Owner, (byte)Gen, (byte)(Gen >> 8) }; }
        public static bool TryParse(byte[] b, out AssociateRecord r)
        {
            r = default(AssociateRecord); if (b == null || b.Length != 3 || b[0] > 2) return false;
            r.Owner = b[0]; r.Gen = (ushort)(b[1] | b[2] << 8); return true;
        }
    }

    public enum AssociateMode : byte { Local, Hold, Owner, Replica }

    public static class AssociateRules
    {
        public const double SendSeconds = 0.066, HoldSeconds = 3.0, RetrySeconds = 1.0, GoneSeconds = 1.5, StaleSeconds = 3.0;
        public const float SnapDistance = 6f;

        // Host: slot asks for the associate of a region. opener = who opened her cell (0 = unknown).
        public static ProposalCode Claim(AssociateRecord cur, byte slot, int slotRegion, AssociateRequest q, byte opener, int openerRegion, out byte owner)
        {
            owner = cur.Owner;
            if (slotRegion != q.Region) return ProposalCode.NotAuthorized;
            if (q.Op == AssociateOp.Gone) { if (cur.Owner != slot) return ProposalCode.Unchanged; owner = 0; return ProposalCode.Accepted; }
            if (cur.Owner != 0) return cur.Owner == slot ? ProposalCode.Unchanged : ProposalCode.Busy;
            if (q.Op == AssociateOp.Freed && q.Region != JailRules.JailRegion) return ProposalCode.Invalid;
            owner = q.Op == AssociateOp.Freed && (opener == 1 || opener == 2) && openerRegion == q.Region ? opener : slot;
            return ProposalCode.Accepted;
        }

        // What this PC does with its original object. sinceClaim < 0 = no claim open.
        public static AssociateMode Mode(bool live, byte owner, byte me, bool localActive, double sinceClaim)
        {
            if (!live) return AssociateMode.Local;
            if (owner == me) return AssociateMode.Owner;
            if (owner != 0) return AssociateMode.Replica;
            return localActive && sinceClaim >= 0 && sinceClaim < HoldSeconds ? AssociateMode.Hold : AssociateMode.Local;
        }

        // The original companion takes the car's associate seat; a human passenger keeps that seat, she follows on foot.
        public static bool MayTakeSeat(byte passenger) { return passenger == 0; }
    }

    public struct AssociateState
    {
        public int Region; public ushort Gen; public uint Seq; public Vec3 Pos; public float Yaw; public byte Anim; public bool InCar, Sneak, Mask;
        public const int WireSize = 28;
        // original clip fields of CodenameAI, wire order
        public static readonly string[] AnimFields = { "idleAnim", "walkAnim", "runAnim", "sneakAnim", "kneelAnim", "heavyRunAnim", "sitAnim" };

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.Associate); w.Put(Region); w.Put(Gen); w.Put(Seq); w.Put(Pos.X); w.Put(Pos.Y); w.Put(Pos.Z); w.Put(Yaw); w.Put(Anim);
            w.Put((byte)((InCar ? 1 : 0) | (Sneak ? 2 : 0) | (Mask ? 4 : 0)));
        }
        public static bool TryRead(NetDataReader r, out AssociateState s)   // after the type byte
        {
            s = default(AssociateState); if (r.AvailableBytes != WireSize) return false;
            s.Region = r.GetInt(); s.Gen = r.GetUShort(); s.Seq = r.GetUInt(); s.Pos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat()); s.Yaw = r.GetFloat(); s.Anim = r.GetByte();
            byte f = r.GetByte(); s.InCar = (f & 1) != 0; s.Sneak = (f & 2) != 0; s.Mask = (f & 4) != 0;
            float sum = s.Pos.X + s.Pos.Y + s.Pos.Z + s.Yaw;
            return f < 8 && s.Anim < AnimFields.Length && !float.IsNaN(sum) && !float.IsInfinity(sum);
        }
    }
}
