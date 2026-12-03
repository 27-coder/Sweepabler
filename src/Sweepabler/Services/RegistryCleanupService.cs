using System.Diagnostics;
using Microsoft.Win32;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public sealed record RegistryKeyReference(
    RegistryHive Hive,
    RegistryView View,
    string SubKeyPath)
{
    public string FullDisplayPath
    {
        get
        {
            var hivePrefix = Hive switch
            {
                RegistryHive.CurrentUser => "HKCU",
                RegistryHive.LocalMachine => "HKLM",
                _ => Hive.ToString()
            };
            return $@"{hivePrefix}\{SubKeyPath}";
        }
    }

    public string RegExePath
    {
        get
        {
            var hivePrefix = Hive switch
            {
                RegistryHive.CurrentUser => "HKEY_CURRENT_USER",
                RegistryHive.LocalMachine => "HKEY_LOCAL_MACHINE",
                _ => throw new InvalidOperationException("Unsupported registry hive.")
            };
            return $@"{hivePrefix}\{SubKeyPath}";
        }
    }
}

public sealed record RegistryDeleteOutcome(
    bool Succeeded,
    string BackupPath,
    DeleteRecord Record);

/// <summary>
/// Safely backs up and deletes strictly scoped application software or Uninstall registry
/// keys. Blocks critical Windows/Microsoft/system branches and always exports a .reg backup
/// before removing any key.
/// </summary>
public sealed class RegistryCleanupService
{
    private static readonly string[] BlockedSoftwareTopSegments =
    [
        "Microsoft",
        "Windows",
        "Windows NT",
        "Classes",
        "Clients",
        "Policies",
        "RegisteredApplications",
        "ODBC",
        "WOW6432Node",
        "Intel",
        "AMD",
        "NVIDIA Corporation"
    ];

    private readonly DeleteHistoryService _historyService;
    private readonly string _backupsRoot;
    private readonly Func<RegistryKeyReference, string, CancellationToken, Task<bool>>? _exportOverride;
    private readonly Action<RegistryKeyReference>? _deleteOverride;

    public RegistryCleanupService(
        DeleteHistoryService? historyService = null,
        string? backupsRoot = null,
        Func<RegistryKeyReference, string, CancellationToken, Task<bool>>? exportOverride = null,
        Action<RegistryKeyReference>? deleteOverride = null)
    {
        _historyService = historyService ?? new DeleteHistoryService();
        _backupsRoot = backupsRoot ?? AppPaths.RegistryBackupsRoot;
        _exportOverride = exportOverride;
        _deleteOverride = deleteOverride;
    }

    public static bool TryParseInstalledAppRegistryPath(string registryPath, out RegistryKeyReference reference)
    {
        reference = default!;
        if (string.IsNullOrWhiteSpace(registryPath))
        {
            return false;
        }

        // Format produced by InstalledAppScanner: "{hive}\{view}\{subKeyPath}\{subKeyName}"
        var parts = registryPath.Split('\\', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return false;
        }

        if (!Enum.TryParse<RegistryHive>(parts[0], ignoreCase: true, out var hive) ||
            hive is not (RegistryHive.CurrentUser or RegistryHive.LocalMachine))
        {
            return false;
        }

        if (!Enum.TryParse<RegistryView>(parts[1], ignoreCase: true, out var view))
        {
            return false;
        }

        var subKeyPath = parts[2].Trim('\\');
        var candidate = new RegistryKeyReference(hive, view, subKeyPath);
        if (!IsAllowedForDeletion(candidate))
        {
            return false;
        }

        reference = candidate;
        return true;
    }

