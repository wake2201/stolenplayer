// 0.1.8 jewelry and electronics processing (Jewelery_Minigame_Manager.Win_Minigame, ItemID.HackedElectronic).
// Original: one method changes both backpack counts (source -1, result +1); an aborted minigame keeps nothing. Player 2's backpack
// report is one complete snapshot, so both changes always reach the host together. Added here:
//   - time no longer stands still while a player works: the source can be gone at the end (arrest) -> no result without a source;
//   - Player 1's unsaved processing is remembered (LootProvenance): a result handed to Player 2 costs the source unit after a reload.
// Cost: only at the end of a minigame.
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class ProcessSync : IDisposable
    {
        static ProcessSync _inst; readonly InstanceLog _log; readonly bool _host; readonly Harmony _h; readonly bool _ok; long _done, _refused;
        static Func<object, object> _jewel, _final, _clean; static Func<object, int> _id, _amount; static Action<object> _end; static Type _itemT;
        public bool Ready { get { return _ok; } }

        public ProcessSync(SessionNode node, InstanceLog log)
        {
            _log = log; _host = node.Role == Role.Host; _h = new Harmony("ts2mp.process");
            var mg = AccessTools.TypeByName("Jewelery_Minigame_Manager"); var jw = AccessTools.TypeByName("Jewelery_Item"); _itemT = AccessTools.TypeByName("ItemID");
            if (mg == null || jw == null || _itemT == null) { _log.Warn("PROCESS original types not found (original rules)"); return; }
            _jewel = Fast.Getter<object>(mg, "assigned_jewelery_script"); _final = Fast.Getter<object>(jw, "final_item_script"); _clean = Fast.Getter<object>(_itemT, "unhacked_item_ID"); _id = Fast.Getter<int>(_itemT, "item_ID"); _amount = Fast.Getter<int>(_itemT, "item_amount"); _end = Fast.Call0(mg, "End_Minigame");
            var win = AccessTools.Method(mg, "Win_Minigame", Type.EmptyTypes); var hack = AccessTools.Method(_itemT, "HackedElectronic", Type.EmptyTypes);
            foreach (var o in new object[] { _jewel, _final, _clean, _id, _amount, _end, win, hack }) if (o == null) { _log.Warn("PROCESS original members not found (original rules)"); return; }
            _inst = this;
            _h.Patch(win, new HarmonyMethod(typeof(ProcessSync), "WinPre"), new HarmonyMethod(typeof(ProcessSync), "WinPost"));
            _h.Patch(hack, new HarmonyMethod(typeof(ProcessSync), "HackPre"), new HarmonyMethod(typeof(ProcessSync), "HackPost"));
            _ok = true;
        }
        public void Dispose() { if (_inst == this) _inst = null; _h.UnpatchSelf(); }

        static bool WinPre(object __instance)
        {
            var i = _inst; if (i == null) return true;
            var s = Source(__instance); if ((UnityEngine.Object)s == null || _amount(s) > 0) return true;
            i._refused++; i._log.Info("PROCESS jewelry item " + _id(s) + " is no longer in the backpack: no result"); _end(__instance); return false;
        }
        static void WinPost(object __instance, bool __runOriginal) { if (_inst != null && __runOriginal) { var j = _jewel(__instance); if ((UnityEngine.Object)j != null) _inst.Note(Source(__instance), _final(j)); } }
        static object Source(object mg) { var j = _jewel(mg) as Component; return j != null ? j.GetComponent(_itemT) : null; }
        static bool HackPre(object __instance)
        {
            var i = _inst; if (i == null || _amount(__instance) > 0) return true;
            i._refused++; i._log.Info("PROCESS electronic item " + _id(__instance) + " is no longer in the backpack: no result"); return false;
        }
        static void HackPost(object __instance, bool __runOriginal) { if (_inst != null && __runOriginal) _inst.Note(__instance, _clean(__instance)); }

        void Note(object from, object to)
        {
            if ((UnityEngine.Object)from == null || (UnityEngine.Object)to == null) return; _done++;
            _log.Info("PROCESS item " + _id(from) + " -> item " + _id(to) + " (own backpack)");
            if (_host && Player2Sync.Instance != null) Player2Sync.Instance.NoteP1Processed(_id(from), _id(to));
        }
        public string Stats { get { return "PROCESS done " + _done + " refused " + _refused; } }
    }
}
