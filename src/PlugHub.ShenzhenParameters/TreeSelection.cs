using System;
using System.Collections.Generic;
using System.Linq;

namespace PlugHub.ShenzhenParameters
{
    internal sealed class TreeSelection<T> where T : class
    {
        private readonly HashSet<T> _nodes = new HashSet<T>();
        private T? _anchor;

        internal IReadOnlyCollection<T> Nodes => _nodes;
        internal bool Contains(T node) => _nodes.Contains(node);

        internal TItem[] Targets<TItem>(Func<T, IEnumerable<TItem>> descendants) =>
            _nodes.SelectMany(descendants).Distinct().ToArray();

        internal void Clear()
        {
            _nodes.Clear();
            _anchor = null;
        }

        internal void Remove(T node)
        {
            _nodes.Remove(node);
            if (_anchor == node)
                _anchor = null;
        }

        internal void Select(T target, bool extend, bool toggle, IEnumerable<T> visible)
        {
            if (extend)
            {
                var rows = visible.ToList();
                int anchor = _anchor == null ? -1 : rows.IndexOf(_anchor);
                int end = rows.IndexOf(target);
                if (anchor >= 0 && end >= 0)
                {
                    if (!toggle)
                        _nodes.Clear();
                    _nodes.UnionWith(rows.Skip(Math.Min(anchor, end)).Take(Math.Abs(end - anchor) + 1));
                    return;
                }
            }
            if (!toggle)
                _nodes.Clear();
            if (!toggle || !_nodes.Remove(target))
                _nodes.Add(target);
            _anchor = target;
        }
    }
}
