using System.Diagnostics;
using Microsoft.Win32;
using ProperAppUpdater.Models;
using ProperAppUpdater.Services;

namespace ProperAppUpdater.Tests;

internal static class DeleteFeatureTests
{
    public static Task UninstallCommandParserAsync()
    {
        var existingExe = @"C:\Apps\My Cool App\unins000.exe";
        var existingQuietExe = @"C:\Apps\My Cool App\quiet-uninstall.exe";
        bool FakeExists(string path) =>
            path.Equals(existingExe, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(existingQuietExe, StringComparison.OrdinalIgnoreCase);

        // 1. MSI /I{GUID} must be normalized to silent /x {GUID} /qn /norestart.
        const string guid = "{12345678-1234-1234-1234-1234567890AB}";
        var msiApp = new InstalledApp
        {
            DisplayName = "Sample MSI",
            UninstallString = $"MsiExec.exe /I{guid}"
        };
        var parsedMsi = UninstallCommandParser.TryParse(msiApp, FakeExists);
        Check(parsedMsi is { Kind: UninstallCommandKind.Msi, IsSilent: true }, "MSI uninstall was not recognized as silent MSI");
        Check(parsedMsi!.FileName.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase), "MSI did not resolve to msiexec.exe");
        Check(parsedMsi.Arguments == $"/x {guid} /qn /norestart", $"unexpected MSI args: {parsedMsi.Arguments}");

        // 2. WindowsInstaller with GUID subkey falls back cleanly even if UninstallString is blank.
        var msiByKey = new InstalledApp
        {
            DisplayName = "Key MSI",
            IsWindowsInstaller = true,
            RegistrySubKeyName = guid
        };
        var parsedKeyMsi = UninstallCommandParser.TryParse(msiByKey, FakeExists);
        Check(parsedKeyMsi is { Kind: UninstallCommandKind.Msi } && parsedKeyMsi.Arguments.Contains(guid, StringComparison.Ordinal),
            "MSI registry subkey GUID was not detected");

        // 3. QuietUninstallString takes priority over UninstallString.
        var quietApp = new InstalledApp
        {
            DisplayName = "Cool App",
            UninstallString = $"\"{existingExe}\"",
            QuietUninstallString = $"\"{existingQuietExe}\" /VERYSILENT /NORESTART"
        };
        var parsedQuiet = UninstallCommandParser.TryParse(quietApp, FakeExists);
        Check(parsedQuiet is { Kind: UninstallCommandKind.QuietRegistry, IsSilent: true }, "QuietUninstallString was not preferred");
        Check(parsedQuiet!.FileName.Equals(existingQuietExe, StringComparison.OrdinalIgnoreCase), "wrong quiet executable");
        Check(parsedQuiet.Arguments == "/VERYSILENT /NORESTART", $"unexpected quiet args: {parsedQuiet.Arguments}");

        // 4. Unquoted path with spaces splits executable and arguments cleanly.
        var unquotedApp = new InstalledApp
        {
            DisplayName = "Unquoted App",
            UninstallString = $"{existingExe} /S /NORESTART"
        };
        var parsedUnquoted = UninstallCommandParser.TryParse(unquotedApp, FakeExists);
        Check(parsedUnquoted is { Kind: UninstallCommandKind.Registry, IsSilent: false }, "unquoted exe path failed to parse");
        Check(parsedUnquoted!.FileName.Equals(existingExe, StringComparison.OrdinalIgnoreCase), $"wrong unquoted exe: {parsedUnquoted.FileName}");
        Check(parsedUnquoted.Arguments == "/S /NORESTART", $"wrong unquoted args: {parsedUnquoted.Arguments}");

        // 5. Shell wrappers (cmd.exe / powershell.exe / mshta.exe) must be rejected.
        foreach (var dangerous in new[]
        {
            "cmd.exe /c del /f /q C:\\important",
            "powershell.exe -Command Remove-Item foo",
            "mshta.exe http://example.invalid/uninstall.hta",
            "\"C:\\Missing\\nonexistent.exe\" /S"
        })
        {
            var rejected = UninstallCommandParser.TryParse(
                new InstalledApp { DisplayName = "Bad", UninstallString = dangerous },
                FakeExists);
            Check(rejected is null, $"unsafe or missing uninstall command was accepted: {dangerous}");
        }

        // 6. rundll32.exe resolves to System32 rundll32.exe.
        var rundllApp = new InstalledApp
        {
            DisplayName = "ClickOnce App",
            UninstallString = "rundll32.exe dfshim.dll,ShArpMaintain Foo.application"
        };
        var parsedRundll = UninstallCommandParser.TryParse(rundllApp, FakeExists);
        Check(parsedRundll is { Kind: UninstallCommandKind.RunDll32 } &&
              parsedRundll.FileName.EndsWith("rundll32.exe", StringComparison.OrdinalIgnoreCase),
            "rundll32 uninstall command failed to parse");

        return Task.CompletedTask;
    }

