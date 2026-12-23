// 0.1.9: mailbox microcameras (rules: src/Shared/Mailboxes.cs). Placing and taking stay the original MailBox methods behind the host
// reservation (InteractSync.MailPre / MailGranted); this part keeps the loaded mailboxes on the shared camera state.
using System.Collections.Generic;
using LiteNetLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class InteractSync
    {
        sealed class MailKeys : IKeyStore
        {
            public int Get(string key) { return (int)_getPref.Invoke(null, new object[] { key }); }
            public void Set(string key, int value) { _setPref.Invoke(null, new object[] { key, value }); }
        }
        static System.Reflection.MethodInfo _getPref;
        static System.Func<object, object> _mailGmPs; static System.Func<object, int> _mailHours, _mailNumber;
        MailHost _mailHost; MailClient _mailClient; uint _mailRev; readonly List<MailEntry> _mailBuf = new List<MailEntry>();

        // PlayerScript.totalHoursPassed of this PC; -1 = no player object
        int OwnHours()
        {
            var gm = _world.GameManagerObject; if (gm == null) return -1;
            var ps = _mailGmPs(gm) as Object; return ps != null ? _mailHours(ps) : -1;
        }

        void MailInit()
        {
            var keys = new MailKeys();
            if (_host) { _mailHost = new MailHost(keys); _world.Host.Mail = _mailHost; } else _mailClient = new MailClient(keys);
        }

        // 1 Hz (region independent)
        void MailTick()
        {
            int hours = OwnHours(); if (hours < 0) return;
            if (_host)
            {
                if (!_mailHost.Ready) _mailHost.Discover();
                _mailHost.Hours = hours;
                if (_world.Host.CommitMail()) _world.FlushOutbox();
                return;
            }
            _mailClient.Tick(hours);
            var e = _world.Registry.Get(StateScope.Session, 0, MailRules.Key);
            if (e != null && e.Rev != _mailRev) { _mailRev = e.Rev; if (MailRules.TryRead(e.Value, _mailBuf)) _mailClient.Apply(_mailBuf); else _log.Warn("INTERACT mailbox record malformed: ignored"); }
        }

        // the loaded mailboxes show the shared state (original CheckIfPlaced; MailBox.Update then offers a camera that is due)
        void MailShow()
        {
            if (!_host && _mailRev == 0) return;
            foreach (var kv in _byKey)
            {
                if ((ObjectKind)(byte)(kv.Key >> 32) != ObjectKind.MailBox || kv.Value == null || _pendKeys.Contains(kv.Key)) continue;
                InteractEntry held; if (_committed.TryGetValue(kv.Key, out held) && held.Holder == _me) continue;   // this player's own action is running
                var c = kv.Value; if (string.IsNullOrEmpty(_mailPref(c))) continue;   // its Start has not run yet and will read the key
                int n = _mailNumber(c), due = _host ? _mailHost.Due(n) : _mailClient.Due(n);
                if (_mailDue(c) != due)
                {
                    int before = _mailDue(c); _checkMail.Invoke(c, null); _applied++;
                    _log.Info("INTERACT mailbox " + n + " '" + c.name + "': camera " + (due > 0 ? "placed, ready at own hour " + due + " (now " + OwnHours() + ")" : "gone") + ", was " + before + " (original CheckIfPlaced)");
                }
                if (!_host && _mailClient.Report(n))
                {
                    InteractRequest r; if (!TryId(c, ObjectKind.MailBox, out r)) continue;
                    r.Op = InteractOp.Progress; r.State = InteractRules.On; r.Due = n;
                    bool sync; Submit(r, null, null, out sync); return;   // one per second; the published remaining hours end it
                }
            }
        }

        void MailReset() { if (_mailClient != null) { _mailClient.Reset(); _mailRev = 0; } }
    }
}
