using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public enum AppRemovalMethod
{
    Scoop,
    Chocolatey,
    Msi,
    QuietRegistry,
    WinGet,
    Registry,
    ForceCleanOnly
}

public sealed record AppRemovalPlan(
    string DisplayName,
    string DisplayVersion,
    string Publisher,
    string InstallLocation,
    string DisplayIcon,
    string UninstallString,
    string QuietUninstallString,
    string RegistryPath,
    long? EstimatedSizeBytes,
    AppRemovalMethod Method,
    string PackageProvider,
    string PackageId,
    ParsedUninstallCommand? ParsedCommand,
    bool IsRuntimeOrDriverCaution);

/// <summary>
/// Merges Windows Uninstall registry entries with WinGet, Chocolatey, and Scoop package
/// inventories into a safe, deduplicated list of user-removable applications.
/// Excludes Sweepable'r itself, NoRemove entries, patches (ParentKeyName), and entries
/// without an actionable uninstall command.
/// </summary>
public static class AppRemovalPlanner
{
    private static readonly string[] CautionTokens =
    [
        "visual c++",
        "redistributable",
        ".net runtime",
        ".net desktop runtime",
        "asp.net core",
        "windows desktop runtime",
        "windows sdk",
        "graphics driver",
        "display driver",
        "chipset",
        "audio driver",
        "realtek",
        "nvidia driver",
        "amd software",
        "intel(r) management",
        "vulkan runtime",
        "directx",
        "webview2 runtime"
    ];

