using Microsoft.Win32;
using ProperAppUpdater.Services;

namespace ProperAppUpdater.Tests;

internal static class PatchFeatureTests
{
    public static Task SafetyGuardAndCatalogIntegrityAsync()
    {
        var en = new LocalizationService("en");
        var tr = new LocalizationService("tr");

        foreach (var ctrl in WindowsPatchCatalog.Controls)
        {
            Check(en.Get(ctrl.TitleKey) != ctrl.TitleKey, $"missing EN title for {ctrl.Id}");
            Check(tr.Get(ctrl.TitleKey) != ctrl.TitleKey, $"missing TR title for {ctrl.Id}");
            Check(en.Get(ctrl.SummaryKey) != ctrl.SummaryKey, $"missing EN summary for {ctrl.Id}");
            Check(tr.Get(ctrl.SummaryKey) != ctrl.SummaryKey, $"missing TR summary for {ctrl.Id}");
            if (!string.IsNullOrWhiteSpace(ctrl.CautionKey))
            {
                Check(en.Get(ctrl.CautionKey) != ctrl.CautionKey, $"missing EN caution for {ctrl.Id}");
                Check(tr.Get(ctrl.CautionKey) != ctrl.CautionKey, $"missing TR caution for {ctrl.Id}");
            }

            foreach (var rule in ctrl.RegistryRules)
            {
                Check(PatchSafetyGuard.IsAllowedRegistryTarget(rule.Hive, rule.SubKeyPath),
                    $"catalog rule rejected by PatchSafetyGuard: {ctrl.Id} -> {rule.SubKeyPath}");
            }

            foreach (var svc in ctrl.DisableServices)
            {
                Check(PatchSafetyGuard.IsAllowedManagedService(svc), $"catalog service rejected: {svc}");
            }

            foreach (var task in ctrl.DisableScheduledTasks)
            {
                Check(PatchSafetyGuard.IsAllowedScheduledTaskPath(task), $"catalog task rejected: {task}");
            }

            foreach (var appx in ctrl.CompanionAppxNames)
            {
                PatchSafetyGuard.RequireSafeAppxIdentifier(appx);
            }
        }

        foreach (var app in WindowsPatchCatalog.Apps)
        {
            Check(en.Get(app.DescriptionKey) != app.DescriptionKey, $"missing EN desc for {app.Id}");
            Check(tr.Get(app.DescriptionKey) != app.DescriptionKey, $"missing TR desc for {app.Id}");
            foreach (var pattern in app.PackageNamePatterns)
            {
                PatchSafetyGuard.RequireSafeAppxIdentifier(pattern);
            }
        }

        // Core Windows, security, Store, WinGet, WebView2, EdgeCore, and injected names must ALWAYS be blocked.
        foreach (var protectedPkg in new[]
        {
            "Microsoft.WindowsStore",
            "Microsoft.DesktopAppInstaller",
            "Microsoft.EdgeWebView2",
            "Microsoft.EdgeCore",
            "Microsoft.Windows.ShellExperienceHost",
            "Microsoft.Windows.StartMenuExperienceHost",
            "Microsoft.Windows.SecHealthUI",
            "Microsoft.VCLibs.140.00",
            "Microsoft.UI.Xaml.2.8",
            "Microsoft.WindowsAppRuntime.1.6",
            "Microsoft.WinAppRuntime.DDLM.2.6.5.0-x6",
            "Microsoft.Winget.Source",
            "Microsoft.WindowsTerminal",
            "Microsoft.Paint",
            "Microsoft.WindowsCalculator",
            "Süpürücü",
            "Microsoft.Copilot;calc.exe"
        })
        {
            Check(PatchSafetyGuard.IsProtectedWindowsPackage(protectedPkg) ||
                  Throws(() => PatchSafetyGuard.RequireSafeAppxIdentifier(protectedPkg)),
                $"protected or unsafe package was not blocked: {protectedPkg}");
        }

        // Paint 3D (Microsoft.MSPaint) must remain allowed even though classic Microsoft.Paint is protected.
        Check(!PatchSafetyGuard.IsProtectedWindowsPackage("Microsoft.MSPaint"),
            "Microsoft.MSPaint (Paint 3D) was wrongly blocked by Microsoft.Paint protection");

        Check(PatchSafetyGuard.IsProtectedEdgePath(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\setup.exe"),
            "EdgeWebView path was not protected");
        Check(PatchSafetyGuard.IsProtectedEdgePath(@"C:\Program Files (x86)\Microsoft\EdgeCore\130\setup.exe"),
            "EdgeCore path was not protected");
        Check(!PatchSafetyGuard.IsProtectedEdgePath(@"C:\Program Files (x86)\Microsoft\Edge\Application\130\Installer\setup.exe"),
            "real Edge browser installer path was falsely blocked");

        foreach (var badSvc in new[] { "WinDefend", "wuauserv", "RpcSs", "BITS", "" })
        {
            Check(!PatchSafetyGuard.IsAllowedManagedService(badSvc), $"non-allowlisted service was allowed: {badSvc}");
        }

        foreach (var badTask in new[]
        {
            @"\Microsoft\Windows\WindowsUpdate\Scheduled Start",
            @"\Microsoft\Windows\Defender\Scan",
            @"\CustomTask",
            @"\Microsoft\Windows\Application Experience\..\Bad"
        })
        {
            Check(!PatchSafetyGuard.IsAllowedScheduledTaskPath(badTask), $"unsafe scheduled task was allowed: {badTask}");
        }

        foreach (var (hive, path) in new[]
        {
            (RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\WinDefend"),
            (RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender"),
            (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (RegistryHive.CurrentUser, @"SOFTWARE\Policies\Microsoft\Windows\..\System")
        })
        {
            Check(!PatchSafetyGuard.IsAllowedRegistryTarget(hive, path), $"unsafe registry path was allowed: {path}");
        }

        return Task.CompletedTask;
    }

    public static async Task ScannerDriftAndJsonParsersAsync()
    {
        var probe = new FakePatchSystem { OsBuild = 19045 }; // Windows 10
        var telemetry = WindowsPatchCatalog.Controls.Single(c => c.Id == "telemetry-hard-off");
        var recall = WindowsPatchCatalog.Controls.Single(c => c.Id == "kill-recall");
        var contextMenu = WindowsPatchCatalog.Controls.Single(c => c.Id == "classic-context-menu");

        probe.Services["DiagTrack"] = 2; // Automatic
        probe.Services["dmwappushservice"] = 3; // Manual
        probe.Tasks[@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"] = true;

        var scanner = new WindowsPatchScanner(probe);
        var win10Controls = await scanner.ScanControlsAsync(CancellationToken.None);

        Check(win10Controls.Single(c => c.Spec.Id == recall.Id).Status == PatchControlStatus.NotApplicable,
            "Win11 24H2 Recall control was not marked N/A on Windows 10");
        Check(win10Controls.Single(c => c.Spec.Id == contextMenu.Id).Status == PatchControlStatus.NotApplicable,
            "Win11 Classic Context Menu was not marked N/A on Windows 10");
        Check(win10Controls.Single(c => c.Spec.Id == telemetry.Id).Status == PatchControlStatus.Active,
            "unpatched telemetry was not reported Active");

        // Patch everything EXCEPT one scheduled task that Windows Update turned back on -> Drifted!
        foreach (var rule in telemetry.RegistryRules)
        {
            probe.SetRegistryValue(rule.Hive, rule.View, rule.SubKeyPath, rule.ValueName, rule.ValueKind, rule.PatchedValue);
        }

        probe.Services["DiagTrack"] = 4;
        probe.Services["dmwappushservice"] = 4;
        var drifted = await scanner.ScanSingleControlAsync(telemetry, CancellationToken.None);
        Check(drifted.Status == PatchControlStatus.Drifted &&
              drifted.MatchedChecks == drifted.TotalChecks - 1 &&
              drifted.Checks.Count == drifted.TotalChecks &&
              drifted.Checks.Count(c => !c.IsLocked) == 1 &&
              drifted.Checks.Single(c => !c.IsLocked).Kind == "Task",
            $"expected Drifted telemetry state with 1 open Task check, got {drifted.Status} ({drifted.MatchedChecks}/{drifted.TotalChecks})");

        probe.Tasks[@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"] = false;
        var locked = await scanner.ScanSingleControlAsync(telemetry, CancellationToken.None);
        Check(locked.Status == PatchControlStatus.LockedOff, "fully disabled telemetry was not reported LockedOff");

        // Locale-independent JSON parsers (single object, array, and protected-package filtering).
        var singleTask = WindowsPatchScanner.ParseScheduledTaskJson("""{"Path":"\\Microsoft\\Windows\\Autochk\\Proxy","Enabled":false}""");
        Check(singleTask.Count == 1 && !singleTask[@"\Microsoft\Windows\Autochk\Proxy"], "single-object task JSON failed");

        var appx = WindowsPatchScanner.ParseAppxInventoryJson("""
            {
              "Installed": [
                { "Name": "Microsoft.WindowsStore", "PackageFullName": "Microsoft.WindowsStore_1.0", "Version": "1.0", "NonRemovable": true },
                { "Name": "Microsoft.DesktopAppInstaller", "PackageFullName": "Microsoft.DesktopAppInstaller_1.0", "Version": "1.0", "NonRemovable": false },
                { "Name": "Microsoft.Copilot", "PackageFullName": "Microsoft.Copilot_1.2.3_x64__8wekyb3d8bbwe", "Version": "1.2.3", "NonRemovable": false },
                { "Name": "Microsoft.BingNews", "PackageFullName": "Microsoft.BingNews_1.0_x64__8wekyb3d8bbwe", "Version": "1.0", "NonRemovable": true }
              ],
              "Provisioned": [
                { "DisplayName": "Microsoft.BingNews", "PackageName": "Microsoft.BingNews_4.0_neutral" }
              ]
            }
            """);
        Check(appx.Installed.Count == 2 &&
              appx.Installed.Any(p => p.Name == "Microsoft.Copilot" && !p.NonRemovable) &&
              appx.Installed.Any(p => p.Name == "Microsoft.BingNews" && p.NonRemovable),
            "protected packages were not stripped or NonRemovable flag was lost");
        Check(appx.Provisioned.Count == 1 && appx.Provisioned[0].DisplayName == "Microsoft.BingNews",
            "provisioned Appx package failed to parse");

        // Edge region policy parser distinguishes EEA vs non-EEA accurately.
        const string sampleRegionPolicy = """
            { "policies": [{ "guid": "{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}", "defaultState": "disabled", "conditions": { "region": { "enabled": ["DE", "FR"] } } }] }
            """;
        Check(WindowsPatchSystemProbe.IsEdgeUninstallBlockedByPolicyJson(sampleRegionPolicy, "TR"),
            "non-EEA region TR was not flagged as Edge region-locked");
        Check(!WindowsPatchSystemProbe.IsEdgeUninstallBlockedByPolicyJson(sampleRegionPolicy, "DE"),
            "EEA region DE was falsely flagged as Edge region-locked");

        // SystemLocked detection & live PC conflict notes.
        probe.InstalledAppx.Add(new InstalledAppxRecord("Microsoft.BingNews", "Microsoft.BingNews_1.0", "1.0", NonRemovable: true));
        probe.InstalledAppx.Add(new InstalledAppxRecord("5319275A.WhatsAppDesktop", "WhatsApp_1.0", "1.0", NonRemovable: false));
        probe.EdgeExe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        probe.EdgeSetup = string.Empty; // missing setup.exe -> SystemLocked!
        probe.AltBrowserInstalled = false;
        probe.OneDriveFoldersActive = true;
        probe.WindowsEdition = "Core";

        LocalizationService.SetCurrent("en");
        var lockedNews = await scanner.ScanSingleAppAsync(WindowsPatchCatalog.Apps.Single(a => a.Id == "bing-news"), CancellationToken.None);
        Check(lockedNews.Status == PatchAppStatus.SystemLocked && !string.IsNullOrWhiteSpace(lockedNews.ConflictNote),
            "NonRemovable Appx was not surfaced honestly as SystemLocked");
        var lockedEdge = await scanner.ScanSingleAppAsync(WindowsPatchCatalog.Apps.Single(a => a.Id == "edge-browser"), CancellationToken.None);
        Check(lockedEdge.Status == PatchAppStatus.SystemLocked && lockedEdge.ConflictNote.Contains("no other browser", StringComparison.OrdinalIgnoreCase),
            "Edge without setup.exe/alt browser did not report SystemLocked + missing browser conflict");
        var bgControl = await scanner.ScanSingleControlAsync(WindowsPatchCatalog.Controls.Single(c => c.Id == "no-background-uwp"), CancellationToken.None);
        Check(bgControl.ConflictNote.Contains("WhatsAppDesktop", StringComparison.OrdinalIgnoreCase),
            "background UWP control did not warn about installed WhatsAppDesktop");
        var odControl = await scanner.ScanSingleControlAsync(WindowsPatchCatalog.Controls.Single(c => c.Id == "block-onedrive-sync"), CancellationToken.None);
        Check(odControl.ConflictNote.Contains("OneDrive", StringComparison.OrdinalIgnoreCase),
            "OneDrive control did not warn about active OneDrive known folders");
        var homeTelemetry = await scanner.ScanSingleControlAsync(telemetry, CancellationToken.None);
        Check(homeTelemetry.ConflictNote.Contains("Home", StringComparison.OrdinalIgnoreCase),
            "telemetry control did not note Windows Home AllowTelemetry cap");
    }

    public static async Task ExecutorBackupVerifyAndExactRollbackAsync()
    {
        var root = Scratch();
        var historyPath = Path.Combine(root, "patch-history.json");
        var backupsRoot = Path.Combine(root, "PatchBackups");

        try
        {
            var fake = new FakePatchSystem { OsBuild = 26300 };
            var telemetry = WindowsPatchCatalog.Controls.Single(c => c.Id == "telemetry-hard-off");
            var contextMenu = WindowsPatchCatalog.Controls.Single(c => c.Id == "classic-context-menu");

            // Seed realistic existing state: AllowTelemetry=3 exists, DisableOneSettingsDownloads absent,
            // DiagTrack=Automatic (2), one telemetry task enabled.
            fake.SetRegistryValue(
                RegistryHive.LocalMachine,
                RegistryView.Registry64,
                @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                "AllowTelemetry",
                RegistryValueKind.DWord,
                3);
            fake.Services["DiagTrack"] = 2;
            fake.Tasks[@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"] = true;
            fake.ResetWriteCounts();

            var history = new PatchHistoryService(historyPath);
            var executor = new WindowsPatchExecutor(fake, fake, history, backupsRoot);

            // 1. If .reg backup fails, executor MUST abort with zero writes.
            fake.FailBackup = true;
            var aborted = await executor.ApplyControlAsync(telemetry, "sess-fail", new Progress<string>(), CancellationToken.None);
            Check(!aborted.Succeeded && fake.RegistryWrites == 0 && fake.ServiceWrites == 0 && fake.TaskWrites == 0,
                "executor wrote changes after registry backup failed");

            // 2. Apply telemetry hard-off with backup succeeding -> verified LockedOff.
            fake.FailBackup = false;
            var applied = await executor.ApplyControlAsync(telemetry, "sess-1", new Progress<string>(), CancellationToken.None);
            Check(applied.Succeeded && applied.Record.BackupRegPaths.Count > 0 && File.Exists(applied.Record.BackupRegPaths[0]),
                $"telemetry apply failed: {applied.ErrorMessage}");
            Check(fake.Services["DiagTrack"] == 4, "DiagTrack was not set to Disabled (4)");
            Check(!fake.Tasks[@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"],
                "telemetry scheduled task was not disabled");

            // 3. Apply Win11 Classic Context Menu (previously non-existent key).
            var ctxApplied = await executor.ApplyControlAsync(contextMenu, "sess-1", new Progress<string>(), CancellationToken.None);
            Check(ctxApplied.Succeeded, $"context menu apply failed: {ctxApplied.ErrorMessage}");
            Check(fake.ReadRegistryValue(RegistryHive.CurrentUser, RegistryView.Registry64,
                @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "").ValueExists,
                "classic context menu key was not created");

            // 4. Revert latest session -> restores AllowTelemetry=3, deletes newly-created values/keys, restores DiagTrack=2 & task!
            var session = await history.FindLatestReversibleSessionAsync(CancellationToken.None);
            Check(session.Count == 2, $"expected 2 reversible records in session, got {session.Count}");

            foreach (var rec in session)
            {
                var reverted = await executor.RevertRecordAsync(rec, new Progress<string>(), CancellationToken.None);
                Check(reverted.Succeeded, $"revert failed for {rec.ItemId}: {reverted.ErrorMessage}");
            }

            var restoredAllowTelemetry = fake.ReadRegistryValue(
                RegistryHive.LocalMachine,
                RegistryView.Registry64,
                @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                "AllowTelemetry");
            Check(restoredAllowTelemetry.ValueExists && Convert.ToInt32(restoredAllowTelemetry.Value) == 3,
                "AllowTelemetry was not restored to prior value 3");

            var removedNewVal = fake.ReadRegistryValue(
                RegistryHive.LocalMachine,
                RegistryView.Registry64,
                @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                "DisableOneSettingsDownloads");
            Check(!removedNewVal.ValueExists, "newly created policy value was not deleted on revert");

            var removedCtxKey = fake.ReadRegistryValue(
                RegistryHive.CurrentUser,
                RegistryView.Registry64,
                @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32",
                "");
            Check(!removedCtxKey.KeyExists, "classic context menu CLSID key was not deleted on revert");

            // Policy keys created from scratch by Apply must not remain as empty keys after Revert.
            var removedCreatedPolicyKey = fake.ReadRegistryValue(
                RegistryHive.LocalMachine,
                RegistryView.Registry64,
                @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo",
                "DisabledByGroupPolicy");
            Check(!removedCreatedPolicyKey.KeyExists, "newly created empty policy key was left behind after revert");

            Check(fake.Services["DiagTrack"] == 2, "DiagTrack StartType was not restored to Automatic (2)");
            Check(fake.Tasks[@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"],
                "telemetry scheduled task was not re-enabled on revert");
            Check((await history.FindLatestReversibleSessionAsync(CancellationToken.None)).Count == 0,
                "reverted session was still reported as undoable");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    public static async Task EdgeAndAppxRemovalVerificationAsync()
    {
        var root = Scratch();
        var historyPath = Path.Combine(root, "patch-history.json");
        var backupsRoot = Path.Combine(root, "PatchBackups");

        try
        {
            var fake = new FakePatchSystem
            {
                OsBuild = 26300,
                EdgeExe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                EdgeSetup = @"C:\Program Files (x86)\Microsoft\Edge\Application\130.0\Installer\setup.exe",
                SimulateEdgeUninstallDeletesExe = false
            };

            var scanner = new WindowsPatchScanner(fake);
            var executor = new WindowsPatchExecutor(fake, fake, new PatchHistoryService(historyPath), backupsRoot);
            var edgeSpec = WindowsPatchCatalog.Apps.Single(a => a.Id == "edge-browser");

            // 1. If Windows region lock prevents msedge.exe from disappearing, executor MUST report failure honestly
            //    while still applying the Browser-GUID-only EdgeUpdate lock.
            var detectedBefore = await scanner.ScanSingleAppAsync(edgeSpec, CancellationToken.None);
            Check(detectedBefore.Status == PatchAppStatus.Installed, "Edge was not detected as installed");
            var regionBlocked = await executor.RemoveAppAsync(detectedBefore, deprovision: true, "edge-1", new Progress<string>(), CancellationToken.None);
            Check(!regionBlocked.Succeeded, "Edge removal falsely reported success while msedge.exe remained");
            Check(fake.ReadRegistryValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                @"SOFTWARE\Policies\Microsoft\EdgeUpdate",
                $"Install{WindowsPatchCatalog.EdgeBrowserAppGuid}").Value is int lockVal && lockVal == 0,
                "EdgeUpdate Browser-GUID lock was not applied");

            // 2. When setup.exe removes msedge.exe, verification succeeds and orphaned Edge shortcuts are cleaned.
            fake.SimulateEdgeUninstallDeletesExe = true;
            var removedEdge = await executor.RemoveAppAsync(detectedBefore, deprovision: true, "edge-2", new Progress<string>(), CancellationToken.None);
            Check(removedEdge.Succeeded, $"Edge removal failed when msedge.exe was removed: {removedEdge.ErrorMessage}");
            Check(fake.CleanedShortcutExes.Contains("msedge.exe", StringComparer.OrdinalIgnoreCase),
                "orphaned msedge.exe shortcuts were not cleaned after verified Edge removal");

            // 3. Appx removal honours deprovision flag and re-verifies removal.
            fake.InstalledAppx.Add(new InstalledAppxRecord("Microsoft.Copilot", "Microsoft.Copilot_1.0_x64__8wekyb3d8bbwe", "1.0"));
            fake.ProvisionedAppx.Add(new ProvisionedAppxRecord("Microsoft.Copilot", "Microsoft.Copilot_1.0_neutral"));
            var copilotSpec = WindowsPatchCatalog.Apps.Single(a => a.Id == "copilot");
            var detectedCopilot = await scanner.ScanSingleAppAsync(copilotSpec, CancellationToken.None);
            var removedCopilot = await executor.RemoveAppAsync(detectedCopilot, deprovision: true, "appx-1", new Progress<string>(), CancellationToken.None);
            Check(removedCopilot.Succeeded && fake.InstalledAppx.Count == 0 && fake.ProvisionedAppx.Count == 0,
                "Copilot Appx + deprovision did not verify cleanly");

            // 4. OneDrive removal clears Appx sync packages, remnants/shortcuts, AND locks policy + Explorer pin.
            fake.InstalledAppx.Add(new InstalledAppxRecord("Microsoft.OneDriveSync", "Microsoft.OneDriveSync_1.0_x64__8wekyb3d8bbwe", "1.0"));
            var oneDriveSpec = WindowsPatchCatalog.Apps.Single(a => a.Id == "onedrive");
            var detectedOneDrive = await scanner.ScanSingleAppAsync(oneDriveSpec, CancellationToken.None);
            Check(detectedOneDrive.Status == PatchAppStatus.Installed, "OneDrive Appx was not detected");
            var removedOneDrive = await executor.RemoveAppAsync(detectedOneDrive, deprovision: true, "od-1", new Progress<string>(), CancellationToken.None);
            Check(removedOneDrive.Succeeded && fake.InstalledAppx.Count == 0, "OneDrive removal failed");
            Check(fake.OneDriveRemnantsCleaned && fake.CleanedShortcutExes.Contains("OneDrive.exe", StringComparer.OrdinalIgnoreCase),
                "OneDrive Run/tasks/shortcuts leftovers were not cleaned");
            Check(fake.ReadRegistryValue(RegistryHive.LocalMachine, RegistryView.Registry64,
                @"SOFTWARE\Policies\Microsoft\Windows\OneDrive", "DisableFileSyncNGSC").Value is int odLock && odLock == 1,
                "OneDrive policy lock was not applied after removal");
            Check(fake.ReadRegistryValue(RegistryHive.CurrentUser, RegistryView.Registry64,
                @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}", "System.IsPinnedToNameSpaceTree").Value is int pinVal && pinVal == 0,
                "OneDrive Explorer sidebar pin was not unpinned");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakePatchSystem : IPatchSystemProbe, IPatchSystemWriter
    {
        private readonly Dictionary<string, (RegistryValueKind Kind, object Value)> _registry = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _existingKeys = new(StringComparer.OrdinalIgnoreCase);

        public int OsBuild { get; set; } = 26300;
        public string WindowsEdition { get; set; } = "Professional";
        public bool EdgeRegionLocked { get; set; }
        public bool AltBrowserInstalled { get; set; } = true;
        public bool OneDriveFoldersActive { get; set; }
        public Dictionary<string, int> Services { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<InstalledAppxRecord> InstalledAppx { get; } = new();
        public List<ProvisionedAppxRecord> ProvisionedAppx { get; } = new();
        public string EdgeExe { get; set; } = string.Empty;
        public string EdgeSetup { get; set; } = string.Empty;
        public bool SimulateEdgeUninstallDeletesExe { get; set; }
        public bool FailBackup { get; set; }
        public int RegistryWrites { get; private set; }
        public int ServiceWrites { get; private set; }
        public int TaskWrites { get; private set; }
        public bool OneDriveRemnantsCleaned { get; private set; }
        public List<string> CleanedShortcutExes { get; } = new();

        public void ResetWriteCounts()
        {
            RegistryWrites = 0;
            ServiceWrites = 0;
            TaskWrites = 0;
        }

        public int GetWindowsBuildNumber() => OsBuild;
        public string GetWindowsEdition() => WindowsEdition;
        public bool IsEdgeUninstallRegionLocked() => EdgeRegionLocked;
        public bool HasAlternateBrowserInstalled() => AltBrowserInstalled;
        public bool IsOneDriveKnownFolderActive() => OneDriveFoldersActive;

        public RegistryValueReading ReadRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
        {
            var keyId = $"{hive}|{view}|{subKeyPath}";
            var valId = $"{keyId}|{valueName}";
            var keyExists = _existingKeys.Contains(keyId);
            if (_registry.TryGetValue(valId, out var entry))
            {
                return new RegistryValueReading(true, true, entry.Kind, entry.Value);
            }

            return new RegistryValueReading(keyExists, false, RegistryValueKind.Unknown, null);
        }

        public int? ReadServiceStartType(string serviceName) => Services.TryGetValue(serviceName, out var s) ? s : null;

        public Task<IReadOnlyDictionary<string, bool>> QueryScheduledTasksAsync(IReadOnlyList<string> taskPaths, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, bool>>(new Dictionary<string, bool>(Tasks, StringComparer.OrdinalIgnoreCase));

        public Task<AppxInventory> QueryAppxInventoryAsync(CancellationToken ct) =>
            Task.FromResult(new AppxInventory(InstalledAppx.ToList(), ProvisionedAppx.ToList()));

        public string FindEdgeExecutablePath() => EdgeExe;
        public string FindEdgeSetupPath() => EdgeSetup;
        public string FindOneDriveExecutablePath() => string.Empty;
        public string FindOneDriveSetupPath() => string.Empty;

        public async Task<bool> ExportRegistryBackupAsync(RegistryHive hive, RegistryView view, string subKeyPath, string backupPath, CancellationToken ct)
        {
            if (FailBackup) return false;
            await File.WriteAllTextAsync(backupPath, "Windows Registry Editor Version 5.00\r\n", ct);
            return true;
        }

        public void SetRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName, RegistryValueKind valueKind, object value)
        {
            RegistryWrites++;
            var keyId = $"{hive}|{view}|{subKeyPath}";
            _existingKeys.Add(keyId);
            _registry[$"{keyId}|{valueName}"] = (valueKind, value);
        }

        public void DeleteRegistryValue(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
        {
            RegistryWrites++;
            _registry.Remove($"{hive}|{view}|{subKeyPath}|{valueName}");
        }

        public void DeleteRegistrySubKeyTree(RegistryHive hive, RegistryView view, string subKeyPath)
        {
            RegistryWrites++;
            var prefix = $"{hive}|{view}|{subKeyPath}";
            _existingKeys.RemoveWhere(k => k.Equals(prefix, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix + @"\", StringComparison.OrdinalIgnoreCase));
            foreach (var key in _registry.Keys.Where(k => k.StartsWith(prefix + "|", StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix + @"\", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _registry.Remove(key);
            }
        }

        public void DeleteRegistryKeyIfEmpty(RegistryHive hive, RegistryView view, string subKeyPath)
        {
            var keyId = $"{hive}|{view}|{subKeyPath}";
            var hasValues = _registry.Keys.Any(k => k.StartsWith(keyId + "|", StringComparison.OrdinalIgnoreCase));
            var hasChildren = _existingKeys.Any(k => k.StartsWith(keyId + @"\", StringComparison.OrdinalIgnoreCase));
            if (!hasValues && !hasChildren)
            {
                _existingKeys.Remove(keyId);
            }
        }

        public Task<bool> SetServiceStartTypeAsync(string serviceName, int startValue, bool stopIfDisabling, CancellationToken ct)
        {
            ServiceWrites++;
            Services[serviceName] = startValue;
            return Task.FromResult(true);
        }

        public Task<bool> SetScheduledTaskEnabledAsync(string taskPath, bool enabled, CancellationToken ct)
        {
            TaskWrites++;
            Tasks[taskPath] = enabled;
            return Task.FromResult(true);
        }

        public Task<bool> RemoveAppxPackageAsync(string packageFullName, CancellationToken ct)
        {
            InstalledAppx.RemoveAll(p => p.PackageFullName.Equals(packageFullName, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(true);
        }

        public Task<bool> RemoveProvisionedAppxPackageAsync(string packageName, CancellationToken ct)
        {
            ProvisionedAppx.RemoveAll(p => p.PackageName.Equals(packageName, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(true);
        }

        public Task<int> RunUninstallExecutableAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken ct)
        {
            if (SimulateEdgeUninstallDeletesExe && fileName.Equals(EdgeSetup, StringComparison.OrdinalIgnoreCase))
            {
                EdgeExe = string.Empty;
            }

            return Task.FromResult(0);
        }

        public void ClearEdgeNoRemoveFlag() { }
        public Task CleanupOneDriveRemnantsAsync(CancellationToken ct) { OneDriveRemnantsCleaned = true; return Task.CompletedTask; }
        public void CleanupOrphanedAppShortcuts(string executableFileName) => CleanedShortcutExes.Add(executableFileName);
    }

    private static string Scratch()
    {
        var root = Path.Combine(Path.GetTempPath(), "SupurucuTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
