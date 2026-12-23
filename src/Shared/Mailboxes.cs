// 0.1.9: microcameras in mailboxes, shared between both players.
// Original (1.27c): MailBox.PlaceCamera stores SPrefs "Mailbox_<residence_number>" = PlayerScript.totalHoursPassed + 24 and removes item
//   51; MailBox.Update offers the camera once totalHoursPassed >= that hour; RetrieveCamera stores 0, adds item 51 and discovers the
//   residents' habits. totalHoursPassed counts the hours the local player has lived through (DayNightTime.Update, sleep included), so
//   the counters of two PCs differ and an hour of one PC means nothing on the other.
// Shared: the host owns the original keys in its own hour frame and publishes the REMAINING hours per residence ("wmail", Session scope,
//   independent of regions and region epochs). Each PC turns them into its own frame once, when the camera appears, and then counts
//   its own hours. The camera is ready for both as soon as 24 hours have passed for either player, never later than in single player.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct MailEntry { public int Number; public int Remaining; }

    public static class MailRules
    {
        public const string Key = "wmail", PrefPrefix = "Mailbox_";
        public const int Hours = 24, MaxNumber = 999, MaxPlaced = 100;
        public static string Pref(int number) { return PrefPrefix + number; }
        public static bool ValidNumber(int n) { return n >= 0 && n <= MaxNumber; }
        public static int Remaining(int due, int hours) { long r = (long)due - hours; return r <= 0 ? 0 : r > 255 ? 255 : (int)r; }
        // 0 means "no camera" in the original key, so a camera that is already due in hour 0 is stored as hour 1
        public static int Due(int hours, int remaining) { return Math.Max(1, hours + remaining); }

        public static byte[] Write(List<MailEntry> l)
        {
            int n = Math.Min(MaxPlaced, l.Count);
            var w = new NetDataWriter(); w.Put((byte)1); w.Put((byte)n);
            for (int i = 0; i < n; i++) { w.Put((ushort)l[i].Number); w.Put((byte)l[i].Remaining); }
            return w.CopyData();
        }
        public static bool TryRead(byte[] b, List<MailEntry> into)
        {
            into.Clear();
            if (b == null || b.Length < 2 || b[0] != 1 || b[1] > MaxPlaced || b.Length != 2 + 3 * b[1]) return false;
            var r = new NetDataReader(b); r.GetByte(); int n = r.GetByte();
            for (int i = 0; i < n; i++) { var e = new MailEntry { Number = r.GetUShort(), Remaining = r.GetByte() }; if (!ValidNumber(e.Number)) { into.Clear(); return false; } into.Add(e); }
            return true;
        }
    }

    // Host: the original keys, wherever the mailbox's region is loaded.
    public sealed class MailHost
    {
        readonly IKeyStore _keys; readonly SortedSet<int> _placed = new SortedSet<int>(); readonly List<MailEntry> _buf = new List<MailEntry>();
        public int Hours = -1;   // the host player's totalHoursPassed; -1 until its player exists
        public MailHost(IKeyStore keys) { _keys = keys; }
        public bool Ready { get { return Hours >= 0; } }
        // the original save may already contain cameras (session start, another save loaded)
        public void Discover() { _placed.Clear(); for (int n = 0; n <= MailRules.MaxNumber; n++) if (_keys.Get(MailRules.Pref(n)) > 0) _placed.Add(n); }
        public int Due(int n) { return _keys.Get(MailRules.Pref(n)); }
        public void Set(int n, int due) { if (_keys.Get(MailRules.Pref(n)) != due) _keys.Set(MailRules.Pref(n), due); if (due > 0) _placed.Add(n); else _placed.Remove(n); }
        // the other player has lived through the 24 hours first
        public bool Mature(int n) { int d = Due(n); if (d <= 0 || d <= Hours) return false; Set(n, MailRules.Due(Hours, 0)); return true; }
        public byte[] Publish()
        {
            _buf.Clear();
            foreach (var n in _placed) { int d = Due(n); if (d > 0) _buf.Add(new MailEntry { Number = n, Remaining = MailRules.Remaining(d, Hours) }); }
            return MailRules.Write(_buf);
        }
    }

    // Client: the published cameras in this PC's own hour frame, kept in this PC's original keys (the original MailBox.Start reads them).
    public sealed class MailClient
    {
        sealed class Cam { public int Due, Published; }
        readonly IKeyStore _keys; readonly Dictionary<int, Cam> _cams = new Dictionary<int, Cam>(); int _hours = -1; bool _fresh = true;
        public MailClient(IKeyStore keys) { _keys = keys; }
        public int Count { get { return _cams.Count; } }
        public void Reset() { _cams.Clear(); _fresh = true; _hours = -1; }

        // A counter that jumps back (scene load restores an older hour) moves the running cameras with it.
        public void Tick(int hours)
        {
            if (_hours >= 0 && hours < _hours) foreach (var kv in _cams) { kv.Value.Due = Math.Max(1, kv.Value.Due + hours - _hours); Store(kv.Key, kv.Value.Due); }
            _hours = hours;
        }
        public void Apply(List<MailEntry> l)
        {
            if (_hours < 0) return;
            var gone = new List<int>();
            if (_fresh) { for (int n = 0; n <= MailRules.MaxNumber; n++) if (_keys.Get(MailRules.Pref(n)) != 0 && !Has(l, n)) gone.Add(n); _fresh = false; }
            foreach (var n in _cams.Keys) if (!Has(l, n)) gone.Add(n);
            foreach (var n in gone) { _cams.Remove(n); Store(n, 0); }
            foreach (var e in l)
            {
                Cam c; int due = MailRules.Due(_hours, e.Remaining);
                if (!_cams.TryGetValue(e.Number, out c)) _cams[e.Number] = c = new Cam { Due = due };
                else if (e.Remaining > c.Published) c.Due = due;          // taken out and placed again
                else if (e.Remaining == 0 && due < c.Due) c.Due = due;    // 24 hours have passed for the host. A partial remainder is not mixed in: the
                                                                          // two clocks tick at different moments, the camera would be ready too early
                c.Published = e.Remaining; Store(e.Number, c.Due);
            }
        }
        public int Due(int n) { Cam c; return _cams.TryGetValue(n, out c) ? c.Due : 0; }
        // ready here by this player's own hours, not yet for the host
        public bool Report(int n) { Cam c; return _cams.TryGetValue(n, out c) && c.Published > 0 && _hours >= c.Due; }
        void Store(int n, int due) { if (_keys.Get(MailRules.Pref(n)) != due) _keys.Set(MailRules.Pref(n), due); }
        static bool Has(List<MailEntry> l, int n) { foreach (var e in l) if (e.Number == n) return true; return false; }
    }
}