    public static Task AppRemovalPlannerAndParsersAsync()
    {
        var existingExe = @"C:\Apps\Custom\uninstall.exe";
        bool FakeExists(string path) => path.Equals(existingExe, StringComparison.OrdinalIgnoreCase);

        var registryApps = new[]
        {
            new InstalledApp { DisplayName = "Süpürücü", DisplayVersion = "1.2.6", UninstallString = $"\"{existingExe}\"" },
            new InstalledApp { DisplayName = "Locked Component", DisplayVersion = "1.0", NoRemove = true, UninstallString = $"\"{existingExe}\"" },
            new InstalledApp { DisplayName = "KB Patch", DisplayVersion = "1.0", ParentKeyName = "ParentApp", UninstallString = $"\"{existingExe}\"" },
            new InstalledApp { DisplayName = "Broken Entry", DisplayVersion = "1.0", UninstallString = @"C:\Missing\gone.exe" },
            new InstalledApp
            {
                DisplayName = "Orphaned Broken App",
                DisplayVersion = "2.0",
                UninstallString = @"C:\Missing\deleted-unins.exe",
                RegistryPath = @"LocalMachine\Registry64\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OrphanedBrokenApp"
            },
            // Duplicate same app+version: richer entry with QuietUninstallString and size should win.
            new InstalledApp { DisplayName = "7-Zip", DisplayVersion = "24.09", UninstallString = $"\"{existingExe}\"" },
            new InstalledApp
            {
                DisplayName = "7-Zip",
                DisplayVersion = "24.09",
                Publisher = "Igor Pavlov",
                EstimatedSizeBytes = 5_000_000,
                QuietUninstallString = $"\"{existingExe}\" /S",
                UninstallString = $"\"{existingExe}\""
            },
            // Distinct versions stay separate.
            new InstalledApp
            {
                DisplayName = "Python 3.13",
                DisplayVersion = "3.13.4",
                UninstallString = "MsiExec.exe /I{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"
            },
            new InstalledApp
            {
                DisplayName = "Microsoft Visual C++ 2022 Redistributable",
                DisplayVersion = "14.40",
                Publisher = "Microsoft Corporation",
                UninstallString = "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}"
            },
            new InstalledApp
            {
                DisplayName = "Ripgrep",
                DisplayVersion = "14.1.0",
                UninstallString = $"\"{existingExe}\""
            }
        };

        var packages = new[]
        {
            new InstalledPackageInfo("scoop", "ripgrep", "ripgrep", "14.1.0", "Scoop"),
            new InstalledPackageInfo("choco", "jq", "jq", "1.7.1", "Chocolatey"),
            new InstalledPackageInfo("winget", "7zip.7zip", "7-Zip", "24.09", "WinGet"),
            new InstalledPackageInfo("winget", "Bad;Id", "Injected", "1.0", "WinGet")
        };

        var plans = AppRemovalPlanner.BuildPlans(registryApps, packages, FakeExists);
        Check(plans.All(p => !p.DisplayName.Equals("Süpürücü", StringComparison.OrdinalIgnoreCase)), "self app appeared in removal list");
        Check(plans.All(p => p.DisplayName != "Locked Component"), "NoRemove app appeared in removal list");
        Check(plans.All(p => p.DisplayName != "KB Patch"), "ParentKeyName patch appeared in removal list");
        Check(plans.All(p => p.DisplayName != "Broken Entry"), "unexecutable entry with no force-clean target appeared in removal list");
        Check(plans.All(p => p.DisplayName != "Injected"), "unsafe package id survived planning");

        var orphaned = plans.Single(p => p.DisplayName == "Orphaned Broken App");
        Check(orphaned.Method == AppRemovalMethod.ForceCleanOnly,
            "broken uninstaller with valid Uninstall registry key was not surfaced as ForceCleanOnly");

        var sevenZip = plans.Single(p => p.DisplayName == "7-Zip");
        Check(sevenZip.Method == AppRemovalMethod.QuietRegistry && sevenZip.EstimatedSizeBytes == 5_000_000,
            "7-Zip did not keep the richer QuietRegistry entry");
        Check(!sevenZip.IsRuntimeOrDriverCaution, "7-Zip was falsely marked as runtime caution");

        var ripgrep = plans.Single(p => p.DisplayName == "Ripgrep");
        Check(ripgrep.Method == AppRemovalMethod.Scoop && ripgrep.PackageId == "ripgrep",
            "Scoop did not take priority for a Scoop-managed app");

        var jq = plans.Single(p => p.DisplayName == "jq");
        Check(jq.Method == AppRemovalMethod.Chocolatey, "package-manager-only Chocolatey app was dropped");

        var vcpp = plans.Single(p => p.DisplayName.Contains("Visual C++", StringComparison.Ordinal));
        Check(vcpp.IsRuntimeOrDriverCaution, "Visual C++ redistributable was not flagged with runtime caution");

        // Verify WinGet installed table parsing supports both 4-column and 5-column layouts and filters ARP rows.
        var header4 = $"{"Name",-24}{"Id",-28}{"Version",-14}Source";
        var row4Winget = $"{"Git",-24}{"Git.Git",-28}{"2.55.0",-14}winget";
        var row4Arp = $"{"Random ARP",-24}{@"ARP\Machine\X64\Foo",-28}{"1.0",-14}";
        var winget4 = PackageManagerUpdateScanner.ParseWingetInstalled($"{header4}\n{new string('-', header4.Length)}\n{row4Winget}\n{row4Arp}\n");
        Check(winget4.Count == 1 && winget4[0].PackageId == "Git.Git", "4-column winget list parsing failed");

        var header5 = $"{"Name",-24}{"Id",-28}{"Version",-12}{"Available",-12}Source";
        var row5Winget = $"{"7-Zip",-24}{"7zip.7zip",-28}{"24.08",-12}{"24.09",-12}winget";
        var winget5 = PackageManagerUpdateScanner.ParseWingetInstalled($"{header5}\n{new string('-', header5.Length)}\n{row5Winget}\n");
        Check(winget5.Count == 1 && winget5[0].PackageId == "7zip.7zip" && winget5[0].InstalledVersion == "24.08",
            "5-column winget list parsing failed");

        var chocoList = PackageManagerUpdateScanner.ParseChocolateyInstalled("chocolatey|2.5.1\nchocolatey-core.extension|1.4.0\njq|1.7.1\n");
        Check(chocoList.Count == 1 && chocoList[0].PackageId == "jq", "Chocolatey installed list did not filter chocolatey core packages");

        var scoopList = PackageManagerUpdateScanner.ParseScoopInstalled("Installed apps:\nName Version Source\n---- ------- ------\nscoop 0.5.0 main\nripgrep 14.1.0 main\n");
        Check(scoopList.Count == 1 && scoopList[0].PackageId == "ripgrep", "Scoop installed list did not filter scoop itself");

        return Task.CompletedTask;
    }

