# Süpürücü / Sweepable’r — Agent handoff

Last updated: 2026-10-07 (Europe/Istanbul)
Release covered: **v1.2.6**
Repository: <https://github.com/27-coder/Sweepabler>
Default branch: `main`

## Read this first

This is the current source-oriented handoff. The old `Süpürücü-Memo.md` on the maintainer's Desktop describes the August 2026 v1.1.0 layout and is historical. In particular, its claim that the source folder has no Git repository is obsolete.

The maintainer's checkout is `C:\Geliştireyrum\Süpürücü\V1`. It is a Git repository connected to `27-coder/Sweepabler`. The active project is `src/Sweepabler/Sweepabler.csproj`, not the former root-level `ProperAppUpdater.csproj`. Verify the checkout and current branch before editing. Treat tracked source, the current release, and this document as the starting point; preserve unrelated working changes.

Süpürücü is the Turkish product name; Sweepable’r is the English name. The C# root namespace remains `ProperAppUpdater`. The Windows EXE assembly name remains `Süpürücü`. Do not rename these just to make them match the repository name.

The product is a native WPF application targeting .NET 10 for Windows. It is a portable desktop updater and cleanup helper with local data. It has no account, web front end, server, or background service. Update and Delete are working features; Patch and Backup remain UI previews whose action buttons are disabled.

## Delete deck (unreleased working-tree work after v1.2.6)

### Scope and behavior

Switching the wardrobe control to **Delete** (**Sil**) opens an active green workspace with two sub-modes inside the compact 430×340 window:

1. **Apps (`Review apps` / `Uygulamaları incele`)**:
   - Merges Windows Uninstall registry entries (`InstalledAppScanner`) with installed WinGet, Chocolatey, and Scoop inventories (`PackageManagerUpdateScanner.ScanInstalledPackagesAsync`) in parallel via `AppRemovalPlanner.BuildPlans`.
   - Excludes Sweepable’r itself (`AppSelfIdentity.IsSelf`), `NoRemove` entries, `ParentKeyName` sub-patches, and entries without an actionable uninstall command.
   - Supports live inline search filtering (`DeleteAppsSearchBox`), `Size` / `A–Z` sorting, right-click `Open file location`, and `Open Windows Apps`.
   - Resolves removal priority: Scoop → Chocolatey → MSI (`/x {GUID} /qn /norestart`, normalizing `/I` modify strings) → registry `QuietUninstallString` → WinGet → registry `UninstallString`. `UninstallCommandParser` parses executables and arguments directly and rejects shell wrappers (`cmd.exe`, `powershell.exe`, `pwsh.exe`, `wscript.exe`, `cscript.exe`, `mshta.exe`).
   - Checks `RunningAppGuard` before uninstalling and uses the same foreground, topmost `RunningAppPromptService.ConfirmClose` dialog (No default) before closing open apps.
   - Runs uninstallers one at a time with a 20-minute timeout, 30-second heartbeats, child-process tree cleanup on cancellation, and post-uninstall registry/package-manager verification (handling user-cancelled exit codes `1602`/`1223` and brief NSIS self-copy delays without falsely marking still-installed apps removed).

2. **Large files (`Find large files` / `Büyük dosyaları bul`)**:
   - Defaults to scanning bounded user folders (`Downloads` via `SHGetKnownFolderPath`, `Desktop`, `Documents`, `Videos`, `Pictures`, `Music`, plus Sweepable’r’s own `Downloads` cache) with a bounded top-100 min-heap (`LargeFileScanner`).
   - Allows picking a custom non-protected folder via `OpenFolderDialog`, with right-click reset back to user folders.
   - Enforces `DeleteSafetyGuard` on both scan and delete: blocks OS/program directories (`Windows`, `Program Files`, `Program Files (x86)`, `ProgramData`, `$Recycle.Bin`, `System Volume Information`, `Recovery`, `Boot`, `PerfLogs`, `%LOCALAPPDATA%\Microsoft`, `%APPDATA%\Microsoft`), root swap/hibernation/boot files, Sweepable’r’s own executable, directories, out-of-root paths, and NTFS reparse points/junctions/symlinks.
   - Deletes files through `FileDeletionService`, defaulting to the Windows Recycle Bin via `IFileOperation` (`FOFX_RECYCLEONDELETE | FOF_ALLOWUNDO | FOF_WANTNUKEWARNING | FOF_NOERRORUI`) on an STA thread so items that cannot fit in the Recycle Bin fail cleanly instead of silently permanently deleting. Permanent deletion happens only when explicitly opted into in the review dialog.

