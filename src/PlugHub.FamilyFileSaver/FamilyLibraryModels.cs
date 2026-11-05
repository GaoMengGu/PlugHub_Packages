using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace PlugHub.FamilyFileSaver
{
    public enum FamilyLibrarySourceType
    {
        LocalFolder,
        NetworkFolder
    }

    public enum FamilyLibraryScanStatus
    {
        NotScanned,
        Available,
        PartiallyAvailable,
        Unavailable,
        Cancelled
    }

    public enum FamilyLibraryNodeKind
    {
        Source,
        Directory,
        RfaFile
    }

    public enum FamilyLibraryNodeStatus
    {
        Available,
        Unreadable,
        Removed,
        UnsupportedExtension
    }

    public enum FamilyLibraryErrorKind
    {
        Permission,
        Io,
        NotFound,
        UnsupportedExtension,
        Cancelled,
        Unknown
    }

    [DataContract]
    public sealed class FamilyLibrarySource
    {
        [DataMember(Order = 1)]
        public Guid Id { get; set; }

        [DataMember(Order = 2)]
        public string DisplayName { get; set; } = string.Empty;

        [DataMember(Order = 3)]
        public string RootPath { get; set; } = string.Empty;

        [DataMember(Order = 4)]
        public FamilyLibrarySourceType SourceType { get; set; }

        [DataMember(Order = 5)]
        public bool Enabled { get; set; } = true;

        [DataMember(Order = 6)]
        public FamilyLibraryScanStatus LastScanStatus { get; set; } = FamilyLibraryScanStatus.NotScanned;

        [DataMember(Order = 7)]
        public DateTime? LastScanUtc { get; set; }

        [DataMember(Order = 8)]
        public string LastScanError { get; set; } = string.Empty;
    }

    public sealed class FamilyLibraryError
    {
        public string Path { get; }
        public FamilyLibraryErrorKind Kind { get; }
        public string Message { get; }

        public FamilyLibraryError(string path, FamilyLibraryErrorKind kind, string message)
        {
            Path = path ?? string.Empty;
            Kind = kind;
            Message = message ?? string.Empty;
        }

        public override string ToString()
        {
            return Kind + ": " + Path + " - " + Message;
        }
    }

    public sealed class FamilyLibraryTreeNode
    {
        public FamilyLibraryNodeKind Kind { get; internal set; }
        public FamilyLibraryNodeStatus Status { get; internal set; }
        public string Name { get; internal set; } = string.Empty;
        public string FullPath { get; internal set; } = string.Empty;
        public string RelativePath { get; internal set; } = string.Empty;
        public long? SizeBytes { get; internal set; }
        public DateTime? LastWriteTimeUtc { get; internal set; }
        public FamilyLibraryErrorKind? ErrorKind { get; internal set; }
        public string Error { get; internal set; } = string.Empty;
        public List<FamilyLibraryTreeNode> Children { get; } = new List<FamilyLibraryTreeNode>();
    }

    public sealed class FamilyLibraryScanResult
    {
        public Guid SourceId { get; internal set; }
        public FamilyLibraryScanStatus Status { get; internal set; }
        public FamilyLibraryTreeNode Root { get; internal set; } = null!;
        public List<FamilyLibraryError> Errors { get; } = new List<FamilyLibraryError>();
        public int DirectoryCount { get; internal set; }
        public int RfaFileCount { get; internal set; }
        public bool IsCancelled => Status == FamilyLibraryScanStatus.Cancelled;

        public string ErrorSummary(int maxItems = 10)
        {
            IEnumerable<string> messages = Errors.Take(Math.Max(0, maxItems)).Select(error => error.ToString());
            string summary = string.Join(Environment.NewLine, messages);
            if (Errors.Count > maxItems)
            {
                summary += Environment.NewLine + "... 还有 " + (Errors.Count - maxItems) + " 个错误";
            }
            return summary;
        }
    }
}