    public static async Task DeleteSafetyGuardAsync()
    {
        var root = Scratch();
        var outside = Scratch();
        var junction = Path.Combine(root, "linked-dir");
        try
        {
            var normalFile = Path.Combine(root, "normal.bin");
            var outsideFile = Path.Combine(outside, "outside.bin");
            await File.WriteAllBytesAsync(normalFile, new byte[128]);
            await File.WriteAllBytesAsync(outsideFile, new byte[128]);

            // Protected system paths must always be flagged.
            foreach (var protectedPath in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SomeApp", "app.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SomeApp", "data.bin"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "edge.dat"),
                @"C:\$Recycle.Bin\item.bin",
                @"C:\pagefile.sys",
                @"C:\hiberfil.sys",
                @"C:\"
            })
            {
                Check(DeleteSafetyGuard.IsProtectedSystemPath(protectedPath), $"protected path was not blocked: {protectedPath}");
            }

            // Own executable must be blocked.
            Check(DeleteSafetyGuard.IsProtectedSystemPath(normalFile, selfExecutablePath: normalFile),
                "Sweepable'r's own executable was not blocked");

            // Normal file inside approved root succeeds.
            var validated = DeleteSafetyGuard.ValidateFileForDeletion(normalFile, root, selfExecutablePath: outsideFile);
            Check(validated.Equals(Path.GetFullPath(normalFile), StringComparison.OrdinalIgnoreCase), "valid file was rejected");

            // File outside approved root fails.
            ExpectThrows(() => DeleteSafetyGuard.ValidateFileForDeletion(outsideFile, root), "outside-root file was accepted");

            // Directory target fails.
            ExpectThrows(() => DeleteSafetyGuard.ValidateFileForDeletion(root, Path.GetDirectoryName(root)!), "directory target was accepted");

            // Junction inside approved root fails.
            CreateJunction(junction, outside);
            var throughJunction = Path.Combine(junction, "outside.bin");
            ExpectThrows(() => DeleteSafetyGuard.ValidateFileForDeletion(throughJunction, root),
                "file behind NTFS junction was accepted for deletion");
            ExpectThrows(() => DeleteSafetyGuard.ValidateFileForDeletion(throughJunction, junction),
                "junction as approved root was accepted");

            // File nested inside a subdirectory under an ancestor junction also fails.
            var nestedUnderOutside = Path.Combine(outside, "DeepApp");
            Directory.CreateDirectory(nestedUnderOutside);
            var nestedOutsideFile = Path.Combine(nestedUnderOutside, "nested.bin");
            await File.WriteAllBytesAsync(nestedOutsideFile, new byte[64]);
            var nestedThroughJunctionDir = Path.Combine(junction, "DeepApp");
            var nestedThroughJunctionFile = Path.Combine(nestedThroughJunctionDir, "nested.bin");
            ExpectThrows(() => DeleteSafetyGuard.ValidateFileForDeletion(nestedThroughJunctionFile, nestedThroughJunctionDir),
                "file with ancestor junction above approvedRoot was accepted");

            // Start Menu Programs .lnk shortcut allowance is strictly scoped to .lnk under official Start Menu roots.
            var userStartPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            var commonStartPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            if (!string.IsNullOrWhiteSpace(userStartPrograms))
            {
                Check(DeleteSafetyGuard.IsAllowedStartMenuShortcutPath(
                    Path.Combine(userStartPrograms, "OmegaNotes", "OmegaNotes.lnk"), userStartPrograms),
                    "user Start Menu .lnk leftover was rejected");
                Check(!DeleteSafetyGuard.IsAllowedStartMenuShortcutPath(
                    Path.Combine(userStartPrograms, "OmegaNotes", "not-a-shortcut.exe"), userStartPrograms),
                    "non-.lnk file inside user Start Menu was wrongly allowed");
                Check(!DeleteSafetyGuard.IsAllowedStartMenuShortcutPath(
                    Path.Combine(userStartPrograms, "OmegaNotes", "OmegaNotes.lnk"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft")),
                    "Start Menu shortcut was wrongly allowed with overly broad AppData\\Microsoft root");
            }
            if (!string.IsNullOrWhiteSpace(commonStartPrograms))
            {
                Check(DeleteSafetyGuard.IsAllowedStartMenuShortcutPath(
                    Path.Combine(commonStartPrograms, "OmegaNotes", "OmegaNotes.lnk"), commonStartPrograms),
                    "common Start Menu .lnk leftover was rejected");
                Check(!DeleteSafetyGuard.IsAllowedStartMenuShortcutPath(
                    Path.Combine(commonStartPrograms, "OmegaNotes", "OmegaNotes.lnk"),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
                    "common Start Menu shortcut was wrongly allowed with overly broad ProgramData root");
            }
        }
        finally
        {
            CleanupScratch(junction, root, outside);
        }
    }

    public static async Task LargeFileScannerAsync()
    {
        var root = Scratch();
        var outside = Scratch();
        var junction = Path.Combine(root, "escape-junction");
        try
        {
            var nested = Path.Combine(root, "Sub", "Deep");
            Directory.CreateDirectory(nested);

            var small = Path.Combine(root, "small.bin");
            var medium = Path.Combine(root, "medium.bin");
            var large = Path.Combine(nested, "large.bin");
            var hugeOutside = Path.Combine(outside, "huge-outside.bin");

            await File.WriteAllBytesAsync(small, new byte[100]);
            await File.WriteAllBytesAsync(medium, new byte[4_000]);
            await File.WriteAllBytesAsync(large, new byte[12_000]);
            await File.WriteAllBytesAsync(hugeOutside, new byte[90_000]);

            CreateJunction(junction, outside);

            var result = await new LargeFileScanner().ScanAsync(
                new[] { root, nested }, // nested root should deduplicate cleanly
                maxResults: 2,
                minBytes: 500,
                cancellationToken: CancellationToken.None);

            Check(result.Files.Count == 2, $"expected 2 files, got {result.Files.Count}");
            Check(result.Files[0].FileName == "large.bin" && result.Files[0].SizeBytes == 12_000, "largest file was not first");
            Check(result.Files[1].FileName == "medium.bin" && result.Files[1].SizeBytes == 4_000, "second largest file was wrong");
            Check(result.Files.All(f => f.FileName != "huge-outside.bin"), "scanner followed an NTFS junction");
            Check(result.Files.All(f => f.FileName != "small.bin"), "scanner included a file below minBytes");

            Check(LargeFileScanner.FormatBytes(512) == "512 B", "byte formatting wrong");
            Check(LargeFileScanner.FormatBytes(2L * 1024 * 1024 * 1024) == "2.00 GB", "GB formatting wrong");
            var compact = LargeFileScanner.BuildCompactLocation(nested, root);
            Check(compact.EndsWith(Path.Combine("Sub", "Deep"), StringComparison.OrdinalIgnoreCase), $"compact location unexpected: {compact}");

            // Cancellation stops cleanly.
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var threwCancel = false;
            try
            {
                await new LargeFileScanner().ScanAsync(new[] { root }, cancellationToken: cancelled.Token);
            }
            catch (OperationCanceledException)
            {
                threwCancel = true;
            }
            Check(threwCancel, "cancelled large-file scan did not propagate cancellation");
        }
        finally
        {
            CleanupScratch(junction, root, outside);
        }
    }

    public static async Task FileDeletionRoutingAndSafetyAsync()
    {
        var root = Scratch();
        var outside = Scratch();
        var junction = Path.Combine(root, "link");
        var historyPath = Path.Combine(root, "delete-history.json");
        try
        {
            var recycleTarget = Path.Combine(root, "recycle-me.dat");
            var permanentTarget = Path.Combine(root, "nuke-me.dat");
            var failRecycleTarget = Path.Combine(root, "too-big.dat");
            var outsideTarget = Path.Combine(outside, "safe.dat");

            await File.WriteAllBytesAsync(recycleTarget, new byte[2048]);
            await File.WriteAllBytesAsync(permanentTarget, new byte[4096]);
            await File.WriteAllBytesAsync(failRecycleTarget, new byte[1024]);
            await File.WriteAllBytesAsync(outsideTarget, new byte[1024]);
            CreateJunction(junction, outside);

            var recycledPaths = new List<string>();
            var permanentPaths = new List<string>();
            var history = new DeleteHistoryService(historyPath);
            var service = new FileDeletionService(
                historyService: history,
                recycleBackend: path =>
                {
                    if (path.EndsWith("too-big.dat", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("Too large for Recycle Bin");
                    }

                    recycledPaths.Add(path);
                    File.Delete(path);
                },
                permanentBackend: path =>
                {
                    permanentPaths.Add(path);
                    File.Delete(path);
                });

            // 1. Default delete routes to Recycle Bin only.
            var recycleOutcome = await service.DeleteFileAsync(
                new LargeFileEntry(recycleTarget, "recycle-me.dat", root, root, 2048, DateTime.UtcNow),
                permanentDelete: false,
                CancellationToken.None);
            Check(recycleOutcome.Succeeded && recycleOutcome.FreedBytes == 2048, "recycle delete did not succeed");
            Check(recycledPaths.Count == 1 && permanentPaths.Count == 0, "default delete did not route exclusively to Recycle Bin");

            // 2. Failed Recycle Bin delete NEVER falls back to permanent deletion.
            var failedRecycle = await service.DeleteFileAsync(
                new LargeFileEntry(failRecycleTarget, "too-big.dat", root, root, 1024, DateTime.UtcNow),
                permanentDelete: false,
                CancellationToken.None);
            Check(!failedRecycle.Succeeded && File.Exists(failRecycleTarget) && permanentPaths.Count == 0,
                "failed Recycle Bin delete fell back to permanent deletion");

            // 3. Explicit permanent delete routes to permanent backend.
            var permOutcome = await service.DeleteFileAsync(
                new LargeFileEntry(permanentTarget, "nuke-me.dat", root, root, 4096, DateTime.UtcNow),
                permanentDelete: true,
                CancellationToken.None);
            Check(permOutcome.Succeeded && permanentPaths.Count == 1 && !File.Exists(permanentTarget),
                "explicit permanent delete did not succeed");

            // 4. Junction-backed target is blocked BEFORE either backend runs.
            var junctionFile = Path.Combine(junction, "safe.dat");
            var blockedOutcome = await service.DeleteFileAsync(
                new LargeFileEntry(junctionFile, "safe.dat", junction, root, 1024, DateTime.UtcNow),
                permanentDelete: true,
                CancellationToken.None);
            Check(!blockedOutcome.Succeeded && File.Exists(outsideTarget) && permanentPaths.Count == 1,
                "junction file reached the deletion backend");

            // 5. Audit history persisted all four attempts.
            var records = await history.LoadAsync(CancellationToken.None);
            Check(records.Count == 4, $"expected 4 delete audit records, got {records.Count}");
            Check(records[0].Method == "RecycleBin" && records[2].Method == "PermanentDelete",
                "delete history did not preserve exact deletion method");
        }
        finally
        {
            CleanupScratch(junction, root, outside);
        }
    }

    public static Task RunningAppGuardExcludesSelfAsync()
    {
        var current = Process.GetCurrentProcess();
        var exePath = Environment.ProcessPath ?? string.Empty;
        var dir = string.IsNullOrWhiteSpace(exePath) ? string.Empty : Path.GetDirectoryName(exePath) ?? string.Empty;
        var matches = RunningAppGuard.FindBlockingProcesses(current.ProcessName, dir, exePath, exePath);
        try
        {
            Check(matches.All(process => process.Id != Environment.ProcessId),
                "RunningAppGuard Delete overload matched the current process");
        }
        finally
        {
            foreach (var process in matches) process.Dispose();
        }

        // Shared/container directories and system executables must never be treated as app-exclusive targets.
        Check(RunningAppGuard.NormalizeDedicatedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), _ => true) == string.Empty,
            "Program Files was accepted as a dedicated InstallLocation");
        Check(RunningAppGuard.NormalizeDedicatedDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft"), _ => true) == string.Empty,
            "shared vendor folder Microsoft was accepted as dedicated InstallLocation");
        Check(RunningAppGuard.NormalizeDedicatedDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OmegaNotes"), _ => true).Length > 0,
            "genuine dedicated app folder was rejected");
        Check(RunningAppGuard.NormalizeAppExecutable(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe"), _ => true) == string.Empty,
            "msiexec.exe was accepted as an app executable");

        // Process matching must never kill OS processes, cross-folder runtimes, or unrelated prefixes.
        Check(!RunningAppGuard.IsBlockingMatch(5000, "explorer", @"C:\Windows\explorer.exe", "Explorer Patcher", string.Empty, string.Empty, string.Empty),
            "critical OS process explorer matched");
        Check(!RunningAppGuard.IsBlockingMatch(5001, "python", @"C:\ProgramData\miniconda3\python.exe", "Python 3.13", @"C:\Apps\Python313\", string.Empty, string.Empty),
            "unrelated miniconda python matched Python 3.13 despite different install folder");
        Check(!RunningAppGuard.IsBlockingMatch(5002, "python", null, "Python 3.13", string.Empty, string.Empty, string.Empty),
            "shared runtime process python matched without an install directory");
        Check(RunningAppGuard.IsBlockingMatch(5003, "python", @"C:\Apps\Python313\python.exe", "Python 3.13", @"C:\Apps\Python313\", string.Empty, string.Empty),
            "python inside the exact dedicated install folder did not match");
        Check(RunningAppGuard.IsBlockingMatch(5004, "Signal", null, "Signal Desktop", string.Empty, string.Empty, string.Empty),
            "exact token-boundary app name did not match");

        return Task.CompletedTask;
    }

    public static async Task DedicatedAppDirectoryGuardAsync()
    {
        var root = Scratch();
        var outside = Scratch();
        var junction = Path.Combine(root, "LinkedApp");
        try
        {
            var dedicated = Path.Combine(root, "MySampleApp");
            var vendorUmbrella = Path.Combine(root, "Google");
            var vendorChild = Path.Combine(vendorUmbrella, "SampleBrowser");
            Directory.CreateDirectory(dedicated);
            Directory.CreateDirectory(vendorChild);

            var selfFile = Path.Combine(dedicated, "Süpürücü.exe");
            await File.WriteAllBytesAsync(selfFile, new byte[16]);

            // Valid dedicated folder succeeds when it does not contain Sweepable'r itself.
            var ok = DeleteSafetyGuard.ValidateDedicatedAppDirectory(vendorChild, selfExecutablePath: selfFile);
            Check(ok.Equals(Path.GetFullPath(vendorChild), StringComparison.OrdinalIgnoreCase), "dedicated vendor child folder was rejected");

            // Folder containing Sweepable'r's own EXE must be rejected.
            ExpectThrows(() => DeleteSafetyGuard.ValidateDedicatedAppDirectory(dedicated, selfExecutablePath: selfFile),
                "folder containing Sweepable'r executable was accepted");

            // Shared vendor umbrella folder must be rejected.
            ExpectThrows(() => DeleteSafetyGuard.ValidateDedicatedAppDirectory(vendorUmbrella, selfExecutablePath: selfFile),
                "shared vendor umbrella folder was accepted");

            // Critical OS/user roots must be rejected.
            foreach (var bad in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
                @"C:\SingleLevel"
            })
            {
                if (!string.IsNullOrWhiteSpace(bad))
                {
                    ExpectThrows(() => DeleteSafetyGuard.ValidateDedicatedAppDirectory(bad), $"protected directory accepted: {bad}");
                }
            }

            // Junction folder and any child folder beneath an ancestor junction must be rejected.
            CreateJunction(junction, outside);
            ExpectThrows(() => DeleteSafetyGuard.ValidateDedicatedAppDirectory(junction), "junction folder accepted");
            var childUnderOutside = Path.Combine(outside, "ChildApp");
            Directory.CreateDirectory(childUnderOutside);
            ExpectThrows(() => DeleteSafetyGuard.ValidateDedicatedAppDirectory(Path.Combine(junction, "ChildApp")),
                "directory beneath an ancestor NTFS junction was accepted");
        }
        finally
        {
            CleanupScratch(junction, root, outside);
        }
    }

    public static async Task AppLeftoverScannerAndForceCleanAsync()
    {
        var root = Scratch();
        try
        {
            var installDir = Path.Combine(root, "InstallRoot", "OmegaNotes");
            var sharedDir = Path.Combine(root, "InstallRoot", "SharedSuite");
            var appDataRoot = Path.Combine(root, "Roaming");
            var appDataMatch = Path.Combine(appDataRoot, "OmegaNotes");
            var vendorDir = Path.Combine(appDataRoot, "OmegaCorp");
            var vendorChildMatch = Path.Combine(vendorDir, "OmegaNotes");
            var unrelatedDir = Path.Combine(appDataRoot, "OtherApp");
            var sharedVendorDir = Path.Combine(appDataRoot, "Microsoft");
            var shortcutsDir = Path.Combine(root, "Desktop");

            Directory.CreateDirectory(installDir);
            Directory.CreateDirectory(sharedDir);
            Directory.CreateDirectory(appDataMatch);
            Directory.CreateDirectory(vendorChildMatch);
            Directory.CreateDirectory(unrelatedDir);
            Directory.CreateDirectory(sharedVendorDir);
            Directory.CreateDirectory(shortcutsDir);

            await File.WriteAllBytesAsync(Path.Combine(installDir, "leftover.dll"), new byte[4096]);
            await File.WriteAllBytesAsync(Path.Combine(appDataMatch, "settings.json"), new byte[1024]);
            await File.WriteAllBytesAsync(Path.Combine(vendorChildMatch, "cache.bin"), new byte[2048]);

            var brokenShortcut = Path.Combine(shortcutsDir, "OmegaNotes.lnk");
            var liveTarget = Path.Combine(unrelatedDir, "alive.exe");
            var liveShortcut = Path.Combine(shortcutsDir, "OtherApp.lnk");
            await File.WriteAllBytesAsync(brokenShortcut, new byte[256]);
            await File.WriteAllBytesAsync(liveTarget, new byte[256]);
            await File.WriteAllBytesAsync(liveShortcut, new byte[256]);

            var plan = new AppRemovalPlan(
                DisplayName: "OmegaNotes 3.4.1 (64-bit)",
                DisplayVersion: "3.4.1",
                Publisher: "OmegaCorp Inc.",
                InstallLocation: installDir,
                DisplayIcon: Path.Combine(installDir, "OmegaNotes.exe"),
                UninstallString: string.Empty,
                QuietUninstallString: string.Empty,
                RegistryPath: string.Empty,
                EstimatedSizeBytes: 5000,
                Method: AppRemovalMethod.Registry,
                PackageProvider: string.Empty,
                PackageId: string.Empty,
                ParsedCommand: null,
                IsRuntimeOrDriverCaution: false);

            var remainingApps = new[]
            {
                new InstalledApp { DisplayName = "OtherApp", InstallLocation = sharedDir }
            };

            var scanRoots = new LeftoverScanRoots(new[] { appDataRoot }, new[] { shortcutsDir }, ScanRegistry: false);
            string FakeResolveShortcut(string lnk) =>
                lnk.Equals(brokenShortcut, StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(installDir, "OmegaNotes.exe") // target does not exist -> broken!
                    : liveTarget;

            var leftovers = AppLeftoverScanner.ScanForRemovedApp(plan, remainingApps, scanRoots, FakeResolveShortcut);
            Check(leftovers.Any(i => i.Kind == LeftoverKind.InstallFolder && i.FullPath.Equals(installDir, StringComparison.OrdinalIgnoreCase) && i.RecommendedByDefault),
                "residual install folder was not detected or default-checked");
            Check(leftovers.Any(i => i.Kind == LeftoverKind.AppDataFolder && i.FullPath.Equals(appDataMatch, StringComparison.OrdinalIgnoreCase) && !i.RecommendedByDefault),
                "AppData leftover was missing or wrongly auto-checked");
            Check(leftovers.Any(i => i.Kind == LeftoverKind.AppDataFolder && i.FullPath.Equals(vendorChildMatch, StringComparison.OrdinalIgnoreCase)),
                "vendor-nested AppData leftover was missed");
            Check(leftovers.Any(i => i.Kind == LeftoverKind.Shortcut && i.FullPath.Equals(brokenShortcut, StringComparison.OrdinalIgnoreCase) && i.RecommendedByDefault),
                "broken shortcut was not detected");
            Check(leftovers.All(i => !i.FullPath.Equals(unrelatedDir, StringComparison.OrdinalIgnoreCase) &&
                                     !i.FullPath.Equals(sharedVendorDir, StringComparison.OrdinalIgnoreCase) &&
                                     !i.FullPath.Equals(liveShortcut, StringComparison.OrdinalIgnoreCase)),
                "leftover scanner suggested an unrelated, shared-vendor, or live item");

            // Force clean must skip an InstallLocation shared with another installed app.
            var sharedPlan = plan with { InstallLocation = sharedDir, RegistryPath = @"LocalMachine\Registry64\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AppA" };
            var forcePlan = AppForceCleaner.BuildPlan(sharedPlan, new[]
            {
                new InstalledApp { DisplayName = "AppA", InstallLocation = sharedDir, RegistryPath = sharedPlan.RegistryPath },
                new InstalledApp { DisplayName = "AppB", InstallLocation = sharedDir, RegistryPath = @"LocalMachine\Registry64\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AppB" }
            });
            Check(forcePlan.DedicatedInstallFolder is null && forcePlan.InstallFolderSkippedBecauseShared,
                "ForceClean did not protect a shared InstallLocation");

            // Force clean must infer a verified dedicated folder from DisplayIcon when InstallLocation is blank.
            var blankInstallPlan = plan with
            {
                InstallLocation = string.Empty,
                DisplayIcon = $"\"{Path.Combine(installDir, "OmegaNotes.exe")}\",0",
                RegistryPath = @"LocalMachine\Registry64\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OmegaNotes"
            };
            var inferredPlan = AppForceCleaner.BuildPlan(blankInstallPlan, Array.Empty<InstalledApp>(), keyExists: _ => true);
            Check(inferredPlan.DedicatedInstallFolder is not null &&
                  inferredPlan.DedicatedInstallFolder.Equals(installDir, StringComparison.OrdinalIgnoreCase) &&
                  inferredPlan.UninstallRegistryKey is not null,
                "ForceClean did not infer dedicated folder from DisplayIcon when InstallLocation was blank");

            // Generic subfolder names like "bin" must NOT be inferred as the app's dedicated folder.
            var genericBinDir = Path.Combine(root, "InstallRoot", "bin");
            Directory.CreateDirectory(genericBinDir);
            var genericBinPlan = blankInstallPlan with { DisplayIcon = Path.Combine(genericBinDir, "OmegaNotes.exe") };
            var notInferredPlan = AppForceCleaner.BuildPlan(genericBinPlan, Array.Empty<InstalledApp>(), keyExists: _ => false);
            Check(notInferredPlan.DedicatedInstallFolder is null,
                "ForceClean wrongly inferred a generic non-matching 'bin' folder");
        }
        finally
        {
            CleanupScratch(string.Empty, root);
        }
    }

    public static async Task RegistryCleanupGuardAndBackupAsync()
    {
        var root = Scratch();
        var historyPath = Path.Combine(root, "delete-history.json");
        var backupsRoot = Path.Combine(root, "RegistryBackups");
        try
        {
            // Allowed keys
            Check(RegistryCleanupService.IsAllowedForDeletion(new RegistryKeyReference(RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\OmegaNotes")),
                "valid HKCU software key was rejected");
            Check(RegistryCleanupService.IsAllowedForDeletion(new RegistryKeyReference(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\OmegaCorp\OmegaNotes")),
                "valid HKLM vendor/app key was rejected");
            Check(RegistryCleanupService.IsAllowedForDeletion(new RegistryKeyReference(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OmegaNotes")),
                "valid Uninstall leaf key was rejected");

            // Blocked keys
            foreach (var blocked in new[]
            {
                new RegistryKeyReference(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft"),
                new RegistryKeyReference(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows"),
                new RegistryKeyReference(RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\Microsoft\Edge"),
                new RegistryKeyReference(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                new RegistryKeyReference(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet"),
                new RegistryKeyReference(RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\..\Classes")
            })
            {
                Check(!RegistryCleanupService.IsAllowedForDeletion(blocked), $"dangerous registry key was allowed: {blocked.FullDisplayPath}");
            }

            var validRef = new RegistryKeyReference(RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\OmegaNotes");
            var deletedCount = 0;

            // Backup failure must abort deletion.
            var failBackupService = new RegistryCleanupService(
                new DeleteHistoryService(historyPath),
                backupsRoot,
                exportOverride: (_, _, _) => Task.FromResult(false),
                deleteOverride: _ => deletedCount++);
            var failed = await failBackupService.BackupAndDeleteKeyAsync(validRef, "OmegaNotes", CancellationToken.None);
            Check(!failed.Succeeded && deletedCount == 0, "registry key was deleted despite backup failure");

            // Backup success proceeds and records audit entry.
            var okService = new RegistryCleanupService(
                new DeleteHistoryService(historyPath),
                backupsRoot,
                exportOverride: async (_, backupPath, ct) =>
                {
                    await File.WriteAllTextAsync(backupPath, "Windows Registry Editor Version 5.00\r\n", ct);
                    return true;
                },
                deleteOverride: _ => deletedCount++);
            var ok = await okService.BackupAndDeleteKeyAsync(validRef, "OmegaNotes", CancellationToken.None);
            Check(ok.Succeeded && deletedCount == 1 && File.Exists(ok.BackupPath), "registry backup-and-delete did not succeed");
        }
        finally
        {
            CleanupScratch(string.Empty, root);
        }
    }

    public static async Task StubbornDeleteEscalationAndRebootAsync()
    {
        var root = Scratch();
        var outside = Scratch();
        var junction = Path.Combine(root, "AppFolder", "escape");
        var historyPath = Path.Combine(root, "delete-history.json");
        try
        {
            // Critical OS processes & self must never be killable.
            Check(FileLockInspector.IsCriticalOrSelfProcess(Environment.ProcessId, "test"), "self PID was not marked critical");
            Check(FileLockInspector.IsCriticalOrSelfProcess(4, "System"), "System PID was not marked critical");
            Check(FileLockInspector.IsCriticalOrSelfProcess(1234, "explorer"), "explorer.exe was not marked critical");
            Check(FileLockInspector.IsCriticalOrSelfProcess(1234, "svchost"), "svchost.exe was not marked critical");
            Check(FileLockInspector.IsCriticalOrSelfProcess(1234, "custom", applicationType: 1000), "RmCritical was not marked critical");
            Check(!FileLockInspector.IsCriticalOrSelfProcess(99999, "vlc"), "ordinary user app was falsely marked critical");

            var appFolder = Path.Combine(root, "AppFolder");
            var subFolder = Path.Combine(appFolder, "Data");
            Directory.CreateDirectory(subFolder);
            var lockedFile = Path.Combine(subFolder, "locked.bin");
            var outsideFile = Path.Combine(outside, "stay.bin");
            await File.WriteAllBytesAsync(lockedFile, new byte[512]);
            await File.WriteAllBytesAsync(outsideFile, new byte[512]);
            File.SetAttributes(lockedFile, FileAttributes.ReadOnly);
            CreateJunction(junction, outside);

            var scheduledPaths = new List<string>();
            var service = new FileDeletionService(
                historyService: new DeleteHistoryService(historyPath),
                recycleBackend: path =>
                {
                    if (path.EndsWith("locked.bin", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("The process cannot access the file.");
                    }

                    throw new FileDeletionService.RecycleBinRejectedException("Too large");
                },
                permanentBackend: File.Delete,
                scheduleRebootDeleteBackend: path =>
                {
                    scheduledPaths.Add(path);
                    return true;
                },
                lockInspector: path => path.EndsWith("locked.bin", StringComparison.OrdinalIgnoreCase)
                    ? new[] { new LockingProcessInfo(99999, "vlc", "VLC media player", false) }
                    : Array.Empty<LockingProcessInfo>());

            // 1. Locked file classifies as LockedByProcess with locking info.
            var lockedOutcome = await service.DeleteFileAsync(
                new LargeFileEntry(lockedFile, "locked.bin", subFolder, root, 512, DateTime.UtcNow),
                permanentDelete: false,
                CancellationToken.None);
            Check(!lockedOutcome.Succeeded &&
                  lockedOutcome.FailureKind == FileDeleteFailureKind.LockedByProcess &&
                  lockedOutcome.LockingProcesses?.Count == 1 &&
                  lockedOutcome.LockingProcesses[0].ProcessName == "vlc",
                "locked file did not classify as LockedByProcess");

            // 2. Too large for Recycle Bin classifies as TooLargeForRecycleBin.
            var bigFile = Path.Combine(root, "giant.iso");
            await File.WriteAllBytesAsync(bigFile, new byte[256]);
            var tooBigOutcome = await service.DeleteFileAsync(
                new LargeFileEntry(bigFile, "giant.iso", root, root, 256, DateTime.UtcNow),
                permanentDelete: false,
                CancellationToken.None);
            Check(!tooBigOutcome.Succeeded && tooBigOutcome.FailureKind == FileDeleteFailureKind.TooLargeForRecycleBin,
                "Recycle Bin rejection did not classify as TooLargeForRecycleBin");

            // 3. Reboot scheduling for a dedicated folder schedules files BEFORE directories and skips junctions.
            var rebootOutcome = await service.ScheduleDeleteOnRebootAsync(appFolder, null, isDirectory: true, 512, CancellationToken.None);
            Check(rebootOutcome.Succeeded, "reboot delete scheduling failed for dedicated folder");
            Check(scheduledPaths.Contains(lockedFile, StringComparer.OrdinalIgnoreCase), "contained file was not scheduled for reboot delete");
            Check(scheduledPaths[^1].Equals(appFolder, StringComparison.OrdinalIgnoreCase), "root folder was not scheduled last");
            Check(scheduledPaths.All(p => !p.Equals(outsideFile, StringComparison.OrdinalIgnoreCase)), "reboot scheduler traversed an NTFS junction");

            // 4. Permanent dedicated directory delete clears ReadOnly and never touches files behind a nested junction.
            var permDirService = new FileDeletionService(historyService: new DeleteHistoryService(historyPath));
            var dirOutcome = await permDirService.DeleteDedicatedDirectoryAsync(appFolder, 512, permanentDelete: true, CancellationToken.None);
            Check(dirOutcome.Succeeded && !Directory.Exists(appFolder) && File.Exists(outsideFile),
                "permanent dedicated directory delete failed or damaged files behind a nested junction");
        }
        finally
        {
            CleanupScratch(junction, root, outside);
        }
    }

    public static Task JunkRecommendationRulesAsync()
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var cacheRoot = @"C:\Users\alice\AppData\Local\Supurucu\Downloads";

        var oldDownloadSetup = new LargeFileEntry(@"C:\Users\alice\Downloads\setup.exe", "setup.exe", @"C:\Users\alice\Downloads", @"C:\Users\alice\Downloads", 50_000_000, now.AddDays(-14));
        var freshDownloadSetup = new LargeFileEntry(@"C:\Users\alice\Downloads\new.exe", "new.exe", @"C:\Users\alice\Downloads", @"C:\Users\alice\Downloads", 50_000_000, now.AddDays(-1));
        var cachedInstaller = new LargeFileEntry($@"{cacheRoot}\git\2.55\Git.exe", "Git.exe", $@"{cacheRoot}\git\2.55", cacheRoot, 60_000_000, now);
        var crashDump = new LargeFileEntry(@"C:\Users\alice\Documents\app.dmp", "app.dmp", @"C:\Users\alice\Documents", @"C:\Users\alice\Documents", 40_000_000, now);
        var bigLog = new LargeFileEntry(@"C:\Users\alice\Documents\trace.log", "trace.log", @"C:\Users\alice\Documents", @"C:\Users\alice\Documents", 20_000_000, now);
        var smallLog = new LargeFileEntry(@"C:\Users\alice\Documents\tiny.log", "tiny.log", @"C:\Users\alice\Documents", @"C:\Users\alice\Documents", 500_000, now);
        var oldIso = new LargeFileEntry(@"C:\Users\alice\Downloads\ubuntu.iso", "ubuntu.iso", @"C:\Users\alice\Downloads", @"C:\Users\alice\Downloads", 3_000_000_000, now.AddDays(-45));
        var familyVideo = new LargeFileEntry(@"C:\Users\alice\Videos\trip.mp4", "trip.mp4", @"C:\Users\alice\Videos", @"C:\Users\alice\Videos", 2_000_000_000, now.AddDays(-90));

        Check(JunkRecommendationRules.Evaluate(oldDownloadSetup, now, cacheRoot) is { IsSuggested: true, ReasonKey: "JunkReasonOldInstaller" }, "old Downloads installer not flagged");
        Check(!JunkRecommendationRules.Evaluate(freshDownloadSetup, now, cacheRoot).IsSuggested, "fresh 1-day-old installer was prematurely flagged");
        Check(JunkRecommendationRules.Evaluate(cachedInstaller, now, cacheRoot) is { IsSuggested: true, ReasonKey: "JunkReasonOldInstaller" }, "cached installer not flagged");
        Check(JunkRecommendationRules.Evaluate(crashDump, now, cacheRoot) is { IsSuggested: true, ReasonKey: "JunkReasonTempOrDump" }, "crash dump not flagged");
        Check(JunkRecommendationRules.Evaluate(bigLog, now, cacheRoot) is { IsSuggested: true, ReasonKey: "JunkReasonLargeLog" }, "large log not flagged");
        Check(!JunkRecommendationRules.Evaluate(smallLog, now, cacheRoot).IsSuggested, "small log was falsely flagged");
        Check(JunkRecommendationRules.Evaluate(oldIso, now, cacheRoot) is { IsSuggested: true, ReasonKey: "JunkReasonOldDiskImage" }, "old Downloads ISO not flagged");
        Check(!JunkRecommendationRules.Evaluate(familyVideo, now, cacheRoot).IsSuggested, "personal video file was falsely flagged as junk");

        return Task.CompletedTask;
    }

    private static void CreateJunction(string junctionPath, string targetPath)
    {
        using var mklink = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{targetPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException("could not start mklink");
        mklink.WaitForExit();
        if (mklink.ExitCode != 0)
        {
            throw new InvalidOperationException("could not create junction for safety test");
        }
    }

    private static string Scratch()
    {
        var root = Path.Combine(Path.GetTempPath(), "SupurucuTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void CleanupScratch(string junction, params string[] roots)
    {
        try
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }
        catch
        {
        }

        foreach (var root in roots)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static void ExpectThrows(Action action, string failureMessage)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            return;
        }

        throw new InvalidOperationException(failureMessage);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