    public static bool IsAllowedForDeletion(RegistryKeyReference reference)
    {
        if (reference.Hive is not (RegistryHive.CurrentUser or RegistryHive.LocalMachine))
        {
            return false;
        }

        var subKey = reference.SubKeyPath.Trim('\\');
        if (string.IsNullOrWhiteSpace(subKey) || subKey.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        // Allow an exact Uninstall subkey leaf (never the Uninstall parent itself).
        const string uninstallPrefix = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
        const string wowUninstallPrefix = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";
        if (subKey.StartsWith(uninstallPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var leaf = subKey[uninstallPrefix.Length..];
            return !string.IsNullOrWhiteSpace(leaf) && !leaf.Contains('\\');
        }

        if (subKey.StartsWith(wowUninstallPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var leaf = subKey[wowUninstallPrefix.Length..];
            return !string.IsNullOrWhiteSpace(leaf) && !leaf.Contains('\\');
        }

        // Allow HKCU/HKLM SOFTWARE\<App> or SOFTWARE\<Vendor>\<App> (and WOW6432Node equivalent),
        // strictly excluding Windows/Microsoft/system branches.
        string rest;
        if (subKey.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
        {
            rest = subKey[@"SOFTWARE\WOW6432Node\".Length..];
        }
        else if (subKey.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase))
        {
            rest = subKey[@"SOFTWARE\".Length..];
        }
        else
        {
            return false;
        }

        var segments = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length is < 1 or > 2)
        {
            return false;
        }

        var top = segments[0];
        if (BlockedSoftwareTopSegments.Any(blocked => top.Equals(blocked, StringComparison.OrdinalIgnoreCase)))
        {
            // Never allow deleting top-level Microsoft/Windows/system keys.
            // Even a 2nd-level key under Microsoft/Windows is blocked to stay conservative.
            return false;
        }

        return true;
    }

    public static bool KeyExists(RegistryKeyReference reference)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(reference.Hive, reference.View);
            using var key = baseKey.OpenSubKey(reference.SubKeyPath, writable: false);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public async Task<RegistryDeleteOutcome> BackupAndDeleteKeyAsync(
        RegistryKeyReference reference,
        string appName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var record = new DeleteRecord
        {
            Kind = "Registry",
            TargetName = appName,
            TargetPath = reference.FullDisplayPath,
            Method = "RegistryBackupAndDelete"
        };

        try
        {
            if (!IsAllowedForDeletion(reference))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
            }

            if (_deleteOverride is null && !KeyExists(reference))
            {
                record.Outcome = "Already removed";
                await _historyService.AppendAsync(record, cancellationToken);
                return new RegistryDeleteOutcome(true, string.Empty, record);
            }

            Directory.CreateDirectory(_backupsRoot);
            SafePath.RejectReparsePoints(_backupsRoot);
            var safeLabel = SafePath.FileSegment($"{appName}-{Path.GetFileName(reference.SubKeyPath)}");
            if (string.IsNullOrWhiteSpace(safeLabel)) safeLabel = "registry-key";
            if (safeLabel.Length > 60) safeLabel = safeLabel[..60];
            var backupPath = SafePath.RequireInside(
                _backupsRoot,
                Path.Combine(_backupsRoot, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{safeLabel}-{Guid.NewGuid().ToString("N")[..6]}.reg"));

            var backedUp = _exportOverride is not null
                ? await _exportOverride(reference, backupPath, cancellationToken)
                : await ExportKeyAsync(reference, backupPath, cancellationToken);

            if (!backedUp)
            {
                throw new IOException(LocalizationService.Current.Get("DeleteRegistryBackupFailed"));
            }

            if (_deleteOverride is not null)
            {
                _deleteOverride(reference);
            }
            else
            {
                DeleteRegistrySubKeyTree(reference);
            }

            record.Outcome = $"Removed (backup: {Path.GetFileName(backupPath)})";
            await _historyService.AppendAsync(record, cancellationToken);
            return new RegistryDeleteOutcome(true, backupPath, record);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            record.Outcome = "Failed";
            record.Error = exception.Message;
            try
            {
                await _historyService.AppendAsync(record, CancellationToken.None);
            }
            catch
            {
            }

            return new RegistryDeleteOutcome(false, string.Empty, record);
        }
    }

    private static async Task<bool> ExportKeyAsync(
        RegistryKeyReference reference,
        string backupPath,
        CancellationToken cancellationToken)
    {
        var regExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe");
        var viewArg = reference.View == RegistryView.Registry32 ? " /reg:32" : " /reg:64";
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = regExe,
                Arguments = $"export \"{reference.RegExePath}\" \"{backupPath}\" /y{viewArg}",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            await ProcessTermination.KillTreeAndWaitAsync(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return false;
        }

        return process.ExitCode == 0 && File.Exists(backupPath);
    }

    private static void DeleteRegistrySubKeyTree(RegistryKeyReference reference)
    {
        var lastSlash = reference.SubKeyPath.LastIndexOf('\\');
        if (lastSlash <= 0 || lastSlash >= reference.SubKeyPath.Length - 1)
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        var parentPath = reference.SubKeyPath[..lastSlash];
        var leafName = reference.SubKeyPath[(lastSlash + 1)..];

        using var baseKey = RegistryKey.OpenBaseKey(reference.Hive, reference.View);
        using var parentKey = baseKey.OpenSubKey(parentPath, writable: true)
            ?? throw new InvalidOperationException("Registry parent key could not be opened for writing.");
        parentKey.DeleteSubKeyTree(leafName, throwOnMissingSubKey: false);
    }
}
