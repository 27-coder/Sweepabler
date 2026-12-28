using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public sealed record PatchExecutionOutcome(
    bool Succeeded,
    PatchRecord Record,
    string ErrorMessage = "");

public interface IPatchSystemWriter
{
    Task<bool> ExportRegistryBackupAsync(RegistryHive hive, RegistryView view, string subKeyPath, string backupPath, CancellationToken cancellationToken);
    void SetRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName, RegistryValueKind valueKind, object value);
    void DeleteRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName);
    void DeleteRegistrySubKeyTree(RegistryHive hive, RegistryView view, string subKeyPath);
    void DeleteRegistryKeyIfEmpty(RegistryHive hive, RegistryView view, string subKeyPath);
    Task<bool> SetServiceStartTypeAsync(string serviceName, int startValue, bool stopIfDisabling, CancellationToken cancellationToken);
    Task<bool> SetScheduledTaskEnabledAsync(string taskPath, bool enabled, CancellationToken cancellationToken);
    Task<bool> RemoveAppxPackageAsync(string packageFullName, CancellationToken cancellationToken);
    Task<bool> RemoveProvisionedAppxPackageAsync(string packageName, CancellationToken cancellationToken);
    Task<int> RunUninstallExecutableAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken);
    void ClearEdgeNoRemoveFlag();
    Task CleanupOneDriveRemnantsAsync(CancellationToken cancellationToken);
    void CleanupOrphanedAppShortcuts(string executableFileName);
}

/// <summary>
/// Executes confirmed Patch operations with mandatory .reg backups before any registry write,
/// exact prior-state capture for deterministic rollback, post-apply live verification, and
/// hard PatchSafetyGuard enforcement.
/// </summary>
public sealed class WindowsPatchExecutor
{
    private readonly IPatchSystemProbe _probe;
    private readonly IPatchSystemWriter _writer;
    private readonly PatchHistoryService _historyService;
    private readonly WindowsPatchScanner _scanner;
    private readonly string _backupsRoot;

    public WindowsPatchExecutor(
        IPatchSystemProbe? probe = null,
        IPatchSystemWriter? writer = null,
        PatchHistoryService? historyService = null,
        string? backupsRoot = null)
    {
        _probe = probe ?? new WindowsPatchSystemProbe();
        _writer = writer ?? new WindowsPatchSystemWriter();
        _historyService = historyService ?? new PatchHistoryService();
        _scanner = new WindowsPatchScanner(_probe);
        _backupsRoot = backupsRoot ?? AppPaths.PatchBackupsRoot;
    }

