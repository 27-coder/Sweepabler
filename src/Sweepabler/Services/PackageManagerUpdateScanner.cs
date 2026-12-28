using System.Diagnostics;
using System.Text;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public sealed class PackageManagerUpdateScanner
{
    private const int WingetNoApplicableUpdate = unchecked((int)0x8A15002B);
    private const int WingetNoApplicationsFound = unchecked((int)0x8A150014);

    public async Task<PackageManagerScanResult> ScanWithInventoryAsync(CancellationToken cancellationToken)
    {
        var updates = new List<PackageManagerUpdate>();
        var managedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var probes = await Task.WhenAll(
            TryScanWingetAsync(cancellationToken),
            TryScanChocolateyAsync(cancellationToken),
            TryScanScoopAsync(cancellationToken));

        foreach (var probe in probes)
        {
            updates.AddRange(probe.Updates);
            foreach (var name in probe.ManagedDisplayNames)
            {
                managedNames.Add(name);
            }
        }

        var normalizedUpdates = updates
            .Where(update => !string.IsNullOrWhiteSpace(update.PackageId))
            .GroupBy(update => $"{AppMatcher.Normalize(update.DisplayName)}|{update.Provider}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(update => update.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PackageManagerScanResult(normalizedUpdates, managedNames.OrderBy(name => name).ToList());
    }

    public async Task<IReadOnlyList<PackageManagerUpdate>> ScanAsync(CancellationToken cancellationToken)
    {
        return (await ScanWithInventoryAsync(cancellationToken)).Updates;
    }

    public async Task<IReadOnlyList<InstalledPackageInfo>> ScanInstalledPackagesAsync(CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(
            TryListWingetInstalledAsync(cancellationToken),
            TryListChocolateyInstalledAsync(cancellationToken),
            TryListScoopInstalledAsync(cancellationToken));

        return results
            .SelectMany(list => list)
            .Where(pkg => !string.IsNullOrWhiteSpace(pkg.PackageId))
            .GroupBy(pkg => $"{pkg.Provider}|{pkg.PackageId}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(pkg => pkg.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<bool> IsPackageInstalledAsync(string provider, string packageId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return false;
        }

        var normalizedProvider = provider.Trim().ToLowerInvariant();
        try
        {
            PackageIdentity.Require(normalizedProvider, packageId);
        }
        catch
        {
            return false;
        }

        var timeout = TimeSpan.FromMinutes(2);
        try
        {
            switch (normalizedProvider)
            {
                case "winget":
                {
                    var result = await RunAsync(
                        "winget",
                        $"list --id \"{packageId}\" --exact --accept-source-agreements --disable-interactivity",
                        timeout,
                        cancellationToken);
                    return WingetInstalledQueryShowsPresent(result, packageId);
                }

                case "choco":
                case "chocolatey":
                {
                    var result = await RunAsync("choco", "list --limit-output -r", timeout, cancellationToken);
                    if (result.TimedOut || result.ExitCode != 0) return true;
                    return ParseChocolateyInstalled(result.StdOut)
                        .Any(pkg => pkg.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase));
                }

                case "scoop":
                {
                    var result = await RunAsync("powershell.exe", BuildPowerShellCommand("scoop list"), timeout, cancellationToken);
                    if (result.TimedOut || result.ExitCode != 0) return true;
                    var bareName = packageId.Split('/')[^1];
                    return ParseScoopInstalled(result.StdOut)
                        .Any(pkg => pkg.PackageId.Equals(bareName, StringComparison.OrdinalIgnoreCase));
                }

                default:
                    return false;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return true;
        }
    }

    /// <summary>
    /// Re-queries a single package manager to see whether <paramref name="packageId"/>
    /// still has a pending update. Used after an update to confirm success without
    /// trusting the package manager's exit code. On any uncertainty (timeout/error) it
    /// returns true (still pending) so a real failure is never masked as success.
    /// </summary>
    public async Task<bool> HasPendingUpdateAsync(string provider, string packageId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return true;
        }

        var timeout = TimeSpan.FromMinutes(2);
        try
        {
            switch (provider.Trim().ToLowerInvariant())
            {
                case "winget":
                {
                    var result = await RunAsync(
                        "winget",
                        "upgrade --accept-source-agreements --disable-interactivity",
                        timeout,
                        cancellationToken);
                    return WingetQueryShowsPending(result, packageId);
                }

                case "choco":
                case "chocolatey":
                {
                    var result = await RunAsync("choco", "outdated -r --limit-output", timeout, cancellationToken);
                    return ChocolateyQueryShowsPending(result, packageId);
                }

                case "scoop":
                {
                    var result = await RunAsync("powershell.exe", BuildPowerShellCommand("scoop status"), timeout, cancellationToken);
                    return ScoopQueryShowsPending(result, packageId);
                }

                default:
                    return true;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return true;
        }
    }

    internal static bool WingetInstalledQueryShowsPresent(ProcessResult result, string packageId)
    {
        if (result.TimedOut)
        {
            return true;
        }

        if (ParseWingetInstalled(result.StdOut)
            .Any(pkg => pkg.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Only exit 0 (table parsed without this id) or APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND
        // confirms absence. Any other non-zero exit code indicates a failed query.
        return result.ExitCode != 0 && result.ExitCode != WingetNoApplicationsFound;
    }

    internal static bool WingetQueryShowsPending(ProcessResult result, string packageId)
    {
        if (result.TimedOut)
        {
            return true;
        }

        // Inspect rows before the exit code. WinGet can return UPDATE_NOT_APPLICABLE
        // for an installer-scope mismatch even while the global table still lists the
        // update; in that case it is not verified as current.
        if (ParseWinget(result.StdOut, onlyUpgradeRows: true)
            .Any(update => update.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return result.ExitCode != 0 && result.ExitCode != WingetNoApplicableUpdate;
    }

    internal static bool ChocolateyQueryShowsPending(ProcessResult result, string packageId)
    {
        if (result.TimedOut)
        {
            return true;
        }

        if (ParseChocolatey(result.StdOut)
            .Any(update => update.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return result.ExitCode is not 0 and not 2;
    }

    internal static bool ScoopQueryShowsPending(ProcessResult result, string packageId)
    {
        if (result.TimedOut)
        {
            return true;
        }

        if (ParseScoop(result.StdOut)
            .Any(update => update.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return result.ExitCode != 0;
    }

    private static async Task<PackageManagerProbeResult> TryScanWingetAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!CommandExists("winget"))
            {
                return PackageManagerProbeResult.Empty;
            }

            var upgradeTask = RunAsync(
                "winget",
                "upgrade --accept-source-agreements --disable-interactivity",
                TimeSpan.FromMinutes(3),
                cancellationToken);

            var listTask = RunAsync(
                "winget",
                "list --accept-source-agreements --disable-interactivity",
                TimeSpan.FromMinutes(3),
                cancellationToken);

            await Task.WhenAll(upgradeTask, listTask);
            var upgradeResult = await upgradeTask;
            var listResult = await listTask;

            var updates = !upgradeResult.TimedOut && (upgradeResult.ExitCode == 0 || !string.IsNullOrWhiteSpace(upgradeResult.StdOut))
                ? ParseWinget(upgradeResult.StdOut, onlyUpgradeRows: true).ToList()
                : new List<PackageManagerUpdate>();

            var managedNames = !listResult.TimedOut && (listResult.ExitCode == 0 || !string.IsNullOrWhiteSpace(listResult.StdOut))
                ? ParseWingetManagedNames(listResult.StdOut)
                : Array.Empty<string>();

            return new PackageManagerProbeResult(updates, managedNames);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return PackageManagerProbeResult.Empty;
        }
    }

    private static async Task<PackageManagerProbeResult> TryScanChocolateyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!CommandExists("choco"))
            {
                return PackageManagerProbeResult.Empty;
            }

            var outdatedTask = RunAsync(
                "choco",
                "outdated -r --limit-output",
                TimeSpan.FromMinutes(3),
                cancellationToken);

            var listTask = RunAsync(
                "choco",
                "list --limit-output -r",
                TimeSpan.FromMinutes(3),
                cancellationToken);

            await Task.WhenAll(outdatedTask, listTask);
            var outdatedResult = await outdatedTask;
            var listResult = await listTask;

            var updates = !outdatedResult.TimedOut && (outdatedResult.ExitCode is 0 or 2 || !string.IsNullOrWhiteSpace(outdatedResult.StdOut))
                ? ParseChocolatey(outdatedResult.StdOut).ToList()
                : new List<PackageManagerUpdate>();

            var managedNames = !listResult.TimedOut && (listResult.ExitCode == 0 || !string.IsNullOrWhiteSpace(listResult.StdOut))
                ? ParseChocolateyManagedNames(listResult.StdOut)
                : Array.Empty<string>();

            return new PackageManagerProbeResult(updates, managedNames);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return PackageManagerProbeResult.Empty;
        }
    }

    private static async Task<PackageManagerProbeResult> TryScanScoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!CommandExists("scoop"))
            {
                return PackageManagerProbeResult.Empty;
            }

            var statusTask = RunAsync(
                "powershell.exe",
                BuildPowerShellCommand("scoop status"),
                TimeSpan.FromMinutes(3),
                cancellationToken);

            var listTask = RunAsync(
                "powershell.exe",
                BuildPowerShellCommand("scoop list"),
                TimeSpan.FromMinutes(3),
                cancellationToken);

            await Task.WhenAll(statusTask, listTask);
            var statusResult = await statusTask;
            var listResult = await listTask;

            var updates = !statusResult.TimedOut && (statusResult.ExitCode == 0 || !string.IsNullOrWhiteSpace(statusResult.StdOut))
                ? ParseScoop(statusResult.StdOut).ToList()
                : new List<PackageManagerUpdate>();

            var managedNames = !listResult.TimedOut && (listResult.ExitCode == 0 || !string.IsNullOrWhiteSpace(listResult.StdOut))
                ? ParseScoopManagedNames(listResult.StdOut)
                : Array.Empty<string>();

            return new PackageManagerProbeResult(updates, managedNames);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return PackageManagerProbeResult.Empty;
        }
    }

    internal static IReadOnlyList<PackageManagerUpdate> ParseWinget(string output, bool onlyUpgradeRows)
    {
        var updates = new List<PackageManagerUpdate>();
        foreach (var row in EnumerateWingetRows(output, onlyUpgradeRows))
        {
            updates.Add(new PackageManagerUpdate
            {
                Provider = "winget",
                PackageId = row.PackageId,
                DisplayName = row.Name,
                InstalledVersion = row.InstalledVersion,
                AvailableVersion = row.AvailableVersion,
                SourceName = "WinGet",
                TrustSummary = $"manifest:{row.PackageId}",
                RequiresElevation = IsLikelyMachineWideWingetPackage(row.PackageId, row.Source)
            });
        }

        return updates;
    }

    private sealed record WingetTableLayout(int IdStart, int VersionStart, int AvailableStart, int SourceStart)
    {
        public bool HasAvailable => AvailableStart > VersionStart && AvailableStart < SourceStart;
    }

    private sealed record WingetParsedRow(
        string Name,
        string PackageId,
        string InstalledVersion,
        string AvailableVersion,
        string Source);

    private static IEnumerable<WingetParsedRow> EnumerateWingetRows(string output, bool onlyUpgradeRows)
    {
        var lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

        for (var index = 1; index < lines.Length; index++)
        {
            if (!IsWingetSeparatorLine(lines[index]))
            {
                continue;
            }

            // WinGet localizes column titles to the OS display language (e.g. Turkish
            // "Ad / Kimlik / Sürüm / Kullanılabilir / Kaynak"), so locate columns structurally
            // from the header line directly above the dash separator rather than English words.
            var layout = TryParseWingetHeader(lines[index - 1]);
            if (layout is null)
            {
                continue;
            }

            if (onlyUpgradeRows && !layout.HasAvailable)
            {
                continue;
            }

            for (index += 1; index < lines.Length; index++)
            {
                var line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    break;
                }

                if (IsWingetSeparatorLine(line))
                {
                    continue;
                }

                if (TryParseWingetRow(line, layout, onlyUpgradeRows, out var row))
                {
                    yield return row;
                }
            }
        }
    }

    private static bool IsWingetSeparatorLine(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < 10)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static WingetTableLayout? TryParseWingetHeader(string header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        // Fast path: 4 or 5 whitespace-delimited single-word headers (EN, TR, DE, FR, ES, RU, CJK, etc.).
        var wordStarts = FindTokenStarts(header);
        if (wordStarts.Count == 4)
        {
            return new WingetTableLayout(wordStarts[1], wordStarts[2], -1, wordStarts[3]);
        }

        if (wordStarts.Count == 5)
        {
            return new WingetTableLayout(wordStarts[1], wordStarts[2], wordStarts[3], wordStarts[4]);
        }

        // Fallback for locales where a column title itself contains a single space: split on 2+ spaces.
        var multiSpaceStarts = FindMultiSpaceColumnStarts(header);
        if (multiSpaceStarts.Count == 4)
        {
            return new WingetTableLayout(multiSpaceStarts[1], multiSpaceStarts[2], -1, multiSpaceStarts[3]);
        }

        if (multiSpaceStarts.Count == 5)
        {
            return new WingetTableLayout(multiSpaceStarts[1], multiSpaceStarts[2], multiSpaceStarts[3], multiSpaceStarts[4]);
        }

        return null;
    }

    private static List<int> FindTokenStarts(string line)
    {
        var starts = new List<int>();
        var inToken = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (!char.IsWhiteSpace(line[i]))
            {
                if (!inToken)
                {
                    starts.Add(i);
                    inToken = true;
                }
            }
            else
            {
                inToken = false;
            }
        }

        return starts;
    }

    private static List<int> FindMultiSpaceColumnStarts(string line)
    {
        var starts = new List<int>();
        var i = 0;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        if (i >= line.Length) return starts;

        starts.Add(i);
        var spaces = 0;
        for (; i < line.Length; i++)
        {
            if (line[i] == ' ')
            {
                spaces++;
            }
            else
            {
                if (spaces >= 2)
                {
                    starts.Add(i);
                }

                spaces = 0;
            }
        }

        return starts;
    }

    private static bool TryParseWingetRow(
        string line,
        WingetTableLayout layout,
        bool onlyUpgradeRows,
        out WingetParsedRow row)
    {
        row = default!;

        // 1. Try header-aligned column slicing first.
        if (line.Length > layout.SourceStart)
        {
            var source = Slice(line, layout.SourceStart, line.Length - layout.SourceStart).Trim();
            if (IsSupportedWingetSource(source))
            {
                var versionEnd = layout.HasAvailable ? layout.AvailableStart : layout.SourceStart;
                var name = Slice(line, 0, layout.IdStart).Trim();
                var packageId = Slice(line, layout.IdStart, layout.VersionStart - layout.IdStart).Trim();
                var installed = Slice(line, layout.VersionStart, versionEnd - layout.VersionStart).Trim();
                var available = layout.HasAvailable
                    ? Slice(line, layout.AvailableStart, layout.SourceStart - layout.AvailableStart).Trim()
                    : string.Empty;

                if (IsCleanWingetRow(name, packageId, installed, available, onlyUpgradeRows))
                {
                    row = new WingetParsedRow(name, packageId, installed, available, source);
                    return true;
                }
            }
        }

        // 2. Fallback for wide/non-ASCII rows whose columns overflowed header character offsets:
        // parse right-to-left anchored on the untranslated trailing source token ("winget"/"msstore").
        return TryParseWingetRowRightToLeft(line, layout.HasAvailable, onlyUpgradeRows, out row);
    }

    private static bool TryParseWingetRowRightToLeft(
        string line,
        bool hasAvailableColumn,
        bool onlyUpgradeRows,
        out WingetParsedRow row)
    {
        row = default!;
        var tokens = FindTokenSpans(line);
        if (tokens.Count < (onlyUpgradeRows ? 5 : 4))
        {
            return false;
        }

        var sourceSpan = tokens[^1];
        var source = line.Substring(sourceSpan.Start, sourceSpan.Length);
        if (!IsSupportedWingetSource(source))
        {
            return false;
        }

        var cursor = tokens.Count - 2;
        var available = string.Empty;

        if (hasAvailableColumn && onlyUpgradeRows)
        {
            if (!TryPopVersionToken(line, tokens, ref cursor, out available))
            {
                return false;
            }
        }

        if (!TryPopVersionToken(line, tokens, ref cursor, out var installed))
        {
            return false;
        }

        if (cursor < 1)
        {
            return false;
        }

        // In a 5-column `winget list` row where Available is populated, `installed` above was
        // actually Available when the preceding token is a version (e.g. "24.08" or "< 1.0.0")
        // rather than a package id.
        if (hasAvailableColumn && !onlyUpgradeRows && cursor >= 2)
        {
            var probeCursor = cursor;
            var candidateSpan = tokens[probeCursor];
            var candidate = line.Substring(candidateSpan.Start, candidateSpan.Length);
            var candidateLooksLikeVersion = LooksLikePureVersionToken(candidate) || !IsValidWingetPackageId(candidate);
            if (candidateLooksLikeVersion)
            {
                var nextCursor = probeCursor - 1;
                if (nextCursor >= 1 && line.Substring(tokens[nextCursor].Start, tokens[nextCursor].Length) is "<" or ">")
                {
                    nextCursor--;
                }

                if (nextCursor >= 1)
                {
                    var earlierId = line.Substring(tokens[nextCursor].Start, tokens[nextCursor].Length);
                    if (IsValidWingetPackageId(earlierId) && !LooksLikePureVersionToken(earlierId))
                    {
                        available = installed;
                        if (!TryPopVersionToken(line, tokens, ref cursor, out installed) || cursor < 1)
                        {
                            return false;
                        }
                    }
                }
            }
        }

        var idSpan = tokens[cursor];
        var packageId = line.Substring(idSpan.Start, idSpan.Length);
        var name = line[..idSpan.Start].Trim();

        if (!IsCleanWingetRow(name, packageId, installed, available, onlyUpgradeRows))
        {
            return false;
        }

        row = new WingetParsedRow(name, packageId, installed, available, source);
        return true;
    }

    private static bool TryPopVersionToken(
        string line,
        List<(int Start, int Length)> tokens,
        ref int cursor,
        out string value)
    {
        value = string.Empty;
        if (cursor < 0)
        {
            return false;
        }

        var span = tokens[cursor];
        var token = line.Substring(span.Start, span.Length);
        cursor--;

        // WinGet formats lower-bounded versions as "< 1.2.3" (two whitespace-separated tokens).
        if (cursor >= 0)
        {
            var prevSpan = tokens[cursor];
            var prev = line.Substring(prevSpan.Start, prevSpan.Length);
            if (prev is "<" or ">")
            {
                token = $"{prev} {token}";
                cursor--;
            }
        }

        value = token;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static List<(int Start, int Length)> FindTokenSpans(string line)
    {
        var spans = new List<(int Start, int Length)>();
        var i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            var start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            spans.Add((start, i - start));
        }

        return spans;
    }

    private static bool IsSupportedWingetSource(string source)
    {
        return source.Equals("winget", StringComparison.OrdinalIgnoreCase) ||
               source.Equals("msstore", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCleanWingetRow(
        string name,
        string packageId,
        string installed,
        string available,
        bool onlyUpgradeRows)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(packageId) ||
            string.IsNullOrWhiteSpace(installed) ||
            !IsValidWingetPackageId(packageId))
        {
            return false;
        }

        if (onlyUpgradeRows && string.IsNullOrWhiteSpace(available))
        {
            return false;
        }

        return true;
    }

    private static bool LooksLikePureVersionToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        if (token.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("Bilinmiyor", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var core = token.Split(['-', '+'], 2)[0];
        if (!core.Contains('.') || !char.IsDigit(core[0]))
        {
            return false;
        }

        foreach (var ch in core)
        {
            if (!char.IsDigit(ch) && ch != '.')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidWingetPackageId(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId) || packageId.Any(char.IsWhiteSpace))
        {
            return false;
        }

        try
        {
            PackageIdentity.Require("winget", packageId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsLikelyMachineWideWingetPackage(string packageId, string source)
    {
        if (source.Contains("msstore", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return packageId.StartsWith("Python.Python.", StringComparison.OrdinalIgnoreCase) ||
               packageId.StartsWith("Python.Launcher", StringComparison.OrdinalIgnoreCase) ||
               packageId.StartsWith("Microsoft.AppInstaller", StringComparison.OrdinalIgnoreCase) ||
               packageId.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> ParseWingetManagedNames(string output)
    {
        return ParseWinget(output, onlyUpgradeRows: false)
            .Select(update => update.DisplayName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static IReadOnlyList<PackageManagerUpdate> ParseChocolatey(string output)
    {
        var updates = output
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('|'))
            .Where(parts => parts.Length >= 3)
            .Select(parts => new
            {
                PackageId = parts[0].Trim(),
                InstalledVersion = parts[1].Trim(),
                AvailableVersion = parts[2].Trim()
            })
            // Chocolatey has occasionally emitted stale rows whose installed and
            // available versions are identical. They are not updates and previously
            // produced false "Updated" history records.
            .Where(row =>
                !string.IsNullOrWhiteSpace(row.PackageId) &&
                !string.IsNullOrWhiteSpace(row.InstalledVersion) &&
                !string.IsNullOrWhiteSpace(row.AvailableVersion) &&
                !string.Equals(row.InstalledVersion, row.AvailableVersion, StringComparison.OrdinalIgnoreCase))
            .GroupBy(row => row.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        // Chocolatey's python/python3 packages are aliases for the concrete packages
        // (for example python313). Showing all of them asks the user to update the same
        // runtime multiple times. Prefer the concrete package whenever it is present.
        var hasConcretePython = updates.Any(row => IsConcretePythonPackage(row.PackageId));
        var hasPython3Alias = updates.Any(row => row.PackageId.Equals("python3", StringComparison.OrdinalIgnoreCase));

        return updates
            .Where(row =>
                !(hasConcretePython && IsPythonAlias(row.PackageId)) &&
                !(hasPython3Alias && row.PackageId.Equals("python", StringComparison.OrdinalIgnoreCase)))
            .Select(parts => new PackageManagerUpdate
            {
                Provider = "choco",
                PackageId = parts.PackageId,
                DisplayName = parts.PackageId,
                InstalledVersion = parts.InstalledVersion,
                AvailableVersion = parts.AvailableVersion,
                SourceName = "Chocolatey",
                TrustSummary = $"package:{parts.PackageId}",
                RequiresElevation = true
            })
            .ToList();
    }

    private static bool IsPythonAlias(string packageId)
    {
        return packageId.Equals("python", StringComparison.OrdinalIgnoreCase) ||
               packageId.Equals("python3", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsConcretePythonPackage(string packageId)
    {
        const string prefix = "python";
        if (!packageId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = packageId[prefix.Length..];
        return suffix.Length >= 2 && suffix.All(char.IsDigit);
    }

    private static IReadOnlyList<string> ParseChocolateyManagedNames(string output)
    {
        return output
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('|')[0].Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IReadOnlyList<PackageManagerUpdate> ParseScoop(string output)
    {
        var updates = new List<PackageManagerUpdate>();

        foreach (var rawLine in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 ||
                line.StartsWith("WARN", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Name", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("-", StringComparison.Ordinal) ||
                // Scoop status banners are full sentences, not app rows. Filtering these
                // is what stops "Scoop is up to date." becoming a phantom "Scoop" update.
                line.Contains("is ok", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("up to date", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("out of date", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("updates are available", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                continue;
            }

            var installed = parts[1];
            var available = parts[2];

            // A genuine app row has version-like columns (they contain digits) and a real
            // version change. English words like "is"/"up" never qualify.
            if (!installed.Any(char.IsDigit) ||
                !available.Any(char.IsDigit) ||
                string.Equals(installed, available, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            updates.Add(new PackageManagerUpdate
            {
                Provider = "scoop",
                PackageId = parts[0],
                DisplayName = parts[0],
                InstalledVersion = installed,
                AvailableVersion = available,
                SourceName = "Scoop",
                TrustSummary = $"manifest:{parts[0]}",
                RequiresElevation = false
            });
        }

        return updates;
    }

    private static IReadOnlyList<string> ParseScoopManagedNames(string output)
    {
        var names = new List<string>();

        foreach (var rawLine in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 ||
                line.StartsWith("Installed apps", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Name", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("-", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
            {
                names.Add(parts[0]);
            }
        }

        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Slice(string value, int startIndex, int length)
    {
        if (startIndex >= value.Length)
        {
            return string.Empty;
        }

        var safeLength = Math.Min(length, value.Length - startIndex);
        return value.Substring(startIndex, safeLength);
    }

    private static bool CommandExists(string command) => ToolLocator.Find(command) is not null;

    private static string BuildPowerShellCommand(string command)
    {
        return $"-NoProfile -ExecutionPolicy Bypass -Command \"$ErrorActionPreference='Stop'; {(command.StartsWith("scoop ", StringComparison.Ordinal) ? ToolLocator.ScoopCommand(command) : command)}\"";
    }

    private static async Task<ProcessResult> RunAsync(
        string fileName,
        string arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ToolLocator.Require(fileName),
                Arguments = arguments,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false
            }
        };

        // Keep stdout and stderr separate: stderr (error banners, warnings) must never
        // be fed to the row parsers, or it fabricates phantom update entries.
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                stdout.AppendLine(args.Data);
            }
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                stderr.AppendLine(args.Data);
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            await ProcessTermination.KillTreeAndWaitAsync(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            timedOut = true;
        }

        return new ProcessResult(process.HasExited ? process.ExitCode : -1, stdout.ToString(), stderr.ToString(), timedOut);
    }

    internal sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    private static async Task<IReadOnlyList<InstalledPackageInfo>> TryListWingetInstalledAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!CommandExists("winget")) return Array.Empty<InstalledPackageInfo>();
            var result = await RunAsync("winget", "list --accept-source-agreements --disable-interactivity", TimeSpan.FromMinutes(2), cancellationToken);
            if (result.TimedOut || (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.StdOut)))
                return Array.Empty<InstalledPackageInfo>();
            return ParseWingetInstalled(result.StdOut);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Array.Empty<InstalledPackageInfo>();
        }
    }

    private static async Task<IReadOnlyList<InstalledPackageInfo>> TryListChocolateyInstalledAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!CommandExists("choco")) return Array.Empty<InstalledPackageInfo>();
            var result = await RunAsync("choco", "list --limit-output -r", TimeSpan.FromMinutes(2), cancellationToken);
            if (result.TimedOut || (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.StdOut)))
                return Array.Empty<InstalledPackageInfo>();
            return ParseChocolateyInstalled(result.StdOut);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Array.Empty<InstalledPackageInfo>();
        }
    }

    private static async Task<IReadOnlyList<InstalledPackageInfo>> TryListScoopInstalledAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!CommandExists("scoop")) return Array.Empty<InstalledPackageInfo>();
            var result = await RunAsync("powershell.exe", BuildPowerShellCommand("scoop list"), TimeSpan.FromMinutes(2), cancellationToken);
            if (result.TimedOut || (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.StdOut)))
                return Array.Empty<InstalledPackageInfo>();
            return ParseScoopInstalled(result.StdOut);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Array.Empty<InstalledPackageInfo>();
        }
    }

    internal static IReadOnlyList<InstalledPackageInfo> ParseWingetInstalled(string output)
    {
        return EnumerateWingetRows(output, onlyUpgradeRows: false)
            .Select(row => new InstalledPackageInfo("winget", row.PackageId, row.Name, row.InstalledVersion, "WinGet"))
            .ToList();
    }

    internal static IReadOnlyList<InstalledPackageInfo> ParseChocolateyInstalled(string output)
    {
        var packages = new List<InstalledPackageInfo>();
        foreach (var rawLine in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split('|');
            if (parts.Length < 2) continue;
            var id = parts[0].Trim();
            var version = parts[1].Trim();
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (id.Equals("chocolatey", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("chocolatey-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                PackageIdentity.Require("choco", id);
            }
            catch
            {
                continue;
            }

            packages.Add(new InstalledPackageInfo("choco", id, id, version, "Chocolatey"));
        }

        return packages;
    }

    internal static IReadOnlyList<InstalledPackageInfo> ParseScoopInstalled(string output)
    {
        var packages = new List<InstalledPackageInfo>();
        foreach (var rawLine in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 ||
                line.StartsWith("Installed apps", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Name", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("-", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var id = parts[0].Trim();
            var version = parts[1].Trim();
            if (id.Equals("scoop", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                PackageIdentity.Require("scoop", id);
            }
            catch
            {
                continue;
            }

            packages.Add(new InstalledPackageInfo("scoop", id, id, version, "Scoop"));
        }

        return packages;
    }

    private sealed record PackageManagerProbeResult(
        IReadOnlyList<PackageManagerUpdate> Updates,
        IReadOnlyList<string> ManagedDisplayNames)
    {
        public static PackageManagerProbeResult Empty { get; } = new(
            Array.Empty<PackageManagerUpdate>(),
            Array.Empty<string>());
    }
}

public sealed record PackageManagerScanResult(
    IReadOnlyList<PackageManagerUpdate> Updates,
    IReadOnlyList<string> ManagedDisplayNames);

public sealed record InstalledPackageInfo(
    string Provider,
    string PackageId,
    string DisplayName,
    string InstalledVersion,
    string SourceName);