3. **Post-uninstall leftovers, Force Clean, and stubborn-item escalation**:
   - After an app finishes uninstalling (or Force Clean), `AppLeftoverScanner` scans strictly app-scoped leftover targets: remaining `InstallLocation` (never shared with another installed app), matching `%APPDATA%` / `%LOCALAPPDATA%` / `%ProgramData%` subfolders (excluding shared vendor umbrellas), broken `.lnk` shortcuts pointing to the removed app, and leftover `HKCU`/`HKLM` `SOFTWARE` or dead `Uninstall` registry keys.
   - `LeftoversReviewWindow` surfaces found leftovers with checkboxes (residual install folders, broken shortcuts, and dead Uninstall keys pre-checked; AppData and software registry keys unchecked for deliberate review), right-click `Open in Explorer`, Recycle Bin default for leftover files/folders, and mandatory `.reg` backup under `%LOCALAPPDATA%\Supurucu\RegistryBackups` via `RegistryCleanupService` before any registry deletion.
   - `AppForceCleaner` provides a guided Force Clean fallback (via right-click `Force clean…` or automatic prompt after a failed uninstall): previews every verified target in `DeleteReviewWindow`, skips shared install folders, moves dedicated folders to the Recycle Bin by default, backs up and removes the dead Uninstall key, then runs the leftover scanner.
   - When Windows refuses to delete a file or dedicated folder, `FileDeletionService` + `FileLockInspector` (Windows Restart Manager `rstrtmgr.dll`) escalate transparently with foreground consent prompts (`No` default): (1) close non-critical locking user processes (never critical OS hosts like `explorer`/`svchost`/`csrss` or self), (2) offer permanent deletion if `IFileOperation` rejects an item as too large for the Recycle Bin, or (3) schedule `MoveFileExW(..., MOVEFILE_DELAY_UNTIL_REBOOT)` delete-on-next-restart. Safety rejections from `DeleteSafetyGuard` are never escalated.
   - In **Large files**, `JunkRecommendationRules` flags old Downloads/cache installers, crash dumps/temp/backup files, large logs, and aged Downloads disk images with a *"Likely junk"* hint, footer recommendation, and one-click `Junk? (N)` selection chip.
   - Both Apps, Force Clean, and Large files require inspecting every target in `DeleteReviewWindow` before execution (`Cancel` focused by default). Audit records are appended atomically to `%LOCALAPPDATA%\Supurucu\delete-history.json` (`DeleteHistoryService`).

### Delete validation and limits

- Release solution build (`Sweepabler.slnx -c Release`): **0 warnings, 0 errors**.
- Deterministic regression harness: **50/50 passed** (39 existing + 11 Delete suites in `tests/Sweepabler.Tests/DeleteFeatureTests.cs` covering uninstall command parsing, app removal planning & package list parsers, protected-path/dedicated-folder/junction safety guardrails, leftover scanner matching & shared-folder protection, registry key guardrails & mandatory `.reg` backup, Restart Manager critical-process filtering & reboot-delete ordering, Recycle Bin vs permanent routing without silent fallback, junk recommendation rules, and running-app self-exclusion).
- Isolated `.NET 10` WPF UI smoke (`SWEEPABLER_DATA_ROOT` isolated) rendered and inspected English & Turkish screenshots of empty/populated Delete Apps (157 real read-only registry apps), Large Files with `Junk? (N)` recommendation chip (5 sample scratch files), `DeleteReviewWindow` for apps and files, `LeftoversReviewWindow` in English and Turkish, untouched disabled `Patch` deck preview, and `IFileOperation` COM CLSID resolution.
- Limits: automated QA did not uninstall a live application on the host machine, modify the real host registry, schedule a real reboot deletion, or place a file into the user’s real Recycle Bin; `Sweepabler.csproj` remains at version `1.2.6` until a release is explicitly cut.

## v1.2.6: visible confirmation for running applications

### Problem and trigger

During a sweep, `MainWindow.UpdateSelectedAsync` detects processes belonging to an app that is about to be updated. It asks the user whether the app should be closed. The previous code used a standard owned WPF `MessageBox.Show` with Yes/No buttons. If the user had moved to another application, or minimized Süpürücü while downloads or earlier installations ran, the confirmation could stay behind other windows. The sweep then waited for an unnoticed response.