    public async Task<PatchExecutionOutcome> ApplyControlAsync(
        PatchControlSpec spec,
        string sessionId,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var title = LocalizationService.Current.Get(spec.TitleKey);
        var record = new PatchRecord
        {
            SessionId = sessionId,
            Kind = "Control",
            ItemId = spec.Id,
            TargetName = title,
            Action = "Apply",
            Reversible = true
        };

        try
        {
            // 1. Validate every rule against PatchSafetyGuard BEFORE touching anything.
            ValidateControlSpec(spec);

            // 2. Capture exact prior registry state and back up every existing key to .reg first.
            progress.Report(LocalizationService.Current.Get("PatchBackingUp"));
            var distinctKeys = spec.RegistryRules
                .Select(r => (r.Hive, r.View, r.SubKeyPath))
                .Distinct()
                .ToList();

            foreach (var (hive, view, subKeyPath) in distinctKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var probeKey = _probe.ReadRegistryValue(hive, view, subKeyPath, string.Empty);
                if (!probeKey.KeyExists)
                {
                    // Check via a value from this key in case default value doesn't exist.
                    var firstRule = spec.RegistryRules.First(r => r.Hive == hive && r.View == view && r.SubKeyPath == subKeyPath);
                    probeKey = _probe.ReadRegistryValue(hive, view, subKeyPath, firstRule.ValueName);
                }

                if (!probeKey.KeyExists)
                {
                    continue;
                }

                var backupPath = BuildBackupFilePath(spec.Id, subKeyPath);
                var exported = await _writer.ExportRegistryBackupAsync(hive, view, subKeyPath, backupPath, cancellationToken);
                if (!exported)
                {
                    throw new IOException(LocalizationService.Current.Get("PatchBackupFailed"));
                }

                record.BackupRegPaths.Add(backupPath);
            }

            foreach (var rule in spec.RegistryRules)
            {
                var before = _probe.ReadRegistryValue(rule.Hive, rule.View, rule.SubKeyPath, rule.ValueName);
                record.RegistrySnapshots.Add(new RegistryValueSnapshot
                {
                    Hive = rule.Hive.ToString(),
                    View = rule.View.ToString(),
                    SubKeyPath = rule.SubKeyPath,
                    ValueName = rule.ValueName,
                    KeyExistedBefore = before.KeyExists,
                    ValueExistedBefore = before.ValueExists,
                    PreviousValueKind = before.ValueExists ? before.Kind.ToString() : string.Empty,
                    PreviousValueText = before.ValueExists ? Convert.ToString(before.Value, CultureInfo.InvariantCulture) : null,
                    DeleteKeyOnRevert = rule.DeleteKeyOnRevert
                });
            }

            foreach (var serviceName in spec.DisableServices)
            {
                var startType = _probe.ReadServiceStartType(serviceName);
                record.ServiceSnapshots.Add(new ServiceStartSnapshot
                {
                    ServiceName = serviceName,
                    ExistedBefore = startType.HasValue,
                    PreviousStartValue = startType
                });
            }

            if (spec.DisableScheduledTasks.Count > 0)
            {
                var taskStates = await _probe.QueryScheduledTasksAsync(spec.DisableScheduledTasks, cancellationToken);
                foreach (var taskPath in spec.DisableScheduledTasks)
                {
                    var existed = taskStates.TryGetValue(taskPath, out var enabled);
                    record.TaskSnapshots.Add(new ScheduledTaskSnapshot
                    {
                        TaskPath = taskPath,
                        ExistedBefore = existed,
                        WasEnabledBefore = existed && enabled
                    });
                }
            }

            // 3. Apply registry policies, services, scheduled tasks, and companion Appx packages.
            progress.Report(LocalizationService.Current.Get("PatchApplying"));
            foreach (var rule in spec.RegistryRules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _writer.SetRegistryValue(rule.Hive, rule.View, rule.SubKeyPath, rule.ValueName, rule.ValueKind, rule.PatchedValue);
            }

            foreach (var serviceSnap in record.ServiceSnapshots.Where(s => s.ExistedBefore))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _writer.SetServiceStartTypeAsync(serviceSnap.ServiceName, startValue: 4, stopIfDisabling: true, cancellationToken);
            }

            foreach (var taskSnap in record.TaskSnapshots.Where(t => t.ExistedBefore && t.WasEnabledBefore))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _writer.SetScheduledTaskEnabledAsync(taskSnap.TaskPath, enabled: false, cancellationToken);
            }

            if (spec.CompanionAppxNames.Count > 0)
            {
                var appx = await _probe.QueryAppxInventoryAsync(cancellationToken);
                foreach (var pkg in appx.Installed.Where(p =>
                             spec.CompanionAppxNames.Any(pat => p.Name.Equals(pat, StringComparison.OrdinalIgnoreCase))))
                {
                    var safeFullName = PatchSafetyGuard.RequireSafeAppxIdentifier(pkg.PackageFullName);
                    await _writer.RemoveAppxPackageAsync(safeFullName, cancellationToken);
                }

                foreach (var prov in appx.Provisioned.Where(p =>
                             spec.CompanionAppxNames.Any(pat => p.DisplayName.Equals(pat, StringComparison.OrdinalIgnoreCase))))
                {
                    var safeProvName = PatchSafetyGuard.RequireSafeAppxIdentifier(prov.PackageName);
                    await _writer.RemoveProvisionedAppxPackageAsync(safeProvName, cancellationToken);
                }
            }

            // 4. Re-verify live state — never assume success without reading back.
            progress.Report(LocalizationService.Current.Get("VerifyingInstalled"));
            var verified = await _scanner.ScanSingleControlAsync(spec, cancellationToken);
            if (verified.Status == PatchControlStatus.LockedOff)
            {
                record.Outcome = "Applied";
                await _historyService.AppendAsync(record, cancellationToken);
                return new PatchExecutionOutcome(true, record);
            }

