// 0.1.8 no pause in multiplayer menus (rule: src/Shared/MenuGate.cs). Harmony transpilers, installed for the session only:
//   Writers: the timeScale stores of the original menu open / close methods go through the gate. Nothing writes timeScale per frame.
//   Readers: the original already refuses gameplay input with "Time.timeScale > 0" checks; those reads see 0 while a menu is open.
//   Inputs without such a check (walking and jumping, car controls) read neutral; gravity, the car's physics and the engine go on.
// Not touched: GameManager loading / caught / checkpoint stores, PassTime, JailSync, PlayerTimeEffector, NPC / police / weather readers.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.Audio;

namespace TS2MP.Plugin
{
    internal sealed class MenuPause : IDisposable
    {
        static readonly MenuGate Gate = new MenuGate();
        // Local menu open (session) or the game really paused: no gameplay input from this player.
        internal static bool Blocked { get { return Gate.Open || Time.timeScale <= 0f; } }
        internal static bool Active { get { return Gate.Live; } }

        readonly InstanceLog _log; readonly WorldSync _world; Harmony _h; static int _sites; static bool _travelSite;
        object _gm; bool _muted; static object _associate;
        readonly Func<object, object> _gmPs, _pauseObj, _townObj, _inv, _vehicle; readonly Func<object, object> _mixer; readonly Func<object, bool> _selling; readonly Action<object, bool> _setSelling;
        readonly Action<object> _closeInv, _closeTut, _closeAssoc; readonly Action<object, bool> _closeTown;
        public bool Ready { get { return _h != null; } }

        public MenuPause(InstanceLog log, WorldSync world)
        {
            _log = log; _world = world;
            var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var inv = AccessTools.TypeByName("Inventory");
            _gmPs = Fast.Getter<object>(gm, "PS"); _pauseObj = Fast.Getter<object>(ps, "PauseMenuObj"); _townObj = Fast.Getter<object>(ps, "TownSelection"); _inv = Fast.Getter<object>(ps, "invScript");
            _vehicle = Fast.Getter<object>(ps, "current_vehicle"); _mixer = Fast.Getter<object>(inv, "mixerMain"); _selling = Fast.Getter<bool>(inv, "sellingItems"); _setSelling = Fast.Setter<bool>(inv, "sellingItems");
            _closeInv = Fast.Call0(ps, "DisableInventory"); _closeTut = Fast.Call0(ps, "DisableTutorial"); _closeTown = Fast.Call<bool>(ps, "DisableTownSelection"); _closeAssoc = Fast.Call0(AccessTools.TypeByName("CodenameAI"), "DisableUI");
            if (_gmPs == null || _pauseObj == null || _townObj == null || _inv == null || _vehicle == null || _mixer == null || _selling == null || _setSelling == null || _closeInv == null || _closeTut == null || _closeTown == null || _closeAssoc == null)
            { _log.Error("MENU API incomplete: menus keep pausing this PC like the original"); return; }
            var h = new Harmony("com.ts2mp.multiplayer.menupause");
            try
            {
                foreach (var n in MenuGate.Writers) Patch(h, n, "WriteTranspiler", true);
                foreach (var n in MenuGate.Readers) Patch(h, n, "ReadTranspiler", true);
                int moves = 0;
                foreach (var m in AccessTools.GetDeclaredMethods(AccessTools.TypeByName("PlayerMotorBehavior"))) if (!m.IsAbstract && !m.IsGenericMethod && m.GetMethodBody() != null) moves += Patch(h, m, "InputTranspiler", false);
                Need(moves, "PlayerMotorBehavior input");
                Need(Patch(h, Find("EVP.VehicleStandardInput.FixedUpdate"), "InputTranspiler", false), "car controls");
                Need(Patch(h, Find("EVP.VehicleStandardInput.Update"), "InputTranspiler", false), "car reset key");
                Need(Patch(h, Find("CarController.Update"), "AxisTranspiler", false), "steering wheel view");
                h.Patch(Find("CodenameAI.EnableUI"), new HarmonyMethod(AccessTools.Method(typeof(MenuPause), "AssociatePrefix")));
                h.Patch(AccessTools.Method(gm, "GotCaught", new[] { typeof(int) }), new HarmonyMethod(AccessTools.Method(typeof(MenuPause), "CaughtPrefix")) { priority = Priority.First });
            }
            catch (Exception ex) { h.UnpatchSelf(); _log.Error("MENU hooks failed: menus keep pausing this PC like the original", ex); return; }
            _h = h; _inst = this; Gate.Begin();
            _log.Info("MENU personal menus do not pause this session (" + MenuGate.Writers.Length + " menu methods, " + MenuGate.Readers.Length + " input readers)");
        }
        static MenuPause _inst;

        static MethodBase Find(string path)
        {
            int d = path.LastIndexOf('.'); var t = AccessTools.TypeByName(path.Substring(0, d)); string name = path.Substring(d + 1);
            if (t == null) return null;
            if (name != "ShowTownSelection") return AccessTools.Method(t, name);
            foreach (var n in t.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)) if (n.Name.StartsWith("<ShowTownSelection>")) return AccessTools.Method(n, "MoveNext");
            return null;
        }
        static void Need(int sites, string what) { if (sites == 0) throw new Exception(what + ": no site"); }
        static void Patch(Harmony h, string path, string transpiler, bool need) { int n = Patch(h, Find(path), transpiler, path.EndsWith("ShowTownSelection")); if (need) Need(n, path); }
        static int Patch(Harmony h, MethodBase m, string transpiler, bool travel)
        {
            if (m == null) return 0;
            _sites = 0; _travelSite = travel;
            h.Patch(m, transpiler: new HarmonyMethod(AccessTools.Method(typeof(MenuPause), transpiler)));
            return _sites;
        }