The owner requested that this confirmation appear directly in front of the user. This release changes the prompt's presentation while preserving the existing process detection and update decisions.

### Code changed

- `src/Sweepabler/MainWindow.xaml.cs`: the running-app confirmation now calls `RunningAppPromptService.ConfirmClose(this, localizedMessage, localizedTitle)`.
- `src/Sweepabler/Services/RunningAppPromptService.cs`: a small Windows-specific service owns the foreground dialog behavior.
- `src/Sweepabler/Sweepabler.csproj`: release version is `1.2.6`.
- Both READMEs identify the new release and describe the more visible confirmation.
- `AGENTS.md` points future agents to this handoff.

### Exact behavior

1. The service verifies that it is running on the owner's WPF dispatcher thread.
2. A minimized main window is restored to `WindowState.Normal` before the dialog is shown.
3. The owner is asked to activate and its native handle is obtained with `WindowInteropHelper.EnsureHandle()`.
4. The Unicode Win32 `MessageBoxW` function shows the existing localized message and title with these flags:

| Flag | Value | Purpose |
| --- | --- | --- |
| `MB_YESNO` | `0x00000004` | Preserve the Yes/No decision |
| `MB_ICONWARNING` | `0x00000030` | Present a warning icon and use Windows' normal alert behavior |
| `MB_DEFBUTTON2` | `0x00000100` | Make No the default button |
| `MB_SETFOREGROUND` | `0x00010000` | Request foreground focus for the prompt |
| `MB_TOPMOST` | `0x00040000` | Keep the prompt above ordinary application windows |

Only `IDYES` (`6`) produces a `true` result. If the native call returns zero, the service throws a `Win32Exception` so the normal application error path can report the failure.

The dialog stays visible until the user chooses. There is no timeout that silently accepts, no automatic force-close, no input injection, and no global foreground-lock configuration change. The main window's `Topmost` property is never changed. The dialog's topmost state ends when the dialog closes.

No is deliberately the default because the user may be typing in another application when the warning appears. Pressing Enter must not accidentally authorize a force-close.

Windows controls foreground activation policy, system alert sounds, native button language, and secure desktops. The code explicitly requests activation and independently makes the prompt topmost on the normal interactive desktop. It does not claim to bypass the lock screen, UAC's secure desktop, or exclusive full-screen applications.

### Consent and update flow remain intact

`RunningAppGuard.FindBlockingProcesses` matches installed-app identity/path information and excludes Süpürücü's own current process. When a candidate is a self-update, the existing plain skip behavior remains. When the user chooses No, only that candidate is skipped. When the user chooses Yes, the existing guard force-closes the matched processes and their child trees, waits up to ten seconds, and proceeds only if they exited. A failed close skips that candidate.

Keep this consent boundary. Do not automatically answer the real dialog in a production sweep, make Yes the default, or broaden process matching while changing the prompt.

### Prompt localization

The text remains in `Services/LocalizationService.cs` under `AppOpenAskClose`:

- English: `I can't update {0} because it's open in the background. Would you like to close it?`
- Turkish: `{0} arka planda açık olduğu için güncelleyemiyorum. Kapatmamı ister misin?`

`ClosingApp`, `AppOpenStatus`, `AppOpenFooter`, and `AppCloseFailed` still handle the existing progress and skip states. Native Yes/No button labels follow Windows' UI language, as with the previous native message box.

## Validation and its limits

Implementation verification on the maintainer's Windows machine completed with a Release build containing **0 warnings and 0 errors** and **39/39 deterministic regression checks passing**. The v1.2.6 release preparation repeats the build/tests after updating the version. GitHub's Windows build workflow also runs the same solution build and harness for the pushed commit; its run is checked before publishing the release.

A temporary WPF/native-dialog harness exercised the actual `RunningAppPromptService`, using a worker to inspect and answer its synthetic dialog. It checked:

- English prompt: visible, foreground, topmost, No is the default, No returns false.
- Turkish prompt: visible, foreground, topmost, No is the default, Yes returns true.
- Minimized owner: restored before showing the prompt; visible, foreground, topmost; No returns false.
- The owner remains non-topmost after each dialog.

A separate manual preview showed `I can't update Notepad (test)...` on the real interactive desktop and waited for the owner's response. It explicitly said no apps would be closed. Native inspection confirmed `Visible=true`, `Topmost=true`, and `Foreground=true`; the owner accepted the presentation.

