// 0.1.4: update check and approved download (rules: src/Shared/Updates.cs; installation at the next start: src/Shared/UpdateInstall.cs).
// F8 mode only, and it only ever works while the original main menu is shown: one HTTPS request per hour at most (answer cached on disk,
// ETag), three tries, no request in a loaded world or during a session, nothing at all with Updates.CheckForUpdates = false. The request
// carries no player data. Any failure is logged once and changes nothing in the game. Nothing is downloaded before the player's click.
// Cost: idle = one state test per frame in the main menu, nothing in the world; unpacking and hashing run on a pool thread.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.Networking;

namespace TS2MP.Plugin
{
    internal sealed class UpdateService : IDisposable
    {
        internal enum Phase { Idle, Checking, Current, Available, Downloading, Verifying, Ready, Failed }

        readonly InstanceLog _log; readonly bool _enabled, _wantPre; readonly string _dir, _game; readonly UpdateInstall _install; readonly SemVer _installed;
        UnityWebRequest _req; int _failures; double _next = 3; string _etag = "", _dismissed = ""; long _checkedAt; bool _loadedCache;
        volatile string _workError; volatile bool _workDone; int _job;
        public Phase State { get; private set; }
        public ReleaseInfo Offer { get; private set; }
        public string Error { get; private set; }     // last download / install problem, shown in the menu
        public string Notice { get; private set; }    // outcome of the installation at this start
        public string ManualReason { get; private set; }
        public string StagedVersion { get; private set; }   // Ready: the version the next start installs
        public bool CanWithdraw { get; private set; }       // staged in an earlier run and not installed at this start: the only case in which it can be taken back

        public UpdateService(InstanceLog log, string dataDir, bool enabled, bool wantPre)
        {
            _log = log; _dir = dataDir; _enabled = enabled; _wantPre = wantPre; _game = BepInEx.Paths.GameRootPath; _install = new UpdateInstall(_game, delegate(string m) { _log.Info("UPDATE " + m); });
            if (!SemVer.TryParse(ProtocolInfo.ModVersion, out _installed)) _enabled = false;
            string updater = AppDomain.CurrentDomain.GetData("TS2MP.Updater") as string;
            try
            {
                string v = _install.Confirm(); if (v != null) _log.Info("UPDATE " + v + " confirmed: the new plugin is running");
                if (File.Exists(_install.Result))
                {
                    var r = UpdateInstall.ReadKeys(_install.Result); string outcome, version, why; r.TryGetValue("outcome", out outcome); r.TryGetValue("version", out version); r.TryGetValue("why", out why); File.Delete(_install.Result);
                    Notice = outcome == "Installed" ? "Update installed: version " + ProtocolInfo.ModVersion + "." : outcome == "RolledBack" ? "The update to " + version + " could not be installed. Your previous version was restored." : outcome == "Refused" ? "The update to " + version + " was not installed. Nothing was changed." : "The update waits until no other game instance is running.";
                    _log.Info("UPDATE at this start: " + outcome + " " + version + " (" + why + ")");
                }
                CanWithdraw = AdoptStaged();
            }
            catch (Exception ex) { _log.Warn("UPDATE state not read: " + ex.Message); }
            ManualReason = updater == null ? "the installer part is not active" : UpdateInstall.Unsupported(_game) ?? InstalledProblem();
            _log.Info("UPDATE check " + (_enabled ? "on" : "off") + ", automatic installation " + (ManualReason == null ? "available" : "off (" + ManualReason + ")"));
        }

        // An approved update is already on disk (this or another game instance staged it): wait for the restart, never download it again.
        // A leftover approval for the running version or an older one (installed by hand meanwhile) is removed.
        bool AdoptStaged()
        {
            if (!File.Exists(_install.Approved)) return false;
            string s; SemVer v; UpdateInstall.ReadKeys(_install.Approved).TryGetValue("version", out s);
            if (!SemVer.TryParse(s, out v) || v.CompareTo(_installed) <= 0) { _install.Discard(); _log.Info("UPDATE staged version " + s + " is not newer than the installed " + _installed + ": removed"); return false; }
            StagedVersion = v.ToString(); State = Phase.Ready; _log.Info("UPDATE " + StagedVersion + " is already staged; it is installed when the game starts the next time"); return true;
        }

