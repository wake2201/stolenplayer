// W9.3.4 shared original notifications: the game's own side-info cards (Side_Info_Spawner.AddNew(title, body, sprite), found by
// its tag "SideInfoSpawner" exactly like Mission_UI_Object.Accept_Job IL_008f / BuyTip.BuyTipp IL_004b) with the original
// localisation keys (GleyLocalization.Manager.GetText: "new_task", "new_tip"). Presentation only: nothing here grants money,
// XP, points or rewards. Cards wait (bounded) while the world UI is not loaded; callers decide liveness (no replay on join).
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal static class OriginalNotify
    {
        sealed class Card { public string TitleKey, Body; public object Sprite; public string What; }
        static readonly Queue<Card> _queue = new Queue<Card>();
        static bool _init, _ok; static Type _spawnerT; static MethodInfo _addNew, _getText; static PropertyInfo _textText;
        static int _frame = -1; static long _shown;
        public const int MaxQueued = 8;
        internal static InstanceLog Log;

        static bool Init()
        {
            if (_init) return _ok;
            _init = true;
            try
            {
                _spawnerT = AccessTools.TypeByName("Side_Info_Spawner");
                var spriteT = typeof(Sprite);
                _addNew = _spawnerT != null ? AccessTools.Method(_spawnerT, "AddNew", new[] { typeof(string), typeof(string), spriteT }) : null;
                var loc = AccessTools.TypeByName("GleyLocalization.Manager");
                _getText = loc != null ? AccessTools.Method(loc, "GetText", new[] { typeof(string) }) : null;
                var textT = AccessTools.TypeByName("UnityEngine.UI.Text"); _textText = textT != null ? textT.GetProperty("text") : null;
                _ok = _addNew != null && _getText != null;
                if (!_ok && Log != null) Log.Warn("NOTIFY original side-info API not found: shared notifications are log-only");
            }
            catch (Exception ex) { _ok = false; if (Log != null) Log.Error("NOTIFY init failed", ex); }
            return _ok;
        }

        // The text of an original UnityEngine.UI.Text field value (BuyTip.tipTxt).
        internal static string TextOf(object uiText)
        {
            Init();
            try { return uiText as UnityEngine.Object != null && _textText != null ? _textText.GetValue(uiText, null) as string : null; } catch { return null; }
        }

        internal static string Localized(string key)
        {
            if (!Init() || string.IsNullOrEmpty(key)) return key;
            try { return _getText.Invoke(null, new object[] { key }) as string ?? key; } catch { return key; }
        }

        // One original side-info card. what = log label (never shown in game).
        internal static void SideInfo(string titleKey, string body, object sprite, string what)
        {
            if (!Init()) { if (Log != null) Log.Info("NOTIFY " + what + " (no original side-info API)"); return; }
            if (_queue.Count >= MaxQueued) { if (Log != null) Log.Warn("NOTIFY queue full: " + what + " dropped"); return; }
            _queue.Enqueue(new Card { TitleKey = titleKey, Body = body ?? "", Sprite = sprite, What = what });
            Pump();
        }

        // Called every frame by the shared systems; at most one pass per frame.
        internal static void Pump()
        {
            if (_queue.Count == 0 || Time.frameCount == _frame) return;
            _frame = Time.frameCount;
            GameObject go;
            try { go = GameObject.FindGameObjectWithTag("SideInfoSpawner"); } catch { go = null; }   // tag lookup: only while cards wait
            var spawner = go != null ? go.GetComponent(_spawnerT) : null;
            if (spawner == null) return;                                                            // world UI not loaded: kept
            while (_queue.Count > 0)
            {
                var c = _queue.Dequeue();
                try
                {
                    _addNew.Invoke(spawner, new object[] { Localized(c.TitleKey), c.Body, c.Sprite as Sprite });
                    _shown++;
                    if (Log != null) Log.Info("NOTIFY original side info '" + c.TitleKey + "': " + c.What);
                }
                catch (Exception ex) { if (Log != null) Log.Error("NOTIFY side info failed: " + c.What, ex); }
            }
        }

        internal static void Clear() { _queue.Clear(); }
        internal static long Shown { get { return _shown; } }
    }
}