These tests do not install updates or kill a real user's app. They verify the prompt's presentation and return values. Existing regression checks cover the update pipeline and process cleanup separately. Do not describe the synthetic Yes test as a live installation or a live force-close test.

The temporary harness is outside the repository, under the maintainer's Codex work directory for `2026-10-07/supurucu-prompt/work/qa`. Its scheduled tasks are temporary interactive test launchers, not product features. Remove those task registrations after use. Do not leave a recurring task or ship the QA harness in a release.

## Current project map

| Path | Responsibility |
| --- | --- |
| `Sweepabler.slnx` | Application and regression-harness solution |
| `global.json` | .NET SDK minimum `10.0.100`, `latestFeature` roll-forward |
| `src/Sweepabler/App.xaml.cs` | Startup, settings, required-tool setup, exception reporting |
| `src/Sweepabler/MainWindow.xaml` | Main updater UI and workspace presentation |
| `src/Sweepabler/MainWindow.xaml.cs` | Detection, selected update loop, progress, cancellation, app-close consent |
| `src/Sweepabler/MainWindow.Decks.cs` | Update/Delete/Patch/Backup navigation and palette switching |
| `src/Sweepabler/MainWindow.Delete.cs` | Delete deck scan, filter/scope, review, uninstall, and file-cleanup orchestration |
| `src/Sweepabler/DeleteReviewWindow.*` | Pre-deletion review dialog for selected apps, Force Clean, and large files |
| `src/Sweepabler/LeftoversReviewWindow.*` | Post-uninstall leftover and junk recommendation checklist dialog |
| `src/Sweepabler/Services/AppRemovalPlanner.cs` | Registry + package-manager removal planning and runtime caution flags |
| `src/Sweepabler/Services/AppRemovalExecutor.cs` | Verified one-by-one uninstaller execution with cancellation cleanup |
| `src/Sweepabler/Services/AppLeftoverScanner.cs` | Post-uninstall residual install folder, AppData, broken shortcut, and registry scanner |
| `src/Sweepabler/Services/AppForceCleaner.cs` | Safe Force Clean fallback for broken/stubborn app uninstallers |
| `src/Sweepabler/Services/RegistryCleanupService.cs` | Bounded registry deletion with mandatory `.reg` backup under `RegistryBackups` |
| `src/Sweepabler/Services/FileLockInspector.cs` | Windows Restart Manager (`rstrtmgr.dll`) locking-process inspector |
| `src/Sweepabler/Services/JunkRecommendationRules.cs` | Conservative likely-junk heuristics for Large Files recommendations |
| `src/Sweepabler/Services/UninstallCommandParser.cs` | Direct MSI/quiet/registry uninstall command parser (no shell wrappers) |
| `src/Sweepabler/Services/LargeFileScanner.cs` | Bounded top-N large-file scanner across safe user roots or custom folders |
| `src/Sweepabler/Services/DeleteSafetyGuard.cs` | Protected system path, root-bound, and reparse-point/junction guardrails |
| `src/Sweepabler/Services/FileDeletionService.cs` | Recycle Bin (`IFileOperation`) default and opt-in permanent file deletion |
| `src/Sweepabler/Services/DeleteHistoryService.cs` | Atomic local audit log (`delete-history.json`) |
| `src/Sweepabler/MainWindow.SelfUpdate.cs` | Self-update UI state and detection integration |
| `src/Sweepabler/SweepAssistantWindow.*` | Draggable broom assistant and update presentation |
| `src/Sweepabler/PirateLoverWindow.*` | Ignore picker |
| `src/Sweepabler/SetupWindow.*` | First-run language/tool setup |
| `src/Sweepabler/Services/RunningAppGuard.cs` | Running-process matching and consented process-tree closure |
| `src/Sweepabler/Services/RunningAppPromptService.cs` | Foreground, topmost running-app warning |
| `src/Sweepabler/Services/UpdateDownloadQueue.cs` | Up to three direct installer downloads and ready-work ordering |
| `src/Sweepabler/Services/DownloadBandwidthCoordinator.cs` | Bandwidth sharing between download jobs |
| `src/Sweepabler/Services/UpdateExecutor.cs` | Prepare, verify, and install an update |
| `src/Sweepabler/Services/PackageManagerUpdateScanner.cs` | WinGet, Chocolatey, and Scoop inventory/update parsing |
| `src/Sweepabler/Services/GitHubReleaseProvider.cs` | Release metadata, asset selection, digests, cache behavior |
| `src/Sweepabler/Services/SelfMaintenanceService.cs` | Verified self-update and bounded portable-EXE removal helpers |
| `src/Sweepabler/Services/SourceTrustPolicy.cs` | Allowed source/redirect checks |
| `src/Sweepabler/Services/SignatureInspector.cs` | Authenticode trust and publisher validation |
| `src/Sweepabler/Services/SafePath.cs` | Data-root bounds and reparse-point rejection |
| `src/Sweepabler/Services/AtomicJsonFile.cs` | Atomic JSON persistence |
| `src/Sweepabler/Services/ProcessTermination.cs` | Cancellation/process-tree cleanup |
| `src/Sweepabler/Services/DesktopShortcutCleanupService.cs` | New shortcuts associated with a successfully updated app |
| `src/Sweepabler/Services/UpdateFailureBlockService.cs` | Version-specific failure blocks and expiry |
| `src/Sweepabler/Services/LocalizationService.cs` | English/Turkish strings |
| `src/Sweepabler/catalog.json` | Embedded supported direct-update catalog |
| `tests/Sweepabler.Tests` | No-package executable regression harness |
| `.github/workflows/build.yml` | Windows build and regression checks; not an automatic release publisher |