        // ---- transpilers ----
        static readonly MethodInfo SetScale = AccessTools.PropertySetter(typeof(Time), "timeScale"), GetScale = AccessTools.PropertyGetter(typeof(Time), "timeScale");
        static CodeInstruction To(string name) { _sites++; return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MenuPause), name)); }
        static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code, MethodInfo from, string to)
        {
            foreach (var ci in code)
            {
                if (!from.Equals(ci.operand as MethodInfo)) { yield return ci; continue; }
                var n = To(to); n.labels.AddRange(ci.labels); n.blocks.AddRange(ci.blocks); yield return n;
            }
        }
        static IEnumerable<CodeInstruction> WriteTranspiler(IEnumerable<CodeInstruction> code) { return new List<CodeInstruction>(Swap(code, SetScale, _travelSite ? "StoreTravel" : "Store")); }
        static IEnumerable<CodeInstruction> ReadTranspiler(IEnumerable<CodeInstruction> code) { return new List<CodeInstruction>(Swap(code, GetScale, "InputScale")); }
        static IEnumerable<CodeInstruction> InputTranspiler(IEnumerable<CodeInstruction> code) { return Filter(code, true); }
        static IEnumerable<CodeInstruction> AxisTranspiler(IEnumerable<CodeInstruction> code) { return Filter(code, false); }
        static List<CodeInstruction> Filter(IEnumerable<CodeInstruction> code, bool buttons)
        {
            var l = new List<CodeInstruction>(); string arg = null;
            foreach (var ci in code)
            {
                l.Add(ci);
                if (ci.opcode == OpCodes.Ldstr) arg = ci.operand as string;
                var m = ci.operand as MethodInfo;
                if (m == null || m.DeclaringType == null || (m.DeclaringType.FullName != "Rewired.Player" && m.DeclaringType != typeof(Input))) continue;
                if (m.ReturnType == typeof(float) && m.Name.StartsWith("GetAxis")) l.Add(To(arg == "handbrake_axis" ? "Handbrake" : "Axis"));
                else if (buttons && m.ReturnType == typeof(bool) && (m.Name.StartsWith("GetButton") || m.Name.StartsWith("GetKey"))) l.Add(To("Button"));
            }
            return l;
        }

        // ---- called from the original methods ----
        static void Store(float v) { if (Gate.Store(v, false)) Time.timeScale = v; }
        static void StoreTravel(float v) { if (Gate.Store(v, true)) Time.timeScale = v; }
        static float InputScale() { return Gate.InputScale(Time.timeScale); }
        static float Axis(float v) { return Gate.Open ? 0f : v; }
        static bool Button(bool v) { return v && !Gate.Open; }
        static float Handbrake(float v) { return !Gate.Open ? v : Gate.Travel ? 1f : 0f; }

        static void AssociatePrefix(object __instance) { _associate = __instance; }
        // An arrest / a death can now happen inside a menu: close it with its own original method first, then the original goes on.
        static void CaughtPrefix() { var i = _inst; if (i != null && Gate.Open) i.CloseMenu("caught"); }

        internal static void CloseOpen(string why) { var i = _inst; if (i != null && Gate.Open) i.CloseMenu(why); }

        void CloseMenu(string why)
        {
            try
            {
                var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null;
                if (ps != null)
                {
                    var town = _townObj(ps) as GameObject; var pause = _pauseObj(ps) as GameObject; var assoc = _associate as UnityEngine.Object;
                    if (town != null && town.activeInHierarchy) _closeTown(ps, _vehicle(ps) as UnityEngine.Object != null);
                    else if (pause != null && pause.activeInHierarchy) { var inv = _inv(ps); if (_selling(inv)) _setSelling(inv, false); _closeInv(ps); }
                    else if (assoc != null) _closeAssoc(assoc);
                    else _closeTut(ps);
                }
                _log.Info("MENU closed (" + why + ")");
            }
            catch (Exception ex) { _log.Error("MENU close failed", ex); }
            _associate = null; Gate.Close();
        }

        // Once per scene: a menu that was open when the scene ended belongs to the old scene; its world-sound mute does not.
        public void Update()
        {
            var gm = _world.GameManagerObject;
            if (ReferenceEquals(gm, _gm)) return;
            if (Gate.Open) { _muted = true; _associate = null; Gate.Close(); }
            _gm = gm;
            if (gm == null || !_muted) return;
            var ps = _gmPs(gm); var inv = ps != null ? _inv(ps) : null; var mixer = inv != null ? _mixer(inv) as AudioMixer : null;
            if (mixer != null) mixer.SetFloat("VolumePause", 0f);
            _muted = false;
        }

        public string Stats { get { return "MENU_STATS opened " + Gate.Opened + " closed " + Gate.Closed + (Gate.Open ? " (open)" : ""); } }

        public void Dispose()
        {
            if (_h == null) return;
            _h.UnpatchSelf(); _h = null; if (ReferenceEquals(_inst, this)) _inst = null;
            if (Gate.End()) Time.timeScale = 0f;   // the session ended with a menu open: single player pauses again until it is closed
        }
    }
}
