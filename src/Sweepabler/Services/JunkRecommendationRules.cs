namespace ProperAppUpdater.Services;

public sealed record JunkRecommendation(
    bool IsSuggested,
    string ReasonKey)
{
    public static JunkRecommendation None { get; } = new(false, string.Empty);
}

/// <summary>
/// Conservative, deterministic heuristics that flag likely-junk large files for user review
/// (old installers in Downloads or Sweepable'r cache, crash dumps/temp/backup files, large logs,
/// and aged disk images in Downloads). Never auto-deletes anything.
/// </summary>
public static class JunkRecommendationRules
{
    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".msp", ".cab"
    };

    private static readonly HashSet<string> TempAndDumpExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dmp", ".mdmp", ".hdmp", ".tmp", ".temp", ".bak", ".old"
    };

    private static readonly HashSet<string> DiskImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".img"
    };

    private const long LargeLogThresholdBytes = 10L * 1024 * 1024; // 10 MB

    public static JunkRecommendation Evaluate(
        LargeFileEntry file,
        DateTime? utcNow = null,
        string? appDownloadsCacheRoot = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var extension = Path.GetExtension(file.FileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            return JunkRecommendation.None;
        }

        var age = now - file.LastWriteTimeUtc;
        var cacheRoot = appDownloadsCacheRoot ?? AppPaths.DownloadsRoot;
        var inSupurucuCache = IsInsideDirectory(file.FullPath, cacheRoot);
        var inDownloadsFolder = IsInDownloadsNamedPath(file.FullPath);

        if (TempAndDumpExtensions.Contains(extension))
        {
            return new JunkRecommendation(true, "JunkReasonTempOrDump");
        }

        if (extension.Equals(".log", StringComparison.OrdinalIgnoreCase) && file.SizeBytes >= LargeLogThresholdBytes)
        {
            return new JunkRecommendation(true, "JunkReasonLargeLog");
        }

        if (InstallerExtensions.Contains(extension))
        {
            if (inSupurucuCache || (inDownloadsFolder && age >= TimeSpan.FromDays(7)))
            {
                return new JunkRecommendation(true, "JunkReasonOldInstaller");
            }
        }

        if (DiskImageExtensions.Contains(extension) && inDownloadsFolder && age >= TimeSpan.FromDays(30))
        {
            return new JunkRecommendation(true, "JunkReasonOldDiskImage");
        }

        return JunkRecommendation.None;
    }

    private static bool IsInsideDirectory(string fullPath, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            var normDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            var normFile = Path.GetFullPath(fullPath);
            return normFile.StartsWith(normDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsInDownloadsNamedPath(string fullPath)
    {
        var segments = fullPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(segment =>
            segment.Equals("Downloads", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("İndirilenler", StringComparison.OrdinalIgnoreCase));
    }
}
