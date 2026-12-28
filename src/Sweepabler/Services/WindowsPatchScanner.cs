using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ProperAppUpdater.Services;

public enum PatchControlStatus
{
    Active,
    LockedOff,
    Drifted,
    NotApplicable
}

public enum PatchAppStatus
{
    Installed,
    ProvisionedOnly,
    SystemLocked,
    Removed
}

public sealed record RegistryValueReading(bool KeyExists, bool ValueExists, RegistryValueKind Kind, object? Value);

public sealed record InstalledAppxRecord(string Name, string PackageFullName, string Version, bool NonRemovable = false);

public sealed record ProvisionedAppxRecord(string DisplayName, string PackageName);

public sealed record AppxInventory(
    IReadOnlyList<InstalledAppxRecord> Installed,
    IReadOnlyList<ProvisionedAppxRecord> Provisioned)
{
    public static AppxInventory Empty { get; } = new(Array.Empty<InstalledAppxRecord>(), Array.Empty<ProvisionedAppxRecord>());
}

public sealed record PatchCheckResult(
    string Kind,
    string Target,
    bool IsLocked,
    string CurrentValue);

public sealed record DetectedPatchControl(
    PatchControlSpec Spec,
    PatchControlStatus Status,
    int MatchedChecks,
    int TotalChecks,
    IReadOnlyList<PatchCheckResult> Checks,
    string ConflictNote = "");

public sealed record DetectedPatchApp(
    PatchAppSpec Spec,
    PatchAppStatus Status,
    IReadOnlyList<InstalledAppxRecord> InstalledPackages,
    IReadOnlyList<ProvisionedAppxRecord> ProvisionedPackages,
    string ExecutablePath,
    string UninstallerPath,
    string ConflictNote = "");

public interface IPatchSystemProbe
{
    int GetWindowsBuildNumber();
    string GetWindowsEdition();
    bool IsEdgeUninstallRegionLocked();
    bool HasAlternateBrowserInstalled();
    bool IsOneDriveKnownFolderActive();
    RegistryValueReading ReadRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName);
    int? ReadServiceStartType(string serviceName);
    Task<IReadOnlyDictionary<string, bool>> QueryScheduledTasksAsync(IReadOnlyList<string> taskPaths, CancellationToken cancellationToken);
    Task<AppxInventory> QueryAppxInventoryAsync(CancellationToken cancellationToken);
    string FindEdgeExecutablePath();
    string FindEdgeSetupPath();
    string FindOneDriveExecutablePath();
    string FindOneDriveSetupPath();
}

/// <summary>
/// Read-only live scanner for the Patch deck. Evaluates Windows build, registry policy
/// values, service start types, scheduled task enabled states, Appx packages, Edge, and
/// OneDrive using locale-independent APIs and JSON PowerShell probes.
/// </summary>
public sealed class WindowsPatchScanner
{
    private readonly IPatchSystemProbe _probe;

    public WindowsPatchScanner(IPatchSystemProbe? probe = null)
    {
        _probe = probe ?? new WindowsPatchSystemProbe();
    }

    public async Task<IReadOnlyList<DetectedPatchControl>> ScanControlsAsync(CancellationToken cancellationToken)
    {
        var osBuild = _probe.GetWindowsBuildNumber();
        var allTasks = WindowsPatchCatalog.Controls
            .SelectMany(c => c.DisableScheduledTasks)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var needsAppx = WindowsPatchCatalog.Controls.Any(c => c.CompanionAppxNames.Count > 0);

        var tasksProbe = allTasks.Count > 0
            ? _probe.QueryScheduledTasksAsync(allTasks, cancellationToken)
            : Task.FromResult<IReadOnlyDictionary<string, bool>>(new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase));
        var appxProbe = needsAppx
            ? _probe.QueryAppxInventoryAsync(cancellationToken)
            : Task.FromResult(AppxInventory.Empty);

        await Task.WhenAll(tasksProbe, appxProbe);
        var taskStates = await tasksProbe;
        var appxInventory = await appxProbe;