            record.Outcome = $"Partially applied ({verified.MatchedChecks}/{verified.TotalChecks})";
            record.Error = string.Format(
                LocalizationService.Current.Get("PatchPartialVerifyError"),
                verified.MatchedChecks,
                verified.TotalChecks);
            await _historyService.AppendAsync(record, cancellationToken);
            return new PatchExecutionOutcome(false, record, record.Error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            record.Outcome = "Failed";
            record.Error = exception.Message;
            record.Reversible = false;
            await TryAppendHistoryAsync(record);
            return new PatchExecutionOutcome(false, record, exception.Message);
        }
    }

    public async Task<PatchExecutionOutcome> RevertRecordAsync(
        PatchRecord original,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var revertRecord = new PatchRecord
        {
            SessionId = original.SessionId,
            Kind = "Revert",
            ItemId = original.ItemId,
            TargetName = original.TargetName,
            Action = "Revert",
            Reversible = false
        };

        try
        {
            progress.Report(LocalizationService.Current.Get("PatchReverting"));

            // Restore registry values in reverse order.
            for (var index = original.RegistrySnapshots.Count - 1; index >= 0; index--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var snap = original.RegistrySnapshots[index];
                if (!Enum.TryParse<RegistryHive>(snap.Hive, ignoreCase: true, out var hive) ||
                    !Enum.TryParse<RegistryView>(snap.View, ignoreCase: true, out var view) ||
                    !PatchSafetyGuard.IsAllowedRegistryTarget(hive, snap.SubKeyPath))
                {
                    throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
                }

                if (snap.DeleteKeyOnRevert && !snap.KeyExistedBefore)
                {
                    // Remove the key created solely for this tweak (e.g. Classic Context Menu CLSID).
                    var parentToRemove = snap.SubKeyPath.EndsWith(@"\InprocServer32", StringComparison.OrdinalIgnoreCase)
                        ? snap.SubKeyPath[..^@"\InprocServer32".Length]
                        : snap.SubKeyPath;
                    if (PatchSafetyGuard.IsAllowedRegistryTarget(hive, parentToRemove))
                    {
                        _writer.DeleteRegistrySubKeyTree(hive, view, parentToRemove);
                    }
                }
                else if (!snap.ValueExistedBefore)
                {
                    _writer.DeleteRegistryValue(hive, view, snap.SubKeyPath, snap.ValueName);
                }
                else if (Enum.TryParse<RegistryValueKind>(snap.PreviousValueKind, ignoreCase: true, out var kind))
                {
                    var restoredValue = ParseSnapshotValue(kind, snap.PreviousValueText);
                    _writer.SetRegistryValue(hive, view, snap.SubKeyPath, snap.ValueName, kind, restoredValue);
                }
            }

            // Clean up any policy key we created from scratch once all its values are removed.
            var createdKeys = original.RegistrySnapshots
                .Where(s => !s.KeyExistedBefore && !s.DeleteKeyOnRevert)
                .Select(s => (s.Hive, s.View, s.SubKeyPath))
                .Distinct()
                .OrderByDescending(k => k.SubKeyPath.Length);
            foreach (var (hiveName, viewName, subKeyPath) in createdKeys)
            {
                if (Enum.TryParse<RegistryHive>(hiveName, ignoreCase: true, out var hive) &&
                    Enum.TryParse<RegistryView>(viewName, ignoreCase: true, out var view) &&
                    PatchSafetyGuard.IsAllowedRegistryTarget(hive, subKeyPath))
                {
                    _writer.DeleteRegistryKeyIfEmpty(hive, view, subKeyPath);
                }
            }

            foreach (var serviceSnap in original.ServiceSnapshots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!serviceSnap.ExistedBefore || !serviceSnap.PreviousStartValue.HasValue) continue;
                if (!PatchSafetyGuard.IsAllowedManagedService(serviceSnap.ServiceName))
                {
                    throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
                }

                await _writer.SetServiceStartTypeAsync(
                    serviceSnap.ServiceName,
                    serviceSnap.PreviousStartValue.Value,
                    stopIfDisabling: false,
                    cancellationToken);
            }

            foreach (var taskSnap in original.TaskSnapshots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!taskSnap.ExistedBefore || !taskSnap.WasEnabledBefore) continue;
                if (!PatchSafetyGuard.IsAllowedScheduledTaskPath(taskSnap.TaskPath))
                {
                    throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
                }

                await _writer.SetScheduledTaskEnabledAsync(taskSnap.TaskPath, enabled: true, cancellationToken);
            }

            await _historyService.MarkRevertedAsync(original.ItemId, original.SessionId, cancellationToken);
            revertRecord.Outcome = "Reverted";
            await _historyService.AppendAsync(revertRecord, cancellationToken);
            return new PatchExecutionOutcome(true, revertRecord);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            revertRecord.Outcome = "Failed";
            revertRecord.Error = exception.Message;
            await TryAppendHistoryAsync(revertRecord);
            return new PatchExecutionOutcome(false, revertRecord, exception.Message);
        }
    }

    public async Task<PatchExecutionOutcome> RemoveAppAsync(
        DetectedPatchApp detected,
        bool deprovision,
        string sessionId,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var record = new PatchRecord
        {
            SessionId = sessionId,
            Kind = "App",
            ItemId = detected.Spec.Id,
            TargetName = detected.Spec.DisplayName,
            Action = "Remove",
            Reversible = false
        };

        try
        {
            progress.Report(LocalizationService.Current.Get("DeleteUninstalling"));

            switch (detected.Spec.Kind)
            {
                case PatchAppKind.EdgeBrowser:
                    await RemoveEdgeBrowserAsync(detected, deprovision, sessionId, progress, cancellationToken);
                    break;

                case PatchAppKind.OneDrive:
                    await RemoveOneDriveAsync(detected, deprovision, sessionId, progress, cancellationToken);
                    break;

                default:
                    await RemoveAppxPackagesAsync(detected, deprovision, cancellationToken);
                    break;
            }

            progress.Report(LocalizationService.Current.Get("VerifyingInstalled"));
            var after = await _scanner.ScanSingleAppAsync(detected.Spec, cancellationToken);
            var verifiedRemoved = after.Status == PatchAppStatus.Removed ||
                                  (!deprovision && after.Status == PatchAppStatus.ProvisionedOnly);
            if (verifiedRemoved)
            {
                record.Outcome = "Removed";
                await _historyService.AppendAsync(record, cancellationToken);
                return new PatchExecutionOutcome(true, record);
            }

            record.Outcome = "Still present after removal attempt";
            record.Error = detected.Spec.Kind == PatchAppKind.EdgeBrowser
                ? LocalizationService.Current.Get("PatchEdgeStillPresent")
                : LocalizationService.Current.Get("DeleteAppStillInstalled");
            await _historyService.AppendAsync(record, cancellationToken);
            return new PatchExecutionOutcome(false, record, record.Error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            record.Outcome = "Failed";
            record.Error = exception.Message;
            await TryAppendHistoryAsync(record);
            return new PatchExecutionOutcome(false, record, exception.Message);
        }
    }

    private async Task RemoveEdgeBrowserAsync(
        DetectedPatchApp detected,
        bool deprovision,
        string sessionId,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (detected.InstalledPackages.Count > 0 || detected.ProvisionedPackages.Count > 0)
        {
            await RemoveAppxPackagesAsync(detected, deprovision, cancellationToken);
        }

        var setupPath = detected.UninstallerPath;
        if (!string.IsNullOrWhiteSpace(setupPath))
        {
            if (PatchSafetyGuard.IsProtectedEdgePath(setupPath))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
            }

            _writer.ClearEdgeNoRemoveFlag();
            await _writer.RunUninstallExecutableAsync(
                setupPath,
                "--uninstall --system-level --verbose-logging --force-uninstall",
                TimeSpan.FromMinutes(5),
                cancellationToken);
        }

        // Lock EdgeUpdate Browser GUID only (leaves WebView2 & EdgeCore intact) so Windows Update
        // does not silently reinstall Edge browser behind the user's back.
        var edgeLockControl = WindowsPatchCatalog.Controls.FirstOrDefault(c => c.Id == "edge-block-reinstall");
        if (edgeLockControl is not null)
        {
            await ApplyControlAsync(edgeLockControl, sessionId, progress, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(_probe.FindEdgeExecutablePath()))
        {
            _writer.CleanupOrphanedAppShortcuts("msedge.exe");
        }
    }

    private async Task RemoveOneDriveAsync(
        DetectedPatchApp detected,
        bool deprovision,
        string sessionId,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(detected.ExecutablePath))
        {
            if (string.IsNullOrWhiteSpace(detected.UninstallerPath))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("DeleteNoUninstaller"));
            }

            await _writer.RunUninstallExecutableAsync(
                detected.UninstallerPath,
                "/uninstall",
                TimeSpan.FromMinutes(5),
                cancellationToken);
        }

        if (detected.InstalledPackages.Count > 0 || detected.ProvisionedPackages.Count > 0)
        {
            await RemoveAppxPackagesAsync(detected, deprovision, cancellationToken);
        }

        await _writer.CleanupOneDriveRemnantsAsync(cancellationToken);
        _writer.CleanupOrphanedAppShortcuts("OneDrive.exe");

        var oneDriveLock = WindowsPatchCatalog.Controls.FirstOrDefault(c => c.Id == "block-onedrive-sync");
        if (oneDriveLock is not null)
        {
            await ApplyControlAsync(oneDriveLock, sessionId, progress, cancellationToken);
        }
    }

    private async Task RemoveAppxPackagesAsync(DetectedPatchApp detected, bool deprovision, CancellationToken cancellationToken)
    {
        foreach (var pkg in detected.InstalledPackages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var safeFull = PatchSafetyGuard.RequireSafeAppxIdentifier(pkg.PackageFullName);
            await _writer.RemoveAppxPackageAsync(safeFull, cancellationToken);
        }

        if (deprovision)
        {
            foreach (var prov in detected.ProvisionedPackages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var safeProv = PatchSafetyGuard.RequireSafeAppxIdentifier(prov.PackageName);
                await _writer.RemoveProvisionedAppxPackageAsync(safeProv, cancellationToken);
            }
        }
    }

    public static void RestartExplorerSafe()
    {
        foreach (var proc in Process.GetProcessesByName("explorer"))
        {
            try
            {
                proc.Kill();
                proc.WaitForExit(3000);
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }

        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (File.Exists(explorerPath))
        {
            Process.Start(new ProcessStartInfo(explorerPath) { UseShellExecute = true });
        }
    }

    private static void ValidateControlSpec(PatchControlSpec spec)
    {
        foreach (var rule in spec.RegistryRules)
        {
            if (!PatchSafetyGuard.IsAllowedRegistryTarget(rule.Hive, rule.SubKeyPath))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
            }
        }

        foreach (var serviceName in spec.DisableServices)
        {
            if (!PatchSafetyGuard.IsAllowedManagedService(serviceName))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
            }
        }

        foreach (var taskPath in spec.DisableScheduledTasks)
        {
            if (!PatchSafetyGuard.IsAllowedScheduledTaskPath(taskPath))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
            }
        }

        foreach (var appx in spec.CompanionAppxNames)
        {
            PatchSafetyGuard.RequireSafeAppxIdentifier(appx);
        }
    }

    private string BuildBackupFilePath(string controlId, string subKeyPath)
    {
        Directory.CreateDirectory(_backupsRoot);
        SafePath.RejectReparsePoints(_backupsRoot);
        var safeLabel = SafePath.FileSegment($"{controlId}-{Path.GetFileName(subKeyPath)}");
        if (string.IsNullOrWhiteSpace(safeLabel)) safeLabel = "patch";
        if (safeLabel.Length > 60) safeLabel = safeLabel[..60];
        return SafePath.RequireInside(
            _backupsRoot,
            Path.Combine(_backupsRoot, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{safeLabel}-{Guid.NewGuid().ToString("N")[..6]}.reg"));
    }

    private static object ParseSnapshotValue(RegistryValueKind kind, string? text)
    {
        var raw = text ?? string.Empty;
        return kind switch
        {
            RegistryValueKind.DWord => int.Parse(raw, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(raw, CultureInfo.InvariantCulture),
            _ => raw
        };
    }

    private async Task TryAppendHistoryAsync(PatchRecord record)
    {
        try
        {
            await _historyService.AppendAsync(record, CancellationToken.None);
        }
        catch
        {
        }
    }
}

internal sealed class WindowsPatchSystemWriter : IPatchSystemWriter
{
    public async Task<bool> ExportRegistryBackupAsync(
        RegistryHive hive,
        RegistryView view,
        string subKeyPath,
        string backupPath,
        CancellationToken cancellationToken)
    {
        var hivePrefix = hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
        var regPath = $@"{hivePrefix}\{subKeyPath}";
        var regExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe");
        var viewArg = view == RegistryView.Registry32 ? " /reg:32" : " /reg:64";

        var exit = await RunProcessAsync(regExe, $"export \"{regPath}\" \"{backupPath}\" /y{viewArg}", TimeSpan.FromSeconds(30), cancellationToken);
        return exit == 0 && File.Exists(backupPath);
    }

    public void SetRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName, RegistryValueKind valueKind, object value)
    {
        if (!PatchSafetyGuard.IsAllowedRegistryTarget(hive, subKeyPath))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var key = baseKey.CreateSubKey(subKeyPath, writable: true)
            ?? throw new InvalidOperationException($"Could not open registry key '{subKeyPath}'.");
        key.SetValue(valueName, value, valueKind);
    }

    public void DeleteRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
    {
        if (!PatchSafetyGuard.IsAllowedRegistryTarget(hive, subKeyPath))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var key = baseKey.OpenSubKey(subKeyPath, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void DeleteRegistrySubKeyTree(RegistryHive hive, RegistryView view, string subKeyPath)
    {
        if (!PatchSafetyGuard.IsAllowedRegistryTarget(hive, subKeyPath))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        var lastSlash = subKeyPath.LastIndexOf('\\');
        if (lastSlash <= 0 || lastSlash >= subKeyPath.Length - 1) return;
        var parentPath = subKeyPath[..lastSlash];
        var leaf = subKeyPath[(lastSlash + 1)..];
        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var parent = baseKey.OpenSubKey(parentPath, writable: true);
        parent?.DeleteSubKeyTree(leaf, throwOnMissingSubKey: false);
    }

    public void DeleteRegistryKeyIfEmpty(RegistryHive hive, RegistryView view, string subKeyPath)
    {
        if (!PatchSafetyGuard.IsAllowedRegistryTarget(hive, subKeyPath))
        {
            return;
        }

        var lastSlash = subKeyPath.LastIndexOf('\\');
        if (lastSlash <= 0 || lastSlash >= subKeyPath.Length - 1) return;
        var parentPath = subKeyPath[..lastSlash];
        var leaf = subKeyPath[(lastSlash + 1)..];

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using (var key = baseKey.OpenSubKey(subKeyPath, writable: false))
            {
                if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0)
                {
                    return;
                }
            }

            using var parent = baseKey.OpenSubKey(parentPath, writable: true);
            parent?.DeleteSubKey(leaf, throwOnMissingSubKey: false);
        }
        catch
        {
        }
    }

    public async Task<bool> SetServiceStartTypeAsync(string serviceName, int startValue, bool stopIfDisabling, CancellationToken cancellationToken)
    {
        if (!PatchSafetyGuard.IsAllowedManagedService(serviceName))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        var scExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
        var mode = startValue switch
        {
            2 => "auto",
            3 => "demand",
            4 => "disabled",
            _ => "demand"
        };

        var configExit = await RunProcessAsync(scExe, $"config \"{serviceName}\" start= {mode}", TimeSpan.FromSeconds(30), cancellationToken);
        if (stopIfDisabling && startValue == 4)
        {
            // Exit code 1062 means already stopped — that's fine.
            await RunProcessAsync(scExe, $"stop \"{serviceName}\"", TimeSpan.FromSeconds(30), cancellationToken);
        }

        return configExit == 0;
    }

    public async Task<bool> SetScheduledTaskEnabledAsync(string taskPath, bool enabled, CancellationToken cancellationToken)
    {
        if (!PatchSafetyGuard.IsAllowedScheduledTaskPath(taskPath))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        var idx = taskPath.LastIndexOf('\\');
        if (idx <= 0) return false;
        var folder = taskPath[..(idx + 1)].Replace("'", "''");
        var name = taskPath[(idx + 1)..].Replace("'", "''");
        var verb = enabled ? "Enable-ScheduledTask" : "Disable-ScheduledTask";
        var script = $"{verb} -TaskPath '{folder}' -TaskName '{name}' -ErrorAction Stop | Out-Null";
        var exit = await RunPowerShellCommandAsync(script, TimeSpan.FromSeconds(45), cancellationToken);
        return exit == 0;
    }

    public async Task<bool> RemoveAppxPackageAsync(string packageFullName, CancellationToken cancellationToken)
    {
        var safe = PatchSafetyGuard.RequireSafeAppxIdentifier(packageFullName).Replace("'", "''");
        var script = $"try {{ Remove-AppxPackage -Package '{safe}' -AllUsers -ErrorAction Stop }} catch {{ }}; " +
                     $"try {{ Remove-AppxPackage -Package '{safe}' -ErrorAction Stop }} catch {{ }}";
        var exit = await RunPowerShellCommandAsync(script, TimeSpan.FromMinutes(3), cancellationToken);
        return exit == 0;
    }

    public async Task<bool> RemoveProvisionedAppxPackageAsync(string packageName, CancellationToken cancellationToken)
    {
        var safe = PatchSafetyGuard.RequireSafeAppxIdentifier(packageName).Replace("'", "''");
        var script = $"try {{ Remove-AppxProvisionedPackage -Online -PackageName '{safe}' -ErrorAction Stop | Out-Null }} catch {{ }}";
        var exit = await RunPowerShellCommandAsync(script, TimeSpan.FromMinutes(3), cancellationToken);
        return exit == 0;
    }

    public async Task<int> RunUninstallExecutableAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        return await RunProcessAsync(fileName, arguments, timeout, cancellationToken);
    }

    public void ClearEdgeNoRemoveFlag()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Edge", writable: true);
            key?.DeleteValue("NoRemove", throwOnMissingValue: false);
        }
        catch
        {
        }
    }

    public async Task CleanupOneDriveRemnantsAsync(CancellationToken cancellationToken)
    {
        // Remove stale HKCU\Run\OneDrive autostart value left behind by OneDriveSetup.exe /uninstall.
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var runKey = baseKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (runKey is not null)
            {
                foreach (var name in runKey.GetValueNames().Where(n => n.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    runKey.DeleteValue(name, throwOnMissingValue: false);
                }
            }
        }
        catch
        {
        }

        // Disable leftover OneDrive scheduled tasks (update/reporting/startup) so it does not silently return.
        const string disableTasksScript = """
            try {
                Get-ScheduledTask -TaskName 'OneDrive*' -ErrorAction Stop | Disable-ScheduledTask -ErrorAction SilentlyContinue | Out-Null
            } catch { }
            """;
        await RunPowerShellCommandAsync(disableTasksScript, TimeSpan.FromSeconds(30), cancellationToken);
    }

    public void CleanupOrphanedAppShortcuts(string executableFileName)
    {
        if (string.IsNullOrWhiteSpace(executableFileName)) return;
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        }
        .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
        .Distinct(StringComparer.OrdinalIgnoreCase);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var root in roots)
        {
            var dirs = new List<string> { root };
            try { dirs.AddRange(Directory.EnumerateDirectories(root, "*", options)); } catch { }

            foreach (var dir in dirs)
            {
                IEnumerable<string> links;
                try { links = Directory.EnumerateFiles(dir, "*.lnk", options).ToList(); }
                catch { continue; }

                foreach (var lnk in links)
                {
                    try
                    {
                        var target = ResolveShortcutTargetSafe(lnk);
                        if (string.IsNullOrWhiteSpace(target) ||
                            PatchSafetyGuard.IsProtectedEdgePath(target) ||
                            !Path.GetFileName(target).Equals(executableFileName, StringComparison.OrdinalIgnoreCase) ||
                            File.Exists(target))
                        {
                            continue;
                        }

                        if ((File.GetAttributes(lnk) & FileAttributes.ReparsePoint) != 0) continue;
                        File.Delete(lnk);
                        DeleteSafetyGuard.TryRemoveEmptyStartMenuSubfolder(lnk, root);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }

    private static string ResolveShortcutTargetSafe(string lnkPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return string.Empty;
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return string.Empty;
            shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            return shortcut?.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (shortcut is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    private static async Task<int> RunPowerShellCommandAsync(string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = WindowsSetupToolHost.PowerShellStart(script);
        return await RunStartInfoAsync(start, timeout, cancellationToken);
    }

    private static async Task<int> RunProcessAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = AppPaths.DataRoot
        };
        return await RunStartInfoAsync(start, timeout, cancellationToken);
    }

    private static async Task<int> RunStartInfoAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken cancellationToken)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WindowStyle = ProcessWindowStyle.Hidden;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            await ProcessTermination.KillTreeAndWaitAsync(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return -1;
        }
    }
}