## Product behavior to preserve

- Users select apps to update. Do not replace this with a global update-everything operation.
- Direct installer downloads can run in parallel; installation stays one app at a time. Package managers manage their own downloads.
- The catalog is embedded in the EXE. A sidecar catalog must not become required for portable releases.
- Discord is excluded by app/package identity. Autostart registration alone is not a reason to hide an app, and blacklist matching must not use unrelated publisher/path metadata.
- Repeated failure blocking is machine/version/source specific. Three failures block that exact pair; blocks expire after seven days and can be reset from the footer. A new target version must escape an old pair's block.
- Preserve official-source bounds, checksum checks, Authenticode/publisher checks, and visible trust-warning/history behavior. Do not weaken these to make an installation pass.
- Do not run bytes whose publisher-supplied checksum mismatches. Ordinary unverified-installer handling is the existing warn-and-allow policy; a configured signer pin must not be bypassed merely because a hash matches.
- Cancellation and main-window closure must stop and wait for updater/installer child trees. A detached helper may continue only where the explicit self-maintenance flow requires it.
- Cleanup is confined to the app's own bounded download/cache paths. Preserve junction/reparse-point protection. Do not broaden cleanup to user files or all Desktop shortcuts.
- New shortcut cleanup is scoped to shortcuts created by the specific successful update. Existing shortcuts stay.
- Ignore-list edits must replace the checked set, including removals, and preserve distinct versions/family selections where applicable.
- The broom assistant can be closed without cancelling the update. Its visual assets are runtime resources, not an independent web/pet service.
- Delete requires explicit item selection and confirmation in `DeleteReviewWindow` before uninstalling apps or cleaning files; files default to Recycle Bin and must never silently fall back to permanent deletion.
- Patch and Backup remain development previews. Do not imply their disabled actions work in a release note.

## Local data and test isolation

Default data root: `%LOCALAPPDATA%\Supurucu`.

Important files/directories: `settings.json`, `history.json`, `delete-history.json`, `catalog.user.json`, `unsupported-apps.json`, `unsupported.ignore.json`, `blocked-updates.json`, `Downloads`, `Icons`, `GitHubCache`, `RegistryBackups`, `assistant-scale.txt`, `crash.log`, and `self-maintenance.log`.

`AppPaths` supports `SWEEPABLER_DATA_ROOT` as an override for an isolated test data directory. Set it before the process starts because the paths are static. Use a fresh directory under work for UI tests, or explicitly back up and restore any user data that a test must inspect. Never publish settings, local history, credentials, or user override catalogs as source/release assets.

## Build and regression commands

Run in the repository root on Windows with a .NET 10 SDK:

```powershell
dotnet build .\Sweepabler.slnx -c Release
dotnet run --project .\tests\Sweepabler.Tests\Sweepabler.Tests.csproj -c Release --no-build
```

On the maintainer's machine, the system `dotnet` currently resolves to an older SDK and cannot satisfy `global.json`. The already available local SDK is:

```powershell
$dotnet = Join-Path $env:USERPROFILE 'Documents\Codex\2026-08-24\a\work\dotnet10\dotnet.exe'
& $dotnet build .\Sweepabler.slnx -c Release
& $dotnet run --project .\tests\Sweepabler.Tests\Sweepabler.Tests.csproj -c Release --no-build
```