        var results = new List<DetectedPatchControl>(WindowsPatchCatalog.Controls.Count);
        foreach (var spec in WindowsPatchCatalog.Controls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(EvaluateControl(spec, osBuild, taskStates, appxInventory));
        }

        return results;
    }

    public async Task<DetectedPatchControl> ScanSingleControlAsync(PatchControlSpec spec, CancellationToken cancellationToken)
    {
        var osBuild = _probe.GetWindowsBuildNumber();
        var taskStates = spec.DisableScheduledTasks.Count > 0
            ? await _probe.QueryScheduledTasksAsync(spec.DisableScheduledTasks, cancellationToken)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var appxInventory = spec.CompanionAppxNames.Count > 0 || spec.Id == "no-background-uwp"
            ? await _probe.QueryAppxInventoryAsync(cancellationToken)
            : AppxInventory.Empty;
        return EvaluateControl(spec, osBuild, taskStates, appxInventory);
    }

    public async Task<IReadOnlyList<DetectedPatchApp>> ScanAppsAsync(CancellationToken cancellationToken)
    {
        var appxInventory = await _probe.QueryAppxInventoryAsync(cancellationToken);
        var results = new List<DetectedPatchApp>(WindowsPatchCatalog.Apps.Count);

        foreach (var spec in WindowsPatchCatalog.Apps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(EvaluateApp(spec, appxInventory));
        }

        return results;
    }

    public async Task<DetectedPatchApp> ScanSingleAppAsync(PatchAppSpec spec, CancellationToken cancellationToken)
    {
        var appxInventory = await _probe.QueryAppxInventoryAsync(cancellationToken);
        return EvaluateApp(spec, appxInventory);
    }

    internal DetectedPatchControl EvaluateControl(
        PatchControlSpec spec,
        int osBuild,
        IReadOnlyDictionary<string, bool> taskStates,
        AppxInventory appxInventory)
    {
        if (spec.MinWindowsBuild > 0 && osBuild > 0 && osBuild < spec.MinWindowsBuild)
        {
            return new DetectedPatchControl(spec, PatchControlStatus.NotApplicable, 0, 0, Array.Empty<PatchCheckResult>());
        }

        var checks = new List<PatchCheckResult>();
        var total = 0;
        var matched = 0;

        foreach (var rule in spec.RegistryRules)
        {
            total++;
            var reading = _probe.ReadRegistryValue(rule.Hive, rule.View, rule.SubKeyPath, rule.ValueName);
            var isLocked = reading.ValueExists && RegistryValuesEqual(reading.Value, rule.PatchedValue, rule.ValueKind);
            if (isLocked) matched++;
            var currentText = reading.ValueExists
                ? Convert.ToString(reading.Value, CultureInfo.InvariantCulture) ?? string.Empty
                : "<absent>";
            checks.Add(new PatchCheckResult("Registry", rule.FullDisplayPath, isLocked, currentText));
        }

        foreach (var serviceName in spec.DisableServices)
        {
            var startType = _probe.ReadServiceStartType(serviceName);
            if (startType is null)
            {
                continue; // Service does not exist on this SKU — does not block LockedOff.
            }

            total++;
            var isLocked = startType.Value == 4; // Disabled
            if (isLocked) matched++;
            var startLabel = startType.Value switch
            {
                2 => "Automatic",
                3 => "Manual",
                4 => "Disabled",
                _ => $"Start={startType.Value}"
            };
            checks.Add(new PatchCheckResult("Service", serviceName, isLocked, startLabel));
        }

        foreach (var taskPath in spec.DisableScheduledTasks)
        {
            if (!taskStates.TryGetValue(taskPath, out var isEnabled))
            {
                continue; // Task absent on this Windows build.
            }

            total++;
            var isLocked = !isEnabled;
            if (isLocked) matched++;
            checks.Add(new PatchCheckResult("Task", taskPath, isLocked, isEnabled ? "Enabled" : "Disabled"));
        }

        foreach (var appxName in spec.CompanionAppxNames)
        {
            var installed = appxInventory.Installed.Any(pkg =>
                !pkg.NonRemovable &&
                !PatchSafetyGuard.IsProtectedWindowsPackage(pkg.Name) &&
                MatchesPackagePattern(pkg.Name, appxName));
            if (installed)
            {
                total++;
                checks.Add(new PatchCheckResult("Appx", appxName, IsLocked: false, "Installed"));
            }
        }

        var status = total == 0 || matched == total
            ? PatchControlStatus.LockedOff
            : matched == 0
                ? PatchControlStatus.Active
                : PatchControlStatus.Drifted;

        var conflict = BuildControlConflictNote(spec, appxInventory);
        return new DetectedPatchControl(spec, status, matched, total, checks, conflict);
    }

    private string BuildControlConflictNote(PatchControlSpec spec, AppxInventory appxInventory)
    {
        var notes = new List<string>();
        var text = LocalizationService.Current;

        if (!string.IsNullOrWhiteSpace(spec.CautionKey))
        {
            notes.Add(text.Get(spec.CautionKey));
        }

        switch (spec.Id)
        {
            case "telemetry-hard-off":
            {
                var edition = _probe.GetWindowsEdition();
                if (!string.IsNullOrWhiteSpace(edition) &&
                    edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(text.Get("PatchConflictHomeTelemetry"));
                }

                break;
            }

            case "block-onedrive-sync":
                if (_probe.IsOneDriveKnownFolderActive())
                {
                    notes.Add(text.Get("PatchConflictOneDriveFolders"));
                }

                break;

            case "no-background-uwp":
            {
                var bgApps = FindBackgroundSensitiveStoreApps(appxInventory);
                if (bgApps.Count > 0)
                {
                    notes.Add(string.Format(text.Get("PatchConflictBackgroundUwp"), string.Join(", ", bgApps.Take(3))));
                }

                break;
            }

            case "no-game-dvr":
                notes.Add(text.Get("PatchConflictGameDvr"));
                break;
        }

        return string.Join(" ", notes.Where(n => !string.IsNullOrWhiteSpace(n)));
    }

    private static IReadOnlyList<string> FindBackgroundSensitiveStoreApps(AppxInventory inventory)
    {
        string[] sensitiveTokens = ["WhatsApp", "Telegram", "RealtekAudioControl", "Razer", "Discord", "Alarms", "WindowsCommunicationsApps", "Spotify"];
        return inventory.Installed
            .Select(pkg => pkg.Name)
            .Where(name => sensitiveTokens.Any(tok => name.Contains(tok, StringComparison.OrdinalIgnoreCase)))
            .Select(name => name.Contains('.') ? name.Split('.')[^1] : name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private DetectedPatchApp EvaluateApp(PatchAppSpec spec, AppxInventory appxInventory)
    {
        var allMatchedInstalled = MatchInstalledAppx(spec.PackageNamePatterns, appxInventory.Installed, includeNonRemovable: true);
        var removableInstalled = allMatchedInstalled.Where(p => !p.NonRemovable).ToList();
        var lockedInstalled = allMatchedInstalled.Where(p => p.NonRemovable).ToList();
        var provisionedAppx = MatchProvisionedAppx(spec.PackageNamePatterns, appxInventory.Provisioned);
        var text = LocalizationService.Current;
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.CautionKey))
        {
            notes.Add(text.Get(spec.CautionKey));
        }

        switch (spec.Kind)
        {
            case PatchAppKind.EdgeBrowser:
            {
                var edgeExe = _probe.FindEdgeExecutablePath();
                var edgeSetup = _probe.FindEdgeSetupPath();
                var hasEdgeExe = !string.IsNullOrWhiteSpace(edgeExe);
                var isRegionLocked = _probe.IsEdgeUninstallRegionLocked();

                if (hasEdgeExe && !_probe.HasAlternateBrowserInstalled())
                {
                    notes.Add(text.Get("PatchConflictNoAltBrowser"));
                }

                if (hasEdgeExe && isRegionLocked)
                {
                    notes.Add(text.Get("PatchConflictEdgeRegionLock"));
                }

                if (hasEdgeExe && string.IsNullOrWhiteSpace(edgeSetup) && removableInstalled.Count == 0)
                {
                    notes.Add(text.Get("PatchConflictEdgeNoSetup"));
                    return new DetectedPatchApp(spec, PatchAppStatus.SystemLocked, lockedInstalled, provisionedAppx, edgeExe, edgeSetup, string.Join(" ", notes));
                }

                var isInstalled = hasEdgeExe || removableInstalled.Count > 0;
                var status = isInstalled
                    ? PatchAppStatus.Installed
                    : lockedInstalled.Count > 0
                        ? PatchAppStatus.SystemLocked
                        : provisionedAppx.Count > 0
                            ? PatchAppStatus.ProvisionedOnly
                            : PatchAppStatus.Removed;

                if (status == PatchAppStatus.SystemLocked)
                {
                    notes.Add(text.Get("PatchConflictSystemLockedAppx"));
                }

                return new DetectedPatchApp(spec, status, removableInstalled, provisionedAppx, edgeExe, edgeSetup, string.Join(" ", notes));
            }

            case PatchAppKind.OneDrive:
            {
                var exe = _probe.FindOneDriveExecutablePath();
                var setup = _probe.FindOneDriveSetupPath();
                var hasExe = !string.IsNullOrWhiteSpace(exe);

                if ((hasExe || removableInstalled.Count > 0) && _probe.IsOneDriveKnownFolderActive())
                {
                    notes.Add(text.Get("PatchConflictOneDriveFolders"));
                }

                if (hasExe && string.IsNullOrWhiteSpace(setup) && removableInstalled.Count == 0)
                {
                    notes.Add(text.Get("PatchConflictOneDriveNoSetup"));
                    return new DetectedPatchApp(spec, PatchAppStatus.SystemLocked, lockedInstalled, provisionedAppx, exe, setup, string.Join(" ", notes));
                }

                var isInstalled = hasExe || removableInstalled.Count > 0;
                var status = isInstalled
                    ? PatchAppStatus.Installed
                    : provisionedAppx.Count > 0
                        ? PatchAppStatus.ProvisionedOnly
                        : PatchAppStatus.Removed;
                return new DetectedPatchApp(spec, status, removableInstalled, provisionedAppx, exe, setup, string.Join(" ", notes));
            }

            default:
            {
                if (spec.Id == "xbox-apps" &&
                    appxInventory.Installed.Any(p => p.Name.Equals("Microsoft.GamingServices", StringComparison.OrdinalIgnoreCase)))
                {
                    notes.Add(text.Get("PatchConflictXboxGaming"));
                }

                var status = removableInstalled.Count > 0
                    ? PatchAppStatus.Installed
                    : lockedInstalled.Count > 0
                        ? PatchAppStatus.SystemLocked
                        : provisionedAppx.Count > 0
                            ? PatchAppStatus.ProvisionedOnly
                            : PatchAppStatus.Removed;

                if (status == PatchAppStatus.SystemLocked)
                {
                    notes.Add(text.Get("PatchConflictSystemLockedAppx"));
                }

                return new DetectedPatchApp(
                    spec,
                    status,
                    status == PatchAppStatus.SystemLocked ? lockedInstalled : removableInstalled,
                    provisionedAppx,
                    string.Empty,
                    string.Empty,
                    string.Join(" ", notes));
            }
        }
    }

    private static IReadOnlyList<InstalledAppxRecord> MatchInstalledAppx(
        IReadOnlyList<string> patterns,
        IReadOnlyList<InstalledAppxRecord> installed,
        bool includeNonRemovable = false)
    {
        if (patterns.Count == 0 || installed.Count == 0) return Array.Empty<InstalledAppxRecord>();
        return installed
            .Where(pkg =>
                (includeNonRemovable || !pkg.NonRemovable) &&
                !PatchSafetyGuard.IsProtectedWindowsPackage(pkg.Name) &&
                !PatchSafetyGuard.IsProtectedWindowsPackage(pkg.PackageFullName) &&
                patterns.Any(pattern => MatchesPackagePattern(pkg.Name, pattern)))
            .ToList();
    }

    private static IReadOnlyList<ProvisionedAppxRecord> MatchProvisionedAppx(
        IReadOnlyList<string> patterns,
        IReadOnlyList<ProvisionedAppxRecord> provisioned)
    {
        if (patterns.Count == 0 || provisioned.Count == 0) return Array.Empty<ProvisionedAppxRecord>();
        return provisioned
            .Where(pkg =>
                !PatchSafetyGuard.IsProtectedWindowsPackage(pkg.DisplayName) &&
                !PatchSafetyGuard.IsProtectedWindowsPackage(pkg.PackageName) &&
                patterns.Any(pattern => MatchesPackagePattern(pkg.DisplayName, pattern)))
            .ToList();
    }

    private static bool MatchesPackagePattern(string packageName, string pattern)
    {
        return packageName.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RegistryValuesEqual(object? actual, object expected, RegistryValueKind kind)
    {
        if (actual is null) return false;
        return kind switch
        {
            RegistryValueKind.DWord => Convert.ToInt32(actual, CultureInfo.InvariantCulture) == Convert.ToInt32(expected, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => Convert.ToInt64(actual, CultureInfo.InvariantCulture) == Convert.ToInt64(expected, CultureInfo.InvariantCulture),
            _ => string.Equals(actual.ToString(), expected.ToString(), StringComparison.OrdinalIgnoreCase)
        };
    }

    internal static IReadOnlyDictionary<string, bool> ParseScheduledTaskJson(string json)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in doc.RootElement.EnumerateArray())
                {
                    AddTaskEntry(element, result);
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                AddTaskEntry(doc.RootElement, result);
            }
        }
        catch (JsonException)
        {
        }

        return result;
    }

    private static void AddTaskEntry(JsonElement element, Dictionary<string, bool> map)
    {
        if (!element.TryGetProperty("Path", out var pathEl)) return;
        var path = pathEl.GetString();
        if (string.IsNullOrWhiteSpace(path)) return;
        var enabled = element.TryGetProperty("Enabled", out var enabledEl) && enabledEl.ValueKind == JsonValueKind.True;
        map[path] = enabled;
    }

    internal static AppxInventory ParseAppxInventoryJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return AppxInventory.Empty;
        var installed = new List<InstalledAppxRecord>();
        var provisioned = new List<ProvisionedAppxRecord>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return AppxInventory.Empty;

            if (root.TryGetProperty("Installed", out var installedEl))
            {
                foreach (var item in EnumerateObjectOrArray(installedEl))
                {
                    var name = GetStringProp(item, "Name");
                    var fullName = GetStringProp(item, "PackageFullName");
                    var version = GetStringProp(item, "Version");
                    var nonRemovable = item.TryGetProperty("NonRemovable", out var nrEl) && nrEl.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(fullName) &&
                        !PatchSafetyGuard.IsProtectedWindowsPackage(name) &&
                        !PatchSafetyGuard.IsProtectedWindowsPackage(fullName))
                    {
                        installed.Add(new InstalledAppxRecord(name, fullName, version, nonRemovable));
                    }
                }
            }

            if (root.TryGetProperty("Provisioned", out var provEl))
            {
                foreach (var item in EnumerateObjectOrArray(provEl))
                {
                    var displayName = GetStringProp(item, "DisplayName");
                    var packageName = GetStringProp(item, "PackageName");
                    if (!string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(packageName) &&
                        !PatchSafetyGuard.IsProtectedWindowsPackage(displayName) &&
                        !PatchSafetyGuard.IsProtectedWindowsPackage(packageName))
                    {
                        provisioned.Add(new ProvisionedAppxRecord(displayName, packageName));
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return new AppxInventory(installed, provisioned);
    }

    private static IEnumerable<JsonElement> EnumerateObjectOrArray(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                if (child.ValueKind == JsonValueKind.Object) yield return child;
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
        }
    }

    private static string GetStringProp(JsonElement obj, string propName)
    {
        return obj.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim() ?? string.Empty
            : string.Empty;
    }
}

