using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PlugHub.ShenzhenParameters
{
    // IFC user-defined properties select Revit parameters by name, even when Revit can
    // distinguish the definitions by GUID. Use one unambiguous source per property.
    internal sealed class ParameterTargets
    {
        private readonly ILookup<string, (string Name, string Type, Guid? Guid, bool Instance)> _definitions;
        private readonly HashSet<Guid> _occupied;
        private readonly Dictionary<(string Name, string Type, bool Conflict), string> _resolved =
            new Dictionary<(string, string, bool), string>();

        internal ParameterTargets(IEnumerable<(string Name, string Type, Guid? Guid, bool Instance)> definitions)
        {
            _definitions = definitions.ToLookup(field => field.Name, StringComparer.Ordinal);
            _occupied = new HashSet<Guid>(_definitions.SelectMany(group => group)
                .Where(field => field.Guid.HasValue).Select(field => field.Guid!.Value));
        }

        internal string Resolve(string name, string type, bool conflict = false)
        {
            var key = (name, type, conflict);
            if (_resolved.TryGetValue(key, out var target))
                return target;

            // Material references and curve lengths can shadow an identically named
            // shared field. Keep the original fields available for reading only.
            var original = _definitions[name].ToArray();
            bool useOriginal = !conflict && name != "材质" && name != "长度" &&
                (original.Length == 0 ? !_occupied.Contains(StableGuid(name)) :
                    original.Length == 1 && original[0].Instance && original[0].Type == type);

            for (int index = 1; ; index++)
            {
                string alias = "SJG76_" + name + (index == 1 ? "" : "_" + index);
                var candidates = _definitions[alias].ToArray();
                var guid = StableGuid(alias);
                if (candidates.Length == 1 && candidates[0].Instance && candidates[0].Type == type &&
                    candidates[0].Guid == guid)
                    return _resolved[key] = alias;
                if (candidates.Length == 0 && !_occupied.Contains(guid))
                    return _resolved[key] = useOriginal ? name : alias;
            }
        }

        internal static Guid StableGuid(string name)
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes("plughub.modules.shenzhen-parameters/" + name));
            return new Guid(hash.Take(16).ToArray());
        }
    }
}
