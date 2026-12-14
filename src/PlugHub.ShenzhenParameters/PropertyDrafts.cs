using System.Collections.Generic;

namespace PlugHub.ShenzhenParameters
{
    internal sealed class PropertyDrafts
    {
        private readonly Dictionary<(string Major, int Item, string Name, string Unit), string> _values =
            new Dictionary<(string, int, string, string), string>();

        internal string? Get(string major, int item, string name, string unit) =>
            _values.TryGetValue((major, item, name, unit), out var value) ? value : null;

        internal void Set(string major, int item, string name, string unit, string? value)
        {
            var key = (major, item, name, unit);
            if (string.IsNullOrWhiteSpace(value))
                _values.Remove(key);
            else
                _values[key] = value!;
        }
    }
}
