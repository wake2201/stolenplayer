// W7.2 / W8 Part 7: name tag above the other player + a persistent minimap blip for the other player.
//   Name tag: [UI] ShowPlayerNames (default true), independent of Debug.ShowOverlay. Drawn by Plugin.OnGUI (Repaint only) with
//   the game's own UI font (GameManager.caughtTxt : UI.Text .font, else the F8 menu's main-menu font). Text "Spieler 1" /
//   "Spieler 2" (no wire change: names are not exchanged). Hidden when the avatar is hidden (other scene, seated in a car the
//   original shows, drone, loading), behind the camera, farther than MaxDistance, while the game is paused (timeScale 0:
//   pause menu / caught screen) and while the original HUD canvas is faded out (cutscenes, caught screen: MainCanvas alpha 0).
//   Minimap blip: [UI] ShowPlayerBlip (default true). An ORIGINAL bl_MiniMapItem is added to a child of the remote avatar;
//   its serialized configuration (Icon, size, colour, render delay...) is copied from an original bl_MiniMapItem of the scene
//   (preferred: one on a player car), then IconColor is tinted. The original OnEnable -> CreateIcon / RegisterItem draws it
//   (verified IL: CreateIcon IL_0016..IL_0171; Target = own transform). Recreated when the avatar object is recreated (scene
//   change, reconnect); the original OnDisable / OnDestroy hide / remove the icon with the avatar. No template -> no blip,
//   logged once per scene.
// Cost: name tag = one WorldToScreenPoint per Repaint; blip = one check per second, one FindObjectsOfType per scene.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class PlayerLabels : IDisposable
    {
        public const float MaxDistance = 250f;
        readonly InstanceLog _log; readonly PlayerSync _players; readonly WorldSync _world; readonly bool _names, _blip; readonly byte _remoteSlot;
        Font _font; UnityEngine.Object _fontScene; GUIStyle _style, _shadow;
        Func<object, object> _gmCaughtTxt, _gmMainCanvas;
        Type _itemT; FieldInfo[] _itemFields; FieldInfo _itemTarget, _itemColor;
        Transform _blipFor; GameObject _blipGo; UnityEngine.Object _blipScene; bool _noTemplateLogged; double _nextBlip;
        long _blips, _tagsDrawn;

        public PlayerLabels(InstanceLog log, PlayerSync players, WorldSync world, bool host, bool names, bool blip)
        {
            _log = log; _players = players; _world = world; _names = names; _blip = blip; _remoteSlot = host ? (byte)2 : (byte)1;
            var gm = AccessTools.TypeByName("GameManager");
            _gmCaughtTxt = gm != null ? Fast.Getter<object>(gm, "caughtTxt") : null;
            _gmMainCanvas = gm != null ? Fast.Getter<object>(gm, "MainCanvas") : null;
            _itemT = AccessTools.TypeByName("bl_MiniMapItem");
            if (_itemT != null)
            {
                var list = new List<FieldInfo>();
                foreach (var f in _itemT.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    bool serialized = f.IsPublic ? !f.IsNotSerialized : f.GetCustomAttributes(typeof(SerializeField), true).Length > 0;
                    if (!serialized || f.IsInitOnly) continue;
                    // runtime state written by CreateIcon / the minimap: never copied (IL_0045 cacheItem, IL_006b RectRoot,
                    // IL_00a5 Graphic, IL_00aa GraphicRect, IL_0120 Target, IL_016d CircleAreaRect)
                    if (f.Name == "cacheItem" || f.Name == "RectRoot" || f.Name == "Graphic" || f.Name == "GraphicRect" || f.Name == "Target" || f.Name == "CircleAreaRect") continue;
                    list.Add(f);
                }
                _itemFields = list.ToArray();
                _itemTarget = AccessTools.Field(_itemT, "Target"); _itemColor = AccessTools.Field(_itemT, "IconColor");
            }
            _log.Info("LABELS name tag " + (_names ? "on" : "off (UI.ShowPlayerNames = false)") + ", minimap blip " + (!_blip ? "off (UI.ShowPlayerBlip = false)" : _itemT == null || _itemTarget == null ? "unavailable (bl_MiniMapItem not found)" : "on"));
        }

        public string Label { get { return _remoteSlot == 1 ? "Spieler 1" : "Spieler 2"; } }

        // Plugin.OnGUI (Repaint): screen rect centre + text, or false.
        public bool TryTag(out Vector2 screen, out GUIStyle style, out GUIStyle shadow)
        {
            screen = Vector2.zero; style = null; shadow = null;
            if (!_names || _players == null || Time.timeScale <= 0f) return false;
            Vector3 head;
            if (!_players.TryGetAvatarHead(out head)) return false;
            var cam = Camera.main;
            if (cam == null) return false;
            var sp = cam.WorldToScreenPoint(head);
            if (sp.z <= 0.3f || sp.z > MaxDistance) return false;
            var gm = _world.GameManagerObject;
            if (gm != null && _gmMainCanvas != null) { var cg = _gmMainCanvas(gm) as CanvasGroup; if (cg != null && cg.alpha < 0.5f) return false; }
            EnsureStyle(gm);
            screen = new Vector2(sp.x, Screen.height - sp.y);
            style = _style; shadow = _shadow; _tagsDrawn++;
            return true;
        }

        void EnsureStyle(UnityEngine.Object gm)
        {
            if (_style != null && ReferenceEquals(_fontScene, gm)) return;
            _fontScene = gm;
            Font f = null;
            try { var t = gm != null && _gmCaughtTxt != null ? _gmCaughtTxt(gm) : null; var p = t != null ? t.GetType().GetProperty("font") : null; f = p != null ? p.GetValue(t, null) as Font : null; } catch { }
            if (f == null) f = MultiplayerMenu.GameFont;
            if (_style != null && f == _font) return;
            _font = f;
            _style = new GUIStyle { fontSize = 16, alignment = TextAnchor.MiddleCenter, richText = false };
            if (f != null) _style.font = f;
            _style.normal.textColor = new Color(0.95f, 0.95f, 0.92f, 0.95f);
            _shadow = new GUIStyle(_style); _shadow.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
            _log.Info("LABELS name tag font " + (f != null ? "'" + f.name + "' (game)" : "Unity default (game font not found)"));
        }

        public void Update()
        {
            if (!_blip || _itemT == null || _itemTarget == null || Time.realtimeSinceStartup < _nextBlip) return;
            _nextBlip = Time.realtimeSinceStartup + 1.0;
            var avatar = _players != null ? _players.AvatarTransform : null;
            var gm = _world.GameManagerObject;
            if (avatar == null || gm == null) { DropBlip(); return; }
            if (!ReferenceEquals(gm, _blipScene)) { _blipScene = gm; _noTemplateLogged = false; }
            if (_blipGo != null && _blipFor == avatar) return;
            DropBlip();
            var template = FindTemplate();
            if (template == null)
            {
                if (!_noTemplateLogged) { _noTemplateLogged = true; _log.Info("LABELS no original minimap item in this scene to copy: no blip for the other player here"); }
                return;
            }
            var go = new GameObject("TS2MP_PlayerBlip");
            go.SetActive(false);
            go.transform.SetParent(avatar, false);
            var item = go.AddComponent(_itemT);
            foreach (var f in _itemFields) { try { f.SetValue(item, f.GetValue(template)); } catch { } }
            _itemTarget.SetValue(item, avatar);
            if (_itemColor != null && _itemColor.FieldType == typeof(Color)) _itemColor.SetValue(item, new Color(0.25f, 0.85f, 1f, 1f));
            go.SetActive(true);                     // original OnEnable -> CreateIcon + RegisterItem
            _blipGo = go; _blipFor = avatar; _blips++;
            _log.Info("LABELS minimap blip for " + Label + " created from the original item on '" + ((Component)template).gameObject.name + "'");
        }

        object FindTemplate()
        {
            object any = null;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_itemT))
            {
                var c = o as Component;
                if (c == null || c.gameObject.name.StartsWith("TS2MP_", StringComparison.Ordinal)) continue;
                var icon = AccessTools.Field(_itemT, "Icon"); if (icon == null || icon.GetValue(o) == null) continue;
                if (c.GetComponentInParent(AccessTools.TypeByName("CarController")) != null) return o;
                if (any == null) any = o;
            }
            return any;
        }

        void DropBlip()
        {
            if (_blipGo != null) UnityEngine.Object.Destroy(_blipGo);   // our own object only (original OnDestroy removes its icon)
            _blipGo = null; _blipFor = null;
        }

        public string Stats { get { return "LABELS_STATS tags " + _tagsDrawn + " blips " + _blips + (_blipGo != null ? " (shown)" : ""); } }

        public void Dispose() { DropBlip(); }
    }
}
