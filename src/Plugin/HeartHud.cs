// W9 (WP6) heart HUD: the local player's two hearts beside the ORIGINAL minimap (approved exception to AGENTS.md rule 4).
//   Anchored to bl_MiniMap.MiniMapUIRoot (its screen rectangle, any canvas mode) and shown only while that minimap is visible
//   (RootAlpha > 0, active) and the game is not paused / caught / loading -> hidden in menus, loading and death screens.
//   Two heart icons (filled / empty), the next death's bank percentage ("-5%" / "-10%"), a thin regeneration bar while a heart
//   is regenerating (UI.ShowRegenTime adds mm:ss). One instance (Plugin.OnGUI), Repaint only; textures built once, strings
//   cached per value change; minimap lookup once per scene (+1 s retry while missing). No allocations per frame otherwise.
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class HeartHud : IDisposable
    {
        readonly WorldSync _world; readonly bool _showTime;
        Type _mmT; Func<object, object> _mmRoot, _mmAlpha;
        Component _mm; RectTransform _root; CanvasGroup _alpha; Canvas _canvas; UnityEngine.Object _scene; double _nextFind;
        Texture2D _full, _empty, _bar; GUIStyle _style, _shadow; Font _font;
        LifeView _last; bool _haveLast; double _lastAt; string _pct = "", _time = ""; int _timeSec = -1;
        readonly Vector3[] _corners = new Vector3[4];
        static double Now { get { return Time.realtimeSinceStartup; } }

        public HeartHud(WorldSync world, bool showTime)
        {
            _world = world; _showTime = showTime;
            _mmT = AccessTools.TypeByName("bl_MiniMap");
            _mmRoot = Fast.Getter<object>(_mmT, "MiniMapUIRoot"); _mmAlpha = Fast.Getter<object>(_mmT, "RootAlpha");
        }

        bool FindMinimap()
        {
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _scene)) { _scene = gm; _mm = null; _root = null; _nextFind = 0; }
            if (_mm != null && _root != null) return true;
            if (_mmT == null || _mmRoot == null || gm == null || Now < _nextFind) return false;
            _nextFind = Now + 1.0;
            var o = UnityEngine.Object.FindObjectOfType(_mmT) as Component;
            if (o == null) return false;
            _mm = o; _root = _mmRoot(o) as RectTransform; _alpha = _mmAlpha != null ? _mmAlpha(o) as CanvasGroup : null;
            _canvas = _root != null ? _root.GetComponentInParent<Canvas>() : null;
            if (_canvas != null) _canvas = _canvas.rootCanvas;
            return _root != null;
        }

        void Build()
        {
            if (_full != null) return;
            _full = Heart(new Color(0.86f, 0.12f, 0.14f, 0.95f), true);
            _empty = Heart(new Color(1f, 1f, 1f, 0.55f), false);
            _bar = new Texture2D(1, 1, TextureFormat.RGBA32, false); _bar.SetPixel(0, 0, Color.white); _bar.Apply(); _bar.hideFlags = HideFlags.HideAndDontSave;
            if (_font == null) _font = MultiplayerMenu.GameFont;
            _style = new GUIStyle { fontSize = 14, alignment = TextAnchor.MiddleLeft, richText = false };
            if (_font != null) _style.font = _font;
            _style.normal.textColor = new Color(1f, 1f, 1f, 0.9f);
            _shadow = new GUIStyle(_style); _shadow.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
        }

        // 24x22 heart from the implicit curve (x^2 + y^2 - 1)^3 - x^2 y^3 <= 0; outline-only for the empty heart.
        static Texture2D Heart(Color c, bool filled)
        {
            const int W = 24, H = 22;
            var t = new Texture2D(W, H, TextureFormat.RGBA32, false); t.hideFlags = HideFlags.HideAndDontSave; t.wrapMode = TextureWrapMode.Clamp;
            var px = new Color[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    bool inside = In(x, y, W, H, 0f), inner = In(x, y, W, H, 0.22f);
                    bool on = filled ? inside : inside && !inner;
                    px[y * W + x] = on ? c : new Color(0, 0, 0, 0);
                }
            t.SetPixels(px); t.Apply();
            return t;
        }

        static bool In(int x, int y, int w, int h, float shrink)
        {
            float s = 1.32f + shrink * 1.6f;
            float fx = ((x + 0.5f) / w * 2f - 1f) * s, fy = ((y + 0.5f) / h * 2f - 1f) * s + 0.15f;
            float a = fx * fx + fy * fy - 1f;
            return a * a * a - fx * fx * fy * fy * fy <= 0f;
        }

        public void OnGUI(LifeSync life)
        {
            if (Event.current.type != EventType.Repaint || life == null) return;
            if (Time.timeScale <= 0f || DeathSync.LocalDown) return;
            LifeView v; if (!life.TryView(out v)) return;
            if (!FindMinimap() || !_root || !_root.gameObject.activeInHierarchy) return;
            if (_alpha != null && _alpha.alpha < 0.05f) return;
            Build();
            // minimap rectangle in GUI coordinates (top-left origin)
            _root.GetWorldCorners(_corners);
            Camera cam = _canvas != null && _canvas.renderMode != RenderMode.ScreenSpaceOverlay ? _canvas.worldCamera : null;
            Vector2 bl = RectTransformUtility.WorldToScreenPoint(cam, _corners[0]), tr = RectTransformUtility.WorldToScreenPoint(cam, _corners[2]);
            float left = Mathf.Min(bl.x, tr.x), right = Mathf.Max(bl.x, tr.x), top = Screen.height - Mathf.Max(bl.y, tr.y), bottom = Screen.height - Mathf.Min(bl.y, tr.y);
            if (right - left < 20f) return;
            // below the minimap when there is room, else above it
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f), hw = 24f * scale, hh = 22f * scale, gap = 4f * scale;
            float y = bottom + gap + hh + 10f * scale <= Screen.height ? bottom + gap : top - gap - hh - 8f * scale;
            float x = left;
            for (int i = 0; i < LifeRules.MaxHearts; i++)
            {
                GUI.DrawTexture(new Rect(x, y, hw, hh), HeartHudRules.Filled(v, i) ? _full : _empty);
                x += hw + gap;
            }
            // values
            if (!_haveLast || v.Rev != _last.Rev || v.RegenLeftMs != _last.RegenLeftMs || v.Pct != _last.Pct) { _last = v; _haveLast = true; _lastAt = Now; _pct = HeartHudRules.PctText(v); }
            _style.fontSize = Mathf.RoundToInt(14 * scale); _shadow.fontSize = _style.fontSize;
            var tr2 = new Rect(x + gap, y, 60f * scale, hh);
            GUI.Label(new Rect(tr2.x + 1, tr2.y + 1, tr2.width, tr2.height), _pct, _shadow); GUI.Label(tr2, _pct, _style);
            if (HeartHudRules.ShowProgress(v))
            {
                int left2 = v.RegenLeftMs - ((v.Flags & 2) != 0 ? (int)((Now - _lastAt) * 1000.0) : 0);
                if (left2 < 0) left2 = 0;
                float p = 1f - (float)left2 / LifeRules.RegenMs;
                float bw = LifeRules.MaxHearts * (hw + gap) - gap, by = y + hh + 3f * scale, bh = Mathf.Max(2f, 3f * scale);
                var old = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.45f); GUI.DrawTexture(new Rect(left, by, bw, bh), _bar);
                GUI.color = new Color(0.86f, 0.12f, 0.14f, (v.Flags & 2) != 0 ? 0.9f : 0.45f); GUI.DrawTexture(new Rect(left, by, bw * Mathf.Clamp01(p), bh), _bar);
                GUI.color = old;
                if (_showTime)
                {
                    int sec = (left2 + 999) / 1000;
                    if (sec != _timeSec) { _timeSec = sec; _time = HeartHudRules.Time(left2); }
                    var trt = new Rect(left + bw + gap, by - 7f * scale, 60f * scale, 16f * scale);
                    GUI.Label(new Rect(trt.x + 1, trt.y + 1, trt.width, trt.height), _time, _shadow); GUI.Label(trt, _time, _style);
                }
            }
        }

        public void Dispose()
        {
            if (_full != null) UnityEngine.Object.Destroy(_full);
            if (_empty != null) UnityEngine.Object.Destroy(_empty);
            if (_bar != null) UnityEngine.Object.Destroy(_bar);
            _full = _empty = _bar = null; _mm = null; _root = null;
        }
    }
}
