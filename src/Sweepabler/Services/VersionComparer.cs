using System.Text.RegularExpressions;

namespace ProperAppUpdater.Services;

public static partial class VersionComparer
{
    public static int Compare(string? installedVersion, string? latestVersion)
    {
        var left = Parse(installedVersion);
        var right = Parse(latestVersion);

        if (left.CoreParts.Count == 0 || right.CoreParts.Count == 0)
        {
            return string.Compare(
                installedVersion ?? string.Empty,
                latestVersion ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
        }

        var max = Math.Max(left.CoreParts.Count, right.CoreParts.Count);
        for (var index = 0; index < max; index++)
        {
            var leftPart = index < left.CoreParts.Count ? left.CoreParts[index] : 0;
            var rightPart = index < right.CoreParts.Count ? right.CoreParts[index] : 0;

            if (leftPart != rightPart)
            {
                return leftPart.CompareTo(rightPart);
            }
        }

        // Per SemVer 2.0.0: a release with no pre-release tag ranks ABOVE any pre-release
        // sharing the same numeric core (e.g. 1.3.0 > 1.3.0-dev and 1.0.0 > 1.0.0beta).
        var leftIsStable = left.PrereleaseParts.Length == 0;
        var rightIsStable = right.PrereleaseParts.Length == 0;
        if (leftIsStable != rightIsStable)
        {
            return leftIsStable ? 1 : -1;
        }

        return ComparePrerelease(left.PrereleaseParts, right.PrereleaseParts);
    }

    public static string CleanVersion(string? version, string? versionRegex = null)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return string.Empty;
        }

        var trimmed = version.Trim();
        if (!string.IsNullOrWhiteSpace(versionRegex))
        {
            var configuredMatch = Regex.Match(
                trimmed,
                versionRegex,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (configuredMatch.Success)
            {
                trimmed = configuredMatch.Groups["version"].Success
                    ? configuredMatch.Groups["version"].Value
                    : configuredMatch.Value;
            }
        }

        // Strip SemVer build metadata (+commitsha) so it never pollutes version strings or comparisons.
        var buildSeparator = trimmed.IndexOf('+');
        if (buildSeparator >= 0)
        {
            trimmed = trimmed[..buildSeparator].Trim();
        }

        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        // Git for Windows tags releases as, for example,
        // "v2.55.0.windows.5" while its registry/installer version is
        // "2.55.0.5". Preserve that packaging revision; truncating the tag to
        // 2.55.0 can hide a real update from 2.55.0.2 to 2.55.0.5.
        trimmed = Regex.Replace(
            trimmed,
            @"(?<=\d)\.windows\.(?=\d)",
            ".",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var match = VersionPattern().Match(trimmed);
        return match.Success ? match.Value : trimmed;
    }

    private static ParsedVersion Parse(string? version)
    {
        var cleaned = CleanVersion(version);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return ParsedVersion.Empty;
        }

        var match = VersionPattern().Match(cleaned);
        if (!match.Success)
        {
            return ParsedVersion.Empty;
        }

        var coreParts = NumberPattern()
            .Matches(match.Groups["core"].Value)
            .Select(part => int.TryParse(part.Value, out var value) ? value : 0)
            .ToList();

        var preRaw = match.Groups["pre"].Value;
        var prereleaseParts = string.IsNullOrWhiteSpace(preRaw)
            ? Array.Empty<string>()
            : preRaw.Split('.', StringSplitOptions.RemoveEmptyEntries);

        return new ParsedVersion(coreParts, prereleaseParts);
    }

    private static int ComparePrerelease(string[] left, string[] right)
    {
        var shared = Math.Min(left.Length, right.Length);
        for (var index = 0; index < shared; index++)
        {
            var leftIsNum = long.TryParse(left[index], out var leftNum);
            var rightIsNum = long.TryParse(right[index], out var rightNum);

            int diff;
            if (leftIsNum && rightIsNum)
            {
                diff = leftNum.CompareTo(rightNum);
            }
            else if (leftIsNum != rightIsNum)
            {
                // SemVer 2.0.0 §11.4.3: numeric identifiers have lower precedence than non-numeric.
                diff = leftIsNum ? -1 : 1;
            }
            else
            {
                diff = string.Compare(left[index], right[index], StringComparison.OrdinalIgnoreCase);
            }

            if (diff != 0)
            {
                return diff;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    private readonly record struct ParsedVersion(List<int> CoreParts, string[] PrereleaseParts)
    {
        public static ParsedVersion Empty { get; } = new(new List<int>(), Array.Empty<string>());
    }

    [GeneratedRegex(@"(?<core>\d+(?:\.\d+){0,5})(?:-(?<pre>[0-9A-Za-z.-]+)|(?<pre>[A-Za-z][0-9A-Za-z]*))?")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumberPattern();
}
