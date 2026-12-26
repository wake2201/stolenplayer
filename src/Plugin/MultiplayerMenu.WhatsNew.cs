// What's New screen (approved UI exception, requested 2026-12-26) and the Discord button of the F8 menu.
// Opens by itself once per installed version, only on the original main page (company logos over, no options / profile page open) and
// never during a session; afterwards only from the F8 menu. Never drawn in a loaded world. It tells what the INSTALLED version changed;
// newer versions on GitHub stay with the update window (MultiplayerMenu.Update.cs), which waits like every panel until this one is closed.
// No request: the notes are CHANGELOG.md inside this DLL (src/Shared/ReleaseNotes.cs). Discord opens in the browser on a click only.
// Cost: until the first acknowledgement one test per half second in the main menu, afterwards nothing; text heights are measured once.
using System;
using System.Collections.Generic;
using System.IO;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class MultiplayerMenu
    {
        const float NewsW = 760, NewsPad = 32, NotesPad = 22, NotesEdge = 20, NewsFixedH = 28 + 70 + 42 + 16 + 112 + 20 + 48 + 28,   // NewsFixedH: everything except the notes box
             NewsClickGuard = 0.35f;   // a click meant for the original menu must not hit a button of a window that just opened
        WhatsNewRecord _news; List<Note> _notes; float _newsNext; bool _newsFromMenu; string _newsFrom;
        float[] _noteH; float _notesH, _notesW, _notesScroll, _notesView; Styles _notesFor;
        Func<object, bool> _menuLogos; Func<object, object> _menuMain; UnityEngine.Object _menuObj;
        Texture2D _discordIcon; bool _discordTried; readonly GUIContent _gc = new GUIContent();

        void InitWhatsNew(SessionSettings s)
        {
            _news = new WhatsNewRecord(s.DataDir, ProtocolInfo.ModVersion);
            if (_news.Error != null) _log.Warn("WHATSNEW last shown version " + _news.Error);
            _newsFrom = _news.UpdatedFrom;
            _menuLogos = Fast.Getter<bool>(_menuType, "logos"); _menuMain = Fast.Getter<object>(_menuType, "mainObj");
            if (!_news.Due) return;
            // This screen already reports the installed version: the update window does not open a second time only to say "Update installed".
            if (_updates != null && _updates.Notice != null && _updates.Notice.StartsWith("Update installed", StringComparison.Ordinal)) _noticeShown = true;
            _log.Info("WHATSNEW due for " + ProtocolInfo.ModVersion + (_news.Seen.Length == 0 ? " (first start)" : ", last shown " + _news.Seen));
        }

        void WhatsNewTick()
        {
            if (_news == null || !_news.Due || _open || Time.realtimeSinceStartup < _newsNext) return;
            _newsNext = Time.realtimeSinceStartup + 0.5f;
            if (!_menuSceneLoaded || _worldSceneLoaded || _devJoin != null) return;
            if (!WhatsNewRules.AutoOpen(true, Context(), MenuPageShown(), _open, _lc.Busy(), Time.realtimeSinceStartup - _lastSceneLoad)) return;
            _newsFromMenu = false; OpenPanel(MenuPanel.WhatsNew);
        }

        // MainMenu.logos = the company logos still cover the menu (MainMenu.Update IL_016c..0195); mainObj = the page with Continue / New Game.
        bool MenuPageShown()
        {
            if (!Alive(_menuObj)) _menuObj = _menuType != null ? UnityEngine.Object.FindObjectOfType(_menuType) : null;
            if (!Alive(_menuObj) || _menuLogos != null && _menuLogos(_menuObj)) return false;
            var page = _menuMain != null ? _menuMain(_menuObj) as GameObject : null;
            return page == null || page.activeInHierarchy;
        }

        void AcknowledgeNews()
        {
            if (_news == null || !_news.Due) return;
            if (_news.Acknowledge()) _log.Info("WHATSNEW " + ProtocolInfo.ModVersion + " closed by the player"); else _log.Warn("WHATSNEW closed; last shown version " + _news.Error);
        }

        // The F8 key replaces the screen through OpenPanel, which acknowledges too. A forced close (scene change) does not count as read.
        void CloseWhatsNew() { AcknowledgeNews(); if (_newsFromMenu) OpenPanel(MenuPanel.Public); else CloseMenu("what's new"); }
        void ShowWhatsNew() { _newsFromMenu = true; OpenPanel(MenuPanel.WhatsNew); }
        void OpenDiscord() { Click(); _log.Info("MENU Discord invitation opened in the browser"); Application.OpenURL(Community.DiscordInvite); }

        List<Note> Notes()
        {
            if (_notes != null) return _notes;
            string text = null;
            try { using (var s = typeof(MultiplayerMenu).Assembly.GetManifestResourceStream(ReleaseNotes.Resource)) if (s != null) using (var r = new StreamReader(s)) text = r.ReadToEnd(); }
            catch (Exception ex) { _log.Warn("WHATSNEW release notes not read: " + ex.Message); }
            _notes = ReleaseNotes.For(text, ProtocolInfo.ModVersion);
            if (_notes.Count == 0) _log.Warn("WHATSNEW no release notes for " + ProtocolInfo.ModVersion + (text == null ? " (changelog missing in this build)" : ""));
            return _notes;
        }

        // ---------------------------------------------------------------- Discord
        // The unmodified white symbol of Discord's brand kit (assets/discord); without it the button shows its text only.
        Texture2D DiscordIcon()
        {
            if (_discordTried) return _discordIcon;
            _discordTried = true;
            try
            {
                using (var s = typeof(MultiplayerMenu).Assembly.GetManifestResourceStream("TS2MP.discord-symbol.png"))
                {
                    if (s == null) { _log.Warn("MENU Discord symbol missing in this build"); return null; }
                    var b = new byte[s.Length]; int at = 0, n; while (at < b.Length && (n = s.Read(b, at, b.Length - at)) > 0) at += n;
                    var t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
                    _textures.Add(t); if (ImageConversion.LoadImage(t, b, true)) _discordIcon = t;
                }
            }
            catch (Exception ex) { _log.Warn("MENU Discord symbol not loaded: " + ex.Message); }
            return _discordIcon;
        }

        void DrawSymbol(float x, float midY, float w) { var t = DiscordIcon(); if (t != null) GUI.DrawTexture(new Rect(x, midY - w * t.height / t.width / 2f, w, w * t.height / t.width), t); }

        // Symbol + label centred together in Discord's own colour.
        void DiscordButton(Styles st, Rect r, string label, float icon)
        {
            if (GUI.Button(r, GUIContent.none, st.Discord)) OpenDiscord();
            if (Event.current.type != EventType.Repaint) return;
            _gc.text = label; float text = st.DiscordText.CalcSize(_gc).x, gap = icon * 0.45f; if (DiscordIcon() == null) icon = gap = 0;
            float x = Mathf.Round(r.x + (r.width - icon - gap - text) / 2f);
            if (icon > 0) DrawSymbol(x, r.y + r.height / 2f, icon);
            GUI.Label(new Rect(x + icon + gap, r.y, text + 4, r.height), _gc, st.DiscordText);
        }

        // ---------------------------------------------------------------- the screen (r = panel, reference pixels)
        void DrawWhatsNew(Styles st, Rect r)
        {
            var e = Event.current; float age = Time.realtimeSinceStartup - _openedAt;
            if (age < NewsClickGuard && (e.type == EventType.MouseDown || e.type == EventType.KeyDown)) e.Use();
            if (NewsKeys(e)) return;
            float x = r.x + NewsPad, w = r.width - 2 * NewsPad, y = r.y + 28;

            GUI.Label(new Rect(x, y, w - 120, 16), "STOLENPLAYER", st.Overline);
            GUI.Label(new Rect(x, y + 18, w - 120, 40), "What's New", st.Title);
            if (GUI.Button(new Rect(x + w - 84, y, 84, 36), "Close", st.Close)) { Click(); CloseWhatsNew(); return; }
            y += 70;
            float cx = NewsChip(x, y, "v" + ProtocolInfo.ModVersion, st.Chip); cx = NewsChip(cx + 8, y, ReleaseVersion.Stage.ToUpperInvariant(), st.ChipWarn);
            GUI.Label(new Rect(cx + 14, y, x + w - cx - 14, 26), _newsFrom != null ? "Installed on this PC. Updated from v" + _newsFrom + "." : "Installed on this PC", st.Footer);
            y += 42;

            float foot = r.yMax - 28 - 48, card = foot - 20 - 112;
            DrawNotes(st, new Rect(x, y, w, card - 16 - y));
            DrawDiscordCard(st, new Rect(x, card, w, 112));
            GUI.Label(new Rect(x, foot, w - 280, 48), _newsFromMenu ? "" : "Read this again at any time: press " + _settings.MenuKey + " and select What's New.", st.Footer);
            if (GUI.Button(new Rect(x + w - 260, foot, 260, 48), _newsFromMenu ? "Back to Multiplayer" : "Continue to Game", st.Primary)) { Click(); CloseWhatsNew(); }
        }

        float NewsChip(float x, float y, string text, GUIStyle s) { _gc.text = text; float w = Mathf.Ceil(s.CalcSize(_gc).x); GUI.Label(new Rect(x, y, w, 26), _gc, s); return x + w; }

        // Esc closes, Enter = the main button, arrow / page keys scroll. True = the window was closed.
        bool NewsKeys(Event e)
        {
            if (e.type != EventType.KeyDown) return false;
            switch (e.keyCode)
            {
                case KeyCode.Escape: case KeyCode.Return: case KeyCode.KeypadEnter: e.Use(); Click(); CloseWhatsNew(); return true;
                case KeyCode.DownArrow: ScrollNotes(40); e.Use(); break;
                case KeyCode.UpArrow: ScrollNotes(-40); e.Use(); break;
                case KeyCode.PageDown: ScrollNotes(_notesView * 0.9f); e.Use(); break;
                case KeyCode.PageUp: ScrollNotes(-_notesView * 0.9f); e.Use(); break;
                case KeyCode.Home: ScrollNotes(-_notesH); e.Use(); break;
                case KeyCode.End: ScrollNotes(_notesH); e.Use(); break;
            }
            return false;
        }
        void ScrollNotes(float by) { _notesScroll = Mathf.Clamp(_notesScroll + by, 0, Mathf.Max(0, _notesH - _notesView)); }

        void DrawDiscordCard(Styles st, Rect r)
        {
            GUI.Box(r, GUIContent.none, st.DiscordCard);
            bool icon = DiscordIcon() != null; float tx = r.x + 22;
            if (icon) { GUI.Box(new Rect(r.x + 22, r.y + 24, 64, 64), GUIContent.none, st.DiscordTile); DrawSymbol(r.x + 34, r.y + 56, 40); tx += 64 + 20; }
            float bw = 196, tw = r.xMax - 22 - bw - 20 - tx;
            GUI.Label(new Rect(tx, r.y + 22, tw, 26), "We're on Discord!", st.CardTitle);
            GUI.Label(new Rect(tx, r.y + 51, tw, 56), "Find other players, report bugs, share feedback and follow the development of StolenPlayer.", st.NoteText);
            DiscordButton(st, new Rect(r.xMax - 22 - bw, r.y + 33, bw, 46), "Join our Discord", 24);
        }

        // ---------------------------------------------------------------- release notes
        static float NoteGap(NoteKind k, NoteKind next) { return next == NoteKind.Bullet && k == NoteKind.Bullet ? 11 : k == NoteKind.Heading ? 8 : 18; }
        static float NotesWidth { get { return NewsW - 2 * NewsPad - 2 * NotesPad - 10; } }
        // Short notes give a lower window, long ones scroll inside the full height.
        float NewsHeight(Styles st) { if (Notes().Count == 0) return 580; MeasureNotes(st, NotesWidth); return Mathf.Clamp(NewsFixedH + _notesH + 2 * NotesEdge + 4, 560, PanelH); }
        static GUIStyle NoteStyle(Styles st, NoteKind k) { return k == NoteKind.Heading ? st.CardTitle : k == NoteKind.Lead ? st.Lead : k == NoteKind.Text ? st.Aside : st.NoteText; }
        const float NoteIndent = 20;

        void MeasureNotes(Styles st, float width)
        {
            if (_notesFor == st && _notesW == width) return;
            var n = Notes(); _notesFor = st; _notesW = width; _noteH = new float[n.Count]; _notesH = 0;
            for (int i = 0; i < n.Count; i++)
            {
                _gc.text = n[i].Text; _noteH[i] = Mathf.Ceil(NoteStyle(st, n[i].Kind).CalcHeight(_gc, n[i].Kind == NoteKind.Bullet ? width - NoteIndent : width));
                _notesH += _noteH[i] + (i + 1 < n.Count ? NoteGap(n[i].Kind, n[i + 1].Kind) : 0);
            }
        }

        void DrawNotes(Styles st, Rect box)
        {
            GUI.Box(box, GUIContent.none, st.Inset);
            const float pad = NotesPad; var view = new Rect(box.x + pad, box.y + 2, NotesWidth, box.height - 4); var n = Notes();
            if (n.Count == 0)
            {
                GUI.Label(new Rect(view.x, box.y + pad, view.width, 26), "Release notes unavailable", st.CardTitle);
                GUI.Label(new Rect(view.x, box.y + pad + 32, view.width, 48), "This copy of StolenPlayer contains no notes for v" + ProtocolInfo.ModVersion + ". The mod itself is not affected.", st.NoteText);
                if (GUI.Button(new Rect(view.x, box.y + pad + 92, 230, 40), "Open GitHub releases", st.Secondary)) { Click(); Application.OpenURL(UpdateRules.ReleasesPage); }
                return;
            }
            MeasureNotes(st, view.width);
            _notesView = view.height - 2 * NotesEdge; ScrollNotes(0);
            var e = Event.current; bool more = _notesH > _notesView + 0.5f;
            if (more && e.type == EventType.ScrollWheel && box.Contains(e.mousePosition)) { ScrollNotes(e.delta.y * 22f); e.Use(); }
            GUI.BeginGroup(view);
            if (e.type == EventType.Repaint)
            {
                float y = NotesEdge - _notesScroll;
                for (int i = 0; i < n.Count; i++)
                {
                    float h = _noteH[i];
                    if (y + h > 0 && y < view.height)
                    {
                        bool dot = n[i].Kind == NoteKind.Bullet; _gc.text = n[i].Text;
                        if (dot) GUI.DrawTexture(new Rect(2, y + 8, 6, 6), st.Accent);
                        NoteStyle(st, n[i].Kind).Draw(new Rect(dot ? NoteIndent : 0, y, dot ? view.width - NoteIndent : view.width, h), _gc, false, false, false, false);
                    }
                    if (i + 1 < n.Count) y += h + NoteGap(n[i].Kind, n[i + 1].Kind);
                }
                float left = _notesH - _notesView - _notesScroll;
                if (more && left > 1) GUI.DrawTexture(new Rect(0, view.height - 36, view.width, 36), st.Fade);   // more text below
            }
            GUI.EndGroup();
            if (more) NotesBar(st, new Rect(box.xMax - 14, box.y + 10, 6, box.height - 20), e);
        }

        // Own scroll bar in the look of the window: drag the thumb or click the track.
        void NotesBar(Styles st, Rect track, Event e)
        {
            float max = _notesH - _notesView, thumb = Mathf.Max(36, track.height * _notesView / _notesH), free = track.height - thumb;
            int id = GUIUtility.GetControlID(FocusType.Passive); var hit = new Rect(track.x - 6, track.y, track.width + 12, track.height);
            if (e.type == EventType.MouseDown && e.button == 0 && hit.Contains(e.mousePosition)) { GUIUtility.hotControl = id; e.Use(); _notesScroll = max * Mathf.Clamp01((e.mousePosition.y - track.y - thumb / 2f) / free); }
            else if (e.type == EventType.MouseDrag && GUIUtility.hotControl == id) { _notesScroll = max * Mathf.Clamp01((e.mousePosition.y - track.y - thumb / 2f) / free); e.Use(); }
            else if (e.rawType == EventType.MouseUp && GUIUtility.hotControl == id) { GUIUtility.hotControl = 0; e.Use(); }
            else if (e.type == EventType.Repaint)
            {
                GUI.DrawTexture(track, st.Line);
                GUI.DrawTexture(new Rect(track.x, track.y + free * _notesScroll / max, track.width, thumb), GUIUtility.hotControl == id || hit.Contains(e.mousePosition) ? st.Accent : st.Dot);
            }
        }
    }
}
