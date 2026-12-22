// 0.1.4: version notification in the original main menu (approved UI exception, requested 2026-12-22) and in the F8 menu.
// The window opens once per new version while the main menu is idle; afterwards a notice line and the F8 menu keep the offer available.
// A staged update shows "Restart Required" with Restart Now / Later; Later keeps the update for the next start.
// Never drawn in a loaded world. Links are fixed project addresses; nothing is downloaded or installed without the player's click.
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class MultiplayerMenu
    {
        UpdateService _updates; bool _updateAsk, _updateFromMenu; string _updMb;

        void InitUpdates(SessionSettings s)
        {
            try { _updates = new UpdateService(_log, s.DataDir, s.CheckForUpdates, s.PreReleaseUpdates); }
            catch (System.Exception ex) { _log.Error("UPDATE init failed (no update check in this run)", ex); _updates = null; }
        }

        void UpdateTick()
        {
            var u = _updates; if (u == null) return;
            try
            {
                if (!_menuSceneLoaded || _worldSceneLoaded || _lc.Busy()) { u.Suspend(); return; }
                u.Tick();
                bool ready = u.State == UpdateService.Phase.Ready; if (ready && _panel == MenuPanel.Update) _restartShown = true;
                if (!_open && _devJoin == null && (u.ShowOnce || u.Notice != null && !_noticeShown || ready && !_restartShown) && Time.realtimeSinceStartup - _lastSceneLoad > 3f) { _noticeShown = true; _updateAsk = false; _updateFromMenu = false; OpenPanel(MenuPanel.Update); }
            }
            catch (System.Exception ex) { _log.Error("UPDATE exception (update check off, the game is not affected)", ex); u.Dispose(); _updates = null; if (_panel == MenuPanel.Update) CloseMenu("update error"); }
        }
        bool _noticeShown, _restartShown;   // once per run each

        string UpdateHint { get { var u = _updates; return u == null ? null : u.State == UpdateService.Phase.Ready ? "Restart the game to install version " + u.StagedVersion : u.Offer != null ? "New Update Available: version " + u.Offer.Version : null; } }

        void CloseUpdate() { if (_updates != null) _updates.Dismiss(); _updateAsk = false; if (_updateFromMenu) OpenPanel(MenuPanel.Public); else CloseMenu("update window"); }

        // F8 menu: one line above the footer.
        void DrawUpdateLine(Styles st)
        {
            var hint = UpdateHint; if (hint == null) return;
            GUILayout.BeginHorizontal(); GUILayout.Label(hint, st.ChipWarn, GUILayout.Height(30)); GUILayout.FlexibleSpace();
            if (GUILayout.Button("Details", st.Secondary, GUILayout.Width(110), GUILayout.Height(30))) { Click(); _updateAsk = false; _updateFromMenu = true; OpenPanel(MenuPanel.Update); }
            GUILayout.EndHorizontal(); GUILayout.Space(10);
        }

        void UpdateRow(Styles st, string name, string value) { GUILayout.BeginHorizontal(); GUILayout.Label(name, st.Muted, GUILayout.Width(170)); GUILayout.Label(value, st.Body); GUILayout.EndHorizontal(); }
        void Link(Styles st, string text, string url) { if (GUILayout.Button(text, st.Secondary, GUILayout.Height(36))) { Click(); Application.OpenURL(url); } }

        void DrawUpdate(Styles st)
        {
            var u = _updates; if (u == null) return; var o = u.Offer; var phase = u.State; bool ready = phase == UpdateService.Phase.Ready;
            GUILayout.Label("STOLENPLAYER", st.Overline);
            GUILayout.Label(ready ? "Restart Required" : o != null ? "New Update Available" : "StolenPlayer Update", st.Title); GUILayout.Space(12);
            if (u.Notice != null) { GUILayout.Label(u.Notice, st.Info); GUILayout.Space(8); }
            UpdateRow(st, "Installed version", ProtocolInfo.ModVersion);
            if (ready) UpdateRow(st, "Ready to install", u.StagedVersion);
            else if (o != null) { UpdateRow(st, "Available version", o.Version + (o.Pre ? " (pre-release)" : "")); GUILayout.Label(UpdateRules.Compatibility(o, ProtocolInfo.ProtocolVersion), st.Muted); }
            GUILayout.Space(10);
            if (u.Error != null) { GUILayout.Label(u.Error, st.Error); GUILayout.Space(8); }
            if (phase == UpdateService.Phase.Downloading)
            {
                GUILayout.Label("Downloading from GitHub: " + (int)(u.Progress * 100f) + " %", st.Body); var r = GUILayoutUtility.GetRect(1, 6, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint) { GUI.DrawTexture(r, st.Line); GUI.DrawTexture(new Rect(r.x, r.y, r.width * u.Progress, r.height), st.Accent); }
                GUILayout.Space(10); if (GUILayout.Button("Cancel download", st.Secondary, GUILayout.Height(42))) { Click(); u.Cancel(); }
            }
            else if (phase == UpdateService.Phase.Verifying) GUILayout.Label("Checking the downloaded package...", st.Body);
            else if (ready)   // staged: no install button any more, only the restart notification
            {
                GUILayout.Label("Version " + u.StagedVersion + " is downloaded and verified. It is installed when the game starts the next time.", st.Info); GUILayout.Space(12);
                if (u.Restarting) GUILayout.Label("The game closes and starts again...", st.Body);
                else
                {
                    bool busy = _lc.Busy(); if (busy) { GUILayout.Label("Stop the multiplayer session before you restart.", st.Muted); GUILayout.Space(8); }
                    bool on = GUI.enabled; GUILayout.BeginHorizontal();
                    GUI.enabled = on && !busy; if (GUILayout.Button("Restart Now", st.Primary, GUILayout.Height(42))) { Click(); u.RestartNow(); } GUI.enabled = on;
                    GUILayout.Space(12); if (GUILayout.Button("Later", st.Secondary, GUILayout.Height(42))) { Click(); CloseUpdate(); }
                    GUILayout.EndHorizontal();
                }
                if (u.CanWithdraw && !u.Restarting) { GUILayout.Space(8); GUILayout.Label("It could not be installed at this start. Close every other game instance before you try again.", st.Muted); GUILayout.Space(8); if (GUILayout.Button("Cancel update", st.Secondary, GUILayout.Height(42))) { Click(); u.Cancel(); } }
            }
            else if (o != null && _updateAsk)
            {
                if (_updMb == null) _updMb = (o.ZipSize / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                GUILayout.Label("Download " + _updMb + " MB from the official GitHub release? The new version is installed when you start the game the next time. Saves, settings and other mods are not changed.", st.Body); GUILayout.Space(8);
                GUILayout.BeginHorizontal(); if (GUILayout.Button("Back", st.Secondary, GUILayout.Height(42))) { Click(); _updateAsk = false; } GUILayout.Space(12);
                if (GUILayout.Button("Download and install", st.Primary, GUILayout.Height(42))) { Click(); _updateAsk = false; u.Approve(); } GUILayout.EndHorizontal();
            }
            else if (o != null)
            {
                if (u.CanInstall && phase == UpdateService.Phase.Available) { if (GUILayout.Button("Update", st.Primary, GUILayout.Height(42))) { Click(); _updateAsk = true; } }
                else { if (GUILayout.Button("Download", st.Primary, GUILayout.Height(42))) { Click(); Application.OpenURL(o.PageUrl); } GUILayout.Label("Close the game, then copy the new files into the game folder.", st.Muted); }
            }
            GUILayout.FlexibleSpace(); if (ready) return;   // only Restart Now and Later
            GUILayout.BeginHorizontal(); if (o != null) { Link(st, "Release notes", o.PageUrl); GUILayout.Space(8); } Link(st, "GitHub", UpdateRules.Project); GUILayout.Space(8); Link(st, "Nexus Mods", UpdateRules.Nexus); GUILayout.EndHorizontal(); GUILayout.Space(8);
            if (GUILayout.Button(_updateFromMenu ? "Back to the multiplayer menu" : phase == UpdateService.Phase.Available ? "Later" : "Close", st.Secondary, GUILayout.Height(38))) { Click(); CloseUpdate(); }
        }
    }
}
