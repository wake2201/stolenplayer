// W11.4 phase 4: shared interactables on the ORIGINAL objects - security panels, light switches, fuse boxes, garage switches,
// automatic garage doors and safes - host-authoritative per region epoch (same lifetime as the W4.2B region objects: the
// original restores these only by reloading the scene).
//
// Wire: client proposal "wactTxn" (Session scope, arg 0) = InteractRequest 14 B; host-committed pages "wact<kind>[.<page>]"
// (Region scope, arg = namespace) = InteractPage (epoch + entries of 8 B). A page of another region epoch is stale (ignored).
// Reservations (security panel hacking, safe cracking): one player at a time, released by the holder, by the result, by a
// region change / disconnect of the holder (host) or after ReservationSeconds.
// Original facts (Cecil, 1.27c):
//   SecurityPanel: PlayerScript.Update IL_6056..IL_60a1 instantiates GameManager.alarm_cables_minigame at Vector3.zero (a private
//     rig seen by the Panel Camera, never in the world), Lock_Player_Minigame(0), Security_Panel_Minigame.Begin_Minigame(panel);
//     Power_Slot_Click.Clicked -> Detach_Cable(slot) / Failure() (Update_Last_Location + StartPoliceChase(2, null));
//     Security_Panel_Minigame.Update -> Success() -> SecurityPanel.PanelDeactivate() (working = false, cameras / lasers / blinds /
//     electric locks / gas detectors / Garage_Switch.HackedOpen / alarms off, optional Mission_Complete + AdvanceStory, timed
//     re-arm via reenablePanel); HackingLaptop.Panel_Deactivate (remote hack) calls PanelDeactivate too.
//   LightSwitch.FlipSwitch (PlayerScript.Update IL_7073), state = lightObj.enabled; NPC_Entered_Room (Light_Trigger) stays per PC.
//   FuseBoxSwitch.PowerOff (PlayerScript.Update IL_70e2): powerTurnedOff, LightSwitch.PowerOut, timed cameras; Update restores.
//   Garage_Switch.SwitchGarage (PlayerScript.Update IL_5217) / SwitchGarageNPC (GarageOpenNPC.CheckAll) / HackedOpen -> OpenGarage(bool);
//     state = isOpen. GarageDoor.OpenGarage / CloseGarage (from its own Update, proximity + key), state = isGarageOpen().
//   SafeCrack.CrackSafe (PlayerScript.Update IL_795d) -> SafeMaster.StartCracking (stethoscope minigame); SafeMaster.Success ->
//     SafeCrack.UnlockSafe (also PlayerScript.Update IL_7980, CodenameAI openLocksMode): DoorObj tagged "Door" (the original
//     Door then opens - a shared W4.2B door), collider off, the SafeCrack component destroyed. SafeMaster.StopCracking ends it.
//   ElectricLock.DisableLock (0.1.9; keypad: PlayerScript.Hacking_Complete, the PDA signal game, SecurityPanel.PanelDeactivate):
//     doorsToUnlock tagged "Door", the lock and its twin (otherLockDisable) untagged, locked = false. Nothing locks it again.
//   WeldDoor.Update (0.1.9; blowtorch) at weld_progress >= 100: Doors_To_Unlock tagged "Door", indicator off, object destroyed.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum InteractOp : byte { Set = 1, Reserve = 2, Release = 3, Progress = 4 }

    public struct InteractEntry
    {
        public ObjectKind Kind; public uint Hash; public byte State, Aux, Holder; public int Due;
        public override string ToString() { return InteractRules.Name(Kind) + " " + Hash.ToString("X8") + " state " + State + (Aux != 0 ? " aux 0x" + Aux.ToString("X2") : "") + (Holder != 0 ? " held by P" + Holder : ""); }
    }

    public static class InteractRules
    {
        public const ObjectKind GarageSwitch = ObjectKind.GarageSwitch, GarageDoor = ObjectKind.GarageDoor;
        public const byte PanelArmed = 0, PanelDisarmed = 1;
        public const byte Off = 0, On = 1;            // LightSwitch (light enabled), FuseBox (1 = power turned off), garages (1 = open)
        public const byte SafeLocked = 0, SafeOpen = 1;
        public const byte Locked = 0, Unlocked = 1;   // ElectricLock, WeldDoor
        public const double ReservationSeconds = 120;
        public static readonly ObjectKind[] Kinds = { ObjectKind.SecurityPanel, ObjectKind.LightSwitch, ObjectKind.FuseBox, GarageSwitch, GarageDoor, ObjectKind.Safe, ObjectKind.MailBox, ObjectKind.ElectricLock, ObjectKind.WeldDoor };
        public static bool OneWay(ObjectKind k) { return k == ObjectKind.ElectricLock || k == ObjectKind.WeldDoor; }   // unlocked until the region reloads

        public static bool Supported(ObjectKind k) { return Array.IndexOf(Kinds, k) >= 0; }
        public static bool Reservable(ObjectKind k) { return k == ObjectKind.SecurityPanel || k == ObjectKind.Safe || k == ObjectKind.MailBox; }
        public static string Name(ObjectKind k)
        {
            if (k == ObjectKind.ElectricLock) return "keypad lock"; if (k == ObjectKind.WeldDoor) return "weld lock";
            switch (k) { case ObjectKind.SecurityPanel: return "panel"; case ObjectKind.LightSwitch: return "light"; case ObjectKind.FuseBox: return "fusebox"; case GarageSwitch: return "garage switch"; case GarageDoor: return "garage door"; case ObjectKind.Safe: return "safe"; case ObjectKind.MailBox: return "mailbox"; }
            return "kind" + (byte)k;
        }
        public static bool ValidState(ObjectKind k, byte s) { return Supported(k) && s <= 1; }

        // Transitions the original game can make within one scene (null = allowed).
        public static string CheckTransition(ObjectKind k, byte cur, byte next)
        {
            if (!ValidState(k, next)) return "invalid state";
            if (k == ObjectKind.Safe && cur == SafeOpen && next != SafeOpen) return "an opened safe stays open (SafeCrack destroyed) until the region reloads";
            if (OneWay(k) && cur == Unlocked && next != Unlocked) return "an unlocked door lock stays unlocked until the region reloads";
            return null;
        }

        // The host decision for one request. entry = current committed entry (State 0 / Holder 0 when absent).
        public static ProposalCode Decide(InteractRequest r, InteractEntry cur, bool present, byte sender, ushort epoch, double heldFor, out string why)
        {
            why = null;
            if (!Supported(r.Kind)) { why = "unsupported kind"; return ProposalCode.Invalid; }
            if (!present) { why = "requester is not in that region"; return ProposalCode.NotAuthorized; }
            if (r.Epoch != epoch) { why = "other region epoch " + r.Epoch + " (current " + epoch + ")"; return ProposalCode.Stale; }
            bool heldByOther = cur.Holder != 0 && cur.Holder != sender && heldFor < ReservationSeconds;
            switch (r.Op)
            {
                case InteractOp.Reserve:
                    if (!Reservable(r.Kind)) { why = "not reservable"; return ProposalCode.Invalid; }
                    if (r.Kind == ObjectKind.MailBox && (cur.Holder != 0 && heldFor < ReservationSeconds || r.State == cur.State))
                    { why = "mailbox already in use or changed"; return ProposalCode.Busy; }
                    if (r.Kind == ObjectKind.Safe && cur.State == SafeOpen) { why = "already open"; return ProposalCode.Stale; }
                    if (r.Kind == ObjectKind.SecurityPanel && cur.State == PanelDisarmed) { why = "already disarmed"; return ProposalCode.Stale; }
                    if (heldByOther) { why = "in use by P" + cur.Holder; return ProposalCode.Busy; }
                    return ProposalCode.Accepted;
                case InteractOp.Release:
                    if (cur.Holder != sender) { why = "not held by P" + sender; return ProposalCode.Unchanged; }
                    return ProposalCode.Accepted;
                case InteractOp.Progress:
                    if (r.Kind != ObjectKind.SecurityPanel || cur.Holder != sender) { why = "progress without the reservation"; return ProposalCode.NotAuthorized; }
                    return ProposalCode.Accepted;
                case InteractOp.Set:
                    if (r.Kind == ObjectKind.MailBox && (cur.Holder != sender || r.State == cur.State || (r.State == On ? r.Due <= 0 : r.Due != 0)))
                    { why = "invalid camera transition"; return ProposalCode.NotAuthorized; }
                    if (Reservable(r.Kind) && heldByOther) { why = "in use by P" + cur.Holder; return ProposalCode.Busy; }
                    why = CheckTransition(r.Kind, cur.State, r.State);
                    if (why != null) return cur.State == r.State ? ProposalCode.Unchanged : ProposalCode.Stale;
                    if (cur.State == r.State && cur.Holder == 0 && (r.Kind != GarageSwitch || (r.Aux & ~cur.Aux) == 0)) { why = "same state"; return ProposalCode.Unchanged; }
                    return ProposalCode.Accepted;
            }
            why = "unknown op"; return ProposalCode.Invalid;
        }

        // Applies an accepted request to the entry (the result of a reservable kind ends the reservation).
        public static InteractEntry Apply(InteractEntry cur, InteractRequest r, byte sender)
        {
            var e = cur; e.Kind = r.Kind; e.Hash = r.Hash;
            switch (r.Op)
            {
                case InteractOp.Reserve: e.Holder = sender; e.Aux = 0; break;
                case InteractOp.Release: e.Holder = 0; break;
                case InteractOp.Progress: e.Aux |= r.Aux; break;
                case InteractOp.Set:
                    e.State = r.State;
                    if (r.Kind == GarageSwitch) e.Aux |= (byte)(r.Aux & 1); // wasHacked survives closing
                    if (r.Kind == ObjectKind.MailBox) e.Due = r.Due;
                    if (Reservable(r.Kind))
                    {
                        e.Holder = 0;
                        if (r.Kind == ObjectKind.SecurityPanel && r.State == PanelDisarmed) e.Aux |= r.Aux;
                        else e.Aux = r.Aux;
                    } break;
            }
            return e;
        }

        public static string PageKey(ObjectKind k, int page) { return page == 0 ? "wact" + (byte)k : "wact" + (byte)k + "." + page; }
        public const string TxnKey = "wactTxn";
        public const int MaxPages = 6;
    }

    // Client proposal (14 B): namespace, epoch, kind, hash, op, state, aux.
    public struct InteractRequest
    {
        public const int Bytes = 18;
        public int Ns; public ushort Epoch; public ObjectKind Kind; public uint Hash; public InteractOp Op; public byte State, Aux; public int Due;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(Ns); w.Put(Epoch); w.Put((byte)Kind); w.Put(Hash); w.Put((byte)Op); w.Put(State); w.Put(Aux); w.Put(Due); return w.CopyData(); }
        public static bool TryParse(byte[] b, out InteractRequest r)
        {
            r = default(InteractRequest);
            if (b == null || b.Length != Bytes) return false;
            var x = new NetDataReader(b);
            r.Ns = x.GetInt(); r.Epoch = x.GetUShort(); r.Kind = (ObjectKind)x.GetByte(); r.Hash = x.GetUInt(); r.Op = (InteractOp)x.GetByte(); r.State = x.GetByte(); r.Aux = x.GetByte(); r.Due = x.GetInt();
            return InteractRules.Supported(r.Kind) && r.Op >= InteractOp.Set && r.Op <= InteractOp.Progress && r.State <= 1;
        }
        public override string ToString() { return Op + " " + InteractRules.Name(Kind) + " " + Hash.ToString("X8") + " -> " + State + (Aux != 0 ? " aux 0x" + Aux.ToString("X2") : "") + " (ns " + Ns + " epoch " + Epoch + ")"; }
    }

    // Committed page: version, epoch, count, entries (kind, hash, state, aux, holder).
    public static class InteractPage
    {
        public const int Header = 4, Entry = 12, PerPage = (StateEntry.MaxValueBytes - Header) / Entry;
        public static byte[] Write(ushort epoch, List<InteractEntry> all, int from, int count)
        {
            var w = new NetDataWriter(); w.Put((byte)1); w.Put(epoch); w.Put((byte)count);
            for (int i = from; i < from + count; i++) { var e = all[i]; w.Put((byte)e.Kind); w.Put(e.Hash); w.Put(e.State); w.Put(e.Aux); w.Put(e.Holder); w.Put(e.Due); }
            return w.CopyData();
        }
        public static bool TryRead(byte[] b, out ushort epoch, List<InteractEntry> into)
        {
            epoch = 0; into.Clear();
            if (b == null || b.Length < Header || b[0] != 1) return false;
            var x = new NetDataReader(b); x.GetByte(); epoch = x.GetUShort(); int n = x.GetByte();
            if (b.Length != Header + n * Entry) return false;
            for (int i = 0; i < n; i++)
            {
                var e = new InteractEntry { Kind = (ObjectKind)x.GetByte(), Hash = x.GetUInt(), State = x.GetByte(), Aux = x.GetByte(), Holder = x.GetByte(), Due = x.GetInt() };
                if (!InteractRules.ValidState(e.Kind, e.State) || e.Holder > 7) { into.Clear(); return false; }
                into.Add(e);
            }
            return true;
        }
    }

    // Host book: committed entries per namespace + kind, reservation times; produces the pages to commit.
    public sealed class InteractBook
    {
        sealed class Slot { public InteractEntry E; public double HeldAt; }
        readonly Dictionary<long, Slot> _e = new Dictionary<long, Slot>();
        readonly Dictionary<int, ushort> _epoch = new Dictionary<int, ushort>();
        public long Accepted, Refused, Expired;
        static long K(int ns, ObjectKind k, uint h) { return ((long)(ns & 0xFFFF) << 40) | ((long)(byte)k << 32) | h; }

        public InteractEntry Get(int ns, ObjectKind k, uint h) { Slot s; return _e.TryGetValue(K(ns, k, h), out s) ? s.E : new InteractEntry { Kind = k, Hash = h }; }

        // A new region epoch (scene reload) starts every object fresh, like the original scene.
        public bool SetEpoch(int ns, ushort epoch)
        {
            ushort had; if (_epoch.TryGetValue(ns, out had) && had == epoch) return false;
            _epoch[ns] = epoch;
            var drop = new List<long>(); foreach (var kv in _e) if ((int)(kv.Key >> 40) == (ns & 0xFFFF)) drop.Add(kv.Key);
            foreach (var k in drop) _e.Remove(k);
            return true;
        }
        // 0.1.9: the original key decides whether a camera is inside (it survives region epochs); a running reservation stays.
        public void SeedMailbox(int ns, uint hash, int due)
        {
            Slot s; if (!_e.TryGetValue(K(ns, ObjectKind.MailBox, hash), out s)) return;
            s.E.State = due > 0 ? InteractRules.On : InteractRules.Off; s.E.Due = due;
        }
        public ushort EpochOf(int ns) { ushort e; return _epoch.TryGetValue(ns, out e) ? e : (ushort)0; }

        public ProposalCode Handle(byte sender, InteractRequest r, bool present, double now, out string why)
        {
            ushort epoch = EpochOf(r.Ns);
            long key = K(r.Ns, r.Kind, r.Hash); Slot s;
            bool first = !_e.TryGetValue(key, out s);
            if (first) s = new Slot { E = new InteractEntry { Kind = r.Kind, Hash = r.Hash } };
            if (first && r.Kind == ObjectKind.MailBox && r.Op == InteractOp.Reserve && r.Due > 0)
            { s.E.State = InteractRules.On; s.E.Due = r.Due; }
            if (s.E.Holder != 0 && now - s.HeldAt >= InteractRules.ReservationSeconds) { s.E.Holder = 0; Expired++; }
            var code = InteractRules.Decide(r, s.E, present, sender, epoch, now - s.HeldAt, out why);
            // There is no implicit initial light or garage state. The first observed OFF is authoritative too.
            if (first && code == ProposalCode.Unchanged && r.Op == InteractOp.Set &&
                (r.Kind == ObjectKind.LightSwitch || r.Kind == ObjectKind.GarageSwitch || r.Kind == ObjectKind.GarageDoor))
            { code = ProposalCode.Accepted; why = null; }
            if (code != ProposalCode.Accepted) { Refused++; return code; }
            var before = s.E.Holder;
            s.E = InteractRules.Apply(s.E, r, sender);
            if (s.E.Holder != 0 && before != s.E.Holder) s.HeldAt = now;
            _e[key] = s; Accepted++;
            return code;
        }

        // The holder left the region / disconnected: its reservations end (the original minigame of that PC is gone).
        public int ReleaseHolder(byte slot, int keepNs, List<KeyValuePair<int, ObjectKind>> touched)
        {
            int n = 0;
            foreach (var kv in _e)
            {
                int ns = (int)(short)(kv.Key >> 40);
                if (kv.Value.E.Holder != slot || ns == keepNs) continue;
                kv.Value.E.Holder = 0; n++; touched.Add(new KeyValuePair<int, ObjectKind>(ns, kv.Value.E.Kind));
            }
            return n;
        }

        public void Entries(int ns, ObjectKind k, List<InteractEntry> into)
        {
            into.Clear();
            foreach (var kv in _e) if ((int)(short)(kv.Key >> 40) == (short)ns && kv.Value.E.Kind == k) into.Add(kv.Value.E);
            into.Sort((a, b) => a.Hash.CompareTo(b.Hash));
        }
        public int Count { get { return _e.Count; } }
    }
}
