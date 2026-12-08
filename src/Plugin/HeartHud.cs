// W9 (WP6) heart HUD: the local player's two hearts beside the ORIGINAL minimap (approved exception to AGENTS.md rule 4).
// W9.1 (WP1) redesign: drawn ABOVE the minimap's screen rectangle in IMGUI (a non-rotating overlay: never inside the
//   bl_MiniMap mask, never rotated with MiniMapUIRoot's euler angles, never attached to the moving map texture). The block is
//   left-aligned with the minimap and moves above the original wanted stars (Police_Manager.stars_parent) when they would
//   overlap; with no room above it sits left of the minimap top (HeartHudRules.Place). Shown only while that minimap is
//   visible (RootAlpha > 0, active) and the game is not paused / caught / loading.
//   Icons: two 2x-supersampled heart textures built once (muted red with a darker outline and soft vertical shading / dark
//   translucent with a grey outline), the next death's bank percentage in the game font at 12 px, a 3 px outlined regeneration bar (W9.2)
//   under the hearts. No numerical cooldown unless UI.ShowRegenTime. One instance (Plugin.OnGUI), Repaint only, no
//   per-frame allocations; minimap / stars lookup once per scene (+1 s retry while missing).
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class HeartHud : IDisposable
    {
        readonly WorldSync _world; readonly bool _showTime;
        Type _mmT, _pmT; Func<object, object> _mmRoot, _mmAlpha, _pmStars;
        Component _mm; RectTransform _root, _stars; CanvasGroup _alpha; Canvas _canvas, _starsCanvas; UnityEngine.Object _scene; double _nextFind, _nextStars;
        Texture2D _full, _empty, _bar; GUIStyle _style, _shadow; Font _font;
        LifeView _last; bool _haveLast; double _lastAt; string _pct = "", _time = ""; int _timeSec = -1;
        readonly Vector3[] _corners = new Vector3[4];
        static double Now { get { return Time.realtimeSinceStartup; } }

        static readonly Color FillTop = new Color(0.78f, 0.20f, 0.20f, 1f), FillBottom = new Color(0.55f, 0.10f, 0.12f, 1f), FillLine = new Color(0.25f, 0.04f, 0.05f, 1f);
        static readonly Color EmptyFill = new Color(0.08f, 0.08f, 0.09f, 0.55f), EmptyLine = new Color(0.62f, 0.62f, 0.64f, 0.85f);
        static readonly Color BarBack = new Color(0.16f, 0.16f, 0.17f, 0.70f), BarEdge = new Color(0f, 0f, 0f, 0.55f), BarFill = new Color(0.72f, 0.18f, 0.19f, 0.85f);

        public HeartHud(WorldSync world, bool showTime)
        {
            _world = world; _showTime = showTime;
            _mmT = AccessTools.TypeByName("bl_MiniMap");
            _mmRoot = Fast.Getter<object>(_mmT, "MiniMapUIRoot"); _mmAlpha = Fast.Getter<object>(_mmT, "RootAlpha");
            _pmT = AccessTools.TypeByName("Police_Manager");
            _pmStars = Fast.Getter<object>(_pmT, "stars_parent");
        }

        bool FindMinimap()
        {
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _scene)) { _scene = gm; _mm = null; _root = null; _stars = null; _nextFind = 0; _nextStars = 0; }
            if (_mm != null && _root != null) return true;
            if (_mmT == null || _mmRoot == null || gm == null || Now < _nextFind) return false;
            _nextFind = Now + 1.0;
            var o = UnityEngine.Object.FindObjectOfType(_mmT) as Component;
            if (o == null) return false;
            _mm = o; _root = _mmRoot(o) as RectTransform; _alpha = _mmAlpha != null ? _mmAlpha(o) as CanvasGroup : null;
            _canvas = RootCanvas(_root);
            return _root != null;
        }

        // the original wanted stars (Police_Manager.stars_parent): avoided by the layout while active
        void FindStars()
        {
            if (_stars != null || _pmT == null || _pmStars == null || Now < _nextStars) return;
            _nextStars = Now + 1.0;
            var pm = UnityEngine.Object.FindObjectOfType(_pmT);
            var go = pm != null ? _pmStars(pm) as GameObject : null;
            if (go == null) return;
            _stars = go.transform as RectTransform; _starsCanvas = RootCanvas(_stars);
        }

        static Canvas RootCanvas(Component c)
        {
            var cv = c != null ? c.GetComponentInParent<Canvas>() : null;
            return cv != null ? cv.rootCanvas : null;
        }

        void Build()
        {
            if (_full != null) return;
            _full = Heart(true); _empty = Heart(false);
            _bar = new Texture2D(1, 1, TextureFormat.RGBA32, false); _bar.SetPixel(0, 0, Color.white); _bar.Apply(); _bar.hideFlags = HideFlags.HideAndDontSave;
            if (_font == null) _font = MultiplayerMenu.GameFont;
            _style = new GUIStyle { fontSize = 12, alignment = TextAnchor.MiddleLeft, richText = false };
            if (_font != null) _style.font = _font;
            _style.normal.textColor = new Color(0.86f, 0.86f, 0.86f, 0.85f);
            _shadow = new GUIStyle(_style); _shadow.normal.textColor = new Color(0f, 0f, 0f, 0.6f);
        }

        // 40x36 heart from the implicit curve (x^2 + y^2 - 1)^3 - x^2 y^3 <= 0, 4x4 supersampled (smooth edges at any scale);
        // outline = the band between the shape and a shrunken copy. Filled: vertical red gradient; empty: dark translucent.
        const int TW = 40, TH = 36, SS = 4;
        static Texture2D Heart(bool filled)
        {
            var t = new Texture2D(TW, TH, TextureFormat.RGBA32, false); t.hideFlags = HideFlags.HideAndDontSave; t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear;
            var px = new Color[TW * TH];
            for (int y = 0; y < TH; y++)
                for (int x = 0; x < TW; x++)
                {
                    int cover = 0, inner = 0;
                    for (int sy = 0; sy < SS; sy++)
                        for (int sx = 0; sx < SS; sx++)
                        {
                            float fx = x + (sx + 0.5f) / SS, fy = y + (sy + 0.5f) / SS;
                            if (In(fx, fy, 0f)) { cover++; if (In(fx, fy, 0.16f)) inner++; }
                        }
                    if (cover == 0) { px[y * TW + x] = new Color(0, 0, 0, 0); continue; }
                    float a = (float)cover / (SS * SS), k = cover > 0 ? (float)inner / cover : 0f;
                    Color body, line;
                    if (filled) { float g = (float)y / (TH - 1); body = Color.Lerp(FillBottom, FillTop, g); line = FillLine; }   // texture y up: top lighter
                    else { body = EmptyFill; line = EmptyLine; }
                    var c = Color.Lerp(line, body, k);
                    c.a *= a;
                    px[y * TW + x] = c;
                }
            t.SetPixels(px); t.Apply();
            return t;
        }

        static bool In(float x, float y, float shrink)
        {
            float s = 1.30f + shrink * 1.6f;
            float fx = (x / TW * 2f - 1f) * s, fy = (y / TH * 2f - 1f) * s + 0.15f;
            float a = fx * fx + fy * fy - 1f;
            return a * a * a - fx * fx * fy * fy * fy <= 0f;
        }

        bool ScreenRect(RectTransform rt, Canvas canvas, out float left, out float top, out float right, out float bottom)
        {
            rt.GetWorldCorners(_corners);
            Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            left = float.MaxValue; right = float.MinValue; top = float.MaxValue; bottom = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, _corners[i]);
                float gy = Screen.height - p.y;
                if (p.x < left) left = p.x; if (p.x > right) right = p.x; if (gy < top) top = gy; if (gy > bottom) bottom = gy;
            }
            return right - left >= 4f;
        }

        public void OnGUI(LifeSync life)
        {
            if (Event.current.type != EventType.Repaint || life == null) return;
            if (Time.timeScale <= 0f || DeathSync.LocalDown) return;
            LifeView v; if (!life.TryView(out v)) return;
            if (!FindMinimap() || !_root || !_root.gameObject.activeInHierarchy) return;
            if (_alpha != null && _alpha.alpha < 0.05f) return;
            Build();
            float left, top, right, bottom;
            if (!ScreenRect(_root, _canvas, out left, out top, out right, out bottom) || right - left < 20f) return;
            FindStars();
            float sl = 0, st = 0, sr = 0, sb = 0;
            bool stars = _stars != null && _stars.gameObject.activeInHierarchy && ScreenRect(_stars, _starsCanvas, out sl, out st, out sr, out sb);

            if (!_haveLast || v.Rev != _last.Rev || v.RegenLeftMs != _last.RegenLeftMs || v.Pct != _last.Pct) { _last = v; _haveLast = true; _lastAt = Now; _pct = HeartHudRules.PctText(v); }
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            float hw = 22f * scale, hh = 20f * scale, gap = 4f * scale, barH = Mathf.Max(3f, Mathf.Round(3f * scale));   // W9.2: 3 px+ (2 px was hard to read)
            int fs = Mathf.RoundToInt(12 * scale);
            if (_style.fontSize != fs) { _style.fontSize = fs; _shadow.fontSize = fs; }
            float heartsW = LifeRules.MaxHearts * (hw + gap) - gap, textW = 36f * scale;
            float blockW = heartsW + gap + textW, blockH = hh + 3f * scale + barH;
            float x, y;
            HeartHudRules.Place(left, top, right, stars, sl, st, sr, sb, blockW, blockH, gap * 2f, out x, out y);

            float hx = x;
            for (int i = 0; i < LifeRules.MaxHearts; i++)
            {
                GUI.DrawTexture(new Rect(hx, y, hw, hh), HeartHudRules.Filled(v, i) ? _full : _empty);
                hx += hw + gap;
            }
            var tr = new Rect(x + heartsW + gap, y, textW, hh);
            GUI.Label(new Rect(tr.x + 1, tr.y + 1, tr.width, tr.height), _pct, _shadow); GUI.Label(tr, _pct, _style);
            if (HeartHudRules.ShowProgress(v))
            {
                int left2 = v.RegenLeftMs - ((v.Flags & 2) != 0 ? (int)((Now - _lastAt) * 1000.0) : 0);
                if (left2 < 0) left2 = 0;
                float p = 1f - (float)left2 / LifeRules.RegenMs;
                float by = y + hh + 3f * scale;
                var old = GUI.color;
                GUI.color = BarEdge; GUI.DrawTexture(new Rect(x - 1f, by - 1f, heartsW + 2f, barH + 2f), _bar);   // 1 px dark edge: readable on bright ground
                GUI.color = BarBack; GUI.DrawTexture(new Rect(x, by, heartsW, barH), _bar);
                GUI.color = new Color(BarFill.r, BarFill.g, BarFill.b, (v.Flags & 2) != 0 ? BarFill.a : BarFill.a * 0.5f); GUI.DrawTexture(new Rect(x, by, heartsW * Mathf.Clamp01(p), barH), _bar);
                GUI.color = old;
                if (_showTime)
                {
                    int sec = (left2 + 999) / 1000;
                    if (sec != _timeSec) { _timeSec = sec; _time = HeartHudRules.Time(left2); }
                    var trt = new Rect(x + heartsW + gap, by - 6f * scale, textW + 10f * scale, 14f * scale);
                    GUI.Label(new Rect(trt.x + 1, trt.y + 1, trt.width, trt.height), _time, _shadow); GUI.Label(trt, _time, _style);
                }
            }
        }

        public void Dispose()
        {
            if (_full != null) UnityEngine.Object.Destroy(_full);
            if (_empty != null) UnityEngine.Object.Destroy(_empty);
            if (_bar != null) UnityEngine.Object.Destroy(_bar);
            _full = _empty = _bar = null; _mm = null; _root = null; _stars = null;
        }
    }
}
