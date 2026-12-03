using System.Text.RegularExpressions;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public enum UninstallCommandKind
{
    Msi,
    QuietRegistry,
    Registry,
    RunDll32
}

public sealed record ParsedUninstallCommand(
    string FileName,
    string Arguments,
    bool IsSilent,
    UninstallCommandKind Kind);

/// <summary>
/// Parses Windows UninstallString / QuietUninstallString registry entries into a direct
/// executable + argument list without ever delegating to cmd.exe or a shell interpreter.
/// </summary>
public static partial class UninstallCommandParser
{
    private static readonly HashSet<string> DisallowedShellHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe",
        "cmd",
        "powershell.exe",
        "powershell",
        "pwsh.exe",
        "pwsh",
        "wscript.exe",
        "cscript.exe",
        "mshta.exe"
    };

    public static ParsedUninstallCommand? TryParse(
        InstalledApp app,
        Func<string, bool>? fileExists = null)
    {
        var checkExists = fileExists ?? File.Exists;

        // 1. MSI product code detection (converts /I{GUID} modify entries to silent /x {GUID} uninstall).
        var msiGuid = TryExtractMsiGuid(app);
        if (!string.IsNullOrWhiteSpace(msiGuid))
        {
            var msiExecPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
            return new ParsedUninstallCommand(
                msiExecPath,
                $"/x {msiGuid} /qn /norestart",
                IsSilent: true,
                UninstallCommandKind.Msi);
        }

        // 2. Prefer QuietUninstallString when present and valid.
        if (!string.IsNullOrWhiteSpace(app.QuietUninstallString))
        {
            var quiet = TryParseCommandLine(app.QuietUninstallString, isQuiet: true, checkExists);
            if (quiet is not null)
            {
                return quiet;
            }
        }

        // 3. Fall back to standard UninstallString.
        if (!string.IsNullOrWhiteSpace(app.UninstallString))
        {
            return TryParseCommandLine(app.UninstallString, isQuiet: false, checkExists);
        }

        return null;
    }

    public static string? TryExtractMsiGuid(InstalledApp app)
    {
        foreach (var raw in new[] { app.QuietUninstallString, app.UninstallString })
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (raw.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                var match = MsiGuidRegex().Match(raw);
                if (match.Success)
                {
                    return match.Value;
                }
            }
        }

        if (app.IsWindowsInstaller && !string.IsNullOrWhiteSpace(app.RegistrySubKeyName))
        {
            var keyMatch = ExactGuidRegex().Match(app.RegistrySubKeyName.Trim());
            if (keyMatch.Success)
            {
                return keyMatch.Value;
            }
        }

        return null;
    }

    internal static ParsedUninstallCommand? TryParseCommandLine(
        string rawCommand,
        bool isQuiet,
        Func<string, bool>? fileExists = null)
    {
        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            return null;
        }

        var checkExists = fileExists ?? File.Exists;
        var expanded = Environment.ExpandEnvironmentVariables(rawCommand.Trim());
        if (string.IsNullOrWhiteSpace(expanded))
        {
            return null;
        }

        // Handle MSI commands passed directly to TryParseCommandLine.
        if (expanded.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var guidMatch = MsiGuidRegex().Match(expanded);
            if (guidMatch.Success)
            {
                var msiExecPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
                return new ParsedUninstallCommand(
                    msiExecPath,
                    $"/x {guidMatch.Value} /qn /norestart",
                    IsSilent: true,
                    UninstallCommandKind.Msi);
            }
        }

        string fileName;
        string arguments;

        if (expanded.StartsWith('"'))
        {
            var closingQuote = expanded.IndexOf('"', 1);
            if (closingQuote <= 1)
            {
                return null;
            }

            fileName = expanded[1..closingQuote].Trim();
            arguments = expanded[(closingQuote + 1)..].Trim();
        }
        else
        {
            (fileName, arguments) = SplitUnquotedExecutable(expanded, checkExists);
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var exeBaseName = Path.GetFileName(fileName);
        if (DisallowedShellHosts.Contains(exeBaseName))
        {
            return null;
        }

        // Handle rundll32.exe explicitly (resolve to System32).
        if (exeBaseName.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) ||
            exeBaseName.Equals("rundll32", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(arguments))
            {
                return null;
            }

            var rundllPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "rundll32.exe");
            return new ParsedUninstallCommand(rundllPath, arguments, isQuiet, UninstallCommandKind.RunDll32);
        }

        if (!Path.IsPathFullyQualified(fileName))
        {
            return null;
        }

        string fullExePath;
        try
        {
            fullExePath = Path.GetFullPath(fileName);
        }
        catch
        {
            return null;
        }

        if (!fullExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!checkExists(fullExePath))
        {
            return null;
        }

        return new ParsedUninstallCommand(
            fullExePath,
            arguments,
            IsSilent: isQuiet,
            isQuiet ? UninstallCommandKind.QuietRegistry : UninstallCommandKind.Registry);
    }

    private static (string FileName, string Arguments) SplitUnquotedExecutable(string command, Func<string, bool> fileExists)
    {
        // Fast check for system tools without full path like "rundll32.exe ..."
        var firstSpace = command.IndexOf(' ');
        if (firstSpace > 0)
        {
            var firstToken = command[..firstSpace].Trim();
            if (firstToken.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) ||
                firstToken.Equals("rundll32", StringComparison.OrdinalIgnoreCase))
            {
                return (firstToken, command[(firstSpace + 1)..].Trim());
            }
        }

        // Try every ".exe" boundary in the command string, preferring an existing executable path.
        var matches = ExeBoundaryRegex().Matches(command);
        foreach (Match match in matches)
        {
            var end = match.Index + 4; // include ".exe"
            var candidate = command[..end].Trim();
            if (fileExists(candidate))
            {
                var args = end < command.Length ? command[end..].Trim() : string.Empty;
                return (candidate, args);
            }
        }

        if (matches.Count > 0)
        {
            var last = matches[^1];
            var end = last.Index + 4;
            return (command[..end].Trim(), end < command.Length ? command[end..].Trim() : string.Empty);
        }

        return (command, string.Empty);
    }

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    private static partial Regex MsiGuidRegex();

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex ExactGuidRegex();

    [GeneratedRegex(@"\.exe(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ExeBoundaryRegex();
}
