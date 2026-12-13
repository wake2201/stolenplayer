// W7.2 / W8 Part 7: name tag above the other player + a persistent minimap blip for the other player.
//   Name tag: [UI] ShowPlayerNames (default true), independent of Debug.ShowOverlay. Drawn by Plugin.OnGUI (Repaint only) with
//   the game's own UI font (GameManager.caughtTxt : UI.Text .font, else the F8 menu's main-menu font). Text "Spieler 1" /
//   "Spieler 2" (no wire change: names are not exchanged). Hidden when the avatar is hidden (other scene, seated in a car the
//   original shows, drone, loading), behind the camera, farther than MaxDistance, while the game is paused (timeScale 0:
//   pause menu / caught screen) and while the original HUD canvas is faded out (cutscenes, caught screen: MainCanvas alpha 0).
//   Minimap blip: [UI] ShowPlayerBlip (default true). An ORIGINAL bl_MiniMapItem on a standalone mod object following the
//   synced pose (W9.3.3: foot + vehicle). W10 (definitive repair, 0.36.6 log: 'garage icon (no NPC item loaded)', size-0 copies):
//   the sprite is ONLY the original resident arrow GameManager.newNPCicon (AI.Start IL_00f6..IL_010c), Size = 8 = the size
//   AI.Update gives a visible resident arrow (IL_275e..IL_2769; 0 = hidden, IL_2770..IL_277b), OffScreenSize = Size; layout
//   fields (never the icon / size / colour) from a resident's own item when one is loaded, else the last seen values, else the
//   item's constructor defaults. IconColor = slot colour (FixedUpdate re-applies it to the item's OWN Image: vertex colour, no
//   shared material). No newNPCicon -> no blip (logged; never another icon). The original OnEnable -> CreateIcon draws it
//   (CreateIcon IL_0016..IL_0171: Instantiate(IconPrefab), Image.sprite = Icon; IconControl sizeDelta = Size, rotation from Target).
//   Dropped after 1 s without a fresh pose (other scene, disconnect, death) and recreated with the next pose; the original
//   OnDisable / OnDestroy remove the icon. One object per scene; a new scene / minimap owner rebuilds it.
//   W10.1 (0.37.0 QA: arrow and car icon on top of each other): while the other player sits in a vehicle (snapshot
//   MoveFlags.InVehicle = driver is_in_vehicle or passenger seat) the arrow object is deactivated (original OnDisable removes
//   its icon), so only the car's own original minimap icon shows them; on exit it is activated again (original OnEnable ->
//   CreateIcon). A car change passes through on foot or stays seated; a scene change drops the object (recreated from the
//   next pose, hidden when seated).
// Cost: name tag = one WorldToScreenPoint per Repaint; blip = one transform write per frame while shown, one FindObjectsOfType(AI) when created; tag camera = GetAllCameras into a reused buffer.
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
        Type _itemT, _aiT; FieldInfo[] _itemFields; FieldInfo _itemTarget, _itemColor, _itemIcon, _itemSize, _itemOffSize, _itemCircle, _itemHoofd, _aiItem; Func<object, object> _gmNpcIcon;
        object[] _layout;   // W10: last seen layout values of a resident arrow (same order as _itemFields)
        GameObject _blipGo; UnityEngine.Object _blipScene; bool _noTemplateLogged; double _nextBlip;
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
                    if (Array.IndexOf(LayoutFields, f.Name) >= 0 && !f.IsInitOnly) list.Add(f);
                _itemFields = list.ToArray();
                _itemTarget = AccessTools.Field(_itemT, "Target"); _itemColor = AccessTools.Field(_itemT, "IconColor");
                _itemIcon = AccessTools.Field(_itemT, "Icon"); _itemSize = AccessTools.Field(_itemT, "Size"); _itemOffSize = AccessTools.Field(_itemT, "OffScreenSize");
                _itemCircle = AccessTools.Field(_itemT, "ShowCircleArea"); _itemHoofd = AccessTools.Field(_itemT, "isHoofdPunt");
                _aiT = AccessTools.TypeByName("AI"); _aiItem = _aiT != null ? AccessTools.Field(_aiT, "minimapItem") : null;
                _gmNpcIcon = gm != null ? Fast.Getter<object>(gm, "newNPCicon") : null;
                if (_itemIcon == null || _itemSize == null || _gmNpcIcon == null) { _log.Warn("LABELS original NPC arrow (GameManager.newNPCicon / bl_MiniMapItem.Icon / Size) not found: no minimap blip"); _itemT = null; }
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
            var av = _players.AvatarTransform;
            var cam = RenderCamera(av != null ? av.gameObject.layer : 0);   // W11.4: the camera that renders the teammate's body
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

        // W9.3.3: Camera.main is the player camera tagged MainCamera even while the drone camera renders the screen (name tag
        // projected from the wrong camera = floating tag). Camera.GetAllCameras into a reused buffer: no allocation per Repaint.
        // W11.4 (phase 7): 0.38.3 took the highest-depth on-screen camera of ANY kind - the 0.38.3 logs show the tag projected from
        // 'Exclamation Markers Camera', 'Lock Camera', 'Lockpick Modern', 'Panel Camera', 'Safe Camera', 'Window Camera' (minigame /
        // marker overlays). The gameplay camera now = enabled, active, on screen, perspective, full viewport and its culling mask
        // renders the teammate's layer (CameraPick.World); a full-screen opaque camera above it that does not render that layer
        // (a minigame view replacing the world) hides the tag (CameraPick.Covered).
        Camera[] _camBuf = new Camera[16];
        internal Camera RenderCamera(int avatarLayer)
        {
            if (Camera.allCamerasCount > _camBuf.Length) _camBuf = new Camera[Camera.allCamerasCount + 8];
            int n = Camera.GetAllCameras(_camBuf); Camera best = null;
            int bit = 1 << Mathf.Clamp(avatarLayer, 0, 31);
            for (int i = 0; i < n; i++)
            {
                var c = _camBuf[i];
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                var r = c.rect;
                if (!CameraPick.World(c.targetTexture != null, c.orthographic, c.cullingMask, bit, r.width, r.height)) continue;
                if (best == null || c.depth > best.depth) best = c;
            }
            if (best != null)
                for (int i = 0; i < n; i++)
                {
                    var c = _camBuf[i];
                    if (c == null || c == best || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                    var r = c.rect;
                    if (CameraPick.Covered(c.depth > best.depth, c.targetTexture != null, c.clearFlags == CameraClearFlags.Skybox || c.clearFlags == CameraClearFlags.SolidColor, c.cullingMask, bit, r.width, r.height)) { best = null; break; }
                }
            for (int i = 0; i < n; i++) _camBuf[i] = null;
            if (best != _lastCam) { _lastCam = best; _camSwitches++; _log.Info(best != null ? "LABELS name tag camera: '" + best.name + "' (depth " + best.depth + ")" : "LABELS name tag hidden: no gameplay camera renders the teammate (minigame / menu view)"); }
            return best;
        }
        Camera _lastCam; long _camSwitches;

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

        // W9.3.3 minimap: the ORIGINAL NPC arrow (bl_MiniMapItem of a resident / AI) instead of the car icon, on a standalone mod
        // object that follows the other player's synced pose on foot AND in a vehicle (the avatar is hidden while seated, so a
        // child of it vanished in cars). Colour by the network slot of the other player: P1 pink #EC4899, P2 red #FF4C4C
        // (fallback when the original item has no Color IconColor: its own colour, logged). One object; dropped when the pose is
        // stale (other scene, disconnect) or the scene changes; the original OnDisable / OnDestroy remove the icon.
        public static readonly Color P1Color = new Color(0xEC / 255f, 0x48 / 255f, 0x99 / 255f, 1f), P2Color = new Color(1f, 0x4C / 255f, 0x4C / 255f, 1f);
        public static Color SlotColor(byte slot) { return slot == 1 ? P1Color : P2Color; }
        double _poseLostAt = -1; string _templateName;

        public void Update()
        {
            if (!_blip || _itemT == null || _itemTarget == null) return;
            double now = Time.realtimeSinceStartup;
            Vector3 pos = Vector3.zero; float yaw = 0f; bool inVehicle = false;
            bool pose = _players != null && _players.TryGetRemotePose(out pos, out yaw, out inVehicle);
            if (_blipGo != null)
            {
                if (pose)
                {
                    _poseLostAt = -1;
                    // W10.1: seated (driver or passenger) -> only the car's own original minimap icon; the arrow comes back on exit
                    bool show = BlipRules.ShowArrow(true, inVehicle);
                    if (_blipGo.activeSelf != show) SetBlipShown(show);
                    if (show) _blipGo.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));   // per frame: one transform write
                    return;
                }
                if (_poseLostAt < 0) _poseLostAt = now;
                if (now - _poseLostAt > 1.0) DropBlip();
                return;
            }
            if (!pose || now < _nextBlip) return;
            _nextBlip = now + 1.0;
            var gm = _world.GameManagerObject;
            if (gm == null) return;
            if (!ReferenceEquals(gm, _blipScene)) { _blipScene = gm; _noTemplateLogged = false; }
            var arrow = _gmNpcIcon(gm) as Sprite;   // W10: the ONLY sprite a player marker may use
            if (arrow == null)
            {
                if (!_noTemplateLogged) { _noTemplateLogged = true; _log.Warn("LABELS GameManager.newNPCicon is not set in this scene: no blip for the other player here (never another icon)"); }
                return;
            }
            string layout = ReadLayout();
            var go = new GameObject("TS2MP_PlayerBlip");
            go.SetActive(false);
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
            var item = go.AddComponent(_itemT);
            if (_layout != null) for (int i = 0; i < _itemFields.Length; i++) { try { _itemFields[i].SetValue(item, _layout[i]); } catch { } }
            _itemTarget.SetValue(item, go.transform);
            _itemIcon.SetValue(item, arrow);
            _itemSize.SetValue(item, ArrowSize);
            if (_itemOffSize != null) _itemOffSize.SetValue(item, ArrowSize);
            if (_itemCircle != null) _itemCircle.SetValue(item, false);
            if (_itemHoofd != null) _itemHoofd.SetValue(item, false);
            string colour = "original colour (IconColor is not a Color)";
            if (_itemColor != null && _itemColor.FieldType == typeof(Color)) { _itemColor.SetValue(item, SlotColor(_remoteSlot)); colour = _remoteSlot == 1 ? "#EC4899" : "#FF4C4C"; }
            _blipGo = go; _poseLostAt = -1; _blips++;
            if (BlipRules.ShowArrow(true, inVehicle)) go.SetActive(true);   // original OnEnable -> CreateIcon + RegisterItem
            else { _hiddenInCar = true; _log.Info("LABELS minimap arrow for " + Label + " created hidden: the other player sits in a vehicle (the car's own icon shows them)"); }
            _templateName = arrow.name;
            _log.Info("LABELS minimap arrow for " + Label + ": original resident arrow sprite '" + arrow.name + "' (GameManager.newNPCicon), size " + ArrowSize + ", layout " + layout + ", colour " + colour + " (slot " + _remoteSlot + "), follows the synced pose on foot and in vehicles");
        }

        // Original visible resident arrow size (AI.Update IL_2764 ldc.r4 8 -> minimapItem.Size).
        public const float ArrowSize = 8f;
        // Layout-only fields copied from a resident's own item; never Icon / Size / colour / runtime state.
        internal static readonly string[] LayoutFields = { "OffSet", "OffScreen", "BorderOffScreen", "keepTextAlwaysFacingUp", "RenderDelay", "m_Effect", "isInteractable", "InfoItem", "DestroyWithObject" };

        // Layout of a loaded resident arrow (AI.minimapItem), remembered for scenes without residents.
        string ReadLayout()
        {
            if (_aiT == null || _aiItem == null) return _layout != null ? "remembered" : "item defaults";
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_aiT))
            {
                var src = _aiItem.GetValue(o);
                if (src == null || !(src is UnityEngine.Object) || !(UnityEngine.Object)src) continue;
                var vals = new object[_itemFields.Length];
                for (int i = 0; i < _itemFields.Length; i++) { try { vals[i] = _itemFields[i].GetValue(src); } catch { vals[i] = null; } }
                _layout = vals;
                return "of resident '" + ((Component)o).gameObject.name + "'";
            }
            return _layout != null ? "remembered" : "item defaults";
        }

        // Original bl_MiniMapItem: OnDisable removes the icon, OnEnable -> CreateIcon draws it again (one icon, never two).
        bool _hiddenInCar; long _carHides;
        void SetBlipShown(bool show)
        {
            _blipGo.SetActive(show);
            if (!show) { _hiddenInCar = true; _carHides++; _log.Info("LABELS minimap arrow for " + Label + " hidden: the other player got into a vehicle (only the car's own original icon is shown)"); }
            else { _hiddenInCar = false; _log.Info("LABELS minimap arrow for " + Label + " shown again: the other player is on foot"); }
        }

        void DropBlip()
        {
            if (_blipGo != null) UnityEngine.Object.Destroy(_blipGo);   // our own object only (original OnDestroy removes its icon)
            _blipGo = null; _poseLostAt = -1; _hiddenInCar = false;
        }

        public string Stats { get { return "LABELS_STATS tags " + _tagsDrawn + " camSwitches " + _camSwitches + " blips " + _blips + " carHides " + _carHides + (_blipGo != null ? (_hiddenInCar ? " (hidden: in a vehicle)" : " (shown)") : ""); } }

        public void Dispose() { DropBlip(); }
    }
}
