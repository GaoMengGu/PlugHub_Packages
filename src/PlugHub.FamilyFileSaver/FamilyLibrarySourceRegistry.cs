using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PlugHub.FamilyFileSaver
{
    public sealed class FamilyLibrarySourceRegistry
    {
        private readonly string _storagePath;
        private readonly List<FamilyLibrarySource> _sources;

        public FamilyLibrarySourceRegistry(string storagePath)
        {
            if (string.IsNullOrWhiteSpace(storagePath))
            {
                throw new ArgumentException("来源登记文件路径不能为空。", nameof(storagePath));
            }

            _storagePath = Path.GetFullPath(storagePath);
            _sources = Load(_storagePath);
        }

        public IReadOnlyList<FamilyLibrarySource> Sources => _sources.AsReadOnly();

        public FamilyLibrarySource Register(
            string displayName,
            string rootPath,
            FamilyLibrarySourceType? sourceType = null)
        {
            string normalizedPath = FamilyLibraryPath.Normalize(rootPath);
            if (_sources.Any(source => FamilyLibraryPath.Equals(source.RootPath, normalizedPath)))
            {
                throw new InvalidOperationException("该族库来源路径已登记：" + normalizedPath);
            }

            var source = new FamilyLibrarySource
            {
                Id = Guid.NewGuid(),
                DisplayName = string.IsNullOrWhiteSpace(displayName)
                    ? Path.GetFileName(normalizedPath.TrimEnd('\\', '/'))
                    : displayName.Trim(),
                RootPath = normalizedPath,
                SourceType = sourceType ?? (FamilyLibraryPath.IsNetworkPath(normalizedPath)
                    ? FamilyLibrarySourceType.NetworkFolder
                    : FamilyLibrarySourceType.LocalFolder),
                Enabled = true,
                LastScanStatus = FamilyLibraryScanStatus.NotScanned
            };
            if (string.IsNullOrWhiteSpace(source.DisplayName))
            {
                source.DisplayName = normalizedPath;
            }

            _sources.Add(source);
            Save();
            return source;
        }

        public FamilyLibrarySource Enable(Guid sourceId)
        {
            return SetEnabled(sourceId, true);
        }

        public FamilyLibrarySource Disable(Guid sourceId)
        {
            return SetEnabled(sourceId, false);
        }

        public bool Remove(Guid sourceId)
        {
            FamilyLibrarySource? source = Find(sourceId);
            if (source == null)
            {
                return false;
            }

            _sources.Remove(source);
            Save();
            return true;
        }

        public void RecordScan(Guid sourceId, FamilyLibraryScanResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            FamilyLibrarySource source = FindRequired(sourceId);
            source.LastScanStatus = result.Status;
            source.LastScanUtc = DateTime.UtcNow;
            source.LastScanError = result.ErrorSummary();
            Save();
        }

        public void Save()
        {
            string directory = Path.GetDirectoryName(_storagePath) ?? string.Empty;
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temporaryPath = _storagePath + ".tmp";
            var payload = new FamilyLibrarySourceRegistryFile { Sources = _sources };
            var serializer = new DataContractJsonSerializer(typeof(FamilyLibrarySourceRegistryFile));
            using (FileStream stream = File.Create(temporaryPath))
            {
                serializer.WriteObject(stream, payload);
            }

            if (File.Exists(_storagePath))
            {
                File.Replace(temporaryPath, _storagePath, null);
            }
            else
            {
                File.Move(temporaryPath, _storagePath);
            }
        }

        private FamilyLibrarySource SetEnabled(Guid sourceId, bool enabled)
        {
            FamilyLibrarySource source = FindRequired(sourceId);
            source.Enabled = enabled;
            Save();
            return source;
        }

        private FamilyLibrarySource? Find(Guid sourceId)
        {
            return _sources.FirstOrDefault(source => source.Id == sourceId);
        }

        private FamilyLibrarySource FindRequired(Guid sourceId)
        {
            return Find(sourceId) ?? throw new KeyNotFoundException("未找到族库来源：" + sourceId);
        }

        private static List<FamilyLibrarySource> Load(string storagePath)
        {
            if (!File.Exists(storagePath))
            {
                return new List<FamilyLibrarySource>();
            }

            var serializer = new DataContractJsonSerializer(typeof(FamilyLibrarySourceRegistryFile));
            using (FileStream stream = File.OpenRead(storagePath))
            {
                var payload = serializer.ReadObject(stream) as FamilyLibrarySourceRegistryFile;
                return payload?.Sources ?? new List<FamilyLibrarySource>();
            }
        }
    }

    [DataContract]
    internal sealed class FamilyLibrarySourceRegistryFile
    {
        [DataMember(Order = 1)]
        public List<FamilyLibrarySource> Sources { get; set; } = new List<FamilyLibrarySource>();
    }

    public static class FamilyLibraryPath
    {
        public static bool IsNetworkPath(string path)
        {
            return !string.IsNullOrWhiteSpace(path)
                && (path.StartsWith("\\\\", StringComparison.Ordinal)
                    || path.StartsWith("//", StringComparison.Ordinal));
        }

        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("族库来源路径不能为空。", nameof(path));
            }

            string value = path.Trim();
            if (IsWindowsPath(value))
            {
                return NormalizeWindowsPath(value);
            }

            string fullPath = Path.GetFullPath(value);
            string root = Path.GetPathRoot(fullPath) ?? string.Empty;
            return string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
                ? fullPath
                : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        public static bool Equals(string left, string right)
        {
            return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
        }

        public static string RelativePath(string rootPath, string fullPath)
        {
            string root = Normalize(rootPath);
            string full = Normalize(fullPath);
            if (string.Equals(root, full, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            string prefix = root.EndsWith("\\", StringComparison.Ordinal) || root.EndsWith("/", StringComparison.Ordinal)
                ? root
                : root + (IsWindowsPath(root) ? "\\" : Path.DirectorySeparatorChar.ToString());
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("文件路径不在来源根目录下。", nameof(fullPath));
            }

            return full.Substring(prefix.Length);
        }

        private static bool IsWindowsPath(string value)
        {
            return IsNetworkPath(value)
                || (value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':');
        }

        private static string NormalizeWindowsPath(string value)
        {
            string path = value.Replace('/', '\\');
            bool unc = path.StartsWith("\\\\", StringComparison.Ordinal);
            string prefix;
            string remainder;
            if (unc)
            {
                prefix = "\\\\";
                remainder = path.Substring(2);
            }
            else
            {
                prefix = path.Substring(0, 2) + "\\";
                remainder = path.Length > 2 ? path.Substring(2).TrimStart('\\') : string.Empty;
            }

            var parts = new List<string>();
            foreach (string part in remainder.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".") continue;
                if (part == ".." && parts.Count > (unc ? 2 : 0))
                {
                    parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                if (part != "..") parts.Add(part);
            }

            if (parts.Count == 0 && !unc)
            {
                return prefix;
            }

            string normalized = prefix + string.Join("\\", parts);
            return normalized.TrimEnd('\\');
        }
    }
}
