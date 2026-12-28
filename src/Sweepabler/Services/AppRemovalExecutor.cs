using System.Diagnostics;
using System.Security.Principal;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public enum AppRemovalStatus
{
    Removed,
    CancelledByUser,
    Failed
}

public sealed record AppRemovalOutcome(
    AppRemovalStatus Status,
    DeleteRecord Record);

/// <summary>
/// Executes a user-confirmed application removal plan one app at a time, enforces
/// timeouts and child-process tree cleanup on cancellation, verifies removal afterward,
/// and records an audit trail in <see cref="DeleteHistoryService"/>.
/// </summary>
public sealed class AppRemovalExecutor
{
    private static readonly TimeSpan UninstallTimeout = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    private readonly InstalledAppScanner _installedAppScanner;
    private readonly PackageManagerUpdateScanner _packageManagerScanner;
    private readonly DeleteHistoryService _historyService;

    public AppRemovalExecutor(
        InstalledAppScanner? installedAppScanner = null,
        PackageManagerUpdateScanner? packageManagerScanner = null,
        DeleteHistoryService? historyService = null)
    {
        _installedAppScanner = installedAppScanner ?? new InstalledAppScanner();
        _packageManagerScanner = packageManagerScanner ?? new PackageManagerUpdateScanner();
        _historyService = historyService ?? new DeleteHistoryService();
    }

    public async Task<AppRemovalOutcome> UninstallAsync(
        AppRemovalPlan plan,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (AppSelfIdentity.IsSelf(plan.DisplayName))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        var record = new DeleteRecord
        {
            Kind = "App",
            TargetName = plan.DisplayName,
            TargetPath = !string.IsNullOrWhiteSpace(plan.InstallLocation) ? plan.InstallLocation : plan.RegistryPath,
            SizeBytes = plan.EstimatedSizeBytes,
            Method = plan.Method.ToString()
        };

        try
        {
            progress.Report(LocalizationService.Current.Get("DeleteUninstalling"));
            var startInfo = BuildStartInfo(plan);
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Windows did not start the uninstaller process.");

            await WaitForProcessExitAsync(
                process,
                UninstallTimeout,
                progress,
                LocalizationService.Current.Get("DeleteStillUninstalling"),
                cancellationToken);

            var exitCode = process.ExitCode;
            record.ExitCode = exitCode;

            progress.Report(LocalizationService.Current.Get("VerifyingInstalled"));
            var stillPresent = await IsStillInstalledAsync(plan, cancellationToken);

            // Some uninstallers (e.g. NSIS self-copy helpers) exit 0 slightly before their
            // child deletes the Uninstall registry key. Poll briefly before concluding it stayed.
            if (stillPresent && IsSuccessfulUninstallExit(exitCode) && !IsPackageManagerMethod(plan.Method))
            {
                for (var attempt = 0; attempt < 6 && stillPresent; attempt++)
                {
                    await Task.Delay(500, cancellationToken);
                    stillPresent = await IsStillInstalledAsync(plan, cancellationToken);
                }
            }

            // Exit codes 1602 (ERROR_INSTALL_USEREXIT) and 1223 (ERROR_CANCELLED) indicate
            // the user clicked Cancel inside a vendor's interactive uninstaller.
            if (IsUserCancelledExit(exitCode) && stillPresent)
            {
                record.Outcome = "Cancelled by user";
                await _historyService.AppendAsync(record, cancellationToken);
                return new AppRemovalOutcome(AppRemovalStatus.CancelledByUser, record);
            }

            if (!stillPresent)
            {
                record.Outcome = exitCode is 3010 or 1641 ? "Removed; restart required" : "Removed";
                await _historyService.AppendAsync(record, cancellationToken);
                return new AppRemovalOutcome(AppRemovalStatus.Removed, record);
            }

            record.Outcome = $"App is still installed (exit code {exitCode})";
            record.Error = LocalizationService.Current.Get("DeleteAppStillInstalled");
            await _historyService.AppendAsync(record, cancellationToken);
            return new AppRemovalOutcome(AppRemovalStatus.Failed, record);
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

            return new AppRemovalOutcome(AppRemovalStatus.Failed, record);
        }
    }

    internal static ProcessStartInfo BuildStartInfo(AppRemovalPlan plan)
    {
        ProcessStartInfo startInfo;
        bool isSilent;
        bool requiresElevation;

        switch (plan.Method)
        {
            case AppRemovalMethod.Scoop:
                PackageIdentity.Require("scoop", plan.PackageId);
                startInfo = new ProcessStartInfo
                {
                    FileName = ToolLocator.PowerShellPath,
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"$ErrorActionPreference='Stop'; {ToolLocator.ScoopCommand($"scoop uninstall '{plan.PackageId.Replace("'", "''")}'")}\""
                };
                isSilent = true;
                requiresElevation = false;
                break;

