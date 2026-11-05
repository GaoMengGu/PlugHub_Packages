using System;
using System.IO;
using System.Linq;
using System.Threading;
using PlugHub.FamilyFileSaver;

internal static class Program
{
    private static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "plughub-family-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RegistryPersistsSources(root);
            ScannerBuildsTreeAndMetadata(root);
            ScannerKeepsErrorsAndCancellationObservable(root);
            Console.WriteLine("Family library source and scanner validation passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void RegistryPersistsSources(string root)
    {
        Require(FamilyLibraryPath.Normalize(@"C:\") == @"C:\", "Windows drive roots must remain rooted.");
        Require(FamilyLibraryPath.Normalize(@"//nas01/revit/families/./shared/../families") == @"\\nas01\revit\families\families", "UNC paths were not normalized.");
        Require(FamilyLibraryPath.RelativePath(@"\\nas01\revit\families", @"\\nas01\revit\families\hvac\Pump.rfa") == @"hvac\Pump.rfa", "UNC relative paths were not calculated.");

        string storagePath = Path.Combine(root, "sources.json");
        var registry = new FamilyLibrarySourceRegistry(storagePath);
        FamilyLibrarySource local = registry.Register("本地族库", Path.Combine(root, "library"));
        FamilyLibrarySource network = registry.Register("NAS族库", @"\\nas01\revit\families");
        Require(local.SourceType == FamilyLibrarySourceType.LocalFolder, "Local source type was not detected.");
        Require(network.SourceType == FamilyLibrarySourceType.NetworkFolder, "UNC source type was not detected.");

        bool duplicateRejected = false;
        try { registry.Register("重复", Path.Combine(root, "library", ".")); }
        catch (InvalidOperationException) { duplicateRejected = true; }
        Require(duplicateRejected, "Equivalent source paths must be rejected as duplicates.");

        registry.Disable(local.Id);
        registry.Enable(local.Id);
        Directory.CreateDirectory(local.RootPath);
        registry.RecordScan(local.Id, new FamilyLibraryScanner().Scan(local, CancellationToken.None));

        var reloaded = new FamilyLibrarySourceRegistry(storagePath);
        FamilyLibrarySource saved = reloaded.Sources.Single(source => source.Id == local.Id);
        Require(saved.RootPath == FamilyLibraryPath.Normalize(Path.Combine(root, "library")), "Normalized source path was not persisted.");
        Require(saved.Enabled && saved.LastScanStatus == FamilyLibraryScanStatus.Available, "Source state was not persisted.");
        Require(reloaded.Remove(network.Id) && reloaded.Sources.Count == 1, "Source removal failed.");
    }

    private static void ScannerBuildsTreeAndMetadata(string root)
    {
        string library = Path.Combine(root, "scan-library");
        string nested = Path.Combine(library, "机械", "水泵");
        Directory.CreateDirectory(nested);
        string pump = Path.Combine(nested, "Pump.RFA");
        File.WriteAllBytes(pump, new byte[] { 1, 2, 3, 4 });
        File.WriteAllText(Path.Combine(nested, "ignored.txt"), "not a family");
        var source = new FamilyLibrarySource { Id = Guid.NewGuid(), DisplayName = "扫描测试", RootPath = library, Enabled = true };

        FamilyLibraryScanResult result = new FamilyLibraryScanner().Scan(source, CancellationToken.None);
        Require(result.Status == FamilyLibraryScanStatus.Available, "A readable source should be available.");
        Require(result.RfaFileCount == 1 && result.DirectoryCount == 3, "The scanner did not preserve the folder structure counts.");
        FamilyLibraryTreeNode file = Find(result.Root, "Pump.RFA");
        if (file == null || file.Status != FamilyLibraryNodeStatus.Available)
        {
            throw new InvalidOperationException("RFA node was not readable.");
        }
        Require(file.FullPath == FamilyLibraryPath.Normalize(pump), "RFA full path is incorrect.");
        Require(file.RelativePath == "机械" + Path.DirectorySeparatorChar + "水泵" + Path.DirectorySeparatorChar + "Pump.RFA", "RFA relative path is incorrect.");
        Require(file.SizeBytes == 4 && file.LastWriteTimeUtc.HasValue, "RFA metadata is incomplete.");
    }

    private static void ScannerKeepsErrorsAndCancellationObservable(string root)
    {
        var source = new FamilyLibrarySource { Id = Guid.NewGuid(), DisplayName = "错误测试", RootPath = Path.Combine(root, "missing"), Enabled = true };
        FamilyLibraryScanResult missing = new FamilyLibraryScanner().Scan(source, CancellationToken.None);
        Require(missing.Status == FamilyLibraryScanStatus.Unavailable, "Missing roots must be unavailable.");
        Require(missing.Errors.Any(error => error.Kind == FamilyLibraryErrorKind.NotFound), "Missing roots must retain a classified error.");

        FamilyLibraryTreeNode unsupported = new FamilyLibraryScanner().InspectFile(
            new FamilyLibrarySource { Id = Guid.NewGuid(), RootPath = root }, Path.Combine(root, "readme.txt"));
        Require(unsupported.Status == FamilyLibraryNodeStatus.UnsupportedExtension
            && unsupported.ErrorKind == FamilyLibraryErrorKind.UnsupportedExtension, "Unsupported extensions must be classified.");

        FamilyLibraryTreeNode removed = new FamilyLibraryScanner().InspectFile(
            new FamilyLibrarySource { Id = Guid.NewGuid(), RootPath = root }, Path.Combine(root, "removed.rfa"));
        Require(removed.Status == FamilyLibraryNodeStatus.Removed
            && removed.ErrorKind == FamilyLibraryErrorKind.NotFound, "Removed files must be classified.");

        string readable = Path.Combine(root, "cancelled");
        Directory.CreateDirectory(readable);
        var cancelledSource = new FamilyLibrarySource { Id = Guid.NewGuid(), DisplayName = "取消测试", RootPath = readable, Enabled = true };
        FamilyLibraryScanResult cancelled = new FamilyLibraryScanner().Scan(cancelledSource, new CancellationToken(true));
        Require(cancelled.IsCancelled && cancelled.Errors.Any(error => error.Kind == FamilyLibraryErrorKind.Cancelled), "Cancellation must remain visible in the scan result.");
    }

    private static FamilyLibraryTreeNode Find(FamilyLibraryTreeNode node, string name)
    {
        if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) return node;
        foreach (FamilyLibraryTreeNode child in node.Children)
        {
            FamilyLibraryTreeNode result = Find(child, name);
            if (result != null) return result;
        }
        return null!;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
