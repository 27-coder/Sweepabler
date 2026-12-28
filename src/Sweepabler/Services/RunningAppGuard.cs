using System.Diagnostics;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater.Services;

public static class RunningAppGuard
{
    private static readonly HashSet<string> SharedSystemExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "msiexec.exe",
        "rundll32.exe",
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "explorer.exe",
        "wscript.exe",
        "cscript.exe",
        "mshta.exe",
        "regsvr32.exe"
    };

    // Multi-instance runtimes/shells that should only be matched by exact dedicated
    // install directory, never by a generic process-name fallback alone.
    private static readonly HashSet<string> SharedRuntimeProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "python",
        "pythonw",
        "java",
        "javaw",
        "node",
        "dotnet",
        "ruby",
        "perl",
        "pwsh",
        "powershell",
        "cmd",
        "conhost",
        "wsl",
        "bash",
        "sh"
    };

    public static string FindBlockingProcess(UpdateCandidateViewModel candidate)
    {
        var processes = FindBlockingProcesses(candidate);
        try
        {
            return processes.Count > 0 ? processes[0].ProcessName : string.Empty;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>
    /// Returns the live processes that belong to this candidate's installed app and
    /// would block its installer. The caller owns the returned processes and must
    /// dispose them (TryForceCloseAsync does this for you). Süpürücü's own process
    /// and critical Windows system processes are never included.
    /// </summary>
    public static IReadOnlyList<Process> FindBlockingProcesses(UpdateCandidateViewModel candidate)
    {
        return FindBlockingProcesses(
            candidate.Name,
            candidate.InstallLocation,
            candidate.DisplayIcon,
            candidate.UninstallString);
    }

    public static IReadOnlyList<Process> FindBlockingProcesses(
        string displayName,
        string installLocationPath,
        string displayIcon,
        string uninstallString)
    {
        var installLocation = NormalizeDedicatedDirectory(installLocationPath);
        var iconPath = NormalizeAppExecutable(AppPathResolver.ExtractExecutablePath(displayIcon));
        var uninstallPath = NormalizeAppExecutable(AppPathResolver.ExtractExecutablePath(uninstallString));
        var currentProcessId = Environment.ProcessId;

        var matches = new List<Process>();
        foreach (var process in Process.GetProcesses())
        {
            var keep = false;
            try
            {
                if (process.Id != currentProcessId &&
                    !FileLockInspector.IsCriticalOrSelfProcess(process.Id, process.ProcessName))
                {
                    string? processPath = null;
                    try
                    {
                        processPath = process.MainModule?.FileName;
                    }
                    catch
                    {
                        // Protected system processes deny MainModule; handled safely below.
                    }

                    keep = IsBlockingMatch(
                        process.Id,
                        process.ProcessName,
                        processPath,
                        displayName,
                        installLocation,
                        iconPath,
                        uninstallPath);
                }
            }
            catch
            {
                keep = false;
            }

            if (keep)
            {
                matches.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        return matches;
    }

    /// <summary>
    /// Force-terminates the given processes (and their child trees) and waits briefly
    /// for them to exit. Returns true if all of them are gone. Disposes every process.
    /// </summary>
    public static async Task<bool> TryForceCloseAsync(IReadOnlyList<Process> processes, CancellationToken cancellationToken)
    {
        foreach (var process in processes)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Already exited, or access denied — re-checked below via HasExited.
            }
        }

        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!processes.All(HasExitedSafe) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200, cancellationToken);
            }

            return processes.All(HasExitedSafe);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    internal static bool IsBlockingMatch(
        int processId,
        string rawProcessName,
        string? processPath,
        string displayName,
        string normalizedInstallLocation,
        string normalizedIconPath,
        string normalizedUninstallPath)
    {
        if (FileLockInspector.IsCriticalOrSelfProcess(processId, rawProcessName))
        {
            return false;
        }

        var hasProcessPath = !string.IsNullOrWhiteSpace(processPath);
        if (hasProcessPath)
        {
            string normalizedProcessPath;
            try
            {
                normalizedProcessPath = Path.GetFullPath(processPath!);
            }
            catch
            {
                normalizedProcessPath = string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(normalizedProcessPath))
            {
                if (!string.IsNullOrWhiteSpace(normalizedInstallLocation) &&
                    normalizedProcessPath.StartsWith(normalizedInstallLocation, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(normalizedIconPath) &&
                    string.Equals(normalizedProcessPath, normalizedIconPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(normalizedUninstallPath) &&
                    string.Equals(normalizedProcessPath, normalizedUninstallPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // We know the app's dedicated install folder AND we know this process runs
                // from a completely different location — do not fall through to a name guess.
                if (!string.IsNullOrWhiteSpace(normalizedInstallLocation))
                {
                    return false;
                }
            }
        }

        var processName = AppMatcher.Normalize(rawProcessName);
        if (processName.Length < 6 || SharedRuntimeProcessNames.Contains(processName))
        {
            return false;
        }

        var cleanDisplayName = AppLeftoverScanner.StripVersionNoise(displayName);
        var normalizedDisplay = AppMatcher.Normalize(cleanDisplayName);
        if (normalizedDisplay.Length < 6)
        {
            return false;
        }

        if (processName.Equals(normalizedDisplay, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Only allow a token-boundary match on the first word of the display name
        // (e.g. "Signal Desktop" -> "signal"), never arbitrary mid-word substring prefixes.
        var firstToken = cleanDisplayName
            .Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? string.Empty;
        var normalizedFirstToken = AppMatcher.Normalize(firstToken);
        return normalizedFirstToken.Length >= 6 &&
               processName.Equals(normalizedFirstToken, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasExitedSafe(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    internal static string NormalizeDedicatedDirectory(string value, Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(expanded))
        {
            return string.Empty;
        }

        var exists = directoryExists ?? Directory.Exists;
        if (!exists(expanded) || DeleteSafetyGuard.IsSharedOrProtectedContainerDirectory(expanded))
        {
            return string.Empty;
        }

        try
        {
            var fullPath = Path.GetFullPath(expanded);
            return fullPath.EndsWith(Path.DirectorySeparatorChar)
                ? fullPath
                : fullPath + Path.DirectorySeparatorChar;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static string NormalizeAppExecutable(string value, Func<string, bool>? fileExists = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        var exists = fileExists ?? File.Exists;
        if (string.IsNullOrWhiteSpace(expanded) || !exists(expanded))
        {
            return string.Empty;
        }

        try
        {
            var fullPath = Path.GetFullPath(expanded);
            var exeName = Path.GetFileName(fullPath);
            if (SharedSystemExecutables.Contains(exeName))
            {
                return string.Empty;
            }

            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(windowsDir))
            {
                var fullWindows = Path.GetFullPath(windowsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(fullWindows, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }
            }

            return fullPath;
        }
        catch
        {
            return string.Empty;
        }
    }
}
