// 0.1.3 campaign counters and thief contracts for both players.
// Original facts (IL, Assembly-CSharp 1.27c): StoryManager.Update advances story43b at Inventory.contractsComplete >= 5, story55_2 at
// stolenBigItemsNr >= 10 and story72_end at moneyMade >= 175000. ContractUIObj.ClaimReward: item -1, XP, moneyAm += addMoney,
// moneyMade += addMoney twice (IL_0094 and IL_01b1), currentRep += addRep, <contract>_complete = 1, then ContractManager.ContractComplete:
// contractsComplete++, currentRep >= nextLevelRep -> nextLevelRep += 1000, currentLevel++. FindHeavyInShopAndDestroy: stolenBigItemsNr++.
// 0.1.2: only the acting PC counted, so contracts, heavy items and sales of Player 2 never moved the shared campaign.
// Now the host's own counters are the campaign's. Player 2's contract is a claim checked against the host's contract list and Player 2's
// recorded backpack; its heavy item counts once per heavy sale the host has granted; its income counts when the host books the money.
// The active contract itself stays personal, like in the original. The endless contract (random goal from personal statistics that the
// host cannot check) is not counted for Player 2.
using System;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct CampaignCounts
    {
        public int Money, Heavy, Contracts, Rep, Level, NextRep; public uint Done;   // Done: bit n-1 = contract<n>_complete
        public const int WireSize = 29;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put((byte)1); w.Put(Money); w.Put(Heavy); w.Put(Contracts); w.Put(Rep); w.Put(Level); w.Put(NextRep); w.Put(Done); return w.CopyData(); }
        public static bool TryParse(byte[] v, out CampaignCounts c)
        {
            c = default(CampaignCounts); if (v == null || v.Length != WireSize || v[0] != 1) return false;
            c.Money = BitConverter.ToInt32(v, 1); c.Heavy = BitConverter.ToInt32(v, 5); c.Contracts = BitConverter.ToInt32(v, 9); c.Rep = BitConverter.ToInt32(v, 13); c.Level = BitConverter.ToInt32(v, 17); c.NextRep = BitConverter.ToInt32(v, 21); c.Done = BitConverter.ToUInt32(v, 25);
            return c.Heavy >= 0 && c.Contracts >= 0 && c.Level >= 0 && c.Done < 1u << ContractRules.Count;
        }
        public bool Same(CampaignCounts o) { return Money == o.Money && Heavy == o.Heavy && Contracts == o.Contracts && Rep == o.Rep && Level == o.Level && NextRep == o.NextRep && Done == o.Done; }
        public bool IsDone(int contract) { return (Done & (1u << (contract - 1))) != 0; }
        public override string ToString() { return "contracts " + Contracts + " (level " + Level + ", reputation " + Rep + "/" + NextRep + "), heavy items " + Heavy + ", money made " + Money; }
    }

    public enum CountOp : byte { Contract = 1, HeavySold = 2 }

    // Proposal "w93cntq" (Session, arg = sender slot 2), 7 bytes.
    public struct CountRequest
    {
        public CountOp Op; public byte Contract; public uint Nonce; public const int WireSize = 7;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put((byte)1); w.Put((byte)Op); w.Put(Contract); w.Put(Nonce); return w.CopyData(); }
        public static bool TryParse(byte[] v, out CountRequest q)
        {
            q = default(CountRequest); if (v == null || v.Length != WireSize || v[0] != 1 || v[1] < 1 || v[1] > 2) return false;
            q.Op = (CountOp)v[1]; q.Contract = v[2]; q.Nonce = BitConverter.ToUInt32(v, 3); return q.Op == CountOp.Contract ? q.Contract >= 1 && q.Contract <= ContractRules.Count : q.Contract == 0;
        }
    }

    public static class ContractRules
    {
        public const int Count = 24;   // contract1 .. contract24 (MainScene ContractManager.contracts, without contract_infinite)
        public static string Pref(int contract) { return "contract" + contract; }
        public static string DoneKey(int contract) { return "contract" + contract + "_complete"; }
        public static int Number(string pref) { for (int i = 1; i <= Count; i++) if (Pref(i) == pref) return i; return 0; }

        public static ProposalCode Decide(CampaignCounts c, int contract, int requiredLevel, int itemsOwned, out string why)
        {
            why = null;
            if (c.IsDone(contract)) { why = "contract already completed (one reward)"; return ProposalCode.Stale; }
            if (c.Level < requiredLevel) { why = "contract level " + requiredLevel + " not reached"; return ProposalCode.NotAuthorized; }
            if (itemsOwned < 1) { why = "Player 2 does not own the contract item"; return ProposalCode.NotAuthorized; }
            return ProposalCode.Accepted;
        }

        // ClaimReward + ContractComplete on the shared counters.
        public static CampaignCounts Complete(CampaignCounts c, int contract, int addMoney, int addRep)
        {
            c.Done |= 1u << (contract - 1); c.Money += 2 * addMoney; c.Rep += addRep; c.Contracts++;
            if (c.Rep >= c.NextRep) { c.NextRep += 1000; c.Level++; }
            return c;
        }
    }
}