internal sealed class WindowsPatchSystemProbe : IPatchSystemProbe
{
    public int GetWindowsBuildNumber()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            var raw = key?.GetValue("CurrentBuildNumber")?.ToString();
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var build))
            {
                return build;
            }
        }
        catch
        {
        }

        return Environment.OSVersion.Version.Build;
    }

    public string GetWindowsEdition()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            return key?.GetValue("EditionID")?.ToString()?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public bool IsEdgeUninstallRegionLocked()
    {
        try
        {
            var policyPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "IntegratedServicesRegionPolicySet.json");
            if (!File.Exists(policyPath)) return false;

            using var geoKey = Registry.CurrentUser.OpenSubKey(@"Control Panel\International\Geo", writable: false);
            var regionCode = geoKey?.GetValue("Name")?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(regionCode)) return false;

            return IsEdgeUninstallBlockedByPolicyJson(File.ReadAllText(policyPath), regionCode);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsEdgeUninstallBlockedByPolicyJson(string json, string regionCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("policies", out var policies) || policies.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var pol in policies.EnumerateArray())
            {
                var guid = pol.TryGetProperty("guid", out var gEl) ? gEl.GetString() : null;
                if (!string.Equals(guid, "{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}", StringComparison.OrdinalIgnoreCase))
                    continue;

                var defaultDisabled = pol.TryGetProperty("defaultState", out var dsEl) &&
                                      string.Equals(dsEl.GetString(), "disabled", StringComparison.OrdinalIgnoreCase);
                if (!defaultDisabled) return false;

                if (pol.TryGetProperty("conditions", out var cond) &&
                    cond.TryGetProperty("region", out var reg) &&
                    reg.TryGetProperty("enabled", out var enabledList) &&
                    enabledList.ValueKind == JsonValueKind.Array)
                {
                    var isAllowed = enabledList.EnumerateArray()
                        .Any(el => el.ValueKind == JsonValueKind.String &&
                                   string.Equals(el.GetString(), regionCode, StringComparison.OrdinalIgnoreCase));
                    return !isAllowed;
                }

                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    public bool HasAlternateBrowserInstalled()
    {
        try
        {
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var clients = baseKey.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet", writable: false);
                if (clients is null) continue;
                foreach (var name in clients.GetSubKeyNames())
                {
                    if (name.Contains("Edge", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("IEXPLORE", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public bool IsOneDriveKnownFolderActive()
    {
        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        })
        {
            if (!string.IsNullOrWhiteSpace(folder) &&
                folder.Contains("OneDrive", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public RegistryValueReading ReadRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(subKeyPath, writable: false);
            if (key is null)
            {
                return new RegistryValueReading(false, false, RegistryValueKind.Unknown, null);
            }

            var value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null)
            {
                return new RegistryValueReading(true, false, RegistryValueKind.Unknown, null);
            }

            return new RegistryValueReading(true, true, key.GetValueKind(valueName), value);
        }
        catch
        {
            return new RegistryValueReading(false, false, RegistryValueKind.Unknown, null);
        }
    }

    public int? ReadServiceStartType(string serviceName)
    {
        if (!PatchSafetyGuard.IsAllowedManagedService(serviceName))
        {
            return null;
        }

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", writable: false);
            if (key?.GetValue("Start") is int startValue)
            {
                return startValue;
            }
        }
        catch
        {
        }

        return null;
    }

    public async Task<IReadOnlyDictionary<string, bool>> QueryScheduledTasksAsync(
        IReadOnlyList<string> taskPaths,
        CancellationToken cancellationToken)
    {
        var safePaths = taskPaths.Where(PatchSafetyGuard.IsAllowedScheduledTaskPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (safePaths.Count == 0)
        {
            return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }

        var pathLiterals = string.Join(",", safePaths.Select(p => "'" + p.Replace("'", "''") + "'"));
        var script = $$"""
            $paths = @({{pathLiterals}})
            $out = @()
            foreach ($full in $paths) {
                $idx = $full.LastIndexOf('\')
                if ($idx -le 0) { continue }
                $folder = $full.Substring(0, $idx + 1)
                $name = $full.Substring($idx + 1)
                $t = Get-ScheduledTask -TaskPath $folder -TaskName $name -ErrorAction SilentlyContinue
                if ($null -ne $t) {
                    $enabled = ($t.State -ne 'Disabled') -and ($t.Settings.Enabled -ne $false)
                    $out += [PSCustomObject]@{ Path = $full; Enabled = [bool]$enabled }
                }
            }
            if ($out.Count -eq 0) { '[]' } else { $out | ConvertTo-Json -Compress }
            """;

        var json = await RunPowerShellReadAsync(script, TimeSpan.FromSeconds(45), cancellationToken);
        return WindowsPatchScanner.ParseScheduledTaskJson(json);
    }

    public async Task<AppxInventory> QueryAppxInventoryAsync(CancellationToken cancellationToken)
    {
        // Isolate every cmdlet with try/catch because PowerShellStart runs under
        // $ErrorActionPreference='Stop' and access-denied errors are terminating.
        const string script = """
            $byFull = @{}
            $inst = @()
            try {
                foreach ($p in @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { -not $_.IsFramework })) {
                    if ($p.PackageFullName -and -not $byFull.ContainsKey($p.PackageFullName)) {
                        $byFull[$p.PackageFullName] = $true
                        $inst += [PSCustomObject]@{ Name = $p.Name; PackageFullName = $p.PackageFullName; Version = [string]$p.Version; NonRemovable = [bool]$p.NonRemovable }
                    }
                }
            } catch { }
            try {
                foreach ($p in @(Get-AppxPackage -ErrorAction Stop | Where-Object { -not $_.IsFramework })) {
                    if ($p.PackageFullName -and -not $byFull.ContainsKey($p.PackageFullName)) {
                        $byFull[$p.PackageFullName] = $true
                        $inst += [PSCustomObject]@{ Name = $p.Name; PackageFullName = $p.PackageFullName; Version = [string]$p.Version; NonRemovable = [bool]$p.NonRemovable }
                    }
                }
            } catch { }
            $prov = @()
            try {
                $prov = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Select-Object DisplayName, PackageName)
            } catch { }
            [PSCustomObject]@{ Installed = $inst; Provisioned = $prov } | ConvertTo-Json -Depth 4 -Compress
            """;

        var json = await RunPowerShellReadAsync(script, TimeSpan.FromSeconds(60), cancellationToken);
        return WindowsPatchScanner.ParseAppxInventoryJson(json);
    }

    public string FindEdgeExecutablePath()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var candidate = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            if (!PatchSafetyGuard.IsProtectedEdgePath(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    public string FindEdgeSetupPath()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var appDir = Path.Combine(root, "Microsoft", "Edge", "Application");
            if (!Directory.Exists(appDir)) continue;
            try
            {
                foreach (var versionDir in Directory.EnumerateDirectories(appDir)
                             .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                {
                    var setup = Path.Combine(versionDir, "Installer", "setup.exe");
                    if (!PatchSafetyGuard.IsProtectedEdgePath(setup) && File.Exists(setup))
                    {
                        return setup;
                    }
                }
            }
            catch
            {
            }
        }

        return string.Empty;
    }

    public string FindOneDriveExecutablePath()
    {
        foreach (var candidate in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "OneDrive", "OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft OneDrive", "OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft OneDrive", "OneDrive.exe")
        })
        {
            if (File.Exists(candidate)) return candidate;
        }

        return string.Empty;
    }

    public string FindOneDriveSetupPath()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var candidate in new[]
        {
            Path.Combine(windows, "SysWOW64", "OneDriveSetup.exe"),
            Path.Combine(windows, "System32", "OneDriveSetup.exe")
        })
        {
            if (File.Exists(candidate)) return candidate;
        }

        return string.Empty;
    }

    private static async Task<string> RunPowerShellReadAsync(string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = WindowsSetupToolHost.PowerShellStart(script);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WindowStyle = ProcessWindowStyle.Hidden;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;

        using var process = new Process { StartInfo = start };
        var stdout = new StringBuilder();
        process.OutputDataReceived += (_, args) => { if (args.Data is not null) stdout.AppendLine(args.Data); };
        process.ErrorDataReceived += (_, _) => { };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            await ProcessTermination.KillTreeAndWaitAsync(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return string.Empty;
        }

        return stdout.ToString().Trim();
    }
}
