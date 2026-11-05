using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PlugHub.FamilyFileSaver
{
    public sealed class FamilyLibraryScanner
    {
        public FamilyLibraryScanResult Scan(FamilyLibrarySource source, CancellationToken cancellationToken)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            string rootPath = FamilyLibraryPath.Normalize(source.RootPath);
            var root = new FamilyLibraryTreeNode
            {
                Kind = FamilyLibraryNodeKind.Source,
                Status = FamilyLibraryNodeStatus.Available,
                Name = source.DisplayName,
                FullPath = rootPath,
                RelativePath = string.Empty
            };
            var result = new FamilyLibraryScanResult
            {
                SourceId = source.Id,
                Root = root,
                Status = FamilyLibraryScanStatus.Available
            };

            if (!Directory.Exists(rootPath))
            {
                SetError(root, FamilyLibraryNodeStatus.Unreadable, FamilyLibraryErrorKind.NotFound, "来源目录不存在或不可访问。", rootPath);
                result.Errors.Add(new FamilyLibraryError(rootPath, FamilyLibraryErrorKind.NotFound, "来源目录不存在或不可访问。"));
                result.Status = FamilyLibraryScanStatus.Unavailable;
                return result;
            }

            var pending = new Stack<FamilyLibraryTreeNode>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                FamilyLibraryTreeNode directoryNode = pending.Pop();
                if (cancellationToken.IsCancellationRequested)
                {
                    result.Status = FamilyLibraryScanStatus.Cancelled;
                    result.Errors.Add(new FamilyLibraryError(directoryNode.FullPath, FamilyLibraryErrorKind.Cancelled, "扫描已取消。"));
                    break;
                }

                result.DirectoryCount++;
                try
                {
                    DirectoryInfo directory = new DirectoryInfo(directoryNode.FullPath);
                    foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            result.Status = FamilyLibraryScanStatus.Cancelled;
                            result.Errors.Add(new FamilyLibraryError(directoryNode.FullPath, FamilyLibraryErrorKind.Cancelled, "扫描已取消。"));
                            break;
                        }

                        if (entry is DirectoryInfo childDirectory)
                        {
                            if ((childDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                // shortcut: reparse-point directories are skipped; add link traversal only with loop-safe semantics.
                                continue;
                            }

                            var childNode = CreateDirectoryNode(rootPath, childDirectory.FullName);
                            directoryNode.Children.Add(childNode);
                            pending.Push(childNode);
                            continue;
                        }

                        if (entry is FileInfo file && string.Equals(file.Extension, ".rfa", StringComparison.OrdinalIgnoreCase))
                        {
                            FamilyLibraryTreeNode fileNode = ReadFileNode(source, file.FullName);
                            directoryNode.Children.Add(fileNode);
                            result.RfaFileCount++;
                            if (fileNode.Status != FamilyLibraryNodeStatus.Available)
                            {
                                AddError(result, fileNode, fileNode.ErrorKind ?? FamilyLibraryErrorKind.Unknown, fileNode.Error, fileNode.FullPath);
                            }
                        }
                    }
                }
                catch (UnauthorizedAccessException exception)
                {
                    AddError(result, directoryNode, FamilyLibraryErrorKind.Permission, exception.Message, directoryNode.FullPath);
                }
                catch (IOException exception)
                {
                    AddError(result, directoryNode, FamilyLibraryErrorKind.Io, exception.Message, directoryNode.FullPath);
                }
                catch (Exception exception)
                {
                    AddError(result, directoryNode, FamilyLibraryErrorKind.Unknown, exception.Message, directoryNode.FullPath);
                }
            }

            if (result.Status != FamilyLibraryScanStatus.Cancelled)
            {
                result.Status = result.Errors.Count == 0
                    ? FamilyLibraryScanStatus.Available
                    : HasReadableContent(root)
                        ? FamilyLibraryScanStatus.PartiallyAvailable
                        : FamilyLibraryScanStatus.Unavailable;
            }

            SortChildren(root);
            return result;
        }

        public FamilyLibraryTreeNode InspectFile(FamilyLibrarySource source, string filePath)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("文件路径不能为空。", nameof(filePath));
            return ReadFileNode(source, filePath);
        }

        private static FamilyLibraryTreeNode CreateDirectoryNode(string rootPath, string fullPath)
        {
            return new FamilyLibraryTreeNode
            {
                Kind = FamilyLibraryNodeKind.Directory,
                Status = FamilyLibraryNodeStatus.Available,
                Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '\\')),
                FullPath = FamilyLibraryPath.Normalize(fullPath),
                RelativePath = FamilyLibraryPath.RelativePath(rootPath, fullPath)
            };
        }

        private static FamilyLibraryTreeNode ReadFileNode(FamilyLibrarySource source, string filePath)
        {
            string fullPath = FamilyLibraryPath.Normalize(filePath);
            var node = new FamilyLibraryTreeNode
            {
                Kind = FamilyLibraryNodeKind.RfaFile,
                Name = Path.GetFileName(fullPath),
                FullPath = fullPath,
                RelativePath = FamilyLibraryPath.RelativePath(source.RootPath, fullPath),
                Status = FamilyLibraryNodeStatus.Available
            };

            if (!string.Equals(Path.GetExtension(fullPath), ".rfa", StringComparison.OrdinalIgnoreCase))
            {
                SetError(node, FamilyLibraryNodeStatus.UnsupportedExtension, FamilyLibraryErrorKind.UnsupportedExtension, "仅支持 RFA 文件。", fullPath);
                return node;
            }

            try
            {
                var file = new FileInfo(fullPath);
                if (!file.Exists)
                {
                    SetError(node, FamilyLibraryNodeStatus.Removed, FamilyLibraryErrorKind.NotFound, "文件已移除或不可访问。", fullPath);
                    return node;
                }

                node.SizeBytes = file.Length;
                node.LastWriteTimeUtc = file.LastWriteTimeUtc;
            }
            catch (UnauthorizedAccessException exception)
            {
                SetError(node, FamilyLibraryNodeStatus.Unreadable, FamilyLibraryErrorKind.Permission, exception.Message, fullPath);
            }
            catch (FileNotFoundException exception)
            {
                SetError(node, FamilyLibraryNodeStatus.Removed, FamilyLibraryErrorKind.NotFound, exception.Message, fullPath);
            }
            catch (DirectoryNotFoundException exception)
            {
                SetError(node, FamilyLibraryNodeStatus.Removed, FamilyLibraryErrorKind.NotFound, exception.Message, fullPath);
            }
            catch (IOException exception)
            {
                SetError(node, FamilyLibraryNodeStatus.Unreadable, FamilyLibraryErrorKind.Io, exception.Message, fullPath);
            }
            catch (Exception exception)
            {
                SetError(node, FamilyLibraryNodeStatus.Unreadable, FamilyLibraryErrorKind.Unknown, exception.Message, fullPath);
            }

            return node;
        }

        private static void AddError(
            FamilyLibraryScanResult result,
            FamilyLibraryTreeNode node,
            FamilyLibraryErrorKind kind,
            string message,
            string path)
        {
            FamilyLibraryNodeStatus errorStatus = node.Kind == FamilyLibraryNodeKind.RfaFile
                ? node.Status
                : FamilyLibraryNodeStatus.Unreadable;
            SetError(node, errorStatus, kind, message, path);
            result.Errors.Add(new FamilyLibraryError(path, kind, message));
        }

        private static void SetError(
            FamilyLibraryTreeNode node,
            FamilyLibraryNodeStatus status,
            FamilyLibraryErrorKind kind,
            string message,
            string path)
        {
            node.Status = status;
            node.ErrorKind = kind;
            node.Error = message ?? string.Empty;
            node.FullPath = path;
        }

        private static bool HasReadableContent(FamilyLibraryTreeNode node)
        {
            return node.Children.Any(child => child.Status == FamilyLibraryNodeStatus.Available || HasReadableContent(child));
        }

        private static void SortChildren(FamilyLibraryTreeNode node)
        {
            node.Children.Sort((left, right) =>
            {
                int kind = left.Kind.CompareTo(right.Kind);
                return kind != 0 ? kind : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
            });
            foreach (FamilyLibraryTreeNode child in node.Children)
            {
                SortChildren(child);
            }
        }
    }
}