    public static IReadOnlyList<AppRemovalPlan> BuildPlans(
        IReadOnlyList<InstalledApp> registryApps,
        IReadOnlyList<InstalledPackageInfo> packageManagerApps,
        Func<string, bool>? fileExists = null)
    {
        var checkExists = fileExists ?? File.Exists;
        var plans = new List<AppRemovalPlan>();
        var consumedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var filteredRegistry = registryApps
            .Where(app =>
                !string.IsNullOrWhiteSpace(app.DisplayName) &&
                !AppSelfIdentity.IsSelf(app.DisplayName) &&
                !app.NoRemove &&
                string.IsNullOrWhiteSpace(app.ParentKeyName))
            .GroupBy(app => BuildRegistryDedupeKey(app), StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(ScoreRegistryEntry)
                .First())
            .ToList();

        foreach (var app in filteredRegistry)
        {
            var matchedPkg = FindMatchingPackage(app, packageManagerApps);
            var parsedCommand = UninstallCommandParser.TryParse(app, checkExists);

            var resolved = ResolveMethod(matchedPkg, parsedCommand);
            AppRemovalMethod method;
            if (resolved is not null)
            {
                method = resolved.Value.Method;
            }
            else if (CanForceCleanRegistryEntry(app, filteredRegistry))
            {
                method = AppRemovalMethod.ForceCleanOnly;
            }
            else
            {
                continue;
            }

            if (matchedPkg is not null)
            {
                consumedPackages.Add($"{matchedPkg.Provider}|{matchedPkg.PackageId}");
            }

            plans.Add(new AppRemovalPlan(
                DisplayName: app.DisplayName,
                DisplayVersion: app.DisplayVersion,
                Publisher: app.Publisher,
                InstallLocation: app.InstallLocation,
                DisplayIcon: app.DisplayIcon,
                UninstallString: app.UninstallString,
                QuietUninstallString: app.QuietUninstallString,
                RegistryPath: app.RegistryPath,
                EstimatedSizeBytes: app.EstimatedSizeBytes,
                Method: method,
                PackageProvider: matchedPkg?.Provider ?? string.Empty,
                PackageId: matchedPkg?.PackageId ?? string.Empty,
                ParsedCommand: parsedCommand,
                IsRuntimeOrDriverCaution: IsCautionApp(app.DisplayName, app.Publisher)));
        }

        // Add package-manager-only apps (common for Scoop, Chocolatey CLI tools, and MSIX/WinGet apps).
        var existingNames = plans
            .Select(plan => AppMatcher.Normalize(plan.DisplayName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var pkg in packageManagerApps)
        {
            var key = $"{pkg.Provider}|{pkg.PackageId}";
            if (consumedPackages.Contains(key) || AppSelfIdentity.IsSelf(pkg.DisplayName))
            {
                continue;
            }

            var normalizedName = AppMatcher.Normalize(pkg.DisplayName);
            if (string.IsNullOrWhiteSpace(normalizedName) || existingNames.Contains(normalizedName))
            {
                continue;
            }

            if (!TryValidatePackageId(pkg.Provider, pkg.PackageId))
            {
                continue;
            }

            var method = pkg.Provider.ToLowerInvariant() switch
            {
                "scoop" => AppRemovalMethod.Scoop,
                "choco" or "chocolatey" => AppRemovalMethod.Chocolatey,
                "winget" => AppRemovalMethod.WinGet,
                _ => (AppRemovalMethod?)null
            };
            if (method is null)
            {
                continue;
            }

            plans.Add(new AppRemovalPlan(
                DisplayName: pkg.DisplayName,
                DisplayVersion: pkg.InstalledVersion,
                Publisher: pkg.SourceName,
                InstallLocation: string.Empty,
                DisplayIcon: string.Empty,
                UninstallString: string.Empty,
                QuietUninstallString: string.Empty,
                RegistryPath: string.Empty,
                EstimatedSizeBytes: null,
                Method: method.Value,
                PackageProvider: pkg.Provider,
                PackageId: pkg.PackageId,
                ParsedCommand: null,
                IsRuntimeOrDriverCaution: IsCautionApp(pkg.DisplayName, pkg.SourceName)));

            existingNames.Add(normalizedName);
        }

        return plans
            .OrderByDescending(plan => plan.EstimatedSizeBytes ?? -1L)
            .ThenBy(plan => plan.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsCautionApp(string displayName, string publisher)
    {
        var combined = $"{displayName} {publisher}";
        return CautionTokens.Any(token => combined.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static (AppRemovalMethod Method, bool IsSilent)? ResolveMethod(
        InstalledPackageInfo? matchedPkg,
        ParsedUninstallCommand? parsed)
    {
        if (matchedPkg is not null && TryValidatePackageId(matchedPkg.Provider, matchedPkg.PackageId))
        {
            if (matchedPkg.Provider.Equals("scoop", StringComparison.OrdinalIgnoreCase))
                return (AppRemovalMethod.Scoop, true);
            if (matchedPkg.Provider.Equals("choco", StringComparison.OrdinalIgnoreCase) ||
                matchedPkg.Provider.Equals("chocolatey", StringComparison.OrdinalIgnoreCase))
                return (AppRemovalMethod.Chocolatey, true);
        }

        if (parsed is { Kind: UninstallCommandKind.Msi })
            return (AppRemovalMethod.Msi, true);

        if (parsed is { Kind: UninstallCommandKind.QuietRegistry })
            return (AppRemovalMethod.QuietRegistry, true);

        if (matchedPkg is not null &&
            matchedPkg.Provider.Equals("winget", StringComparison.OrdinalIgnoreCase) &&
            TryValidatePackageId(matchedPkg.Provider, matchedPkg.PackageId))
        {
            return (AppRemovalMethod.WinGet, true);
        }

        if (parsed is not null)
            return (AppRemovalMethod.Registry, parsed.IsSilent);

        return null;
    }

    private static bool CanForceCleanRegistryEntry(InstalledApp app, IReadOnlyList<InstalledApp> allRegistryApps)
    {
        if (RegistryCleanupService.TryParseInstalledAppRegistryPath(app.RegistryPath, out _))
        {
            return true;
        }

        var otherApps = allRegistryApps
            .Where(other => !ReferenceEquals(other, app) &&
                            !string.Equals(other.RegistryPath, app.RegistryPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var dedicatedFolder = AppLeftoverScanner.TryResolveDedicatedInstallFolder(
            app.DisplayName,
            app.InstallLocation,
            app.DisplayIcon,
            app.UninstallString,
            string.Empty,
            otherApps,
            out _);
        return !string.IsNullOrWhiteSpace(dedicatedFolder);
    }

    private static InstalledPackageInfo? FindMatchingPackage(
        InstalledApp app,
        IReadOnlyList<InstalledPackageInfo> packages)
    {
        var normalizedApp = AppMatcher.Normalize(app.DisplayName);
        if (string.IsNullOrWhiteSpace(normalizedApp))
        {
            return null;
        }

        // Prefer Scoop > Chocolatey > WinGet on exact name/id matches.
        return packages
            .Where(pkg =>
            {
                var pkgName = AppMatcher.Normalize(pkg.DisplayName);
                var pkgId = AppMatcher.Normalize(pkg.PackageId);
                return normalizedApp.Equals(pkgName, StringComparison.OrdinalIgnoreCase) ||
                       normalizedApp.Equals(pkgId, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(pkg => pkg.Provider.ToLowerInvariant() switch
            {
                "scoop" => 0,
                "choco" or "chocolatey" => 1,
                "winget" => 2,
                _ => 3
            })
            .FirstOrDefault();
    }

    private static string BuildRegistryDedupeKey(InstalledApp app)
    {
        return $"{AppMatcher.Normalize(app.DisplayName)}|{app.DisplayVersion.Trim()}";
    }

    private static int ScoreRegistryEntry(InstalledApp app)
    {
        var score = 0;
        if (!string.IsNullOrWhiteSpace(app.QuietUninstallString)) score += 40;
        if (!string.IsNullOrWhiteSpace(app.UninstallString)) score += 20;
        if (app.EstimatedSizeBytes is > 0) score += 10;
        if (!string.IsNullOrWhiteSpace(app.InstallLocation)) score += 5;
        if (!string.IsNullOrWhiteSpace(app.DisplayIcon)) score += 5;
        return score;
    }

    private static bool TryValidatePackageId(string provider, string packageId)
    {
        try
        {
            PackageIdentity.Require(provider, packageId);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
