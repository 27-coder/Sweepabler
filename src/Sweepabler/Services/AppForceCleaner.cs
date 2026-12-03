using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public sealed record ForceCleanPlan(
    AppRemovalPlan App,
    string? DedicatedInstallFolder,
    long InstallFolderSizeBytes,
    bool InstallFolderSkippedBecauseShared,
    RegistryKeyReference? UninstallRegistryKey)
{
    public bool HasAnyTarget => !string.IsNullOrWhiteSpace(DedicatedInstallFolder) || UninstallRegistryKey is not null;
}

public sealed record ForceCleanOutcome(
    bool Succeeded,
    bool FolderRemoved,
    bool RegistryRemoved,
    string RegistryBackupPath,
    FileDeleteOutcome? FolderDeleteOutcome,
    string ErrorMessage);

/// <summary>
/// Safe fallback when a vendor uninstaller is broken, missing, or refuses to remove an app.
/// Never touches shared install directories or protected system paths, moves dedicated app
/// folders to the Recycle Bin by default, and exports a .reg backup before deleting the
/// dead Uninstall registry key.
/// </summary>
public sealed class AppForceCleaner
{
    private readonly FileDeletionService _fileDeletionService;
    private readonly RegistryCleanupService _registryCleanupService;

    public AppForceCleaner(
        FileDeletionService? fileDeletionService = null,
        RegistryCleanupService? registryCleanupService = null)
    {
        _fileDeletionService = fileDeletionService ?? new FileDeletionService();
        _registryCleanupService = registryCleanupService ?? new RegistryCleanupService();
    }

    public static ForceCleanPlan BuildPlan(
        AppRemovalPlan app,
        IReadOnlyList<InstalledApp> allInstalledApps,
        CancellationToken cancellationToken = default)
    {
        var otherApps = allInstalledApps
            .Where(other => !string.Equals(other.RegistryPath, app.RegistryPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        string? dedicatedFolder = null;
        long folderSize = 0;
        var skippedShared = false;

        if (!string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            var expanded = Environment.ExpandEnvironmentVariables(app.InstallLocation.Trim().Trim('"'));
            try
            {
                var validated = DeleteSafetyGuard.ValidateDedicatedAppDirectory(expanded);
                if (AppLeftoverScanner.IsSharedWithRemainingApp(validated, otherApps))
                {
                    skippedShared = true;
                }
                else
                {
                    dedicatedFolder = validated;
                    folderSize = AppLeftoverScanner.MeasureDirectorySizeSafe(validated, cancellationToken);
                }
            }
            catch
            {
                // Protected, missing, or non-dedicated path — intentionally not touched.
            }
        }

        RegistryKeyReference? regKey = null;
        if (RegistryCleanupService.TryParseInstalledAppRegistryPath(app.RegistryPath, out var parsed) &&
            RegistryCleanupService.KeyExists(parsed))
        {
            regKey = parsed;
        }

        return new ForceCleanPlan(app, dedicatedFolder, folderSize, skippedShared, regKey);
    }

    public async Task<ForceCleanOutcome> ExecuteAsync(
        ForceCleanPlan plan,
        bool permanentDeleteFolder,
        CancellationToken cancellationToken)
    {
        if (AppSelfIdentity.IsSelf(plan.App.DisplayName))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        FileDeleteOutcome? folderOutcome = null;
        var folderRemoved = false;
        var registryRemoved = false;
        var backupPath = string.Empty;
        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(plan.DedicatedInstallFolder))
        {
            folderOutcome = await _fileDeletionService.DeleteDedicatedDirectoryAsync(
                plan.DedicatedInstallFolder,
                plan.InstallFolderSizeBytes,
                permanentDeleteFolder,
                cancellationToken);
            folderRemoved = folderOutcome.Succeeded;
            if (!folderRemoved)
            {
                errors.Add(folderOutcome.Record.Error);
            }
        }

        if (plan.UninstallRegistryKey is not null)
        {
            var regOutcome = await _registryCleanupService.BackupAndDeleteKeyAsync(
                plan.UninstallRegistryKey,
                plan.App.DisplayName,
                cancellationToken);
            registryRemoved = regOutcome.Succeeded;
            backupPath = regOutcome.BackupPath;
            if (!registryRemoved)
            {
                errors.Add(regOutcome.Record.Error);
            }
        }

        var succeeded = (string.IsNullOrWhiteSpace(plan.DedicatedInstallFolder) || folderRemoved) &&
                        (plan.UninstallRegistryKey is null || registryRemoved);

        return new ForceCleanOutcome(
            succeeded,
            folderRemoved,
            registryRemoved,
            backupPath,
            folderOutcome,
            string.Join(" ", errors.Where(e => !string.IsNullOrWhiteSpace(e))));
    }
}
