using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ProperAppUpdater.Services;

public sealed record LargeFileEntry(
    string FullPath,
    string FileName,
    string DirectoryPath,
    string RootPath,
    long SizeBytes,
    DateTime LastWriteTimeUtc);

public sealed record LargeFileScanProgress(
    string CurrentFolder,
    long FilesChecked,
    int MatchedCount);

public sealed record LargeFileScanResult(
    IReadOnlyList<LargeFileEntry> Files,
    long TotalFilesChecked,
    int SkippedInaccessible);

public sealed class LargeFileScanner
{
    public const int DefaultMaxResults = 100;
    public const long DefaultUserRootsMinBytes = 1L * 1024 * 1024; // 1 MB
    public const long DefaultCustomFolderMinBytes = 1L;

    private static readonly Guid DownloadsKnownFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    private static readonly EnumerationOptions SafeTopLevelOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public static IReadOnlyList<string> GetDefaultUserRoots()
    {
        var candidates = new List<string>();
        void AddIfValid(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(full) || DeleteSafetyGuard.IsProtectedDirectoryForScan(full))
                {
                    return;
                }

                if (new DirectoryInfo(full).LinkTarget is not null)
                {
                    return;
                }

                candidates.Add(full);
            }
            catch
            {
            }
        }

        AddIfValid(TryGetDownloadsFolder());
        AddIfValid(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddIfValid(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddIfValid(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        AddIfValid(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddIfValid(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        AddIfValid(AppPaths.DownloadsRoot);

        return DeduplicateRoots(candidates);
    }

    public static IReadOnlyList<string> DeduplicateRoots(IEnumerable<string> roots)
    {
        var normalized = roots
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path.Length)
            .ToList();

        var kept = new List<string>();
        foreach (var root in normalized)
        {
            var alreadyCovered = kept.Any(existing =>
                root.StartsWith(existing + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (!alreadyCovered)
            {
                kept.Add(root);
            }
        }

        return kept;
    }

    public Task<LargeFileScanResult> ScanAsync(
        IReadOnlyList<string> roots,
        int maxResults = DefaultMaxResults,
        long minBytes = DefaultUserRootsMinBytes,
        IProgress<LargeFileScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Scan(roots, maxResults, minBytes, progress, cancellationToken), cancellationToken);
    }

    public static LargeFileScanResult Scan(
        IReadOnlyList<string> roots,
        int maxResults = DefaultMaxResults,
        long minBytes = DefaultUserRootsMinBytes,
        IProgress<LargeFileScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveMax = Math.Clamp(maxResults, 1, 500);
        var effectiveMin = Math.Max(1L, minBytes);
        var dedupedRoots = DeduplicateRoots(roots);

        var heap = new PriorityQueue<LargeFileEntry, long>();
        long filesChecked = 0;
        var skipped = 0;
        var progressWatch = Stopwatch.StartNew();

        foreach (var root in dedupedRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root) || DeleteSafetyGuard.IsProtectedDirectoryForScan(root))
            {
                continue;
            }

            try
            {
                if (new DirectoryInfo(root).LinkTarget is not null)
                {
                    continue;
                }
            }
            catch
            {
                skipped++;
                continue;
            }

            var stack = new Stack<string>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var currentDir = stack.Pop();

                if (progress is not null && progressWatch.ElapsedMilliseconds >= 150)
                {
                    var label = Path.GetFileName(currentDir);
                    if (string.IsNullOrWhiteSpace(label)) label = currentDir;
                    progress.Report(new LargeFileScanProgress(label, filesChecked, heap.Count));
                    progressWatch.Restart();
                }

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(currentDir, "*", SafeTopLevelOptions);
                }
                catch
                {
                    skipped++;
                    continue;
                }

                foreach (var filePath in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    filesChecked++;

                    try
                    {
                        var info = new FileInfo(filePath);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }

                        var size = info.Length;
                        if (size < effectiveMin)
                        {
                            continue;
                        }

                        if (heap.Count >= effectiveMax && heap.TryPeek(out _, out var smallest) && size <= smallest)
                        {
                            continue;
                        }

                        if (DeleteSafetyGuard.IsProtectedSystemPath(info.FullName))
                        {
                            continue;
                        }

                        var entry = new LargeFileEntry(
                            info.FullName,
                            info.Name,
                            info.DirectoryName ?? currentDir,
                            root,
                            size,
                            info.LastWriteTimeUtc);

                        heap.Enqueue(entry, size);
                        if (heap.Count > effectiveMax)
                        {
                            heap.Dequeue();
                        }
                    }
                    catch
                    {
                        skipped++;
                    }
                }

                IEnumerable<string> subDirs;
                try
                {
                    subDirs = Directory.EnumerateDirectories(currentDir, "*", SafeTopLevelOptions);
                }
                catch
                {
                    skipped++;
                    continue;
                }

                foreach (var subDir in subDirs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (DeleteSafetyGuard.IsProtectedDirectoryForScan(subDir))
                        {
                            continue;
                        }

                        if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }

                        stack.Push(subDir);
                    }
                    catch
                    {
                        skipped++;
                    }
                }
            }
        }

        var ordered = new List<LargeFileEntry>(heap.Count);
        while (heap.Count > 0)
        {
            ordered.Add(heap.Dequeue());
        }

        ordered.Sort(static (left, right) =>
        {
            var sizeCompare = right.SizeBytes.CompareTo(left.SizeBytes);
            return sizeCompare != 0 ? sizeCompare : StringComparer.OrdinalIgnoreCase.Compare(left.FullPath, right.FullPath);
        });

        return new LargeFileScanResult(ordered, filesChecked, skipped);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} B"
            : value >= 100
                ? string.Format(CultureInfo.InvariantCulture, "{0:0} {1}", value, units[unitIndex])
                : value >= 10
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} {1}", value, units[unitIndex])
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.00} {1}", value, units[unitIndex]);
    }

    public static string BuildCompactLocation(string directoryPath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return string.Empty;
        }

        try
        {
            var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootName = Path.GetFileName(fullRoot);
            if (string.IsNullOrWhiteSpace(rootName))
            {
                rootName = fullRoot;
            }

            if (string.Equals(fullDir, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return rootName;
            }

            if (fullDir.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var relative = fullDir[(fullRoot.Length + 1)..];
                return Path.Combine(rootName, relative);
            }

            return fullDir;
        }
        catch
        {
            return directoryPath;
        }
    }

    private static string TryGetDownloadsFolder()
    {
        var pointer = IntPtr.Zero;
        try
        {
            var hr = SHGetKnownFolderPath(DownloadsKnownFolderId, 0, IntPtr.Zero, out pointer);
            if (hr == 0 && pointer != IntPtr.Zero)
            {
                var path = Marshal.PtrToStringUni(pointer);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return path;
                }
            }
        }
        catch
        {
        }
        finally
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? string.Empty : Path.Combine(profile, "Downloads");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);
}
