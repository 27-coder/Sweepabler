using System.Diagnostics;
using System.Text.RegularExpressions;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater.Services;

public static partial class AppPathResolver
{
    public static string ResolveOpenTarget(UpdateCandidateViewModel candidate)
    {
        return ResolveOpenTarget(
            candidate.InstallLocation,
            candidate.DisplayIcon,
            candidate.UninstallString,
            candidate.Catalog.Provider,
            candidate.Catalog.PackageId ?? candidate.Catalog.Id);
    }

    public static string ResolveOpenTarget(
        string installLocationPath,
        string displayIcon,
        string uninstallString,
        string? packageProvider = null,
        string? packageId = null)
    {
        var installLocation = CleanPath(installLocationPath);
        if (Directory.Exists(installLocation))
        {
            return installLocation;
        }

        var iconPath = ExtractExecutablePath(displayIcon);
        if (File.Exists(iconPath))
        {
            return iconPath;
        }

        var uninstallPath = ExtractExecutablePath(uninstallString);
        if (File.Exists(uninstallPath))
        {
            return uninstallPath;
        }

        if (!string.IsNullOrWhiteSpace(packageProvider) && !string.IsNullOrWhiteSpace(packageId))
        {
            var packageManagerPath = ResolvePackageManagerTarget(packageProvider, packageId);
            if (!string.IsNullOrWhiteSpace(packageManagerPath))
            {
                return packageManagerPath;
            }
        }

        return string.Empty;
    }

    public static void OpenInExplorer(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("FilePathMissing"));
        }

        var fullPath = Path.GetFullPath(target);
        ProcessStartInfo startInfo;
        if (File.Exists(fullPath))
        {
            startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = false
            };
        }
        else if (Directory.Exists(fullPath))
        {
            startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"\"{fullPath}\"",
                UseShellExecute = false
            };
        }
        else
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("FilePathMissing"));
        }

        Process.Start(startInfo);
    }

    public static void OpenSystemUninstaller()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "ms-settings:appsfeatures",
            UseShellExecute = true
        });
    }

    public static string ExtractExecutablePath(string value)
    {
        var cleaned = CleanPath(value);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return string.Empty;
        }

        if (cleaned.StartsWith('"'))
        {
            var endQuote = cleaned.IndexOf('"', 1);
            if (endQuote > 1)
            {
                return cleaned[1..endQuote];
            }
        }

        var exeMatch = ExecutablePathRegex().Match(cleaned);
        if (exeMatch.Success)
        {
            return exeMatch.Groups["path"].Value.Trim('"');
        }

        var lastComma = cleaned.LastIndexOf(',');
        if (lastComma > 0)
        {
            var suffix = cleaned[(lastComma + 1)..].Trim('"', ' ');
            if (int.TryParse(suffix, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                return cleaned[..lastComma].Trim('"', ' ');
            }
        }

        return cleaned.Trim('"', ' ');
    }

    private static string CleanPath(string value)
    {
        var cleaned = (value ?? string.Empty)
            .Trim()
            .Trim('"')
            .Trim();

        return Environment.ExpandEnvironmentVariables(cleaned);
    }

    private static string ResolvePackageManagerTarget(string providerValue, string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return string.Empty;
        }

        var provider = providerValue.Trim().ToLowerInvariant();
        if (provider is "scoop" or "choco" or "chocolatey" or "winget") PackageIdentity.Require(provider, packageId);
        if (provider == "scoop") packageId = packageId.Split('/')[^1];
        return provider switch
        {
            "scoop" => FirstExistingPath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", packageId, "current"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", packageId),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop", "apps", packageId, "current"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop", "apps", packageId)),
            "choco" or "chocolatey" => FirstExistingPath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "lib", packageId, "tools"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "lib", packageId)),
            "winget" => FirstExistingPath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps")),
            _ => string.Empty
        };
    }

    private static string FirstExistingPath(params string[] paths)
    {
        return paths.FirstOrDefault(path => Directory.Exists(path) || File.Exists(path)) ?? string.Empty;
    }

    [GeneratedRegex(@"(?<path>[A-Za-z]:\\.+?\.exe)", RegexOptions.IgnoreCase)]
    private static partial Regex ExecutablePathRegex();
}