        UpdateManifest _manifest;
        string InstalledProblem()
        {
            try
            {
                string why, f = UpdateFiles.At(_game, UpdateFiles.Manifest); if (!File.Exists(f)) return "this copy was not installed from a release package";
                _manifest = UpdateManifest.Parse(File.ReadAllText(f), out why); if (_manifest == null) return why;
                return _manifest.Head("version") == ProtocolInfo.ModVersion && _manifest.Files.ContainsKey(UpdateFiles.Plugin) && _manifest.Files[UpdateFiles.Plugin] == UpdateFiles.ShaFile(UpdateFiles.At(_game, UpdateFiles.Plugin)) ? null : "this copy is not an unmodified release";
            }
            catch (Exception ex) { return ex.Message; }
        }

        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool CanInstall { get { return ManualReason == null && Offer != null && Offer.Verifiable; } }
        public bool ShowOnce { get { return Offer != null && State == Phase.Available && _dismissed != Offer.Version.ToString(); } }
        public float Progress { get { return _req != null && Offer != null && Offer.ZipSize > 0 ? Mathf.Clamp01((float)_req.downloadedBytes / Offer.ZipSize) : 0f; } }

        // Called only while the original main menu is shown and no session is running.
        public void Tick()
        {
            if (_req != null) { if (State == Phase.Checking) Checking(); else Downloading(); return; }
            if (State == Phase.Verifying) { if (_workDone) Verified(); return; }
            if (!_enabled || State != Phase.Idle || Now < _next) return;
            if (!_loadedCache) { _loadedCache = true; LoadCache(); if (State != Phase.Idle) return; }
            State = Phase.Checking; _req = UnityWebRequest.Get(UpdateRules.Api); _req.timeout = UpdateRules.RequestTimeout; _req.redirectLimit = 2;
            _req.SetRequestHeader("User-Agent", UpdateRules.UserAgent); _req.SetRequestHeader("Accept", "application/vnd.github+json"); if (_etag.Length != 0) _req.SetRequestHeader("If-None-Match", _etag);
            _req.SendWebRequest();
        }
        // The world loads or a session starts: a running check ends silently, a running download is cancelled.
        public void Suspend() { if (_req == null) return; bool check = State == Phase.Checking; Drop(); State = check ? Phase.Idle : Phase.Available; if (check) _next = Now + 5; }
        void Drop() { if (_req != null) { _req.Abort(); _req.Dispose(); _req = null; } }

        string CacheHead { get { return Path.Combine(_dir, "update-check.txt"); } }
        string CacheBody { get { return Path.Combine(_dir, "update-releases.json"); } }
        static long Unix { get { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; } }

        void LoadCache()
        {
            try
            {
                if (!File.Exists(CacheHead)) return; var k = UpdateInstall.ReadKeys(CacheHead); string s;
                if (k.TryGetValue("dismissed", out s)) _dismissed = s; if (!File.Exists(CacheBody)) return;
                if (k.TryGetValue("checked", out s)) long.TryParse(s, out _checkedAt); if (k.TryGetValue("etag", out s)) _etag = s;
                double age = Unix - _checkedAt; if (age >= 0 && age < UpdateRules.CacheSeconds) Use(File.ReadAllText(CacheBody), "cached answer, " + (int)(age / 60) + " min old");
            }
            catch (Exception ex) { _etag = ""; _log.Warn("UPDATE cache ignored: " + ex.Message); }
        }
        void SaveHead() { try { Directory.CreateDirectory(_dir); File.WriteAllText(CacheHead, "checked=" + _checkedAt + "\netag=" + _etag + "\ndismissed=" + _dismissed + "\n"); } catch (Exception ex) { _log.Warn("UPDATE cache not written: " + ex.Message); } }

        void Checking()
        {
            if (_req.downloadedBytes > UpdateRules.MaxList) { Drop(); Fail("answer too large"); return; }
            if (!_req.isDone) return;
            long code = _req.responseCode; string body = null, err = _req.error, etag = _req.GetResponseHeader("ETag") ?? "";
            if (err == null && code == 200) body = _req.downloadHandler.text; Drop();
            try
            {
                if (code == 304 && File.Exists(CacheBody)) { _checkedAt = Unix; SaveHead(); Use(File.ReadAllText(CacheBody), "unchanged on GitHub"); return; }
                if (body == null) { if (code == 304) _etag = ""; Fail(err ?? "HTTP " + code); return; }
                Use(body, "GitHub"); _checkedAt = Unix; _etag = etag; Directory.CreateDirectory(_dir); File.WriteAllText(CacheBody, body); SaveHead();
            }
            catch (Exception ex) { _etag = ""; if (Offer == null && State != Phase.Current) Fail("unreadable answer: " + ex.Message); else _log.Warn("UPDATE cache not written: " + ex.Message); }
        }