            case AppRemovalMethod.Chocolatey:
                PackageIdentity.Require("choco", plan.PackageId);
                startInfo = new ProcessStartInfo
                {
                    FileName = ToolLocator.Require("choco"),
                    Arguments = $"uninstall \"{plan.PackageId}\" -y --no-progress"
                };
                isSilent = true;
                requiresElevation = true;
                break;

            case AppRemovalMethod.WinGet:
                PackageIdentity.Require("winget", plan.PackageId);
                startInfo = new ProcessStartInfo
                {
                    FileName = ToolLocator.Require("winget"),
                    Arguments = $"uninstall --id \"{plan.PackageId}\" --exact --silent --accept-source-agreements --disable-interactivity"
                };
                isSilent = true;
                requiresElevation = false;
                break;

            case AppRemovalMethod.Msi:
            case AppRemovalMethod.QuietRegistry:
            case AppRemovalMethod.Registry:
            {
                var parsed = plan.ParsedCommand
                    ?? throw new InvalidOperationException(LocalizationService.Current.Get("DeleteNoUninstaller"));
                startInfo = new ProcessStartInfo
                {
                    FileName = parsed.FileName,
                    Arguments = parsed.Arguments
                };
                isSilent = parsed.IsSilent;
                requiresElevation = true;
                break;
            }

            case AppRemovalMethod.ForceCleanOnly:
                throw new InvalidOperationException(LocalizationService.Current.Get("DeleteNoUninstaller"));

            default:
                throw new NotSupportedException($"Removal method '{plan.Method}' is not supported.");
        }

        var needsElevation = requiresElevation && !IsRunningAsAdministrator();
        startInfo.UseShellExecute = needsElevation;
        startInfo.WorkingDirectory = AppPaths.DataRoot;
        startInfo.CreateNoWindow = isSilent && !needsElevation;
        startInfo.WindowStyle = isSilent ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal;
        if (needsElevation)
        {
            startInfo.Verb = "runas";
        }

        return startInfo;
    }

    public static bool IsSuccessfulUninstallExit(int? exitCode)
    {
        // 0 = OK, 3010 / 1641 = reboot required, 1605 = MSI product already absent.
        return exitCode is 0 or 3010 or 1641 or 1605;
    }

    public static bool IsUserCancelledExit(int? exitCode)
    {
        return exitCode is 1602 or 1223;
    }

    private async Task<bool> IsStillInstalledAsync(AppRemovalPlan plan, CancellationToken cancellationToken)
    {
        if (IsPackageManagerMethod(plan.Method))
        {
            var pkgStillInstalled = await _packageManagerScanner.IsPackageInstalledAsync(
                plan.PackageProvider,
                plan.PackageId,
                cancellationToken);
            if (pkgStillInstalled)
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(plan.RegistryPath))
        {
            var currentRegistry = await Task.Run(_installedAppScanner.Scan, cancellationToken);
            return currentRegistry.Any(app =>
                string.Equals(app.RegistryPath, plan.RegistryPath, StringComparison.OrdinalIgnoreCase) ||
                (AppMatcher.Normalize(app.DisplayName).Equals(AppMatcher.Normalize(plan.DisplayName), StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(app.DisplayVersion.Trim(), plan.DisplayVersion.Trim(), StringComparison.OrdinalIgnoreCase)));
        }

        return false;
    }

    private static bool IsPackageManagerMethod(AppRemovalMethod method)
    {
        return method is AppRemovalMethod.Scoop or AppRemovalMethod.Chocolatey or AppRemovalMethod.WinGet;
    }

    private static async Task WaitForProcessExitAsync(
        Process process,
        TimeSpan timeout,
        IProgress<string> progress,
        string heartbeatMessage,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var nextHeartbeat = startedAt + HeartbeatInterval;

        try
        {
            while (!process.HasExited)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var now = DateTimeOffset.UtcNow;
                if (now - startedAt > timeout)
                {
                    await ProcessTermination.KillTreeAndWaitAsync(process);
                    throw new TimeoutException(LocalizationService.Current.Get("DeleteUninstallerTimedOut"));
                }

                if (now >= nextHeartbeat)
                {
                    progress.Report(heartbeatMessage);
                    nextHeartbeat = now + HeartbeatInterval;
                }

                await Task.Delay(500, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            await ProcessTermination.KillTreeAndWaitAsync(process);
            throw;
        }
    }

    private static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
