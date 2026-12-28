namespace ProperAppUpdater.Services;

public sealed class LocalCleanupService
{
    private static readonly TimeSpan DownloadRetention = TimeSpan.FromDays(14);
    private static readonly TimeSpan GitHubCacheRetention = TimeSpan.FromDays(8);
    private static readonly TimeSpan IconCacheRetention = TimeSpan.FromDays(30);
    private static readonly EnumerationOptions SafeRecursiveEnumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public Task<LocalCleanupResult> CleanAsync(CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            var now = DateTime.UtcNow;
            var downloads = CleanDownloads(AppPaths.DownloadsRoot, now, cancellationToken);
            var github = CleanBoundedCache(AppPaths.GitHubCacheRoot, GitHubCacheRetention, now, cancellationToken);
            var icons = CleanBoundedCache(AppPaths.IconCacheRoot, IconCacheRetention, now, cancellationToken);
            return new LocalCleanupResult(
                downloads.DeletedFiles + github.DeletedFiles + icons.DeletedFiles,
                downloads.DeletedBytes + github.DeletedBytes + icons.DeletedBytes);
        }, cancellationToken);
    }

    /// <summary>
    /// Removes a downloaded installer immediately after its update has been verified as
    /// installed, along with any now-empty version/app subfolders under DownloadsRoot.
    /// </summary>
    public static bool TryDeleteVerifiedInstaller(string? installerPath, string? downloadsRoot = null)
    {
        if (string.IsNullOrWhiteSpace(installerPath))
        {
            return false;
        }

        try
        {
            var root = Path.GetFullPath(downloadsRoot ?? AppPaths.DownloadsRoot).TrimEnd(Path.DirectorySeparatorChar);
            var safeFile = SafePath.RequireInside(root, installerPath);
            if (!File.Exists(safeFile))
            {
                return false;
            }

            File.Delete(safeFile);

            var currentDir = Path.GetDirectoryName(safeFile);
            var rootPrefix = root + Path.DirectorySeparatorChar;
            while (!string.IsNullOrEmpty(currentDir) &&
                   currentDir.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                SafePath.RejectReparsePoints(currentDir);
                if (!Directory.EnumerateFileSystemEntries(currentDir).Any())
                {
                    Directory.Delete(currentDir, recursive: false);
                    currentDir = Path.GetDirectoryName(currentDir);
                }
                else
                {
                    break;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static LocalCleanupResult CleanDownloads(
        string downloadsRoot,
        DateTime utcNow,
        CancellationToken cancellationToken) =>
        CleanBoundedCache(downloadsRoot, DownloadRetention, utcNow, cancellationToken);

    internal static LocalCleanupResult CleanBoundedCache(
        string cacheRoot,
        TimeSpan retention,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        SafePath.RejectReparsePoints(cacheRoot);
        Directory.CreateDirectory(cacheRoot);
        var cutoff = utcNow - retention;
        var deletedFiles = 0;
        long deletedBytes = 0;

        if (!Directory.Exists(cacheRoot))
        {
            return new LocalCleanupResult(deletedFiles, deletedBytes);
        }

        // Never follow junctions or symbolic links. A lexical "inside root"
        // check is not enough because a junction can point at an unrelated user folder.
        foreach (var file in Directory.EnumerateFiles(cacheRoot, "*", SafeRecursiveEnumeration))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var info = new FileInfo(file);
            if (!IsInsideDownloads(cacheRoot, info.FullName) || info.LastWriteTimeUtc >= cutoff)
            {
                continue;
            }

            var length = info.Length;
            try
            {
                info.Delete();
                deletedFiles++;
                deletedBytes += length;
            }
            catch (IOException)
            {
                // A running installer may still hold the file. Try again on a later cleanup pass.
            }
            catch (UnauthorizedAccessException)
            {
                // Keep cleanup conservative; never fight Windows permissions here.
            }
        }

        RemoveEmptyDirectories(cacheRoot, cancellationToken);
        return new LocalCleanupResult(deletedFiles, deletedBytes);
    }

    private static void RemoveEmptyDirectories(string root, CancellationToken cancellationToken)
    {
        foreach (var directory in Directory.EnumerateDirectories(root, "*", SafeRecursiveEnumeration)
                     .OrderByDescending(path => path.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsInsideDownloads(root, directory))
            {
                continue;
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool IsInsideDownloads(string downloadsRoot, string path)
    {
        var root = Path.GetFullPath(downloadsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record LocalCleanupResult(int DeletedFiles, long DeletedBytes);
