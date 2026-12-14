using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PlugHub.ShenzhenParameters
{
    internal static class ParameterTargets
    {
        // Older builds created SJG76_<name> and SJG76_<name>_2, etc. A matching
        // namespace GUID distinguishes those fields from user-defined lookalikes.
        internal static string? LegacyName(string field, Guid? guid)
        {
            const string prefix = "SJG76_";
            if (!field.StartsWith(prefix, StringComparison.Ordinal) || guid != StableGuid(field))
                return null;
            string name = field.Substring(prefix.Length);
            int separator = name.LastIndexOf('_');
            if (separator > 0 && int.TryParse(name.Substring(separator + 1), NumberStyles.None,
                CultureInfo.InvariantCulture, out int index) && index >= 2)
                return name.Substring(0, separator);
            return name;
        }

        internal static Guid AvailableGuid(string name, Func<Guid, bool> occupied)
        {
            var guid = StableGuid(name);
            // A different definition can own the old GUID. The project binding
            // persists the new identity, so subsequent reads need no alternate name.
            return occupied(guid) ? Guid.NewGuid() : guid;
        }

        internal static Guid StableGuid(string name)
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes("plughub.modules.shenzhen-parameters/" + name));
            return new Guid(hash.Take(16).ToArray());
        }
    }
}
