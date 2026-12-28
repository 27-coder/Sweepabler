using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ProperAppUpdater.Services;

public static class AppIconService
{
    public const string FallbackIconSource = "pack://application:,,,/Süpürücü;component/Assets/no-image.png";

    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeNormal = 0x00000080;
    private const int OutputIconSize = 32;

    private static readonly HashSet<string> RasterImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp"
    };

    private static readonly HashSet<string> PeBinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".mun", ".cpl", ".ocx", ".scr"
    };

    private static readonly HashSet<string> GenericSystemRunners = new(StringComparer.OrdinalIgnoreCase)
    {
        "msiexec.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
        "rundll32.exe", "wscript.exe", "cscript.exe", "explorer.exe", "regsvr32.exe"
    };

    private static readonly string[] IgnoredHelperExeTokens =
    [
        "unins", "uninstall", "maintenancetool", "crashpad", "crashreporter",
        "createdump", "elevate", "squirrel", "update.exe", "updater.exe",
        "vc_redist", "vcredist", "dxsetup", "helper", "notification_helper",
        "chrome_pwa_launcher", "nacl64", "werfault"
    ];

    private static readonly object ShortcutIndexLock = new();
    private static DateTime _shortcutIndexExpiresUtc = DateTime.MinValue;
    private static List<(string NormalizedName, string FullPath)> _startMenuShortcuts = new();

    public sealed record ParsedIconLocation(string Path, int IconIndex, bool HasExplicitIndex);

    /// <summary>
    /// Parses a Windows DisplayIcon / IconLocation value into an expanded file path and
    /// optional icon resource index (supporting negative Win32 resource IDs like "-101").
    /// </summary>
    public static ParsedIconLocation ParseIconLocation(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return new ParsedIconLocation(string.Empty, 0, false);
        }

        var expanded = Environment.ExpandEnvironmentVariables(rawValue.Trim());
        if (expanded.StartsWith('@') && !expanded.StartsWith("@{", StringComparison.Ordinal))
        {
            expanded = expanded[1..].Trim();
        }

        var iconIndex = 0;
        var hasExplicitIndex = false;
        var pathPart = expanded;

        var lastComma = expanded.LastIndexOf(',');
        if (lastComma > 0)
        {
            var suffix = expanded[(lastComma + 1)..].Trim().Trim('"');
            if (int.TryParse(suffix, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedIndex))
            {
                iconIndex = parsedIndex;
                hasExplicitIndex = true;
                pathPart = expanded[..lastComma].Trim();
            }
        }

        pathPart = pathPart.Trim();
        if (pathPart.StartsWith('"'))
        {
            var endQuote = pathPart.IndexOf('"', 1);
            pathPart = endQuote > 1
                ? pathPart[1..endQuote]
                : pathPart.Trim('"');
        }
        else if (!File.Exists(pathPart) &&
                 pathPart.Contains(".exe ", StringComparison.OrdinalIgnoreCase))
        {
            var extracted = AppPathResolver.ExtractExecutablePath(pathPart);
            if (!string.IsNullOrWhiteSpace(extracted))
            {
                pathPart = extracted;
            }
        }

        return new ParsedIconLocation(pathPart.Trim('"', ' '), iconIndex, hasExplicitIndex);
    }

    public static string ResolveFileIconSource(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return FallbackIconSource;
            }

            var extension = Path.GetExtension(filePath);
            if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".ico", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                RasterImageExtensions.Contains(extension))
            {
                var resolved = ResolveIconSource(filePath);
                if (!string.Equals(resolved, FallbackIconSource, StringComparison.Ordinal))
                {
                    return resolved;
                }
            }

            AppPaths.EnsureCreated();
            var key = string.IsNullOrWhiteSpace(extension) ? ".file" : extension.ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"v2|ext|{key}")));
            var cachePath = Path.Combine(AppPaths.IconCacheRoot, $"v2-ext-{hash[..16]}.png");
            SafePath.RequireInside(AppPaths.IconCacheRoot, cachePath);
            if (IsValidCachedPng(cachePath))
            {
                return cachePath;
            }

            return TryWriteShellIcon(key, cachePath, FileAttributeNormal, ShgfiIcon | ShgfiLargeIcon | ShgfiUseFileAttributes)
                ? cachePath
                : FallbackIconSource;
        }
        catch
        {
            return FallbackIconSource;
        }
    }

    public static string ResolveAppIconSource(string displayIcon, string uninstallString)
    {
        return ResolveAppIconSource(displayIcon, uninstallString, string.Empty, string.Empty, string.Empty, string.Empty);
    }

    public static string ResolveAppIconSource(
        string displayIcon,
        string uninstallString,
        string installLocation,
        string displayName,
        string? packageProvider = null,
        string? packageId = null)
    {
        try
        {
            // 1. Primary: explicit DisplayIcon (supports .png/.ico/.lnk/.exe,idx/.dll,-id)
            var fromDisplayIcon = ResolveIconLocationCore(displayIcon, requireEmbeddedIconForPe: true, recursionDepth: 0);
            if (fromDisplayIcon is not null)
            {
                return fromDisplayIcon;
            }

            // 2. InstallLocation folder scan (real primary .exe, .ico, or MSIX/app .png logo)
            var fromInstallDir = TryResolveFromDirectory(installLocation, displayName);
            if (fromInstallDir is not null)
            {
                return fromInstallDir;
            }

            // 3. UninstallString executable & its containing dedicated app folder
            var uninstallExe = AppPathResolver.ExtractExecutablePath(uninstallString);
            if (!string.IsNullOrWhiteSpace(uninstallExe) &&
                File.Exists(uninstallExe) &&
                !IsGenericSystemRunner(uninstallExe))
            {
                var uninstallDir = Path.GetDirectoryName(uninstallExe);
                if (!string.IsNullOrWhiteSpace(uninstallDir) && IsDedicatedAppFolder(uninstallDir))
                {
                    var fromSibling = TryResolveFromDirectory(uninstallDir, displayName);
                    if (fromSibling is not null)
                    {
                        return fromSibling;
                    }
                }

                var fromUninstallExe = ResolveIconLocationCore(uninstallExe, requireEmbeddedIconForPe: true, recursionDepth: 0);
                if (fromUninstallExe is not null)
                {
                    return fromUninstallExe;
                }
            }

            // 4. Package manager install folder (Scoop / Chocolatey / WinGet)
            if (!string.IsNullOrWhiteSpace(packageProvider) && !string.IsNullOrWhiteSpace(packageId))
            {
                var pkgTarget = ResolvePackageDirectory(packageProvider, packageId);
                if (!string.IsNullOrWhiteSpace(pkgTarget))
                {
                    var fromPkg = Directory.Exists(pkgTarget)
                        ? TryResolveFromDirectory(pkgTarget, displayName)
                        : ResolveIconLocationCore(pkgTarget, requireEmbeddedIconForPe: true, recursionDepth: 0);
                    if (fromPkg is not null)
                    {
                        return fromPkg;
                    }
                }
            }

            // 5. Start Menu shortcut matching DisplayName (recovers icons for apps with blank DisplayIcon)
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                var fromStartMenu = TryResolveFromStartMenu(displayName);
                if (fromStartMenu is not null)
                {
                    return fromStartMenu;
                }
            }

            return FallbackIconSource;
        }
        catch
        {
            return FallbackIconSource;
        }
    }

    public static string ResolveIconSource(string displayIcon)
    {
        try
        {
            return ResolveIconLocationCore(displayIcon, requireEmbeddedIconForPe: true, recursionDepth: 0)
                ?? FallbackIconSource;
        }
        catch
        {
            return FallbackIconSource;
        }
    }

    private static string? ResolveIconLocationCore(string? rawLocation, bool requireEmbeddedIconForPe, int recursionDepth)
    {
        if (recursionDepth > 2 || string.IsNullOrWhiteSpace(rawLocation))
        {
            return null;
        }

        var parsed = ParseIconLocation(rawLocation);
        if (string.IsNullOrWhiteSpace(parsed.Path) || !File.Exists(parsed.Path))
        {
            return null;
        }

        var extension = Path.GetExtension(parsed.Path);
        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var (shortcutIcon, shortcutTarget) = ReadShortcutIconAndTarget(parsed.Path);
            if (!string.IsNullOrWhiteSpace(shortcutIcon))
            {
                var resolved = ResolveIconLocationCore(shortcutIcon, requireEmbeddedIconForPe: true, recursionDepth + 1);
                if (resolved is not null)
                {
                    return resolved;
                }
            }

            if (!string.IsNullOrWhiteSpace(shortcutTarget))
            {
                var resolved = ResolveIconLocationCore(shortcutTarget, requireEmbeddedIconForPe: true, recursionDepth + 1);
                if (resolved is not null)
                {
                    return resolved;
                }
            }

            return null;
        }

        AppPaths.EnsureCreated();
        var cachePath = BuildCachePath(parsed.Path, parsed.IconIndex);
        SafePath.RequireInside(AppPaths.IconCacheRoot, cachePath);
        if (IsValidCachedPng(cachePath))
        {
            return cachePath;
        }

        if (RasterImageExtensions.Contains(extension))
        {
            return TryWriteRasterImage(parsed.Path, cachePath) ? cachePath : null;
        }

        if (extension.Equals(".ico", StringComparison.OrdinalIgnoreCase))
        {
            if (TryWriteIcoFile(parsed.Path, cachePath) ||
                TryWriteExtractedPeIcon(parsed.Path, 0, cachePath) ||
                TryWriteShellIcon(parsed.Path, cachePath))
            {
                return cachePath;
            }

            return null;
        }

        if (PeBinaryExtensions.Contains(extension))
        {
            if (TryWriteExtractedPeIcon(parsed.Path, parsed.IconIndex, cachePath))
            {
                return cachePath;
            }

            if (parsed.HasExplicitIndex && parsed.IconIndex != 0 &&
                TryWriteExtractedPeIcon(parsed.Path, 0, cachePath))
            {
                return cachePath;
            }

            if (!requireEmbeddedIconForPe && TryWriteShellIcon(parsed.Path, cachePath))
            {
                return cachePath;
            }

            return null;
        }

        return TryWriteShellIcon(parsed.Path, cachePath) ? cachePath : null;
    }

    private static string? TryResolveFromDirectory(string? rawDirectory, string displayName)
    {
        if (string.IsNullOrWhiteSpace(rawDirectory))
        {
            return null;
        }

        var dir = Environment.ExpandEnvironmentVariables(rawDirectory.Trim().Trim('"'));
        if (!Directory.Exists(dir) || !IsDedicatedAppFolder(dir))
        {
            return null;
        }

        var normalizedName = AppMatcher.Normalize(displayName);
        var searchDirs = new List<string> { dir };
        foreach (var sub in new[] { "bin", "app", "current", "Assets" })
        {
            var candidateSub = Path.Combine(dir, sub);
            if (Directory.Exists(candidateSub))
            {
                searchDirs.Add(candidateSub);
            }
        }

        // 1. Primary executables ranked by app name match, skipping generic uninstallers/helpers.
        var exes = new List<string>();
        foreach (var folder in searchDirs)
        {
            try
            {
                exes.AddRange(Directory.EnumerateFiles(folder, "*.exe", SearchOption.TopDirectoryOnly));
            }
            catch
            {
                // Skip unreadable subfolder.
            }
        }

        var orderedExes = exes
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => !IsGenericSystemRunner(path) && !IsIgnoredHelperExe(path))
            .OrderByDescending(path => ScoreCandidateFile(path, normalizedName))
            .Take(6);

        foreach (var exe in orderedExes)
        {
            var resolved = ResolveIconLocationCore(exe, requireEmbeddedIconForPe: true, recursionDepth: 0);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        // 2. Standalone .ico files in the app directory (e.g. app.ico, logo.ico)
        var icos = new List<string>();
        foreach (var folder in searchDirs)
        {
            try
            {
                icos.AddRange(Directory.EnumerateFiles(folder, "*.ico", SearchOption.TopDirectoryOnly));
            }
            catch
            {
            }
        }

        foreach (var ico in icos
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => ScoreCandidateFile(path, normalizedName))
            .Take(4))
        {
            var resolved = ResolveIconLocationCore(ico, requireEmbeddedIconForPe: true, recursionDepth: 0);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        // 3. Dedicated PNG logos (MSIX Assets/*Logo*.png or root icon/logo.png)
        var pngs = new List<string>();
        foreach (var folder in searchDirs)
        {
            try
            {
                foreach (var png in Directory.EnumerateFiles(folder, "*.png", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileNameWithoutExtension(png);
                    if (name.Contains("logo", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("icon", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(normalizedName) &&
                         AppMatcher.Normalize(name).Equals(normalizedName, StringComparison.OrdinalIgnoreCase)))
                    {
                        pngs.Add(png);
                    }
                }
            }
            catch
            {
            }
        }

        foreach (var png in pngs
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ScoreLogoPng)
            .Take(4))
        {
            var resolved = ResolveIconLocationCore(png, requireEmbeddedIconForPe: true, recursionDepth: 0);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static string? TryResolveFromStartMenu(string displayName)
    {
        var normalizedTarget = AppMatcher.Normalize(displayName);
        if (normalizedTarget.Length < 2)
        {
            return null;
        }

        var shortcuts = GetStartMenuShortcuts();
        var best = shortcuts
            .Select(s => (s.FullPath, Score: ScoreShortcutMatch(s.NormalizedName, normalizedTarget)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(3);

        foreach (var candidate in best)
        {
            var resolved = ResolveIconLocationCore(candidate.FullPath, requireEmbeddedIconForPe: true, recursionDepth: 0);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static List<(string NormalizedName, string FullPath)> GetStartMenuShortcuts()
    {
        lock (ShortcutIndexLock)
        {
            if (DateTime.UtcNow < _shortcutIndexExpiresUtc && _startMenuShortcuts.Count > 0)
            {
                return _startMenuShortcuts;
            }

            var results = new List<(string NormalizedName, string FullPath)>();
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
            }
            .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                EnumerateShortcutsSafe(root, results, depth: 0);
            }

            _startMenuShortcuts = results;
            _shortcutIndexExpiresUtc = DateTime.UtcNow.AddSeconds(60);
            return _startMenuShortcuts;
        }
    }

    private static void EnumerateShortcutsSafe(string dir, List<(string NormalizedName, string FullPath)> results, int depth)
    {
        if (depth > 3)
        {
            return;
        }

        try
        {
            foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly))
            {
                var name = AppMatcher.Normalize(Path.GetFileNameWithoutExtension(lnk));
                if (!string.IsNullOrWhiteSpace(name) &&
                    !name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("readme", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("help", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add((name, lnk));
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                EnumerateShortcutsSafe(sub, results, depth + 1);
            }
        }
        catch
        {
        }
    }

    private static int ScoreShortcutMatch(string shortcutNorm, string targetNorm)
    {
        if (shortcutNorm.Equals(targetNorm, StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        if (targetNorm.Length >= 4 && shortcutNorm.StartsWith(targetNorm, StringComparison.OrdinalIgnoreCase))
        {
            return 80 - Math.Min(30, shortcutNorm.Length - targetNorm.Length);
        }

        if (shortcutNorm.Length >= 4 && targetNorm.StartsWith(shortcutNorm, StringComparison.OrdinalIgnoreCase))
        {
            return 72 - Math.Min(30, targetNorm.Length - shortcutNorm.Length);
        }

        return 0;
    }

    private static int ScoreCandidateFile(string path, string normalizedAppName)
    {
        var score = 0;
        var baseName = Path.GetFileNameWithoutExtension(path);
        var normFile = AppMatcher.Normalize(baseName);

        if (!string.IsNullOrWhiteSpace(normalizedAppName))
        {
            if (normFile.Equals(normalizedAppName, StringComparison.OrdinalIgnoreCase))
            {
                score += 120;
            }
            else if (normFile.Length >= 3 && normalizedAppName.Contains(normFile, StringComparison.OrdinalIgnoreCase))
            {
                score += 80;
            }
            else if (normalizedAppName.Length >= 3 && normFile.Contains(normalizedAppName, StringComparison.OrdinalIgnoreCase))
            {
                score += 70;
            }
        }

        // Prefer binaries in the root directory over subdirectories.
        var parentName = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        if (!parentName.Equals("bin", StringComparison.OrdinalIgnoreCase))
        {
            score += 10;
        }

        try
        {
            var len = new FileInfo(path).Length;
            if (len > 150_000) score += 15;
            if (len > 2_000_000) score += 10;
        }
        catch
        {
        }

        return score;
    }

    private static int ScoreLogoPng(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var score = 0;
        if (name.Contains("44x44", StringComparison.OrdinalIgnoreCase)) score += 60;
        else if (name.Contains("storelogo", StringComparison.OrdinalIgnoreCase)) score += 50;
        else if (name.Contains("150x150", StringComparison.OrdinalIgnoreCase)) score += 45;
        else if (name.Equals("icon", StringComparison.OrdinalIgnoreCase) || name.Equals("app", StringComparison.OrdinalIgnoreCase)) score += 40;
        if (name.Contains("scale-200", StringComparison.OrdinalIgnoreCase)) score += 15;
        if (name.Contains("targetsize-48", StringComparison.OrdinalIgnoreCase) || name.Contains("targetsize-32", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (name.Contains("contrast", StringComparison.OrdinalIgnoreCase) || name.Contains("splash", StringComparison.OrdinalIgnoreCase)) score -= 50;
        return score;
    }

    private static string ResolvePackageDirectory(string providerValue, string packageId)
    {
        var provider = providerValue.Trim().ToLowerInvariant();
        if (provider == "scoop")
        {
            var pkgName = packageId.Split('/')[^1];
            foreach (var root in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", pkgName, "current"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop", "apps", pkgName, "current")
            })
            {
                if (Directory.Exists(root)) return root;
            }
        }
        else if (provider is "choco" or "chocolatey")
        {
            foreach (var root in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "lib", packageId, "tools"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "lib", packageId)
            })
            {
                if (Directory.Exists(root)) return root;
            }
        }
        else if (provider == "winget")
        {
            var wingetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetRoot))
            {
                try
                {
                    var match = Directory.EnumerateDirectories(wingetRoot, $"{packageId}*").FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(match)) return match;
                }
                catch
                {
                }
            }
        }

        return string.Empty;
    }

    private static bool IsGenericSystemRunner(string path)
    {
        return GenericSystemRunners.Contains(Path.GetFileName(path));
    }

    private static bool IsIgnoredHelperExe(string path)
    {
        var fileName = Path.GetFileName(path);
        return IgnoredHelperExeTokens.Any(token => fileName.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDedicatedAppFolder(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var blocked = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer")
            };

            return !blocked.Any(b =>
                !string.IsNullOrWhiteSpace(b) &&
                string.Equals(full, b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static (string IconLocation, string TargetPath) ReadShortcutIconAndTarget(string lnkPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return (string.Empty, string.Empty);
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return (string.Empty, string.Empty);
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { lnkPath });
            if (shortcut is null)
            {
                return (string.Empty, string.Empty);
            }

            var iconLoc = shortcut.GetType().InvokeMember("IconLocation", BindingFlags.GetProperty, null, shortcut, null) as string ?? string.Empty;
            var targetPath = shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string ?? string.Empty;

            // WScript returns ",0" when a shortcut has no explicit custom icon.
            if (iconLoc.Trim().StartsWith(','))
            {
                iconLoc = string.Empty;
            }

            return (iconLoc, targetPath);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static string BuildCachePath(string iconPath, int iconIndex)
    {
        var fileInfo = new FileInfo(iconPath);
        var fingerprint = $"v2|{iconPath}|{iconIndex}|{fileInfo.Length}|{fileInfo.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fingerprint)));
        return Path.Combine(AppPaths.IconCacheRoot, $"v2-{hash[..20]}.png");
    }

    public static bool IsValidCachedPng(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 68)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[8];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return fs.Read(header) == 8 &&
                   header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                   header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryWriteRasterImage(string imagePath, string cachePath)
    {
        try
        {
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            var bestFrame = decoder.Frames
                .OrderByDescending(f => f.PixelWidth * f.PixelHeight)
                .First();
            return TryNormalizeAndSavePng(bestFrame, cachePath);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryWriteIcoFile(string icoPath, string cachePath)
    {
        try
        {
            using var stream = new FileStream(icoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            // Prefer the smallest frame >= 32px with highest bit depth, otherwise the largest available frame.
            var bestFrame = decoder.Frames
                .OrderBy(f => f.PixelWidth >= OutputIconSize ? 0 : 1)
                .ThenBy(f => f.PixelWidth >= OutputIconSize ? f.PixelWidth : -f.PixelWidth)
                .ThenByDescending(f => f.Format.BitsPerPixel)
                .First();

            return TryNormalizeAndSavePng(bestFrame, cachePath);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryWriteExtractedPeIcon(string binaryPath, int iconIndex, string cachePath)
    {
        foreach (var size in new[] { 48, 32 })
        {
            var icons = new IntPtr[1];
            var iconIds = new uint[1];
            var count = PrivateExtractIcons(binaryPath, iconIndex, size, size, icons, iconIds, 1, 0);
            if (count == 0 || count == uint.MaxValue || icons[0] == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(
                    icons[0],
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(OutputIconSize, OutputIconSize));
                source.Freeze();
                if (TryNormalizeAndSavePng(source, cachePath))
                {
                    return true;
                }
            }
            catch
            {
                // Try smaller size or next extraction path.
            }
            finally
            {
                DestroyIcon(icons[0]);
            }
        }

        return false;
    }

    private static bool TryWriteShellIcon(
        string iconPath,
        string cachePath,
        uint fileAttributes = 0,
        uint flags = ShgfiIcon | ShgfiLargeIcon)
    {
        var info = new ShellFileInfo();
        var result = SHGetFileInfo(
            iconPath,
            fileAttributes,
            ref info,
            (uint)Marshal.SizeOf<ShellFileInfo>(),
            flags);

        if (result == IntPtr.Zero || info.IconHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.IconHandle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(OutputIconSize, OutputIconSize));
            source.Freeze();
            return TryNormalizeAndSavePng(source, cachePath);
        }
        catch
        {
            return false;
        }
        finally
        {
            DestroyIcon(info.IconHandle);
        }
    }

    private static bool TryNormalizeAndSavePng(BitmapSource rawSource, string cachePath)
    {
        if (rawSource.PixelWidth <= 0 || rawSource.PixelHeight <= 0)
        {
            return false;
        }

        BitmapSource normalized;
        if (rawSource.PixelWidth == OutputIconSize && rawSource.PixelHeight == OutputIconSize)
        {
            normalized = rawSource;
        }
        else
        {
            var scale = Math.Min(
                OutputIconSize / (double)rawSource.PixelWidth,
                OutputIconSize / (double)rawSource.PixelHeight);
            var drawW = rawSource.PixelWidth * scale;
            var drawH = rawSource.PixelHeight * scale;
            var drawX = (OutputIconSize - drawW) / 2.0;
            var drawY = (OutputIconSize - drawH) / 2.0;

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(rawSource, new Rect(drawX, drawY, drawW, drawH));
            }

            var rtb = new RenderTargetBitmap(OutputIconSize, OutputIconSize, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            normalized = rtb;
        }

        if (!HasVisiblePixels(normalized))
        {
            return false;
        }

        var tmpPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(normalized));
            using (var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                encoder.Save(stream);
            }

            if (!IsValidCachedPng(tmpPath))
            {
                TryDeleteQuietly(tmpPath);
                return false;
            }

            try
            {
                File.Move(tmpPath, cachePath, overwrite: true);
            }
            catch (IOException)
            {
                // Another worker thread wrote the same valid cache entry simultaneously.
                TryDeleteQuietly(tmpPath);
                return IsValidCachedPng(cachePath);
            }

            return true;
        }
        catch
        {
            TryDeleteQuietly(tmpPath);
            return false;
        }
    }

    private static bool HasVisiblePixels(BitmapSource source)
    {
        var formatted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var w = formatted.PixelWidth;
        var h = formatted.PixelHeight;
        var stride = w * 4;
        var pixels = new byte[stride * h];
        formatted.CopyPixels(pixels, stride, 0);

        var visibleCount = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] > 16)
            {
                visibleCount++;
                if (visibleCount >= 4)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    [DllImport("User32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string szFileName,
        int nIconIndex,
        int cxIcon,
        int cyIcon,
        [Out] IntPtr[] phicon,
        [Out] uint[] piconid,
        uint nIcons,
        uint flags);

    [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref ShellFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr iconHandle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }
}