        void Use(string json, string source)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Offer = UpdateRules.Select(UpdateRules.Parse(json), _installed, _wantPre); State = Offer != null ? Phase.Available : Phase.Current;
            _log.Info("UPDATE " + (Offer != null ? "available: " + Offer.Version + (Offer.Pre ? " (pre-release)" : "") : "none") + ", installed " + _installed + " (" + source + ", " + ((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("0.0") + " ms)");
        }

        void Fail(string why)
        {
            _failures++; bool again = _failures < UpdateRules.MaxTries; State = again ? Phase.Idle : Phase.Failed; _next = Now + UpdateRules.RetryDelay(_failures);
            _log.Info("UPDATE check failed (" + why + ")" + (again ? ", next try in " + UpdateRules.RetryDelay(_failures) + " s" : ", no further tries in this run") + "; the game is not affected");
        }

        // ---- the player's decisions (menu buttons) ----
        public void Dismiss() { Notice = null; if (Offer == null || _dismissed == Offer.Version.ToString()) return; _dismissed = Offer.Version.ToString(); SaveHead(); }

        public void Approve()   // "Download and install"
        {
            if (!CanInstall || State != Phase.Available) return;
            Error = null;
            try { if (AdoptStaged()) return; _install.Discard(); Directory.CreateDirectory(UpdateFiles.At(_game, UpdateFiles.WorkDir)); string probe = UpdateFiles.At(_game, UpdateFiles.ModDir + "write-test.tmp"); File.WriteAllText(probe, ""); File.Delete(probe); }
            catch (Exception ex) { ManualReason = "the game folder is not writable"; Error = "The game folder is not writable for this Windows user. Please download the update manually."; _log.Warn("UPDATE " + ManualReason + ": " + ex.Message); return; }
            State = Phase.Downloading; _log.Info("UPDATE " + Offer.Version + " approved by the player: downloading " + Offer.ZipName + " (" + Offer.ZipSize + " bytes)");
            _req = UnityWebRequest.Get(Offer.ZipUrl); _req.redirectLimit = 3; _req.SetRequestHeader("User-Agent", UpdateRules.UserAgent); _req.SendWebRequest(); _stall = Now; _got = 0;
        }
        double _stall; ulong _got;

        public void Cancel()   // during the download; a staged update only when it could not be installed at this start (CanWithdraw)
        {
            if (State != Phase.Downloading && !(State == Phase.Ready && CanWithdraw)) return;
            CanWithdraw = false; StagedVersion = null;
            Drop(); try { _install.Discard(); } catch (Exception ex) { _log.Warn("UPDATE staged files not removed: " + ex.Message); }
            State = Offer != null ? Phase.Available : Phase.Idle; _log.Info("UPDATE cancelled by the player; nothing was changed");
        }

        void Downloading()
        {
            if (_req.downloadedBytes != _got) { _got = _req.downloadedBytes; _stall = Now; }
            if (_req.downloadedBytes > (ulong)Offer.ZipSize || Now - _stall > 30) { bool big = _req.downloadedBytes > (ulong)Offer.ZipSize; Drop(); Broken(big ? "unexpected size" : "no data for 30 s"); return; }
            if (!_req.isDone) return;
            string err = _req.error ?? (_req.responseCode != 200 ? "HTTP " + _req.responseCode : UpdateRules.TrustedHost(_req.url) ? null : "unexpected download host"); byte[] zip = err == null ? _req.downloadHandler.data : null; Drop();
            if (err != null) { Broken(err); return; }
            State = Phase.Verifying; _workDone = false; _workError = null; int job = ++_job; var offer = Offer; string game = Application.version, from = ProtocolInfo.ModVersion;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string why;
                try { var p = UpdatePackage.Open(zip, offer, out why); if (p != null) { why = p.Plan(_manifest, game); if (why == null) { p.Stage(_install.Staged); if (job == _job) _install.Approve(p.Manifest.Head("version"), from); } else why = "!" + why; } }
                catch (Exception ex) { why = ex.Message; }
                _workError = why; _workDone = true;
            });
        }

        void Verified()
        {
            if (_workError == null) { StagedVersion = Offer.Version.ToString(); State = Phase.Ready; _log.Info("UPDATE " + Offer.Version + " verified and staged; it is installed when the game starts the next time"); return; }
            if (_workError[0] == '!') { ManualReason = _workError.Substring(1); _log.Info("UPDATE needs a manual installation: " + ManualReason); }
            Broken(_workError.TrimStart('!'));
        }
        void Broken(string why)
        {
            try { _install.Discard(); } catch { }
            State = Phase.Available; Error = "Update not possible: " + why + ". Nothing was changed."; _log.Warn("UPDATE download refused: " + why);
        }

        public void Dispose() { _job++; Drop(); }
    }
}
