// 0.1.8 theft of the original campaign cars: the shared state of the parts a player works on before driving away.
// Original facts (IL, Assembly-CSharp 1.27c; region scene data of the eight stealable CarControllers):
//   Door lock  LockedCarDoor: BeginDrill -> DrillingCarDoor (progress "status" restarts at 0 with every BeginDrill), or the cloned key signal;
//              both end in UnlockDoor (tag "Door", CarController.TriggerAlarm while has_alarm, component destroyed).
//   Alarm      CarAlarm + CarAlarmMinigame: success = CarAlarm.AlarmDisarmed, failure = CarController.TriggerAlarm (can be tried again).
//   Ignition   SteeringWheel: cables (CableMinigame) or PDA (Voltage_Minigame), played on the driver seat; both restart from zero when closed.
//   No part keeps partial progress in the original, so only finished steps are shared; the other player continues with the next step.
//   Every region scene load recreates the car, its lock, alarm and ignition: the shared state ends when the last player leaves the region.
// The forklift's key lock is an ordinary Lockpick + Door pair and already belongs to the shared world objects (WorldObjectSync).
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    public enum TheftPart : byte { Door = 0, Alarm = 1 }                         // parts with a minigame outside the car: one player at a time
    [Flags] public enum TheftBits : byte { None = 0, DoorOpen = 1, AlarmOff = 2, Ignition = 4 }
    public enum TheftOp : byte { Reserve = 1, Release = 2, Done = 3, AlarmSound = 4 }

    // Session proposal "w93thq" (arg = sender slot 2), 4 bytes.
    public struct TheftRequest
    {
        public TheftOp Op; public byte Car, Value;                                // Value: TheftPart (Reserve / Release) or TheftBits, one bit (Done)
        public const int WireSize = 4;
        public byte[] ToBytes() { return new[] { (byte)1, (byte)Op, Car, Value }; }
        public static bool TryParse(byte[] v, out TheftRequest q)
        {
            q = default(TheftRequest); if (v == null || v.Length != WireSize || v[0] != 1 || v[1] < 1 || v[1] > 4 || v[2] >= StolenCarCatalog.All.Count) return false;
            if (v[1] <= 2 ? v[3] > 1 : v[1] == 3 ? v[3] != 1 && v[3] != 2 && v[3] != 4 : v[3] != 0) return false;
            q.Op = (TheftOp)v[1]; q.Car = v[2]; q.Value = v[3]; return true;
        }
        public override string ToString() { return Op + (Op <= TheftOp.Release ? " " + (TheftPart)Value : Op == TheftOp.Done ? " " + (TheftBits)Value : "") + " of " + StolenCarCatalog.All[Car].Name; }
    }

    // Host-committed record "w93theft" (Session, arg 0), 17 bytes: per car bits + alarm counter, part holders.
    public sealed class TheftBook
    {
        public const double HoldSeconds = 120.0;                                   // a lost minigame never blocks a part for longer
        const int Cars = 8;
        // the parts each original car really has (scene data), catalog order
        static readonly TheftBits[] _has = { TheftBits.DoorOpen | TheftBits.AlarmOff | TheftBits.Ignition, TheftBits.None, TheftBits.DoorOpen | TheftBits.Ignition, TheftBits.DoorOpen | TheftBits.Ignition,
            TheftBits.DoorOpen, TheftBits.DoorOpen | TheftBits.AlarmOff | TheftBits.Ignition, TheftBits.DoorOpen, TheftBits.None };
        public static TheftBits Has(int car) { return car >= 0 && car < Cars ? _has[car] : TheftBits.None; }

        readonly TheftBits[] _bits = new TheftBits[Cars]; readonly byte[] _sounds = new byte[Cars]; readonly byte[] _holder = new byte[Cars * 2]; readonly double[] _since = new double[Cars * 2];
        public TheftBits Bits(int car) { return _bits[car]; }
        public byte Sounds(int car) { return _sounds[car]; }                       // 4-bit counter of alarm triggers
        public byte Holder(int car, TheftPart p) { return _holder[car * 2 + (int)p]; }

        public byte[] ToBytes()
        {
            var b = new byte[1 + Cars * 2]; b[0] = 1;
            for (int i = 0; i < Cars; i++) { b[1 + i * 2] = (byte)((byte)_bits[i] | _sounds[i] << 4); b[2 + i * 2] = (byte)(_holder[i * 2] | _holder[i * 2 + 1] << 2); }
            return b;
        }
        public static bool TryParse(byte[] v, out TheftBook k)
        {
            k = null; if (v == null || v.Length != 1 + Cars * 2 || v[0] != 1) return false; var b = new TheftBook();
            for (int i = 0; i < Cars; i++)
            {
                byte s = v[1 + i * 2], h = v[2 + i * 2]; if ((s & 8) != 0 || (h & 0xF0) != 0 || (h & 3) > 2 || (h >> 2) > 2) return false;
                b._bits[i] = (TheftBits)(s & 7); b._sounds[i] = (byte)(s >> 4); b._holder[i * 2] = (byte)(h & 3); b._holder[i * 2 + 1] = (byte)(h >> 2);
            }
            k = b; return true;
        }

        // Host decision and commit of one request. present = the player is in the car's region, stealable = the car still stands there,
        // driving = the player holds the committed driver seat of this car. Finished steps only ever add a bit: a repeated or crossed
        // message cannot undo or double anything.
        public ProposalCode Apply(TheftRequest q, byte slot, bool present, bool stealable, bool driving, double now, out string why)
        {
            why = null; int c = q.Car;
            if (q.Op == TheftOp.Release) { int r = c * 2 + q.Value; if (_holder[r] != slot) return ProposalCode.Unchanged; _holder[r] = 0; return ProposalCode.Accepted; }
            if (!stealable) { why = "the car is no longer in its region"; return ProposalCode.Stale; }
            if (!present) { why = "player is not in the car's region"; return ProposalCode.NotAuthorized; }
            if (q.Op == TheftOp.AlarmSound)
            {
                if ((Has(c) & TheftBits.AlarmOff) == 0) { why = "the car has no alarm"; return ProposalCode.Invalid; }
                _sounds[c] = (byte)((_sounds[c] + 1) & 15); return ProposalCode.Accepted;
            }
            if (q.Op == TheftOp.Reserve)
            {
                var need = q.Value == (byte)TheftPart.Door ? TheftBits.DoorOpen : TheftBits.AlarmOff; int r = c * 2 + q.Value;
                if ((Has(c) & need) == 0) { why = "no such original part"; return ProposalCode.Invalid; }
                if ((_bits[c] & need) != 0) { why = "already done"; return ProposalCode.Stale; }
                if (_holder[r] != 0 && _holder[r] != slot && now - _since[r] < HoldSeconds) { why = "in use by P" + _holder[r]; return ProposalCode.Busy; }
                _since[r] = now; if (_holder[r] == slot) return ProposalCode.Unchanged; _holder[r] = slot; return ProposalCode.Accepted;
            }
            var bit = (TheftBits)q.Value;
            if ((Has(c) & bit) == 0) { why = "no such original part"; return ProposalCode.Invalid; }
            if (bit == TheftBits.Ignition && !driving) { why = "not on the driver seat"; return ProposalCode.NotAuthorized; }
            if (bit == TheftBits.DoorOpen) _holder[c * 2] = 0; else if (bit == TheftBits.AlarmOff) _holder[c * 2 + 1] = 0;
            if ((_bits[c] & bit) != 0) return ProposalCode.Unchanged;
            _bits[c] |= bit; return ProposalCode.Accepted;
        }

        public bool ReleaseSlot(byte slot) { bool any = false; for (int i = 0; i < _holder.Length; i++) if (_holder[i] == slot && slot != 0) { _holder[i] = 0; any = true; } return any; }
        // The original scene reload recreated the car.
        public bool Reset(int car)
        {
            bool any = _bits[car] != 0 || _sounds[car] != 0 || _holder[car * 2] != 0 || _holder[car * 2 + 1] != 0;
            _bits[car] = TheftBits.None; _sounds[car] = 0; _holder[car * 2] = _holder[car * 2 + 1] = 0; return any;
        }
        public override string ToString() { var s = ""; for (int i = 0; i < Cars; i++) if (_bits[i] != 0) s += (s.Length > 0 ? ", " : "") + StolenCarCatalog.All[i].Name + " " + _bits[i]; return s.Length > 0 ? s : "untouched"; }
    }
}
