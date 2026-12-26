// W6A.1: the public F8 multiplayer menu (IMGUI, drawn only while the player has it open in the original main menu) and the
// window plumbing shared with the developer menu (hotkeys, open / close, menu-input block, game font + click sound).
// Look: dark charcoal / graphite panel, one amber accent, the game's own main-menu font (MainMenu.currentProfileTxt.font)
// and click sound (MainMenu.audioClick) when present; scaled to the screen height (1080p reference), short fade-in.
// Contents: Host Game / Join Game / session status / join code / errors / version. No test campaign, story or debug items
// (those live in the developer menu, MultiplayerMenu.Dev.cs).
// While a window is open the original uGUI main menu takes no clicks (its EventSystem is disabled and restored on close; the
// v0.16.1 join loading screen takes over that state when it shows).
// Cost: nothing while closed (one key check per frame); while open: IMGUI layout of ~20 controls, cached strings, textures
// created once per process.
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class MultiplayerMenu
    {
        string _portText;
        int _tab;                 // 0 host, 1 join
        float _openedAt;
        Behaviour _blockedEs; bool _blockTried;
        Font _gameFont; AudioSource _click; bool _assetsTried;
        internal static Font GameFont;   // W7.2 name tags (PlayerLabels) when the scene offers no original UI font
        string _footer;
        const string DevHostLabel = "(Developer test, no code)";
        bool _devHosting;

        // ---------------------------------------------------------------- pointer (W6A.2)
        // Root cause of the invisible pointer (IL 1.27c): MainMenu.Update IL_0000 sets Cursor.visible = false EVERY frame; the
        // main menu's pointer is a software cursor - Cooldhands.UICursorStandaloneInputModule (on the EventSystem) moves the UI
        // image UICursorInputModule.m_cursor from its own axis input (m_inputX / m_inputY * speed, UpdateModule IL_004c..00b4)
        // and also hides the hardware pointer (IL_0000..0027). With a window open the EventSystem is disabled (no click-through),
        // so that image freezes (and IMGUI is drawn over it), while IMGUI hit-tests the hidden HARDWARE pointer.
        // Fix: while a window is open the mod draws its own pointer (not the game's image) at Event.mousePosition - the very
        // position IMGUI uses for hover / click / text / scroll hit tests - as the last IMGUI call (top-most); the game's
        // software cursor image is hidden; Cursor.lockState is forced to None. On close: lockState / visibility restored, the
        // game's cursor image re-shown and moved to the pointer position (UICursorStandaloneInputModule.SetCursorPosition), the
        // EventSystem re-enabled (SyncInputBlock).
        static readonly string[] PointerMask =
        {
            "X           ", "XX          ", "X.X         ", "X..X        ", "X...X       ", "X....X      ", "X.....X     ",
            "X......X    ", "X.......X   ", "X........X  ", "X.........X ", "X......XXXXX", "X...X..X    ", "X..XX..X    ",
            "X.X  X..X   ", "XX   X..X   ", "X     X..X  ", "      X..X  ", "       XX   ",
        };
        Texture2D _pointer;
        bool _cursorOwned; bool _prevVisible; CursorLockMode _prevLock; GameObject _gameCursor; bool _gameCursorWasActive; Component _cursorModule;
        static Type _uiModuleT; static Func<object, object> _uiCursorField; static System.Reflection.MethodInfo _uiSetPos; static bool _uiResolved;

        Texture2D PointerTexture()
        {
            if (_pointer != null) return _pointer;
            int w = PointerMask[0].Length, h = PointerMask.Length;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var fill = Hex(0xF4EFE6); var edge = Hex(0x0B0B0C); var none = new Color(0, 0, 0, 0);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { char c = PointerMask[y][x]; t.SetPixel(x, h - 1 - y, c == 'X' ? edge : c == '.' ? fill : none); }
            t.Apply(); _textures.Add(t); _pointer = t; return t;
        }

        // Called every frame while a window is open (Update) and once on close.
        void SyncCursor()
        {
            if (_open && !_cursorOwned)
            {
                _cursorOwned = true; _prevVisible = Cursor.visible; _prevLock = Cursor.lockState;
                HideGameCursor();
            }
            if (_open)
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;   // pointer must move freely
                if (Cursor.visible) Cursor.visible = false;   // never a second (hardware) pointer next to the mod's
                return;
            }
            if (!_cursorOwned) return;
            _cursorOwned = false;
            Cursor.lockState = _prevLock; Cursor.visible = _prevVisible;
            RestoreGameCursor();
        }

        static void ResolveUiCursor()
        {
            if (_uiResolved) return;
            _uiResolved = true;
            _uiModuleT = AccessTools.TypeByName("Cooldhands.UICursorInputModule") ?? AccessTools.TypeByName("UICursorInputModule");
            var st = AccessTools.TypeByName("Cooldhands.UICursorStandaloneInputModule") ?? AccessTools.TypeByName("UICursorStandaloneInputModule");
            if (_uiModuleT != null) _uiCursorField = Fast.Getter<object>(_uiModuleT, "m_cursor");
            if (st != null) _uiSetPos = AccessTools.Method(st, "SetCursorPosition", new[] { typeof(Vector2) });
        }

        void HideGameCursor()
        {
            _gameCursor = null; _cursorModule = null;
            try
            {
                ResolveUiCursor();
                var es = CurrentEventSystem();
                if (es == null || _uiModuleT == null || _uiCursorField == null) return;
                _cursorModule = es.GetComponent(_uiModuleT);
                var cur = _cursorModule != null ? _uiCursorField(_cursorModule) as Component : null;
                if (cur == null) return;
                _gameCursor = cur.gameObject; _gameCursorWasActive = _gameCursor.activeSelf;
                if (_gameCursorWasActive) _gameCursor.SetActive(false);
            }
            catch (Exception ex) { _log.Warn("MENU game cursor not hidden: " + ex.Message); }
        }

        void RestoreGameCursor()
        {
            try
            {
                if (_gameCursor != null && Alive(_gameCursor) && _gameCursorWasActive) _gameCursor.SetActive(true);
                if (_cursorModule != null && Alive(_cursorModule) && _uiSetPos != null && _uiSetPos.DeclaringType.IsInstanceOfType(_cursorModule))
                    _uiSetPos.Invoke(_cursorModule, new object[] { (Vector2)Input.mousePosition });   // continue where the mod's pointer was
            }
            catch (Exception ex) { _log.Warn("MENU game cursor not restored: " + ex.Message); }
            _gameCursor = null; _cursorModule = null;
        }

        // Last IMGUI call of the frame (identity matrix, screen pixels): drawn exactly at the IMGUI hit-test position.
        void DrawPointer()
        {
            if (Event.current.type != EventType.Repaint) return;
            var m = Event.current.mousePosition;
            float s = Mathf.Max(1f, Mathf.Round(Screen.height / 1080f * 1.6f * 2f) / 2f);
            var old = GUI.color; GUI.color = Color.white;
            GUI.DrawTexture(new Rect(Mathf.Round(m.x), Mathf.Round(m.y), PointerMask[0].Length * s, PointerMask.Length * s), PointerTexture());
            GUI.color = old;
        }

        // ---------------------------------------------------------------- open / close / hotkeys
        void Hotkey(MenuPanel pressed)
        {
            var ctx = Context();
            if (pressed == MenuPanel.Developer && _devAllowed && ctx == GameContext.InWorld && _panel == MenuPanel.None)
            {   // W6A.3: read-only developer status in the world (no pointer / input / cursor change)
                _devStatus = !_devStatus; _log.Info("MENU developer status " + (_devStatus ? "shown" : "hidden") + " (in the world, read-only)"); return;
            }
            bool main = MenuRules.MenuOpens(ctx);
            var next = MenuRouting.Toggle(_panel, pressed, _devAllowed, GUIUtility.keyboardControl != 0, main);
            if (next == _panel)
            {
                double now = Time.realtimeSinceStartup;
                if (!main && now >= _nextIgnoredLog) { _nextIgnoredLog = now + 30; _log.Info("MENU " + (pressed == MenuPanel.Developer ? _settings.DevMenuKey : _settings.MenuKey) + " ignored outside the main menu (context " + ctx + "; multiplayer is prepared / joined in the main menu)"); }
                return;
            }
            if (next == MenuPanel.None) DismissPanel();
            else
            {
                if (_lc.WaitingForPrologue) _lc.ClearError();
                OpenPanel(next);
            }
        }

        void OpenPanel(MenuPanel p)
        {
            _menuHint = false;
            if (_panel == MenuPanel.Update && p != MenuPanel.Update && _updates != null) _updates.Dismiss();   // seen: the window does not open again by itself
            if (_panel == MenuPanel.WhatsNew && p != MenuPanel.WhatsNew) AcknowledgeNews();
            _panel = p; _hint = null; _notesScroll = 0; _openedAt = Time.realtimeSinceStartup; _blockTried = false;
            GUIUtility.keyboardControl = 0;
            if (!_assetsTried) FindGameAssets();
            _log.Info("MENU " + (p == MenuPanel.Developer ? "developer menu (" + _settings.DevMenuKey + ")" : p == MenuPanel.WhatsNew ? "What's New" : "multiplayer menu (" + _settings.MenuKey + ")") + " opened");
        }

        // Only a user dismissal cancels a pending join. Continue and scene changes use CloseMenu directly.
        void DismissPanel()
        {
            if (_hostCode == null && MenuRules.JoinLoadingScreen(_lc.State, Context(), _lc.ContinueIssued))
                StopSession("join cancelled by the player");
            CloseMenu("button");
            SyncLoading();
        }

        void CloseMenu(string why)
        {
            if (_lc.WaitingForPrologue) _lc.ClearError();
            if (_panel == MenuPanel.Update) { _menuHint = _menuSceneLoaded && !_legacy; if (_updates != null) _updates.Dismiss(); }
            if (_panel == MenuPanel.WhatsNew) _menuHint = _menuSceneLoaded && !_legacy;
            _panel = MenuPanel.None;
            GUIUtility.keyboardControl = 0;
            ReleaseInputBlock();
            SyncCursor();   // restore lockState / visibility / the game's cursor image
        }

        // The original main menu (uGUI) must not react to clicks through the window.
        void SyncInputBlock()
        {
            SyncCursor();
            bool want = _open && !(_loading != null && _loading.Shown);
            if (!want) { if (_blockedEs != null) ReleaseInputBlock(); return; }
            if (_blockedEs != null || _blockTried) return;
            _blockTried = true;   // one lookup per opening
            var es = CurrentEventSystem();
            if (es != null && es.enabled) { es.enabled = false; _blockedEs = es; }
        }

        void ReleaseInputBlock()
        {
            if (_blockedEs != null && Alive(_blockedEs)) _blockedEs.enabled = true;
            _blockedEs = null; _blockTried = false;
        }

        static Func<Behaviour> _esCurrent; static bool _esResolved;
        static Behaviour CurrentEventSystem()
        {
            if (!_esResolved)
            {
                _esResolved = true;
                var t = AccessTools.TypeByName("UnityEngine.EventSystems.EventSystem");
                var pi = t != null ? AccessTools.Property(t, "current") : null;
                var g = pi != null ? pi.GetGetMethod() : null;
                if (g != null) _esCurrent = () => g.Invoke(null, null) as Behaviour;
            }
            return _esCurrent != null ? _esCurrent() : null;
        }

        // The game's own main-menu font and click sound (MainMenu.currentProfileTxt : UI.Text, MainMenu.audioClick).
        void FindGameAssets()
        {
            _assetsTried = true;
            try
            {
                var mm = _menuType != null ? UnityEngine.Object.FindObjectOfType(_menuType) : null;   // once per process
                if (mm == null) { _assetsTried = false; return; }
                var txt = Fast.Getter<object>(_menuType, "currentProfileTxt");
                var t = txt != null ? txt(mm) : null;
                var fp = t != null ? t.GetType().GetProperty("font") : null;
                _gameFont = fp != null ? fp.GetValue(t, null) as Font : null;
                if (_gameFont != null) GameFont = _gameFont;   // W7.2: also the in-world name tag fallback
                var snd = Fast.Getter<object>(_menuType, "audioClick");
                _click = snd != null ? snd(mm) as AudioSource : null;
                _styles = null;   // rebuild with the font
                _log.Info("MENU look: game font " + (_gameFont != null ? "'" + _gameFont.name + "'" : "not found (Unity default)") + ", click sound " + (_click != null ? "original" : "none"));
            }
            catch (Exception ex) { _log.Warn("MENU game font / click sound not found: " + ex.Message); }
        }

        void Click() { if (_click != null && Alive(_click)) _click.Play(); }

        // ---------------------------------------------------------------- styles
        sealed class Styles
        {
            public GUIStyle Panel, Overline, Title, Body, Muted, Label, Field, Primary, Secondary, Close, Tab, TabOn, Code, Error, Info, Chip, ChipWarn, Footer,
                Choice, ChoiceOn, Discord, DiscordText, DiscordCard, DiscordTile, CardTitle, Lead, NoteText, Aside, Inset;
            public Texture2D Backdrop, Accent, Line, Dot, DotOk, DotWarn, Fade;
        }
        Styles _styles; readonly System.Collections.Generic.List<Texture2D> _textures = new System.Collections.Generic.List<Texture2D>();

        static readonly Color CPanel = Hex(0x18191B), CInset = Hex(0x0F1012), CBorder = Hex(0x2C2E33), CText = Hex(0xE9E4DB), CMuted = Hex(0x8E9198),
            CAmber = Hex(0xE0922F), CAmberHi = Hex(0xF0A646), CAmberLo = Hex(0xBF7A22), CDark = Hex(0x141414), CSec = Hex(0x25272B), CSecHi = Hex(0x30333A),
            CErrBg = Hex(0x2B1816), CErr = Hex(0xF0A398), CInfoBg = Hex(0x1F2125), COk = Hex(0x7FB37A),
            CEdge = Hex(0x3A3D44), CSoft = Hex(0xC4C1BA), CBlurple = Hex(0x5865F2), CBlurpleHi = Hex(0x6B77F5), CBlurpleLo = Hex(0x4752C4);   // 5865F2 = Discord's brand colour

        static Color Hex(int rgb, float a = 1f) { return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, a); }

        Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c); t.Apply(); _textures.Add(t); return t;
        }

        // Rounded box with a one-pixel edge, stretched from its corners (GUIStyle.border); drawn once per style.
        const int Corner = 5;
        Texture2D Round(Color fill, Color edge)
        {
            const int n = 2 * Corner + 4; var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                float dx = Mathf.Max(0, Mathf.Abs(x + 0.5f - n / 2f) - (n / 2f - Corner)), dy = Mathf.Max(0, Mathf.Abs(y + 0.5f - n / 2f) - (n / 2f - Corner));
                float d = Mathf.Max(Mathf.Sqrt(dx * dx + dy * dy) - Corner, Mathf.Max(Mathf.Abs(x + 0.5f - n / 2f), Mathf.Abs(y + 0.5f - n / 2f)) - n / 2f);
                var c = Color.Lerp(edge, fill, Mathf.Clamp01(-0.5f - d)); c.a *= Mathf.Clamp01(0.5f - d); t.SetPixel(x, y, c);
            }
            t.Apply(); _textures.Add(t); return t;
        }
        static GUIStyle Cornered(GUIStyle s) { s.border = new RectOffset(Corner + 1, Corner + 1, Corner + 1, Corner + 1); return s; }

        Texture2D FadeTo(Color c)
        {
            var t = new Texture2D(1, 16, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < 16; y++) t.SetPixel(0, y, new Color(c.r, c.g, c.b, 1f - y / 15f));
            t.Apply(); _textures.Add(t); return t;
        }

        GUIStyle Box(Color bg, Color fg, int size, FontStyle fs, TextAnchor a, int padH, int padV)
        {
            var s = new GUIStyle { fontSize = size, fontStyle = fs, alignment = a, wordWrap = true, richText = false, padding = new RectOffset(padH, padH, padV, padV) };
            if (_gameFont != null) s.font = _gameFont;
            s.normal.textColor = fg; if (bg.a > 0) s.normal.background = Tex(bg);
            return s;
        }

        GUIStyle Button(Color bg, Color hi, Color lo, Color fg, int size, Color edge = default(Color))
        {
            var s = Cornered(Box(Color.clear, fg, size, FontStyle.Bold, TextAnchor.MiddleCenter, 18, 10));
            s.wordWrap = false; if (bg.a > 0) s.normal.background = Round(bg, edge.a > 0 ? edge : bg);
            s.hover.background = Round(hi, edge.a > 0 ? edge : hi); s.hover.textColor = fg; s.active.background = Round(lo, edge.a > 0 ? edge : lo); s.active.textColor = fg;
            s.focused.background = s.normal.background; s.focused.textColor = fg;
            return s;
        }

        Styles BuildStyles()
        {
            var st = new Styles();
            st.Backdrop = Tex(new Color(0, 0, 0, 0.55f)); st.Accent = Tex(CAmber); st.Line = Tex(CBorder);
            st.Dot = Tex(CMuted); st.DotOk = Tex(COk); st.DotWarn = Tex(CAmber);
            st.Panel = Box(CPanel, CText, 15, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0);
            st.Overline = Box(Color.clear, CAmber, 12, FontStyle.Bold, TextAnchor.MiddleLeft, 0, 0);
            st.Title = Box(Color.clear, CText, 27, FontStyle.Bold, TextAnchor.MiddleLeft, 0, 0);
            st.Body = Box(Color.clear, CText, 15, FontStyle.Normal, TextAnchor.UpperLeft, 0, 2);
            st.Muted = Box(Color.clear, CMuted, 13, FontStyle.Normal, TextAnchor.UpperLeft, 0, 2);
            st.Label = Box(Color.clear, CMuted, 12, FontStyle.Bold, TextAnchor.MiddleLeft, 0, 0); st.Label.padding = new RectOffset(0, 0, 2, 6);
            st.Field = Cornered(Box(Color.clear, CText, 16, FontStyle.Normal, TextAnchor.MiddleLeft, 12, 10)); st.Field.normal.background = Round(CInset, CBorder);
            st.Field.wordWrap = false;
            st.Field.focused.background = Round(Hex(0x15161A), CAmberLo); st.Field.focused.textColor = CText; st.Field.hover.background = Round(Hex(0x131417), CEdge); st.Field.hover.textColor = CText;
            st.Primary = Button(CAmber, CAmberHi, CAmberLo, CDark, 16);
            st.Secondary = Button(CSec, CSecHi, CInset, CText, 14, CEdge);
            st.Close = Button(CPanel, CSec, CInset, CMuted, 13, CBorder); st.Close.padding = new RectOffset(8, 8, 0, 0);
            st.Tab = Box(Color.clear, CMuted, 15, FontStyle.Bold, TextAnchor.MiddleCenter, 8, 10); st.Tab.hover.textColor = CText;
            st.TabOn = Box(Color.clear, CText, 15, FontStyle.Bold, TextAnchor.MiddleCenter, 8, 10);
            st.Choice = Button(CInset, CSec, CInset, CMuted, 13, CBorder); st.Choice.padding = new RectOffset(12, 12, 4, 4);
            st.ChoiceOn = Button(Hex(0x2D2416), Hex(0x2D2416), Hex(0x2D2416), CText, 13, CAmberLo); st.ChoiceOn.padding = st.Choice.padding;
            st.Code = Cornered(Box(Color.clear, CAmber, 26, FontStyle.Bold, TextAnchor.MiddleCenter, 10, 10)); st.Code.normal.background = Round(CInset, CBorder); st.Code.wordWrap = false; st.Code.clipping = TextClipping.Clip;
            st.Code.focused.background = st.Code.hover.background = st.Code.normal.background; st.Code.focused.textColor = st.Code.hover.textColor = CAmber;
            st.Error = Cornered(Box(Color.clear, CErr, 14, FontStyle.Normal, TextAnchor.MiddleLeft, 14, 10)); st.Error.normal.background = Round(CErrBg, Hex(0x5A2E28));
            st.Info = Cornered(Box(Color.clear, CText, 14, FontStyle.Normal, TextAnchor.MiddleLeft, 14, 10)); st.Info.normal.background = Round(CInfoBg, CBorder);
            st.Chip = Cornered(Box(Color.clear, COk, 12, FontStyle.Bold, TextAnchor.MiddleLeft, 10, 5)); st.Chip.normal.background = Round(Hex(0x1E2A1E), Hex(0x35503A)); st.Chip.wordWrap = false;
            st.ChipWarn = Cornered(Box(Color.clear, CAmber, 12, FontStyle.Bold, TextAnchor.MiddleLeft, 10, 5)); st.ChipWarn.normal.background = Round(Hex(0x2D2416), Hex(0x5C4420)); st.ChipWarn.wordWrap = false;
            st.Footer = Box(Color.clear, CMuted, 12, FontStyle.Normal, TextAnchor.MiddleLeft, 0, 0);
            // Discord button / card and the What's New text
            st.Discord = Button(CBlurple, CBlurpleHi, CBlurpleLo, Color.white, 15);
            st.DiscordText = Box(Color.clear, Color.white, 15, FontStyle.Bold, TextAnchor.MiddleLeft, 0, 0); st.DiscordText.wordWrap = false;
            st.DiscordCard = Cornered(Box(Color.clear, CText, 15, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0)); st.DiscordCard.normal.background = Round(Hex(0x1D1F31), Hex(0x3B4287));
            st.DiscordTile = Cornered(Box(Color.clear, CText, 15, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0)); st.DiscordTile.normal.background = Round(CBlurple, CBlurple);
            st.Inset = Cornered(Box(Color.clear, CText, 15, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0)); st.Inset.normal.background = Round(CInset, CBorder); st.Fade = FadeTo(CInset);
            st.CardTitle = Box(Color.clear, CText, 18, FontStyle.Bold, TextAnchor.MiddleLeft, 0, 0);
            st.Lead = Box(Color.clear, CText, 17, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0); st.NoteText = Box(Color.clear, CSoft, 15, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0);
            st.Aside = Box(Color.clear, CMuted, 14, FontStyle.Normal, TextAnchor.UpperLeft, 0, 0); st.Lead.richText = st.NoteText.richText = st.Aside.richText = st.CardTitle.richText = true;
            return st;
        }

        // ---------------------------------------------------------------- drawing
        const float PanelW = 680, PanelH = 800, PanelTabsH = 640;   // W9.3.5: + invitation address section on the host panel; + Discord / What's New in the header
        internal const string CopiedText = "Join code copied. Share it privately with Player 2.";

        bool _menuHint;
        string _menuHintText;
        HostNotices _hostNotices;
        HostNotice _notice;
        float _noticeAt;
        const float NoticeSeconds = 5f;
        GUIStyle _noticeTitle, _noticeBody;
        readonly GUIContent _noticeContent = new GUIContent();

        void UpdateHostNotice(GameContext ctx, bool connected)
        {
            var next = _hostNotices.Next(ctx, _gateNow, connected);
            if (next != HostNotice.None) { _notice = next; _noticeAt = Time.realtimeSinceStartup; }
            if (ctx != GameContext.InWorld || Time.realtimeSinceStartup - _noticeAt >= NoticeSeconds
                || (_notice == HostNotice.Unlocked && (_gateNow != null || connected)))
                _notice = HostNotice.None;
        }

        // Repaint only: no controls, keyboard focus, input blocking or cursor changes.
        void DrawNotice()
        {
            bool hint = _menuHint && _menuSceneLoaded && !_worldSceneLoaded && !(_loading != null && _loading.Shown);
            if ((!hint && _notice == HostNotice.None) || LoadGate.Suspended || Event.current.type != EventType.Repaint) return;
            if (_noticeTitle == null)
            {
                _noticeTitle = Box(Color.clear, CText, 17, FontStyle.Bold, TextAnchor.MiddleLeft, 0, 0);
                _noticeBody = Box(Color.clear, CText, 14, FontStyle.Normal, TextAnchor.MiddleLeft, 0, 0);
            }
            if (_menuHintText == null) _menuHintText = "Press " + _settings.MenuKey + " to open the multiplayer menu";
            bool ready = _notice == HostNotice.Unlocked;
            string title = hint ? "StolenPlayer Multiplayer" : ready ? "Multiplayer unlocked" : "Multiplayer temporarily locked";
            string upd = hint ? UpdateHint : null; if (upd != null) title = upd;
            string body = hint ? _menuHintText : ready ? "Your friend can now join your session." : "Complete the prologue to allow your friend to join.";
            Color accent = ready ? COk : CAmberHi;
            float age = Time.realtimeSinceStartup - _noticeAt;
            float alpha = hint ? 1f : Mathf.Clamp01(Mathf.Min(age / 0.18f, (NoticeSeconds - age) / 0.4f));
            const float margin = 24, pad = 18;
            float width = hint ? 368 : 416;
            float scale = Mathf.Min(Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.5f), Screen.width / (width + margin * 2));
            if (scale <= 0) return;
            float left = Mathf.Round(Screen.width / scale - width - margin);
            float inner = width - 2 * pad;
            _noticeContent.text = body;
            float bodyH = Mathf.Max(20, _noticeBody.CalcHeight(_noticeContent, inner));
            var r = new Rect(left, margin, width, 54 + bodyH);
            var old = GUI.matrix; var color = GUI.color;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            GUI.color = new Color(CPanel.r, CPanel.g, CPanel.b, 0.94f * alpha);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = new Color(accent.r, accent.g, accent.b, alpha);
            GUI.DrawTexture(new Rect(left, margin, 3, r.height), Texture2D.whiteTexture);
            GUI.color = new Color(1, 1, 1, alpha);
            _noticeTitle.normal.textColor = accent;
            GUI.Label(new Rect(left + pad, margin + 13, inner, 23), title, _noticeTitle);
            GUI.Label(new Rect(left + pad, margin + 40, inner, bodyH), _noticeContent, _noticeBody);
            GUI.matrix = old; GUI.color = color;
        }

        public void OnGUI()
        {
            if (!_open) { DrawNotice(); if (_devStatus) DrawDevStatus(); return; }
            bool waiting = _lc.WaitingForPrologue; bool update = _panel == MenuPanel.Update && !waiting, news = _panel == MenuPanel.WhatsNew && !waiting;
            if (_panel == MenuPanel.Developer && !waiting) { DrawDeveloper(); DrawPointer(); return; }
            if (_styles == null) _styles = BuildStyles();
            var st = _styles;
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2.5f);
            scale = Mathf.Max(0.4f, Mathf.Min(scale, Screen.width / (PanelW + 24f), Screen.height / (PanelH + 24f)));   // W9.3.4: small / narrow windows keep the whole panel visible
            if (news) scale = Mathf.Max(0.4f, Mathf.Min(scale, Screen.width / (NewsW + 24f)));
            float vw = Screen.width / scale, vh = Screen.height / scale;
            var old = GUI.matrix; var oldColor = GUI.color;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float t = Mathf.Clamp01((Time.realtimeSinceStartup - _openedAt) / 0.14f);
            GUI.color = new Color(1, 1, 1, t);
            GUI.DrawTexture(new Rect(0, 0, vw, vh), st.Backdrop);
            float W = news ? NewsW : PanelW;
            float H = waiting ? 224 : update ? 500 : news ? NewsHeight(st) : _hostCode != null ? PanelH : PanelTabsH;
            var r = new Rect(Mathf.Round((vw - W) / 2f), Mathf.Round((vh - H) / 2f + (1f - t) * 8f), W, H);
            GUI.Box(r, GUIContent.none, st.Panel);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 3), st.Accent);
            DrawBorder(r, st.Line);
            if (news) DrawWhatsNew(st, r);
            else
            {
                GUILayout.BeginArea(new Rect(r.x + 32, r.y + 28, W - 64, H - 50));
                if (waiting) DrawPrologueWait(st);
                else if (update) DrawUpdate(st);
                else DrawPublic(st);
                GUILayout.EndArea();
            }
            GUI.matrix = old; GUI.color = oldColor;
            DrawPointer();
        }

        static void DrawBorder(Rect r, Texture2D line)
        {
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1, r.width, 1), line);
            GUI.DrawTexture(new Rect(r.x, r.y, 1, r.height), line);
            GUI.DrawTexture(new Rect(r.xMax - 1, r.y, 1, r.height), line);
        }

        void DrawPrologueWait(Styles st)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Waiting for the host", st.Title, GUILayout.Height(36)); GUILayout.FlexibleSpace(); HeaderDiscord(st);
            GUILayout.EndHorizontal();
            GUILayout.Space(12);
            GUILayout.Label(Lifecycle.PrologueJoinText, st.Body);
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Cancel", st.Secondary, GUILayout.Height(44))) { Click(); DismissPanel(); }
            GUILayout.Space(12);
            if (GUILayout.Button("Try again", st.Primary, GUILayout.Height(44)))
            {
                Click();
                _lc.ClearError();
                StartJoin(_joinKind == JoinKind.Any ? JoinKind.Public : _joinKind);
            }
            GUILayout.EndHorizontal();
        }

        void DrawPublic(Styles st)
        {
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.Label("STOLENPLAYER", st.Overline, GUILayout.Height(16));
            GUILayout.Label("Co-op Session", st.Title, GUILayout.Height(40));
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            HeaderDiscord(st);
            GUILayout.Space(8);
            if (GUILayout.Button("What's New", st.Secondary, GUILayout.Width(128), GUILayout.Height(36))) { Click(); ShowWhatsNew(); }
            GUILayout.Space(8);
            if (GUILayout.Button("Close", st.Close, GUILayout.Width(72), GUILayout.Height(36))) { Click(); DismissPanel(); }
            GUILayout.EndHorizontal();
            GUILayout.Space(18);

            var ctx = Context();
            if (_legacy) GUILayout.Label(MenuRules.LegacyText, st.Body);
            else if (_hostCode != null && (_lc.IsHostState || _lc.State == MpState.Connected)) DrawHostingPublic(st);
            else if (_lc.Busy() && !_lc.IsHostState) DrawClientPublic(st);
            else
            {
                DrawTabs(st);
                GUILayout.Space(18);
                if (_tab == 0) DrawHostTab(st, ctx); else DrawJoinTab(st, ctx);
            }
            string err = _lc.State == MpState.Error && _lc.Error != null ? _lc.Error : null;
            if (err != null || _hint != null)
            {
                GUILayout.Space(14);
                if (err != null) GUILayout.Label(err, st.Error);
                if (_hint != null && _hint != err) { if (err != null) GUILayout.Space(6); GUILayout.Label(_hint, _hint == CopiedText || _hint == InviteCopiedText || _hint == InvitePastedText ? st.Info : st.Error); }
            }
            GUILayout.FlexibleSpace();
            DrawUpdateLine(st);
            DrawFooter(st);
        }

        void HeaderDiscord(Styles st) { DiscordButton(st, GUILayoutUtility.GetRect(128, 36, GUILayout.Width(128), GUILayout.Height(36)), "Discord", 22); }

        void DrawTabs(Styles st)
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i < 2; i++)
            {
                bool on = _tab == i;
                if (GUILayout.Button(i == 0 ? "Host Game" : "Join Game", on ? st.TabOn : st.Tab, GUILayout.Height(40)) && !on) { Click(); _tab = i; _hint = null; GUIUtility.keyboardControl = 0; }
                var lr = GUILayoutUtility.GetLastRect();
                if (Event.current.type == EventType.Repaint) GUI.DrawTexture(new Rect(lr.x, lr.yMax - (on ? 2 : 1), lr.width, on ? 2 : 1), on ? st.Accent : st.Line);
            }
            GUILayout.EndHorizontal();
        }

        void DrawHostTab(Styles st, GameContext ctx)
        {
            var a = MenuRouting.PublicHost(ctx, _lc.State, _legacy, _lc.ClientModeSticky, TestActive);
            GUILayout.Label("You play as Player 1 using your own save. Prepare the session, then load your game. Player 2 can join once your world has loaded.", st.Body);
            GUILayout.Space(16);
            GUILayout.Label("UDP PORT", st.Label);
            GUILayout.BeginHorizontal();
            GUI.enabled = a.Enabled;
            _portText = Digits(GUILayout.TextField(_portText ?? "", 5, st.Field, GUILayout.Width(150), GUILayout.Height(42)));
            GUILayout.Space(8);
            if (GUILayout.Button("Default", st.Secondary, GUILayout.Height(42))) { Click(); _portText = NetConfig.DefaultPort.ToString(); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(16);
            if (GUILayout.Button("Prepare Session", st.Primary, GUILayout.Height(46))) { Click(); StartHost(false); }
            GUI.enabled = true;
            GUILayout.Space(10);
            if (!a.Enabled) GUILayout.Label(a.Reason, st.Info);
            else GUILayout.Label("For internet play, forward UDP port " + _portText + " to this PC on your router. Game traffic is unencrypted.", st.Muted);
        }

        void DrawJoinTab(Styles st, GameContext ctx)
        {
            var a = MenuRouting.PublicJoin(ctx, _lc.State, _legacy, _isolationAvailable, TestActive);
            if (!a.Enabled) { GUILayout.Label(a.Reason, st.Info); return; }
            GUILayout.Label("HOST ADDRESS", st.Label);
            _joinHost = GUILayout.TextField(_joinHost ?? "", 253, st.Field, GUILayout.Height(42));
            if (Endpoints.Classify(_joinHost) == AddressClass.Cloudflare) { GUILayout.Space(4); GUILayout.Label("This is a Cloudflare address (such as WARP). Ask the host for their PC's address.", st.Error); }
            GUILayout.Space(12);
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.Width(150));
            GUILayout.Label("PORT", st.Label);
            _joinPort = Digits(GUILayout.TextField(_joinPort ?? "", 5, st.Field, GUILayout.Height(42)));
            GUILayout.EndVertical();
            GUILayout.Space(12);
            GUILayout.BeginVertical();
            GUILayout.Label("JOIN CODE", st.Label);
            GUILayout.BeginHorizontal();
            _joinCode = GUILayout.TextField(_joinCode ?? "", 64, st.Field, GUILayout.Height(42));   // Strg+V works in the field as well
            GUILayout.Space(8);
            if (GUILayout.Button("Paste", st.Secondary, GUILayout.Width(100), GUILayout.Height(42))) { Click(); PasteCode(); }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            string codeHint = MenuRules.JoinCodeHint(_joinCode);   // W9.3.4: validation while typing (null = empty or valid)
            if (codeHint != null) { GUILayout.Space(6); GUILayout.Label(codeHint, st.Muted); }
            GUILayout.Space(16);
            GUI.enabled = codeHint == null && !string.IsNullOrEmpty(_joinCode);
            if (GUILayout.Button("Connect", st.Primary, GUILayout.Height(46))) { Click(); StartJoin(JoinKind.Public); }
            GUI.enabled = true;
            GUILayout.Space(10);
            GUILayout.Label("Select Paste to fill in the host address, port and join code. Use 127.0.0.1 on this PC, a LAN address on the same network or the host's public address over the internet. Your single-player saves stay separate.", st.Muted);
        }

        void DrawHostingPublic(Styles st)
        {
            var node = _runner.Node;
            bool p2 = node != null && node.IsConnected;
            string gate = _gateNow;
            string chip = p2 ? "PLAYER 2 CONNECTED" : gate == null ? "READY FOR PLAYER 2" : "WAITING: " + gate.ToUpperInvariant();
            GUILayout.BeginHorizontal();
            GUILayout.Label(chip, p2 || gate == null ? st.Chip : st.ChipWarn);
            if (_runner.TestCampaignActive) { GUILayout.Space(8); GUILayout.Label("TEST CAMPAIGN", st.ChipWarn); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(16);
            if (_devHosting) GUILayout.Label("Developer test session. Player 2 can join from the developer menu without a code.", st.Info);
            else
            {
                // W9.3.4: the full code in a read-only, selectable field whose font is fitted to the panel width (the 0.36.4
                // label at 32 pt was wider than the panel: clipped, and the Copy button was pushed outside the area).
                GUILayout.Label("JOIN CODE", st.Label);
                FitCode(st, _hostCode, PanelW - 64);
                GUILayout.TextField(_hostCode, st.Code, GUILayout.Height(58));   // edits are discarded: the code stays as generated
                GUILayout.Space(8);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Copy Invitation", st.Primary, GUILayout.Width(210), GUILayout.Height(40))) { Click(); CopyInvite(); }
                GUILayout.Space(10);
                if (GUILayout.Button("Code Only", st.Secondary, GUILayout.Width(120), GUILayout.Height(40))) { Click(); CopyCode(); }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.Space(12);
                DrawInviteAddress(st);
            }
            GUILayout.Space(10);
            GUILayout.Label("Listening on UDP " + _port + " (all adapters)   ·   Player 2: " + (p2 ? "connected" : "disconnected"), st.Body);
            GUILayout.Space(6);
            GUILayout.Label("This invitation is valid for this session only. Select Close, then load your save or start a new game. Returning to the main menu ends the session.", st.Muted);
            GUILayout.Space(14);
            if (GUILayout.Button("Stop Hosting", st.Secondary, GUILayout.Height(42))) { Click(); CancelHost("cancelled by the player in the main menu"); }
        }

        // W9.3.5: which address goes into the invitation. Candidates are this PC's real addresses (no VPN / VM adapters);
        // the field takes a manual entry (router public IPv4 or DNS name for internet play), stored on "Einladung kopieren".
        void DrawInviteAddress(Styles st)
        {
            GUILayout.Label("ADDRESS FOR PLAYER 2", st.Label);
            GUILayout.BeginHorizontal();
            int shown = 0;
            foreach (var c in _endpoints)
            {
                if (shown >= 3) break;
                if (shown++ > 0) GUILayout.Space(8);
                bool on = (_inviteText ?? "").Trim() == c.Address || (string.IsNullOrEmpty((_inviteText ?? "").Trim()) && InviteEndpoint.Address == c.Address);
                if (GUILayout.Button(c.Label + "\n" + c.Address, on ? st.ChoiceOn : st.Choice, GUILayout.Height(46)) && !on) { Click(); _inviteText = c.Address; GUIUtility.keyboardControl = 0; }
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            _inviteText = GUILayout.TextField(_inviteText ?? "", 253, st.Field, GUILayout.Height(36));
            var inv = InviteEndpoint; string typed = (_inviteText ?? "").Trim();
            string note = typed.Length > 0 && !NetConfig.ValidConnectAddress(typed) ? "Invalid address. Using " + inv.Address + "." : InviteScopeText(inv);
            GUILayout.Space(4);
            GUILayout.Label(note, Endpoints.Classify(inv.Address) == AddressClass.Cloudflare ? st.Error : st.Muted);
            if (_vpns.Count > 0) { GUILayout.Space(6); GUILayout.Label("VPN active (" + _vpns[0] + "). IP lookup sites may show the VPN address. Turn off the VPN for internet play.", st.Error); }
        }

        string InviteScopeText(EndpointCandidate inv)
        {
            switch (Endpoints.Classify(inv.Address))
            {
                case AddressClass.Loopback: return "Use this address only for a second game on this PC.";
                case AddressClass.Lan: return inv.Scope == EndpointScope.VirtualLan ? "Both players must be on the same virtual network." : "Use this address on the same LAN. For internet play, enter your router's public address.";
                case AddressClass.Cloudflare: return "Player 2 can't reach this PC through a Cloudflare VPN address.";
                case AddressClass.Cgnat: return "A 100.64.x address requires a shared virtual network (carrier-grade NAT).";
                default: return "For internet play, forward UDP port " + _port + " to this PC" + (FirstLan() != null ? " (" + FirstLan() + ")" : "") + ". Turn off your VPN. Game traffic is unencrypted.";
            }
        }

        string FirstLan() { foreach (var c in _endpoints) if (c.Scope == EndpointScope.Lan) return c.Address; return null; }

        void DrawClientPublic(Styles st)
        {
            GUILayout.Label("PLAYER 2", st.Label);
            GUILayout.Label(_lc.Status, st.Body);
            if (_runner.TestCampaignActive) { GUILayout.Space(6); GUILayout.Label("TEST CAMPAIGN", st.ChipWarn); }
            GUILayout.Space(16);
            if (GUILayout.Button(_lc.State == MpState.Connected ? "Disconnect" : "Cancel", st.Secondary, GUILayout.Height(42)))
            {
                Click();
                if (_lc.State == MpState.Connected) StopSession("disconnected by the player");
                else DismissPanel();
            }
            if (_lc.ClientModeSticky) { GUILayout.Space(10); GUILayout.Label("Restart the game before hosting or playing solo.", st.Muted); }
        }

        void DrawFooter(Styles st)
        {
            var lr = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) GUI.DrawTexture(new Rect(lr.x, lr.y, lr.width, 1), st.Line);
            GUILayout.Space(10);
            if (_footer == null) _footer = "v" + ProtocolInfo.ModVersion + " " + ReleaseVersion.Stage + "  ·  Protocol " + ProtocolInfo.ProtocolVersion + "  ·  Versions must match";
            GUILayout.BeginHorizontal();
            GUILayout.Label(_footer, st.Footer);
            GUILayout.FlexibleSpace();
            var s = _lc.State;
            var dot = s == MpState.Error ? st.DotWarn : s == MpState.Offline ? st.Dot : st.DotOk;
            var dr = GUILayoutUtility.GetRect(8, 8, GUILayout.Width(8), GUILayout.Height(16));
            if (Event.current.type == EventType.Repaint) GUI.DrawTexture(new Rect(dr.x, dr.y + 4, 8, 8), dot);
            GUILayout.Space(6);
            GUILayout.Label(_legacy ? LegacyStatus() : s == MpState.Offline ? "Offline" : _lc.Status, st.Footer);
            GUILayout.EndHorizontal();
        }

        string LegacyStatus()
        {
            var n = _runner.Node;
            return n == null ? "No network" : (n.Role == Role.Host ? "Host" : "Player 2") + " – " + n.State;
        }

        static string Digits(string s)
        {
            if (s == null) return "";
            for (int i = 0; i < s.Length; i++) if (s[i] < '0' || s[i] > '9') { var sb = new System.Text.StringBuilder(s.Length); foreach (char c in s) if (c >= '0' && c <= '9') sb.Append(c); return sb.ToString(); }
            return s;
        }

        // W9.3.4: largest font size (26 .. 12) at which the whole code fits; recomputed only when the code or the width changes.
        string _fitFor; float _fitWidth;
        void FitCode(Styles st, string code, float width)
        {
            if (code == _fitFor && width == _fitWidth) return;
            _fitFor = code; _fitWidth = width;
            var content = new GUIContent(code ?? "");
            for (int size = 26; size >= 12; size -= 2)
            {
                st.Code.fontSize = size;
                if (st.Code.CalcSize(content).x <= width) return;
            }
        }

        // Clipboard = Unity's GUIUtility.systemCopyBuffer (the OS clipboard on Windows standalone). The write is read back, so a
        // failed copy is reported instead of a false confirmation. The code itself is never logged.
        void CopyCode() { CopyText(_hostCode, "join code", CopiedText); }

        // W9.3.5: "TS2MP <address>:<port> <CODE>"; the chosen address is stored as the override (empty = LAN default again).
        void CopyInvite()
        {
            var inv = InviteEndpoint; string typed = (_inviteText ?? "").Trim();
            if (_settings.InviteAddress != null && (typed.Length == 0 || NetConfig.ValidConnectAddress(typed))) _settings.InviteAddress.Value = typed;
            CopyText(Invitation.Format(inv.Address, _port, _hostCode), "invitation (" + inv.Address + ":" + _port + ", " + inv.Scope + " / " + Endpoints.ClassName(Endpoints.Classify(inv.Address)) + ", code not logged)", InviteCopiedText);
        }

        void CopyText(string code, string what, string confirm)
        {
            string back = null;
            try { GUIUtility.systemCopyBuffer = code; back = GUIUtility.systemCopyBuffer; }
            catch (Exception ex) { _log.Warn("MENU copy of the " + what + " failed: " + ex.Message); }
            bool ok = back == code;
            _hint = ok ? confirm : "Copy failed. Select the code and press Ctrl+C.";
            _log.Info("MENU " + what + " copied to the clipboard: " + (ok ? "verified by read-back" : "NOT verified (read-back differs)"));
        }

        internal const string InviteCopiedText = "Invitation copied. Send it privately to Player 2.";
        internal const string InvitePastedText = "Invitation pasted. Check the address, port and join code.";

        void PasteCode()
        {
            string clip = null;
            try { clip = GUIUtility.systemCopyBuffer; } catch (Exception ex) { _log.Warn("MENU clipboard read failed: " + ex.Message); }
            string ih, ic; int ip;
            if (Invitation.TryParse(clip, out ih, out ip, out ic))
            {
                _joinHost = ih; _joinPort = ip.ToString(); _joinCode = JoinAuth.Format(ic); _hint = InvitePastedText; GUIUtility.keyboardControl = 0;
                _log.Info("MENU invitation pasted: " + ih + ":" + ip + " (" + Endpoints.ClassName(Endpoints.Classify(ih)) + ", code not logged)");
                return;
            }
            string n = JoinAuth.Normalize(MenuRules.ExtractCode(clip));
            if (n != null) { _joinCode = JoinAuth.Format(n); _hint = null; GUIUtility.keyboardControl = 0; }
            else _hint = "The clipboard doesn't contain a valid join code.";
        }

        void DisposeUi()
        {
            if (_updates != null) { _updates.Dispose(); _updates = null; }
            foreach (var t in _textures) if (t != null) UnityEngine.Object.Destroy(t);
            _textures.Clear(); _styles = null;
        }
    }
}