That SDK reported `10.0.400` during this work. Do not downgrade the project, modify SDK selection, or install another runtime merely because the default system executable is older. On other machines, use any installed SDK that satisfies `global.json`.

The harness covers version ordering/vendor revisions, catalog selections, package-manager stale rows/re-query decisions, release asset fallback and rate-limit cache, feed mismatch, redirect limits, signer pins, Authenticode, download deadline/path bounds, child cancellation, junction-safe cleanup, atomic persistence, ignore-list behavior, parallel download/bandwidth/ready ordering, prepared-file revalidation, truncation, localization, required-tool setup/failures/cancellation, verified cache reuse, unsafe identities/helper syntax, app-family grouping, and fresh/verified/cancelled self-update detection.

`--live-audit` and `--self-channel-check` are separate opt-in read-only live probes, not part of the normal deterministic harness. Do not report them as run unless they actually were.

## Release procedure

1. Fetch `origin` and inspect status/branch/remote. Confirm the authenticated GitHub identity and destination before pushing.
2. Choose an unused patch tag. Bump `<Version>` in `src/Sweepabler/Sweepabler.csproj` and update both READMEs, release notes, and this handoff.
3. Build and run the deterministic harness. Inspect the diff and run `git diff --check`. Stage exact intended paths; exclude local work files and secrets.
4. Commit and push `main` without force. Confirm the remote branch resolves to that commit. Check the GitHub Windows workflow for that same commit.
5. Publish from the committed source, using the final commit as `SourceRevisionId`:

```powershell
$publish = Join-Path $env:TEMP 'Sweepabler-v1.2.6-publish'
$commit = git rev-parse HEAD
& $dotnet publish .\src\Sweepabler\Sweepabler.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false -p:SourceRevisionId=$commit -o $publish
```

6. Verify file version and launch the final single-file candidate on the interactive Windows desktop with isolated data. Close it normally after UI checks. Compute SHA-256 hashes.
7. Package the Windows x64 ZIP with only `Süpürücü.exe`. Keep the standalone uploaded filename `Supurucu.exe`, matching the existing release convention. Produce the source ZIP using `git archive` of the tagged commit, not a ZIP of the working directory.
8. Create the annotated tag at the reviewed commit and push the tag without force. Prepare the GitHub release as a draft with all assets and human-readable notes.
9. Verify the draft's EXE/ZIP/source hashes against local SHA-256 values. The raw EXE must expose a GitHub `sha256:` asset digest because the application's self-updater requires it.
10. Publish the stable release and mark it latest. Verify the repository's `/releases/latest` API resolves to this tag and the release is neither draft nor prerelease. Recheck tag/commit, asset names, sizes, and digests.

The repository build workflow runs on pushes and PRs; it does not create releases. Publishing the release and assets is a separate action.

### Expected v1.2.6 assets

- `Supurucu.exe`: standalone self-contained Windows x64 EXE, including catalog and runtime resources.
- `Sweepabler-1.2.6-windows-x64.zip`: contains only `Süpürücü.exe`.
- `Sweepabler-1.2.6-source.zip`: tracked source at the release commit under a versioned top-level folder.
- `SHA256SUMS.txt`: checksums for the three assets above.

Latest-release URL: <https://github.com/27-coder/Sweepabler/releases/latest>
Versioned release URL: <https://github.com/27-coder/Sweepabler/releases/tag/v1.2.6>

The EXE remains unsigned. Windows SmartScreen/UAC behavior is unchanged; this UI fix does not add signing or an installer. Do not confuse SHA-256 verification of the distributed bytes with an Authenticode signing certificate.

## First steps for the next agent

Read this file and the relevant implementation before editing. Check the current version/HEAD/working tree instead of assuming v1.2.6 will remain latest. Read the current release notes for published hashes and validation. For running-app prompt work, start with `MainWindow.UpdateSelectedAsync`, `RunningAppPromptService`, `RunningAppGuard`, and the localization strings. Recheck visible/topmost/foreground behavior on a real interactive Windows desktop if you change that path; a successful compile alone cannot prove the warning is visible.

Keep this handoff current when behavior, project layout, tests, or release procedure changes. Record actual validation, remaining limitations, and artifact locations. Keep temporary previews and personal desktop files out of the repository and release assets.
