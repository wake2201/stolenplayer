// 0.1.8: which original associate clips show a walking teammate. The model has a standing heavy-carry clip (CarryRun) and a crouch
// clip (Sneaking) but no crouched carry, so that one state uses both: Sneaking for the hips and legs, CarryRun from the spine up
// (arms, hands and the chest-mounted object keep the original carry pose). No wire change: crouching and carrying are already sent.
using System;

namespace TS2MP.Shared
{
    public enum AvatarClip : byte { Idle, Walk, Run, Crouch, Carry }

    public struct AvatarPose
    {
        public AvatarClip Base; public float Speed;
        public bool CarryUpper; public float UpperSpeed;

        static float Clamp(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; }

        public static AvatarPose Decide(float sp, bool crouching, bool running, bool carrying, bool hasCrouch, bool hasCarry, bool hasUpper, float walkRef, float runRef, float crouchRef)
        {
            var p = new AvatarPose { Speed = 1f };
            bool carry = carrying && hasCarry, crouch = crouching && hasCrouch;
            float carrySpeed = sp < 0.2f ? 0f : Clamp(sp / walkRef, 0.5f, 1.4f);
            if (carry && !(crouch && hasUpper)) { p.Base = AvatarClip.Carry; p.Speed = carrySpeed; return p; }
            if (crouch)
            {
                p.Base = AvatarClip.Crouch; p.Speed = sp < 0.15f ? 0f : Clamp(sp / crouchRef, 0.5f, 1.5f);
                p.CarryUpper = carry; p.UpperSpeed = carry ? carrySpeed : 0f;
                return p;
            }
            if (sp < 0.2f) return p;
            if ((running && sp > walkRef * 1.15f) || sp > (walkRef + runRef) * 0.5f) { p.Base = AvatarClip.Run; p.Speed = Clamp(sp / runRef, 0.6f, 1.5f); }
            else { p.Base = AvatarClip.Walk; p.Speed = Clamp(sp / walkRef, 0.5f, 1.6f); }
            return p;
        }
    }
}
