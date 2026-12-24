// 0.1.10: one hierarchy pass per scene instead of one search per census kind. The caller feeds every script component of every root in
// hierarchy order (GetComponentsInChildren order); Of(k) then lists the components of kind k exactly as "for each root:
// GetComponentsInChildren(kind k)" does: root by root, hierarchy order, component order, inactive objects and subclasses included.
// CensusProof decides per namespace whether that list may be used: only after it was compared, reference by reference and for every
// kind, with the old search on this PC in this session, and never again after a digest change. Pure (tests/V0110Tests.Census.cs).
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    public sealed class CensusPass
    {
        readonly Type[] _kinds; readonly List<object>[] _found;
        readonly Dictionary<Type, int[]> _of = new Dictionary<Type, int[]>();   // concrete script type -> kinds, ascending (kept: types never change)
        public int Seen { get; private set; }

        public CensusPass(Type[] kinds)
        {
            _kinds = kinds; _found = new List<object>[kinds.Length];
            for (int i = 0; i < kinds.Length; i++) _found[i] = new List<object>();
        }

        public void Clear() { foreach (var l in _found) l.Clear(); Seen = 0; }

        public void Add(object component)
        {
            if (component == null) return;   // missing script
            Seen++;
            var t = component.GetType(); int[] ks;
            if (!_of.TryGetValue(t, out ks))
            {
                var l = new List<int>(1);
                for (int k = 0; k < _kinds.Length; k++) if (_kinds[k] != null && _kinds[k].IsAssignableFrom(t)) l.Add(k);
                _of[t] = ks = l.ToArray();
            }
            for (int i = 0; i < ks.Length; i++) _found[ks[i]].Add(component);
        }

        public List<object> Of(int kind) { return _found[kind]; }

        // null = the same components in the same order for every kind.
        public string Difference(List<object>[] reference)
        {
            for (int k = 0; k < _kinds.Length; k++)
            {
                var a = reference[k]; var b = _found[k]; int n = a != null ? a.Count : 0;
                if (n != b.Count) return "kind " + k + ": " + n + " components, single pass " + b.Count;
                for (int i = 0; i < n; i++) if (!ReferenceEquals(a[i], b[i])) return "kind " + k + ": other component at " + i;
            }
            return null;
        }
    }

    public sealed class CensusProof
    {
        readonly Dictionary<int, bool> _ns = new Dictionary<int, bool>();   // true = proven, false = refused for this session
        public bool Unknown(int ns) { return !_ns.ContainsKey(ns); }
        public bool Proven(int ns) { bool p; return _ns.TryGetValue(ns, out p) && p; }
        public void Compared(int ns, bool identical) { bool p; if (!_ns.TryGetValue(ns, out p) || p) _ns[ns] = identical; }   // refused stays refused
        public void Refuse(int ns) { _ns[ns] = false; }
        public string Text { get { int y = 0; foreach (var v in _ns.Values) if (v) y++; return y + "/" + _ns.Count; } }
    }
}
