// 0.1.8 the one car lift of the hideout garage as shared state (removed parts, delivery and sale: StolenCars.cs).
// Original facts (IL, Assembly-CSharp 1.27c):
//   CMS_Car.Use(true): PutCarOnLift (the previous car returns to its place), SPrefs string CurrentCarOnLift = carName_forPref.
//   CMS_Car.Start: the car named by CurrentCarOnLift is put back on the lift after a load. The lift itself always starts down.
//   Moveliftcar.Interact: up / down animation; CMS_Manager.StartMinigame does nothing while the lift moves.
//   CMS_Manager.CalculateTotalValue: remaining parts <= 10 $ -> SPrefs CarCompleted_<car> = 1; ItemID.Start (next scene load) then allows the sale.
// Multiplayer: both players may dismantle the same car at the same time (parts are committed one by one). While the other player is
// working, the car on the lift is not exchanged and the lift does not move (the original has only one player and cannot do either).
using System;

namespace TS2MP.Shared
{
    public enum LiftOp : byte { Place = 1, Move = 2, Work = 3, Completed = 4 }   // Value: Place / Completed 0, Move 1 = up 0 = down, Work 1 = begin 0 = end

    public struct LiftRequest
    {
        public LiftOp Op; public byte Car, Value;
        public byte[] ToBytes() { return new byte[] { 1, (byte)Op, Car, Value }; }
        public static bool TryParse(byte[] v, out LiftRequest q)
        {
            q = default(LiftRequest); if (v == null || v.Length != 4 || v[0] != 1 || v[1] < 1 || v[1] > 4 || v[2] >= StolenCarCatalog.All.Count || v[3] > 1) return false;
            q.Op = (LiftOp)v[1]; q.Car = v[2]; q.Value = v[3]; return true;
        }
        public override string ToString() { return Op + " " + StolenCarCatalog.All[Car].Name + (Op == LiftOp.Move ? Value != 0 ? " up" : " down" : Op == LiftOp.Work ? Value != 0 ? " begin" : " end" : ""); }
    }

    public sealed class LiftBook
    {
        public int Car = -1;            // catalog index of the car on the lift
        public bool Up;
        public byte Working;            // bit 0 = Player 1, bit 1 = Player 2 has the original dismantling view open
        public byte Completed;          // bit = catalog index: CarCompleted_<car>

        public byte[] ToBytes() { return new byte[] { 1, (byte)(Car + 1), (byte)(Up ? 1 : 0), Working, Completed }; }
        public static bool TryParse(byte[] v, out LiftBook b)
        {
            b = null; if (v == null || v.Length != 5 || v[0] != 1 || v[1] > StolenCarCatalog.All.Count || v[2] > 1 || v[3] > 3) return false;
            b = new LiftBook { Car = v[1] - 1, Up = v[2] == 1, Working = v[3], Completed = v[4] }; return true;
        }
        public static LiftBook FromKeys(string onLift, Func<string, int> get, StolenCarBook cars)
        {
            var b = new LiftBook();
            foreach (var c in StolenCarCatalog.All)
            {
                if (c.PartKey == null) continue;
                if (c.PartKey == onLift && cars.State[c.Index] == StolenCarState.Delivered) b.Car = c.Index;
                if (get(CompletedKey(c)) == 1) b.Completed |= (byte)(1 << c.Index);
            }
            return b;
        }
        public static string CompletedKey(StolenCarInfo c) { return "CarCompleted_" + c.Name; }

        public ProposalCode Apply(LiftRequest q, byte slot, StolenCarBook cars, bool atHideout, out string why)
        {
            why = null; byte me = (byte)(1 << (slot - 1)); var c = StolenCarCatalog.All[q.Car];
            if (q.Op == LiftOp.Work && q.Value == 0) { if ((Working & me) == 0) return ProposalCode.Unchanged; Working &= (byte)~me; return ProposalCode.Accepted; }
            if (c.PartKey == null) { why = "no garage model"; return ProposalCode.Invalid; }
            if (!atHideout) { why = "player is not at the hideout"; return ProposalCode.NotAuthorized; }
            if (cars.State[q.Car] != StolenCarState.Delivered && !(q.Op == LiftOp.Move && Car == q.Car)) { why = "car not in the garage"; return ProposalCode.Stale; }
            switch (q.Op)
            {
                case LiftOp.Place:
                    if (Car == q.Car) return ProposalCode.Unchanged;
                    if (Working != 0) { why = "a player is dismantling"; return ProposalCode.Busy; }
                    Car = q.Car; return ProposalCode.Accepted;
                case LiftOp.Move:
                    if (Car != q.Car) { why = "another car is on the lift"; return ProposalCode.Stale; }
                    if (Up == (q.Value != 0)) return ProposalCode.Unchanged;
                    if (Working != 0) { why = "a player is dismantling"; return ProposalCode.Busy; }
                    Up = q.Value != 0; return ProposalCode.Accepted;
                case LiftOp.Work:
                    if (Car != q.Car) { why = "another car is on the lift"; return ProposalCode.Stale; }
                    if ((Working & me) != 0) return ProposalCode.Unchanged;
                    Working |= me; return ProposalCode.Accepted;
                default:
                    if ((Completed & (1 << q.Car)) != 0) return ProposalCode.Unchanged;
                    if (cars.RemovedCount(q.Car) == 0) { why = "nothing removed yet"; return ProposalCode.Invalid; }
                    Completed |= (byte)(1 << q.Car); return ProposalCode.Accepted;
            }
        }
        // Nobody at the hideout: the next scene load shows the original lift, down. A player who left does not work any more.
        public bool Leave(bool one, bool two)
        {
            byte w = (byte)(Working & ((one ? 1 : 0) | (two ? 2 : 0))); bool up = Up && (one || two);
            if (w == Working && up == Up) return false; Working = w; Up = up; return true;
        }
        public override string ToString() { return (Car < 0 ? "lift empty" : StolenCarCatalog.All[Car].Name + (Up ? " up" : " down")) + (Working != 0 ? ", working " + Working : "") + (Completed != 0 ? ", completed 0x" + Completed.ToString("x2") : ""); }
    }
}
