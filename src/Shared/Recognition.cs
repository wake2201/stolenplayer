// W11.5 stage 5 (0.1.2): wanted posters / facial recognition for both players (pure logic, offline-tested in W115Tests.Recognition).
// Verified original (Assembly-CSharp 1.27c, IL read-only):
//  - Location alert = SPrefs int Location_Manager.location_string; MainScene GameManager.location_scripts = [0] "madison" (2
//    posters), [1] "hillville" (3 posters) (scene-file read). CheckIfPoliceAlerted: value >= 3. SetAlert (callers
//    Police_Manager.Activate_Chase / SpawnNewPoliceCar): value <= 4 -> value + 2. RemoveAlert: value > 0 -> 0.
//  - Location_Check.OnEnable (posters of a location): alerted -> poster visuals on + GameManager.PS.recognized = true, else
//    false; skipped while the ski mask is owned (dont_work_if_skill); PlayerScript.Update: ski mask owned -> recognized = false.
//  - Taking a poster down ("Plakat"): GameManager.RemoveOnePoster -> poster_amount - 1; at 0 RemoveAlert + PS.recognized = false.
//  - SidewalkAI.OnEnable -> CheckRecognize: Random.Range(0, 10) > 6 && PS.recognized -> recognizePlayer = true; !recognized ->
//    false. SidewalkAI.Update IL_03a7: recognizePlayer && !PS.recognized -> false; IL_0957..09f8: seeing_illegal && recognizePlayer
//    && !in vehicle && !illegal -> peace drains, < 30 && !isPoliceChase -> StartPoliceChase(starsAmount) + "you_are_recognized".
// 0.1.1 defects:
//  (A) recognizePlayer is ONE field armed at OnEnable from the SIMULATING PC's own PS.recognized (no remote context there):
//      a pedestrian simulated by the host never recognized Player 2 unless Player 1 was recognized too (host preference), and
//      the IL_03a7 reset in one player's remote context cleared the other player's armed state.
//  (B) "madison" / "hillville" were unclassified keys: never mirrored. Each PC kept the alert of the join snapshot plus its own
//      chases, so Player 2's Location_Check saw no posters after Player 1's chase (and vice versa).
// 0.1.2: (A) one recognizePlayer slot per player and pedestrian, each rolled by the ORIGINAL CheckRecognize with that player's
// own recognized flag (the remote one inside the remote context); (B) the alert is host-world state: mirrored host -> client,
// Player 2's original SetAlert / RemoveAlert run as host transactions on the host's own Location_Manager.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public static class RecognitionRules
    {
        public static readonly string[] LocationKeys = { "madison", "hillville" };   // GameManager.location_scripts order
        public const int AlertThreshold = 3, SetCap = 4, SetStep = 2;
        public const byte OpSet = 1, OpRemove = 2;

        public static int IndexOf(string key) { for (int i = 0; i < LocationKeys.Length; i++) if (string.Equals(LocationKeys[i], key, StringComparison.Ordinal)) return i; return -1; }
        public static bool Alerted(int value) { return value >= AlertThreshold; }                 // CheckIfPoliceAlerted
        public static int AfterSet(int value) { return value <= SetCap ? value + SetStep : value; }  // SetAlert
        public static int AfterRemove(int value) { return value > 0 ? 0 : value; }                   // RemoveAlert
        public static int After(byte op, int value) { return op == OpSet ? AfterSet(value) : op == OpRemove ? AfterRemove(value) : value; }
        // A shared alert that ended takes the recognition away like the original RemoveOnePoster does for its player.
        public static bool ClearsRecognition(int before, int after) { return Alerted(before) && !Alerted(after); }
    }

    // Player 2's original SetAlert / RemoveAlert -> host (Session scope, arg = sender slot 2). Nonce: exactly once per call.
    public struct LocAlertRequest
    {
        public byte Location, Op; public uint Nonce;
        public const int Size = 6;
        public byte[] Encode() { var w = new NetDataWriter(); w.Put(Location); w.Put(Op); w.Put(Nonce); return w.CopyData(); }
        public static bool TryDecode(byte[] v, out LocAlertRequest r)
        {
            r = default(LocAlertRequest);
            if (v == null || v.Length != Size) return false;
            r.Location = v[0]; r.Op = v[1]; r.Nonce = BitConverter.ToUInt32(v, 2);
            return r.Location < RecognitionRules.LocationKeys.Length && (r.Op == RecognitionRules.OpSet || r.Op == RecognitionRules.OpRemove) && r.Nonce != 0;
        }
        public override string ToString() { return (Op == RecognitionRules.OpSet ? "SetAlert" : "RemoveAlert") + " " + (Location < RecognitionRules.LocationKeys.Length ? RecognitionRules.LocationKeys[Location] : "?") + " #" + Nonce; }
    }

    // Host: exactly-once decision for Player 2's alert calls (a retransmission / replay never adds a second +2).
    public sealed class LocAlertBook
    {
        uint _last;
        public long Applied, Replays, Refused;
        public void Reset() { _last = 0; }   // Player 2 (re)joined: its nonces start again
        public ProposalCode Decide(byte slot, LocAlertRequest r)
        {
            if (slot != 2) { Refused++; return ProposalCode.NotAuthorized; }
            if (r.Nonce <= _last) { Replays++; return ProposalCode.Unchanged; }
            _last = r.Nonce; Applied++;
            return ProposalCode.Accepted;
        }
    }

    // (A) The OTHER player's SidewalkAI.recognizePlayer slot of each pedestrian, swapped in for the remote context. The local
    // player keeps the original field (rolled by the original OnEnable); the remote slot is rolled once per spawn by the original
    // CheckRecognize inside the remote context (that player's recognized flag), and whatever the original Update does to the
    // field in that context stays in that slot.
    public sealed class RecognitionArm
    {
        readonly Dictionary<int, bool> _remote = new Dictionary<int, bool>();
        bool _inside; int _iid; bool _local;
        public long Rolls, Swaps;
        public int Count { get { return _remote.Count; } }

        public void Spawned(int iid) { _remote.Remove(iid); }      // OnEnable: a new pedestrian life rolls again
        public void Forget(int iid) { _remote.Remove(iid); }

        // Entering the remote context of pedestrian iid whose field currently holds the LOCAL player's value. Returns true when the
        // remote slot must be rolled now (field preset to false, then the original CheckRecognize); otherwise remoteValue is the
        // slot to write into the field.
        public bool Enter(int iid, bool localField, out bool remoteValue)
        {
            _inside = true; _iid = iid; _local = localField; Swaps++;
            bool v; if (_remote.TryGetValue(iid, out v)) { remoteValue = v; return false; }
            remoteValue = false; Rolls++; return true;
        }
        // Leaving the remote context: the field's value is the remote player's slot; returns the local value to restore.
        public bool Exit(int iid, bool field)
        {
            if (!_inside || iid != _iid) return field;
            _remote[iid] = field; _inside = false;
            return _local;
        }
        public bool Inside { get { return _inside; } }
        public bool RemoteOf(int iid, out bool v) { return _remote.TryGetValue(iid, out v); }
    }
}
