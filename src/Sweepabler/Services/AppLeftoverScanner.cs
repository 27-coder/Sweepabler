using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public enum LeftoverKind
{
    InstallFolder,
    AppDataFolder,
    Shortcut,
    RegistryKey
}

public sealed record AppLeftoverItem(
    LeftoverKind Kind,
    string AppName,
    string DisplayTitle,
    string FullPath,
    string ReasonKey,
    long SizeBytes,
    bool RecommendedByDefault,
    RegistryKeyReference? RegistryReference = null,
    string? ApprovedFileRoot = null);

public sealed record LeftoverScanRoots(
    IReadOnlyList<string> DataRoots,
    IReadOnlyList<string> ShortcutRoots,
    bool ScanRegistry = true);

/// <summary>
/// Scans targeted, app-scoped locations after an application is uninstalled (or force-cleaned)
/// to recommend potential leftover files, folders, broken shortcuts, and software registry keys.
/// Enforces strict folder matching and shared-install/vendor safety checks so unrelated apps
/// and shared vendor roots are never suggested.
/// </summary>
public static partial class AppLeftoverScanner
{
    private const int MaxFilesToSumPerFolder = 20_000;

    private static readonly EnumerationOptions SafeTopLevelOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public static LeftoverScanRoots GetDefaultRoots()
    {
        var dataRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Path.Combine("AppData", "LocalLow")),
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        }
        .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

        var shortcutRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        }
        .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

        return new LeftoverScanRoots(dataRoots, shortcutRoots, ScanRegistry: true);
    }

    public static IReadOnlyList<AppLeftoverItem> ScanForRemovedApps(
        IReadOnlyList<AppRemovalPlan> removedPlans,
        IReadOnlyList<InstalledApp> remainingInstalledApps,
        LeftoverScanRoots? roots = null,
        Func<string, string>? shortcutTargetResolver = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveRoots = roots ?? GetDefaultRoots();
        var items = new List<AppLeftoverItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var plan in removedPlans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var item in ScanForRemovedApp(plan, remainingInstalledApps, effectiveRoots, shortcutTargetResolver, cancellationToken))
            {
                var dedupeKey = $"{item.Kind}|{item.FullPath}";
                if (seenPaths.Add(dedupeKey))
                {
                    items.Add(item);
                }
            }
        }

        return items
            .OrderBy(item => item.Kind switch
            {
                LeftoverKind.InstallFolder => 0,
                LeftoverKind.Shortcut => 1,
                LeftoverKind.AppDataFolder => 2,
                LeftoverKind.RegistryKey => 3,
                _ => 4
            })
            .ThenByDescending(item => item.SizeBytes)
            .ThenBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<AppLeftoverItem> ScanForRemovedApp(
        AppRemovalPlan plan,
        IReadOnlyList<InstalledApp> remainingInstalledApps,
        LeftoverScanRoots? roots = null,
        Func<string, string>? shortcutTargetResolver = null,
        CancellationToken cancellationToken = default)
    {
        if (AppSelfIdentity.IsSelf(plan.DisplayName))
        {
            return Array.Empty<AppLeftoverItem>();
        }

        var effectiveRoots = roots ?? GetDefaultRoots();
        var resolveShortcut = shortcutTargetResolver ?? ResolveShortcutTarget;
        var results = new List<AppLeftoverItem>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var remainingNormalizedNames = remainingInstalledApps
            .Select(app => AppMatcher.Normalize(StripVersionNoise(app.DisplayName)))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var tokens = BuildMatchTokens(plan);

        // 1. Residual install directory (InstallLocation, or strictly verified inference from
        // DisplayIcon / UninstallString when InstallLocation was omitted by the vendor).
        var installDir = TryResolveDedicatedInstallFolder(plan, remainingInstalledApps, out _);
        if (!string.IsNullOrWhiteSpace(installDir) && seenFolders.Add(installDir))
        {
            var size = MeasureDirectorySizeSafe(installDir, cancellationToken);
            results.Add(new AppLeftoverItem(
                LeftoverKind.InstallFolder,
                plan.DisplayName,
                Path.GetFileName(installDir),
                installDir,
                "LeftoverReasonInstallFolder",
                size,
                RecommendedByDefault: true));
        }

        // 2. AppData / LocalAppData / ProgramData folders strictly matching this app.
        if (tokens.Count > 0)
        {
            var publisherNormalized = AppMatcher.Normalize(StripPublisherSuffixes(plan.Publisher));
            foreach (var dataRoot in effectiveRoots.DataRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Directory.Exists(dataRoot)) continue;

                foreach (var dir in SafeEnumerateDirectories(dataRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var leaf = Path.GetFileName(dir);
                    if (DeleteSafetyGuard.IsSharedVendorDirectoryName(leaf))
                    {
                        // Check 1 level inside a vendor folder when publisher matches (e.g. AppData\JetBrains\PyCharm2024).
                        var leafNorm = AppMatcher.Normalize(leaf);
                        if (!string.IsNullOrWhiteSpace(publisherNormalized) &&
                            publisherNormalized.Length >= 4 &&
                            (leafNorm.Equals(publisherNormalized, StringComparison.OrdinalIgnoreCase) ||
                             publisherNormalized.Contains(leafNorm, StringComparison.OrdinalIgnoreCase)))
                        {
                            InspectChildDataFolders(dir, plan, tokens, remainingNormalizedNames, remainingInstalledApps, seenFolders, results, cancellationToken);
                        }

                        continue;
                    }

                    TryAddMatchingDataFolder(dir, plan, tokens, remainingNormalizedNames, remainingInstalledApps, seenFolders, results, cancellationToken);

                    // Also inspect 1 level deep when top folder matches the publisher name.
                    var topNorm = AppMatcher.Normalize(leaf);
                    if (!string.IsNullOrWhiteSpace(publisherNormalized) &&
                        publisherNormalized.Length >= 4 &&
                        topNorm.Equals(publisherNormalized, StringComparison.OrdinalIgnoreCase) &&
                        !seenFolders.Contains(dir))
                    {
                        InspectChildDataFolders(dir, plan, tokens, remainingNormalizedNames, remainingInstalledApps, seenFolders, results, cancellationToken);
                    }
                }
            }
        }

        // 3. Orphaned / leftover .lnk shortcuts pointing into the removed app.
        ScanShortcutsForApp(plan, installDir, effectiveRoots.ShortcutRoots, resolveShortcut, results, cancellationToken);

        // 4. Leftover software / Uninstall registry keys.
        if (effectiveRoots.ScanRegistry)
        {
            ScanRegistryKeysForApp(plan, tokens, results, cancellationToken);
        }

        return results;
    }

    public static bool IsSharedWithRemainingApp(string candidateDir, IReadOnlyList<InstalledApp> remainingInstalledApps)
    {
        var fullCandidate = NormalizeDirWithTrailingSlash(candidateDir);
        if (string.IsNullOrWhiteSpace(fullCandidate))
        {
            return true;
        }

        foreach (var app in remainingInstalledApps)
        {
            var otherInstall = NormalizeDirWithTrailingSlash(app.InstallLocation);
            if (!string.IsNullOrWhiteSpace(otherInstall) &&
                (otherInstall.Equals(fullCandidate, StringComparison.OrdinalIgnoreCase) ||
                 otherInstall.StartsWith(fullCandidate, StringComparison.OrdinalIgnoreCase) ||
                 fullCandidate.StartsWith(otherInstall, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    public static string? TryValidateUnsharedInstallLocation(
        string installLocation,
        IReadOnlyList<InstalledApp> remainingInstalledApps)
    {
        if (string.IsNullOrWhiteSpace(installLocation))
        {
            return null;
        }

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(installLocation.Trim().Trim('"'));
            var validated = DeleteSafetyGuard.ValidateDedicatedAppDirectory(expanded);
            return IsSharedWithRemainingApp(validated, remainingInstalledApps) ? null : validated;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves a verified, unshared dedicated install directory for an app. Uses registered
    /// InstallLocation first; if blank or absent, conservatively infers the parent directory
    /// of DisplayIcon or UninstallString ONLY when it passes DeleteSafetyGuard, is unshared,
    /// and its leaf folder name strictly matches the app's own normalized identity tokens.
    /// </summary>
    public static string? TryResolveDedicatedInstallFolder(
        AppRemovalPlan plan,
        IReadOnlyList<InstalledApp> otherInstalledApps,
        out bool skippedBecauseShared)
    {
        return TryResolveDedicatedInstallFolder(
            plan.DisplayName,
            plan.InstallLocation,
            plan.DisplayIcon,
            plan.UninstallString,
            plan.PackageId,
            otherInstalledApps,
            out skippedBecauseShared);
    }

    public static string? TryResolveDedicatedInstallFolder(
        string displayName,
        string installLocation,
        string displayIcon,
        string uninstallString,
        string packageId,
        IReadOnlyList<InstalledApp> otherInstalledApps,
        out bool skippedBecauseShared)
    {
        skippedBecauseShared = false;

        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(installLocation.Trim().Trim('"'));
                var validated = DeleteSafetyGuard.ValidateDedicatedAppDirectory(expanded);
                if (IsSharedWithRemainingApp(validated, otherInstalledApps))
                {
                    skippedBecauseShared = true;
                    return null;
                }

                return validated;
            }
            catch
            {
                // Missing, protected, or non-dedicated InstallLocation — fall through to conservative inference.
            }
        }

        var tokens = BuildMatchTokens(displayName, string.Empty, packageId);
        if (tokens.Count == 0)
        {
            return null;
        }

        foreach (var rawSource in new[] { displayIcon, uninstallString })
        {
            var exePath = AppPathResolver.ExtractExecutablePath(rawSource);
            if (string.IsNullOrWhiteSpace(exePath)) continue;

            string? candidateDir;
            try
            {
                candidateDir = Path.GetDirectoryName(Path.GetFullPath(exePath));
            }
            catch
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(candidateDir)) continue;

            string validated;
            try
            {
                validated = DeleteSafetyGuard.ValidateDedicatedAppDirectory(candidateDir);
            }
            catch
            {
                continue;
            }

            // Strict leaf-name match prevents ever inferring a generic parent like "bin" or "tools".
            var leaf = Path.GetFileName(validated);
            var normalizedLeaf = AppMatcher.Normalize(StripVersionNoise(leaf));
            if (string.IsNullOrWhiteSpace(normalizedLeaf) || !tokens.Contains(normalizedLeaf))
            {
                continue;
            }

            if (IsSharedWithRemainingApp(validated, otherInstalledApps))
            {
                skippedBecauseShared = true;
                return null;
            }

            return validated;
        }

        return null;
    }

    internal static IReadOnlySet<string> BuildMatchTokens(AppRemovalPlan plan) =>
        BuildMatchTokens(plan.DisplayName, plan.InstallLocation, plan.PackageId);

    private static IReadOnlySet<string> BuildMatchTokens(string displayName, string installLocation, string packageId)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleanName = StripVersionNoise(displayName);
        var normalizedFull = AppMatcher.Normalize(cleanName);
        if (normalizedFull.Length >= 4)
        {
            tokens.Add(normalizedFull);
        }

        // Exact leaf folder name of a dedicated InstallLocation (allows short exact names like "vlc", "obs", "7z").
        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            var leaf = Path.GetFileName(installLocation.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!DeleteSafetyGuard.IsSharedVendorDirectoryName(leaf))
            {
                var leafNorm = AppMatcher.Normalize(StripVersionNoise(leaf));
                if (leafNorm.Length >= 3)
                {
                    tokens.Add(leafNorm);
                }
            }
        }

        // Package ID leaf segment (e.g. "OBSProject.OBSStudio" -> "obsstudio", "ripgrep" -> "ripgrep").
        if (!string.IsNullOrWhiteSpace(packageId))
        {
            var segment = packageId.Split(['.', '/']).LastOrDefault() ?? string.Empty;
            var segNorm = AppMatcher.Normalize(segment);
            if (segNorm.Length >= 4)
            {
                tokens.Add(segNorm);
            }
        }

        return tokens;
    }

    public static long MeasureDirectorySizeSafe(string directoryPath, CancellationToken cancellationToken)
    {
        long total = 0;
        var seenFiles = 0;
        var stack = new Stack<string>();
        stack.Push(directoryPath);

        while (stack.Count > 0 && seenFiles < MaxFilesToSumPerFolder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stack.Pop();

            foreach (var file in SafeEnumerateFiles(current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                seenFiles++;
                try
                {
                    var info = new FileInfo(file);
                    if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        total += info.Length;
                    }
                }
                catch
                {
                }

                if (seenFiles >= MaxFilesToSumPerFolder) break;
            }

            foreach (var sub in SafeEnumerateDirectories(current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                stack.Push(sub);
            }
        }

        return total;
    }

    private static void InspectChildDataFolders(
        string vendorDirectory,
        AppRemovalPlan plan,
        IReadOnlySet<string> tokens,
        IReadOnlySet<string> remainingNormalizedNames,
        IReadOnlyList<InstalledApp> remainingInstalledApps,
        HashSet<string> seenFolders,
        List<AppLeftoverItem> results,
        CancellationToken cancellationToken)
    {
        foreach (var child in SafeEnumerateDirectories(vendorDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryAddMatchingDataFolder(child, plan, tokens, remainingNormalizedNames, remainingInstalledApps, seenFolders, results, cancellationToken);
        }
    }

    private static void TryAddMatchingDataFolder(
        string directory,
        AppRemovalPlan plan,
        IReadOnlySet<string> tokens,
        IReadOnlySet<string> remainingNormalizedNames,
        IReadOnlyList<InstalledApp> remainingInstalledApps,
        HashSet<string> seenFolders,
        List<AppLeftoverItem> results,
        CancellationToken cancellationToken)
    {
        var leaf = Path.GetFileName(directory);
        if (DeleteSafetyGuard.IsSharedVendorDirectoryName(leaf))
        {
            return;
        }

        var normalizedLeaf = AppMatcher.Normalize(StripVersionNoise(leaf));
        if (string.IsNullOrWhiteSpace(normalizedLeaf) || !tokens.Contains(normalizedLeaf))
        {
            return;
        }

        // Never suggest a folder whose name matches a remaining still-installed app.
        if (remainingNormalizedNames.Contains(normalizedLeaf))
        {
            return;
        }

        string validated;
        try
        {
            validated = DeleteSafetyGuard.ValidateDedicatedAppDirectory(directory);
        }
        catch
        {
            return;
        }

        if (IsSharedWithRemainingApp(validated, remainingInstalledApps) || !seenFolders.Add(validated))
        {
            return;
        }

        var size = MeasureDirectorySizeSafe(validated, cancellationToken);
        results.Add(new AppLeftoverItem(
            LeftoverKind.AppDataFolder,
            plan.DisplayName,
            leaf,
            validated,
            "LeftoverReasonAppData",
            size,
            // AppData may hold user configs or savegames — show clearly, let user check deliberately.
            RecommendedByDefault: false));
    }

    private static void ScanShortcutsForApp(
        AppRemovalPlan plan,
        string? resolvedInstallDir,
        IReadOnlyList<string> shortcutRoots,
        Func<string, string> resolveShortcut,
        List<AppLeftoverItem> results,
        CancellationToken cancellationToken)
    {
        var installPrefix = NormalizeDirWithTrailingSlash(
            !string.IsNullOrWhiteSpace(plan.InstallLocation) ? plan.InstallLocation : resolvedInstallDir ?? string.Empty);
        var iconExe = NormalizeExe(AppPathResolver.ExtractExecutablePath(plan.DisplayIcon));
        var uninstallExe = NormalizeExe(AppPathResolver.ExtractExecutablePath(plan.UninstallString));

        if (string.IsNullOrWhiteSpace(installPrefix) &&
            string.IsNullOrWhiteSpace(iconExe) &&
            string.IsNullOrWhiteSpace(uninstallExe))
        {
            return;
        }

        foreach (var root in shortcutRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;

            var candidateDirs = new List<string> { root };
            foreach (var level1 in SafeEnumerateDirectories(root))
            {
                candidateDirs.Add(level1);
                candidateDirs.AddRange(SafeEnumerateDirectories(level1));
            }

            foreach (var dir in candidateDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var lnk in SafeEnumerateFiles(dir, "*.lnk"))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var target = resolveShortcut(lnk);
                    if (string.IsNullOrWhiteSpace(target)) continue;

                    string fullTarget;
                    try
                    {
                        fullTarget = Path.GetFullPath(target);
                    }
                    catch
                    {
                        continue;
                    }

                    var matchesApp =
                        (!string.IsNullOrWhiteSpace(installPrefix) &&
                         fullTarget.StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(iconExe) &&
                         fullTarget.Equals(iconExe, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(uninstallExe) &&
                         fullTarget.Equals(uninstallExe, StringComparison.OrdinalIgnoreCase));

                    if (!matchesApp) continue;

                    // Only suggest shortcuts whose target is actually missing (orphaned) or inside the removed install path.
                    if (File.Exists(fullTarget)) continue;

                    long size = 0;
                    try { size = new FileInfo(lnk).Length; } catch { }

                    results.Add(new AppLeftoverItem(
                        LeftoverKind.Shortcut,
                        plan.DisplayName,
                        Path.GetFileName(lnk),
                        lnk,
                        "LeftoverReasonShortcut",
                        size,
                        RecommendedByDefault: true,
                        ApprovedFileRoot: root));
                }
            }
        }
    }

    private static void ScanRegistryKeysForApp(
        AppRemovalPlan plan,
        IReadOnlySet<string> tokens,
        List<AppLeftoverItem> results,
        CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfExists(RegistryKeyReference reference, string reasonKey, bool defaultChecked)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!RegistryCleanupService.IsAllowedForDeletion(reference)) return;
            var keyId = $"{reference.Hive}|{reference.View}|{reference.SubKeyPath}";
            if (!seen.Add(keyId)) return;
            if (!RegistryCleanupService.KeyExists(reference)) return;

            results.Add(new AppLeftoverItem(
                LeftoverKind.RegistryKey,
                plan.DisplayName,
                Path.GetFileName(reference.SubKeyPath),
                reference.FullDisplayPath,
                reasonKey,
                SizeBytes: 0,
                RecommendedByDefault: defaultChecked,
                RegistryReference: reference));
        }

        // 1. Dead Uninstall registry key if the vendor uninstaller left it behind.
        if (RegistryCleanupService.TryParseInstalledAppRegistryPath(plan.RegistryPath, out var uninstallRef))
        {
            AddIfExists(uninstallRef, "LeftoverReasonRegistryUninstall", defaultChecked: true);
        }

        // 2. Exact HKCU/HKLM SOFTWARE\<App> and SOFTWARE\<Publisher>\<App> keys.
        var cleanAppName = StripVersionNoise(plan.DisplayName).Trim();
        var cleanPublisher = StripPublisherSuffixes(plan.Publisher).Trim();
        var nameCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(cleanAppName) && cleanAppName.Length >= 4)
        {
            nameCandidates.Add(cleanAppName);
        }

        if (!string.IsNullOrWhiteSpace(plan.InstallLocation))
        {
            var leaf = Path.GetFileName(plan.InstallLocation.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!DeleteSafetyGuard.IsSharedVendorDirectoryName(leaf) && leaf.Length >= 3)
            {
                nameCandidates.Add(leaf);
            }
        }

        var targets = new[]
        {
            (RegistryHive.CurrentUser, RegistryView.Registry64, "SOFTWARE"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node")
        };

        foreach (var (hive, view, baseSubKey) in targets)
        {
            foreach (var appCandidate in nameCandidates)
            {
                if (DeleteSafetyGuard.IsSharedVendorDirectoryName(appCandidate)) continue;
                AddIfExists(new RegistryKeyReference(hive, view, $@"{baseSubKey}\{appCandidate}"), "LeftoverReasonRegistrySoftware", defaultChecked: false);

                if (!string.IsNullOrWhiteSpace(cleanPublisher) &&
                    cleanPublisher.Length >= 4 &&
                    !cleanPublisher.Equals(appCandidate, StringComparison.OrdinalIgnoreCase))
                {
                    AddIfExists(
                        new RegistryKeyReference(hive, view, $@"{baseSubKey}\{cleanPublisher}\{appCandidate}"),
                        "LeftoverReasonRegistrySoftware",
                        defaultChecked: false);
                }
            }
        }
    }

    private static string ResolveShortcutTarget(string lnkPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return string.Empty;
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return string.Empty;
            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (shortcut is null) return string.Empty;
            return shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path, "*", SafeTopLevelOptions).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string path, string pattern = "*")
    {
        try
        {
            return Directory.EnumerateFiles(path, pattern, SafeTopLevelOptions).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    internal static string StripVersionNoise(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var cleaned = BracketedArchRegex().Replace(value, " ");
        cleaned = TrailingVersionRegex().Replace(cleaned, " ");
        return MultiSpaceRegex().Replace(cleaned, " ").Trim();
    }

    private static string StripPublisherSuffixes(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return PublisherSuffixRegex().Replace(value, string.Empty).Trim(' ', ',', '.');
    }

    private static string NormalizeDirWithTrailingSlash(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            var full = Path.GetFullPath(expanded).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full + Path.DirectorySeparatorChar;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string NormalizeExe(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        try
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')));
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string CombineIfPresent(string root, string child)
    {
        return string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, child);
    }

    [GeneratedRegex(@"\((?:x64|x86|64-bit|32-bit|64 bit|32 bit|win64|win32|windows|user)\)", RegexOptions.IgnoreCase)]
    private static partial Regex BracketedArchRegex();

    [GeneratedRegex(@"\b[vV]?\d+(?:\.\d+){1,4}(?:[-_a-zA-Z0-9]+)?\b")]
    private static partial Regex TrailingVersionRegex();

    [GeneratedRegex(@"\b(?:Inc\.?|LLC\.?|Ltd\.?|Corp\.?|Corporation|GmbH|Software|Technologies|Studio|Studios)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PublisherSuffixRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();
}
