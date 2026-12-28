using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ProperAppUpdater.Services;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater;

public partial class MainWindow
{
    private enum DeleteSubMode
    {
        Apps,
        LargeFiles
    }

    private sealed record EscalatedDeleteResult(
        bool DeletedNow,
        bool ScheduledOnReboot,
        long FreedBytes,
        string ErrorMessage);

    private readonly LargeFileScanner _largeFileScanner = new();
    private readonly FileDeletionService _fileDeletionService = new();
    private readonly RegistryCleanupService _registryCleanupService = new();
    private readonly AppRemovalExecutor _appRemovalExecutor = new();

    private readonly List<DeletableAppViewModel> _allDeletableApps = new();
    private DeleteSubMode _deleteSubMode = DeleteSubMode.Apps;
    private bool _sortAppsBySize = true;
    private bool _hasScannedDeleteApps;
    private bool _hasScannedLargeFiles;
    private string? _customLargeFilesFolder;

    public ObservableCollection<DeletableAppViewModel> FilteredDeletableApps { get; } = new();
    public ObservableCollection<LargeFileViewModel> LargeFiles { get; } = new();

    private void DeleteAppsTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing || _deleteSubMode == DeleteSubMode.Apps) return;
        _deleteSubMode = DeleteSubMode.Apps;
        RefreshDeleteLocalization();
        UpdateDeleteModeVisuals();
        UpdateDeleteButtons();
    }

    private void DeleteFilesTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing || _deleteSubMode == DeleteSubMode.LargeFiles) return;
        _deleteSubMode = DeleteSubMode.LargeFiles;
        RefreshDeleteLocalization();
        UpdateDeleteModeVisuals();
        UpdateDeleteButtons();
    }

    private void DeleteAppsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        DeleteSearchPlaceholderText.Visibility = string.IsNullOrEmpty(DeleteAppsSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RebuildFilteredDeletableApps();
        UpdateDeleteButtons();
    }

    private void DeleteAppsSortButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        _sortAppsBySize = !_sortAppsBySize;
        DeleteAppsSortButton.Content = Text.Get(_sortAppsBySize ? "DeleteSortSize" : "DeleteSortName");
        RebuildFilteredDeletableApps();
    }

    private void DeleteSelectJunkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        foreach (var file in LargeFiles)
        {
            if (file.IsLikelyJunk)
            {
                file.IsSelected = true;
            }
        }

        UpdateDeleteButtons();
    }

    private void DeleteFolderScopeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;

        var dialog = new OpenFolderDialog
        {
            Title = Text.Get("DeleteScanFilesButton"),
            Multiselect = false
        };
        if (!string.IsNullOrWhiteSpace(_customLargeFilesFolder) && Directory.Exists(_customLargeFilesFolder))
        {
            dialog.InitialDirectory = _customLargeFilesFolder;
        }

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        if (DeleteSafetyGuard.IsProtectedDirectoryForScan(dialog.FolderName))
        {
            SetDeleteStatus(Text.Get("DeleteFolderProtected"), Text.Get("DeleteBlockedProtected"));
            return;
        }

        _customLargeFilesFolder = dialog.FolderName;
        RefreshDeleteScopeButton();
    }

    private void DeleteScopeResetMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        _customLargeFilesFolder = null;
        RefreshDeleteScopeButton();
    }

    private void DeleteItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        UpdateDeleteButtons();
    }

    private async void DeleteScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (_deleteSubMode == DeleteSubMode.Apps)
        {
            await ScanDeletableAppsAsync();
        }
        else
        {
            await ScanLargeFilesAsync();
        }
    }

    private async void DeleteExecuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (_deleteSubMode == DeleteSubMode.Apps)
        {
            await RemoveSelectedAppsAsync();
        }
        else
        {
            await DeleteSelectedLargeFilesAsync();
        }
    }

    private async Task ScanDeletableAppsAsync()
    {
        var cancellationToken = StartWorkForDeck(Text.Get("DeleteScanningApps"));
        DeleteFooterText.Text = Text.Get("DeleteScanningAppsFooter");
        UpdateDeleteEmptyHint();

        try
        {
            var registryTask = Task.Run(_installedAppScanner.Scan, cancellationToken);
            var packageTask = _packageManagerUpdateScanner.ScanInstalledPackagesAsync(cancellationToken);
            await Task.WhenAll(registryTask, packageTask);

            var plans = await Task.Run(
                () => AppRemovalPlanner.BuildPlans(registryTask.Result, packageTask.Result),
                cancellationToken);

            var iconPairs = await Task.Run(() =>
            {
                var list = new List<(AppRemovalPlan Plan, string Icon)>(plans.Count);
                foreach (var plan in plans)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    list.Add((plan, AppIconService.ResolveAppIconSource(
                        plan.DisplayIcon,
                        plan.UninstallString,
                        plan.InstallLocation,
                        plan.DisplayName,
                        plan.PackageProvider,
                        plan.PackageId)));
                }

                return list;
            }, cancellationToken);

            foreach (var existing in _allDeletableApps)
            {
                existing.PropertyChanged -= DeleteItem_PropertyChanged;
            }

            _allDeletableApps.Clear();
            foreach (var (plan, icon) in iconPairs)
            {
                var vm = new DeletableAppViewModel(plan, icon);
                vm.PropertyChanged += DeleteItem_PropertyChanged;
                _allDeletableApps.Add(vm);
            }

            _hasScannedDeleteApps = true;
            RebuildFilteredDeletableApps();

            var count = _allDeletableApps.Count;
            SetDeleteStatus(
                count == 0 ? Text.Get("DeleteAppsNone") : string.Format(Text.Get("DeleteAppsFound"), count),
                string.Format(Text.Get("DeleteAppsFooterSummary"), count));
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("CheckCrashed"), exception);
        }
        finally
        {
            EndWork();
            UpdateDeleteEmptyHint();
        }
    }

    private async Task ScanLargeFilesAsync()
    {
        var roots = string.IsNullOrWhiteSpace(_customLargeFilesFolder)
            ? LargeFileScanner.GetDefaultUserRoots()
            : new[] { _customLargeFilesFolder };

        var minBytes = string.IsNullOrWhiteSpace(_customLargeFilesFolder)
            ? LargeFileScanner.DefaultUserRootsMinBytes
            : LargeFileScanner.DefaultCustomFolderMinBytes;

        var cancellationToken = StartWorkForDeck(Text.Get("DeleteScanningFiles"));
        DeleteFooterText.Text = Text.Get("DeleteScanningFiles");
        UpdateDeleteEmptyHint();

        try
        {
            var progress = new Progress<LargeFileScanProgress>(update =>
            {
                if (_isClosing) return;
                DeleteFooterText.Text = string.Format(
                    Text.Get("DeleteScanningFilesProgress"),
                    update.CurrentFolder,
                    update.FilesChecked);
            });

            var result = await _largeFileScanner.ScanAsync(
                roots,
                LargeFileScanner.DefaultMaxResults,
                minBytes,
                progress,
                cancellationToken);

            var iconPairs = await Task.Run(() =>
            {
                var list = new List<(LargeFileEntry Entry, string Icon, JunkRecommendation Junk)>(result.Files.Count);
                foreach (var file in result.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    list.Add((file, AppIconService.ResolveFileIconSource(file.FullPath), JunkRecommendationRules.Evaluate(file)));
                }

                return list;
            }, cancellationToken);

            foreach (var existing in LargeFiles)
            {
                existing.PropertyChanged -= DeleteItem_PropertyChanged;
            }

            LargeFiles.Clear();
            long totalBytes = 0;
            var junkCount = 0;
            long junkBytes = 0;
            foreach (var (entry, icon, junk) in iconPairs)
            {
                var vm = new LargeFileViewModel(entry, icon, junk);
                vm.PropertyChanged += DeleteItem_PropertyChanged;
                LargeFiles.Add(vm);
                totalBytes += entry.SizeBytes;
                if (junk.IsSuggested)
                {
                    junkCount++;
                    junkBytes += entry.SizeBytes;
                }
            }

            _hasScannedLargeFiles = true;
            var status = LargeFiles.Count == 0
                ? Text.Get("DeleteFilesNone")
                : string.Format(Text.Get("DeleteFilesFound"), LargeFiles.Count, LargeFileScanner.FormatBytes(totalBytes));
            var footer = junkCount > 0
                ? string.Format(Text.Get("DeleteFilesRecommendFooter"), junkCount, LargeFileScanner.FormatBytes(junkBytes))
                : string.Format(Text.Get("DeleteFilesFooterSummary"), result.TotalFilesChecked);
            SetDeleteStatus(status, footer);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("CheckCrashed"), exception);
        }
        finally
        {
            EndWork();
            UpdateDeleteEmptyHint();
        }
    }

    private async Task RemoveSelectedAppsAsync()
    {
        var selected = FilteredDeletableApps
            .Where(app => app.IsSelected)
            .ToList();

        if (selected.Count == 0)
        {
            return;
        }

        // Single broken-uninstaller app: open Force Clean review directly without a redundant modal.
        if (selected.Count == 1 && selected[0].Plan.Method == AppRemovalMethod.ForceCleanOnly)
        {
            var brokenApp = selected[0];
            var installedNow = await Task.Run(_installedAppScanner.Scan);
            if (_isClosing) return;
            var forcePlan = AppForceCleaner.BuildPlan(brokenApp.Plan, installedNow);
            if (!forcePlan.HasAnyTarget)
            {
                SetDeleteStatus(Text.Get("DeleteSkippedStatus"), string.Format(Text.Get("DeleteForceCleanNothing"), brokenApp.DisplayName));
                return;
            }

            await RunForceCleanAsync(brokenApp, forcePlan);
            return;
        }

        var review = new DeleteReviewWindow(selected) { Owner = this };
        if (review.ShowDialog() != true)
        {
            return;
        }

        var normalApps = selected.Where(app => app.Plan.Method != AppRemovalMethod.ForceCleanOnly).ToList();
        var brokenApps = selected.Where(app => app.Plan.Method == AppRemovalMethod.ForceCleanOnly).ToList();
        var removedPlans = new List<AppRemovalPlan>();
        var failedApps = new List<DeletableAppViewModel>();

        if (normalApps.Count > 0)
        {
            var cancellationToken = StartWorkForDeck(Text.Get("DeleteRemovingStatus"));
            SweepAssistantWindow? assistant = null;
            try
            {
                assistant = AcquireWorkAssistant(AssistantSceneMode.KickApps);

                var removedCount = 0;
                var failedCount = 0;
                var skippedCount = 0;

                foreach (var app in normalApps)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SetAssistantState(assistant, working: true, target: app.DisplayName, message: app.DisplayName);

                    if (!await TryCloseBlockingAppProcessesAsync(app.Plan, app, cancellationToken))
                    {
                        skippedCount++;
                        continue;
                    }

                    var progress = new Progress<string>(message =>
                    {
                        if (_isClosing) return;
                        app.Status = message;
                        DeleteStatusText.Text = $"{app.DisplayName}: {message}";
                        SetAssistantMessage(assistant, DeleteStatusText.Text);
                    });

                    var outcome = await _appRemovalExecutor.UninstallAsync(app.Plan, progress, cancellationToken);
                    switch (outcome.Status)
                    {
                        case AppRemovalStatus.Removed:
                            removedCount++;
                            removedPlans.Add(app.Plan);
                            app.PropertyChanged -= DeleteItem_PropertyChanged;
                            _allDeletableApps.Remove(app);
                            FilteredDeletableApps.Remove(app);
                            DeleteFooterText.Text = $"{app.DisplayName}: {Text.Get("DeleteRemovedStatus")}";
                            break;

                        case AppRemovalStatus.CancelledByUser:
                            skippedCount++;
                            app.Status = Text.Get("DeleteSkippedStatus");
                            app.IsSelected = false;
                            break;

                        default:
                            failedCount++;
                            failedApps.Add(app);
                            app.Status = Text.Get("DeleteFailedStatus");
                            DeleteFooterText.Text = string.IsNullOrWhiteSpace(outcome.Record.Error)
                                ? outcome.Record.Outcome
                                : outcome.Record.Error;
                            break;
                    }
                }

                var hasIssues = failedCount > 0 || skippedCount > 0;
                DeleteStatusText.Text = hasIssues
                    ? Text.Get("DoneWithIssues")
                    : string.Format(Text.Get("DeleteAppsDone"), removedCount);
                DeleteFooterText.Text = string.Format(Text.Get("DeleteAppsSummary"), removedCount, failedCount, skippedCount);

                if (failedCount > 0)
                {
                    SetAssistantFailure(assistant);
                }

                SetAssistantTarget(assistant, Text.Get(hasIssues ? "AssistantDoneWithIssues" : "AssistantDone"));
                SetAssistantMessage(assistant, DeleteFooterText.Text);
            }
            catch (OperationCanceledException) when (_isClosing)
            {
            }
            catch (Exception exception)
            {
                LogAndShowDeleteError(Text.Get("Error"), exception);
            }
            finally
            {
                ReleaseWorkAssistant(assistant);

                EndWork();
                UpdateDeleteEmptyHint();
            }
        }

        if (_isClosing) return;

        // 1. Automatically scan and recommend leftover junk for every removed app.
        if (removedPlans.Count > 0)
        {
            await PromptAndCleanLeftoversAsync(removedPlans);
        }

        // 2. For selected broken-uninstaller apps, open Force Clean review directly.
        foreach (var brokenApp in brokenApps)
        {
            if (_isClosing) break;
            var installedNow = await Task.Run(_installedAppScanner.Scan);
            var forcePlan = AppForceCleaner.BuildPlan(brokenApp.Plan, installedNow);
            if (!forcePlan.HasAnyTarget)
            {
                brokenApp.Status = Text.Get("DeleteSkippedStatus");
                brokenApp.IsSelected = false;
                SetDeleteStatus(Text.Get("DeleteSkippedStatus"), string.Format(Text.Get("DeleteForceCleanNothing"), brokenApp.DisplayName));
                continue;
            }

            await RunForceCleanAsync(brokenApp, forcePlan);
        }

        // 3. For any app whose official uninstaller refused or failed, offer Force Clean.
        foreach (var failedApp in failedApps)
        {
            if (_isClosing) break;
            var installedNow = await Task.Run(_installedAppScanner.Scan);
            var forcePlan = AppForceCleaner.BuildPlan(failedApp.Plan, installedNow);
            if (!forcePlan.HasAnyTarget)
            {
                continue;
            }

            var wantsForce = RunningAppPromptService.ConfirmClose(
                this,
                string.Format(Text.Get("DeleteForceCleanAsk"), failedApp.DisplayName),
                Text.AppName);
            if (wantsForce)
            {
                await RunForceCleanAsync(failedApp, forcePlan);
            }
        }
    }

    private async void DeleteAppForceCleanMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (sender is not FrameworkElement { DataContext: DeletableAppViewModel app }) return;

        try
        {
            var installedNow = await Task.Run(_installedAppScanner.Scan);
            var forcePlan = AppForceCleaner.BuildPlan(app.Plan, installedNow);
            if (!forcePlan.HasAnyTarget)
            {
                SetDeleteStatus(Text.Get("DeleteSkippedStatus"), string.Format(Text.Get("DeleteForceCleanNothing"), app.DisplayName));
                return;
            }

            await RunForceCleanAsync(app, forcePlan);
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
    }

    private async Task RunForceCleanAsync(DeletableAppViewModel app, ForceCleanPlan forcePlan)
    {
        var review = new DeleteReviewWindow(forcePlan) { Owner = this };
        if (review.ShowDialog() != true)
        {
            return;
        }

        var permanentFolder = review.PermanentDeleteRequested;
        var cancellationToken = StartWorkForDeck(Text.Get("DeleteRemovingStatus"));
        var cleaned = false;
        var scheduledReboot = false;
        SweepAssistantWindow? assistant = null;
        try
        {
            assistant = AcquireWorkAssistant(AssistantSceneMode.KickApps, app.DisplayName);
            if (!await TryCloseBlockingAppProcessesAsync(app.Plan, app, cancellationToken))
            {
                return;
            }

            var folderOk = true;
            if (!string.IsNullOrWhiteSpace(forcePlan.DedicatedInstallFolder))
            {
                var folderResult = await DeleteTargetWithEscalationAsync(
                    displayName: Path.GetFileName(forcePlan.DedicatedInstallFolder),
                    targetPath: forcePlan.DedicatedInstallFolder,
                    approvedFileRoot: null,
                    isDirectory: true,
                    sizeBytes: forcePlan.InstallFolderSizeBytes,
                    initialPermanent: permanentFolder,
                    cancellationToken: cancellationToken);
                folderOk = folderResult.DeletedNow || folderResult.ScheduledOnReboot;
                scheduledReboot = folderResult.ScheduledOnReboot;
                if (!folderOk && !string.IsNullOrWhiteSpace(folderResult.ErrorMessage))
                {
                    DeleteFooterText.Text = folderResult.ErrorMessage;
                }
            }

            var registryOk = true;
            if (forcePlan.UninstallRegistryKey is not null)
            {
                var regOutcome = await _registryCleanupService.BackupAndDeleteKeyAsync(
                    forcePlan.UninstallRegistryKey,
                    app.DisplayName,
                    cancellationToken);
                registryOk = regOutcome.Succeeded;
                if (!registryOk && !string.IsNullOrWhiteSpace(regOutcome.Record.Error))
                {
                    DeleteFooterText.Text = regOutcome.Record.Error;
                }
            }

            cleaned = folderOk && registryOk;
            if (cleaned)
            {
                app.PropertyChanged -= DeleteItem_PropertyChanged;
                _allDeletableApps.Remove(app);
                FilteredDeletableApps.Remove(app);
                DeleteStatusText.Text = string.Format(Text.Get("DeleteForceCleanDone"), app.DisplayName);
                DeleteFooterText.Text = scheduledReboot
                    ? string.Format(Text.Get("DeleteScheduledRebootSummary"), 1)
                    : DeleteStatusText.Text;
            }
            else
            {
                app.Status = Text.Get("DeleteFailedStatus");
                DeleteStatusText.Text = Text.Get("DoneWithIssues");
            }
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
        finally
        {
            ReleaseWorkAssistant(assistant);
            EndWork();
            UpdateDeleteEmptyHint();
        }

        if (cleaned && !_isClosing)
        {
            var planForLeftovers = string.IsNullOrWhiteSpace(app.Plan.InstallLocation) &&
                                   !string.IsNullOrWhiteSpace(forcePlan.DedicatedInstallFolder)
                ? app.Plan with { InstallLocation = forcePlan.DedicatedInstallFolder }
                : app.Plan;
            await PromptAndCleanLeftoversAsync(new[] { planForLeftovers });
        }
    }

    private async Task PromptAndCleanLeftoversAsync(IReadOnlyList<AppRemovalPlan> removedPlans)
    {
        var scanToken = StartWorkForDeck(Text.Get("DeleteCheckingLeftovers"));
        IReadOnlyList<AppLeftoverItem> leftovers;
        try
        {
            var remainingApps = await Task.Run(_installedAppScanner.Scan, scanToken);
            leftovers = await Task.Run(
                () => AppLeftoverScanner.ScanForRemovedApps(removedPlans, remainingApps, cancellationToken: scanToken),
                scanToken);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
            return;
        }
        catch (Exception exception)
        {
            CrashLogger.Log(exception);
            return;
        }
        finally
        {
            EndWork();
        }

        if (leftovers.Count == 0 || _isClosing)
        {
            return;
        }

        var label = removedPlans.Count == 1
            ? removedPlans[0].DisplayName
            : $"{removedPlans[0].DisplayName} +{removedPlans.Count - 1}";

        var dialog = new LeftoversReviewWindow(label, leftovers) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var chosen = dialog.SelectedLeftovers;
        if (chosen.Count == 0)
        {
            return;
        }

        var permanent = dialog.PermanentDeleteRequested;
        var cleanToken = StartWorkForDeck(Text.Get("DeleteCleaningFilesStatus"));
        SweepAssistantWindow? assistant = null;
        try
        {
            assistant = AcquireWorkAssistant(AssistantSceneMode.KickApps, label);
            var cleanedCount = 0;
            var failedCount = 0;
            var rebootCount = 0;
            long freedBytes = 0;

            foreach (var item in chosen)
            {
                cleanToken.ThrowIfCancellationRequested();
                DeleteFooterText.Text = item.DisplayTitle;

                if (item.Kind == LeftoverKind.RegistryKey && item.RegistryReference is not null)
                {
                    var regOutcome = await _registryCleanupService.BackupAndDeleteKeyAsync(
                        item.RegistryReference,
                        item.AppName,
                        cleanToken);
                    if (regOutcome.Succeeded)
                    {
                        cleanedCount++;
                    }
                    else
                    {
                        failedCount++;
                    }

                    continue;
                }

                var isDirectory = item.Kind is LeftoverKind.InstallFolder or LeftoverKind.AppDataFolder;
                var result = await DeleteTargetWithEscalationAsync(
                    displayName: item.DisplayTitle,
                    targetPath: item.FullPath,
                    approvedFileRoot: item.ApprovedFileRoot,
                    isDirectory: isDirectory,
                    sizeBytes: item.SizeBytes,
                    initialPermanent: permanent,
                    cancellationToken: cleanToken);

                if (result.DeletedNow)
                {
                    cleanedCount++;
                    freedBytes += result.FreedBytes;
                }
                else if (result.ScheduledOnReboot)
                {
                    rebootCount++;
                }
                else
                {
                    failedCount++;
                }
            }

            var freedDisplay = LargeFileScanner.FormatBytes(freedBytes);
            DeleteStatusText.Text = failedCount > 0
                ? Text.Get("DoneWithIssues")
                : string.Format(Text.Get("LeftoversCleanedStatus"), cleanedCount, freedDisplay);
            DeleteFooterText.Text = string.Format(
                Text.Get("LeftoversCleanedSummary"),
                cleanedCount,
                freedDisplay,
                failedCount,
                rebootCount);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
        finally
        {
            ReleaseWorkAssistant(assistant);
            EndWork();
        }
    }

    private async Task DeleteSelectedLargeFilesAsync()
    {
        var selected = LargeFiles
            .Where(file => file.IsSelected)
            .ToList();

        if (selected.Count == 0)
        {
            return;
        }

        var review = new DeleteReviewWindow(selected) { Owner = this };
        if (review.ShowDialog() != true)
        {
            return;
        }

        var permanent = review.PermanentDeleteRequested;
        var cancellationToken = StartWorkForDeck(Text.Get("DeleteCleaningFilesStatus"));
        SweepAssistantWindow? assistant = null;
        try
        {
            assistant = AcquireWorkAssistant(AssistantSceneMode.KickApps, selected[0].FileName);
            var deletedCount = 0;
            var failedCount = 0;
            var rebootCount = 0;
            long freedBytes = 0;

            foreach (var file in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DeleteFooterText.Text = file.FileName;
                SetAssistantState(assistant, working: true, target: file.FileName, message: file.FileName);

                var result = await DeleteTargetWithEscalationAsync(
                    displayName: file.FileName,
                    targetPath: file.FullPath,
                    approvedFileRoot: file.Entry.RootPath,
                    isDirectory: false,
                    sizeBytes: file.SizeBytes,
                    initialPermanent: permanent,
                    cancellationToken: cancellationToken);

                if (result.DeletedNow)
                {
                    deletedCount++;
                    freedBytes += result.FreedBytes;
                    file.PropertyChanged -= DeleteItem_PropertyChanged;
                    LargeFiles.Remove(file);
                }
                else if (result.ScheduledOnReboot)
                {
                    rebootCount++;
                    file.Status = Text.Get("DeleteOnRebootStatus");
                    file.IsSelected = false;
                }
                else
                {
                    failedCount++;
                    file.Status = Text.Get("DeleteFailedStatus");
                    file.IsSelected = false;
                    if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                    {
                        DeleteFooterText.Text = result.ErrorMessage;
                    }
                }
            }

            var freedDisplay = LargeFileScanner.FormatBytes(freedBytes);
            DeleteStatusText.Text = failedCount > 0
                ? Text.Get("DoneWithIssues")
                : string.Format(Text.Get("DeleteFilesDone"), deletedCount, freedDisplay);

            var remainingJunk = LargeFiles.Count(f => f.IsLikelyJunk);
            if (rebootCount > 0)
            {
                DeleteFooterText.Text = string.Format(Text.Get("DeleteScheduledRebootSummary"), rebootCount);
            }
            else if (failedCount == 0 && remainingJunk > 0)
            {
                DeleteFooterText.Text = string.Format(
                    Text.Get("DeleteFilesRemainingJunkFooter"),
                    deletedCount,
                    freedDisplay,
                    remainingJunk);
            }
            else
            {
                DeleteFooterText.Text = string.Format(Text.Get("DeleteFilesSummary"), deletedCount, freedDisplay, failedCount);
            }
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
        finally
        {
            ReleaseWorkAssistant(assistant);
            EndWork();
            UpdateDeleteEmptyHint();
        }
    }

    /// <summary>
    /// Attempts to delete a file or dedicated directory and escalates transparently when
    /// Windows refuses: (1) close non-critical locking process via Restart Manager + consent,
    /// (2) offer permanent delete when too large for Recycle Bin, (3) offer MoveFileExW
    /// delete-on-next-restart for stubborn locks. Never bypasses DeleteSafetyGuard.
    /// </summary>
    private async Task<EscalatedDeleteResult> DeleteTargetWithEscalationAsync(
        string displayName,
        string targetPath,
        string? approvedFileRoot,
        bool isDirectory,
        long sizeBytes,
        bool initialPermanent,
        CancellationToken cancellationToken)
    {
        var permanent = initialPermanent;

        Task<FileDeleteOutcome> AttemptAsync(bool usePermanent) => isDirectory
            ? _fileDeletionService.DeleteDedicatedDirectoryAsync(targetPath, sizeBytes, usePermanent, cancellationToken)
            : _fileDeletionService.DeleteFileAsync(
                new LargeFileEntry(
                    targetPath,
                    displayName,
                    Path.GetDirectoryName(targetPath) ?? string.Empty,
                    approvedFileRoot ?? string.Empty,
                    sizeBytes,
                    DateTime.UtcNow),
                usePermanent,
                cancellationToken);

        var outcome = await AttemptAsync(permanent);
        if (outcome.Succeeded)
        {
            return new EscalatedDeleteResult(true, false, outcome.FreedBytes, string.Empty);
        }

        // Never escalate a safety rejection (protected system path, junction, outside root).
        if (outcome.FailureKind == FileDeleteFailureKind.SafetyBlocked)
        {
            return new EscalatedDeleteResult(false, false, 0, outcome.Record.Error);
        }

        // Step 1: Locked by a non-critical user process detected by Restart Manager.
        if (outcome.FailureKind == FileDeleteFailureKind.LockedByProcess &&
            outcome.LockingProcesses is { Count: > 0 })
        {
            var closableInfo = outcome.LockingProcesses.Where(p => !p.IsCriticalSystemProcess).ToList();
            if (closableInfo.Count > 0)
            {
                var names = string.Join(", ", closableInfo.Select(p => p.AppName).Distinct(StringComparer.OrdinalIgnoreCase).Take(3));
                var wantsClose = RunningAppPromptService.ConfirmClose(
                    this,
                    string.Format(Text.Get("DeleteLockedAskClose"), displayName, names),
                    Text.AppName);

                if (wantsClose)
                {
                    var processes = FileLockInspector.ResolveClosableProcesses(closableInfo);
                    if (processes.Count > 0)
                    {
                        await RunningAppGuard.TryForceCloseAsync(processes, cancellationToken);
                    }

                    outcome = await AttemptAsync(permanent);
                    if (outcome.Succeeded)
                    {
                        return new EscalatedDeleteResult(true, false, outcome.FreedBytes, string.Empty);
                    }
                }
            }
        }

        // Step 2: Too large for Recycle Bin -> ask explicit consent before permanent delete.
        if (!permanent && outcome.FailureKind == FileDeleteFailureKind.TooLargeForRecycleBin)
        {
            var wantsPermanent = RunningAppPromptService.ConfirmClose(
                this,
                string.Format(Text.Get("DeleteTooBigAskPermanent"), displayName),
                Text.AppName);

            if (wantsPermanent)
            {
                permanent = true;
                outcome = await AttemptAsync(usePermanent: true);
                if (outcome.Succeeded)
                {
                    return new EscalatedDeleteResult(true, false, outcome.FreedBytes, string.Empty);
                }
            }
        }

        // Step 3: Still refused by Windows -> offer Delete on next restart (MoveFileExW).
        if (outcome.FailureKind is FileDeleteFailureKind.LockedByProcess or FileDeleteFailureKind.AccessDeniedOrStubborn)
        {
            var wantsRebootDelete = RunningAppPromptService.ConfirmClose(
                this,
                string.Format(Text.Get("DeleteStubbornAskReboot"), displayName),
                Text.AppName);

            if (wantsRebootDelete)
            {
                var scheduled = await _fileDeletionService.ScheduleDeleteOnRebootAsync(
                    targetPath,
                    approvedFileRoot,
                    isDirectory,
                    sizeBytes,
                    cancellationToken);
                if (scheduled.Succeeded)
                {
                    return new EscalatedDeleteResult(false, true, 0, string.Empty);
                }

                return new EscalatedDeleteResult(false, false, 0, scheduled.Record.Error);
            }
        }

        return new EscalatedDeleteResult(false, false, 0, outcome.Record.Error);
    }

    private async Task<bool> TryCloseBlockingAppProcessesAsync(
        AppRemovalPlan plan,
        DeletableAppViewModel vm,
        CancellationToken cancellationToken)
    {
        var blockingProcesses = RunningAppGuard.FindBlockingProcesses(
            plan.DisplayName,
            plan.InstallLocation,
            plan.DisplayIcon,
            plan.UninstallString);

        if (blockingProcesses.Count == 0)
        {
            return true;
        }

        var blockingName = blockingProcesses[0].ProcessName;
        var wantsClose = RunningAppPromptService.ConfirmClose(
            this,
            string.Format(Text.Get("AppOpenAskCloseDelete"), plan.DisplayName),
            Text.AppName);

        if (!wantsClose)
        {
            foreach (var process in blockingProcesses) process.Dispose();
            vm.Status = Text.Get("DeleteSkippedStatus");
            vm.IsSelected = false;
            DeleteFooterText.Text = string.Format(Text.Get("DeleteAppOpenStatus"), blockingName);
            return false;
        }

        vm.Status = string.Format(Text.Get("ClosingApp"), plan.DisplayName);
        DeleteStatusText.Text = vm.Status;
        var closed = await RunningAppGuard.TryForceCloseAsync(blockingProcesses, cancellationToken);
        if (!closed)
        {
            vm.Status = Text.Get("DeleteSkippedStatus");
            vm.IsSelected = false;
            DeleteFooterText.Text = string.Format(Text.Get("DeleteAppCloseFailed"), plan.DisplayName);
            return false;
        }

        return true;
    }

    private void DeleteAppOpenLocationMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DeletableAppViewModel app }) return;
        try
        {
            var target = AppPathResolver.ResolveOpenTarget(
                app.Plan.InstallLocation,
                app.Plan.DisplayIcon,
                app.Plan.UninstallString,
                app.Plan.PackageProvider,
                app.Plan.PackageId);
            AppPathResolver.OpenInExplorer(target);
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
    }

    private void DeleteAppOpenWindowsAppsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppPathResolver.OpenSystemUninstaller();
            DeleteFooterText.Text = Text.Get("SystemUninstallerOpened");
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
    }

    private void LargeFileOpenLocationMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LargeFileViewModel file }) return;
        try
        {
            AppPathResolver.OpenInExplorer(file.FullPath);
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
    }

    private void LargeFileCopyPathMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LargeFileViewModel file }) return;
        try
        {
            Clipboard.SetText(file.FullPath);
            DeleteFooterText.Text = Text.Get("DeletePathCopied");
        }
        catch (Exception exception)
        {
            LogAndShowDeleteError(Text.Get("Error"), exception);
        }
    }

    private void DeleteItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeletableAppViewModel.IsSelected) or nameof(LargeFileViewModel.IsSelected))
        {
            UpdateDeleteButtons();
        }
    }

    private void RebuildFilteredDeletableApps()
    {
        var query = DeleteAppsSearchBox?.Text?.Trim() ?? string.Empty;
        IEnumerable<DeletableAppViewModel> items = _allDeletableApps;

        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(app =>
                app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                app.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                app.Plan.PackageId.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        items = _sortAppsBySize
            ? items.OrderByDescending(app => app.EstimatedSizeBytes ?? -1L)
                .ThenBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
            : items.OrderBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase);

        FilteredDeletableApps.Clear();
        foreach (var item in items)
        {
            FilteredDeletableApps.Add(item);
        }

        UpdateDeleteEmptyHint();
    }

    private void RefreshDeleteLocalization()
    {
        if (DeleteAppsTabButton is null) return;

        DeleteAppsTabButton.Content = Text.Get("DeleteModeApps");
        DeleteFilesTabButton.Content = Text.Get("DeleteModeFiles");
        DeleteSearchPlaceholderText.Text = Text.Get("DeleteSearchPlaceholder");
        DeleteAppsSortButton.Content = Text.Get(_sortAppsBySize ? "DeleteSortSize" : "DeleteSortName");
        DeleteScopeResetMenuItem.Header = Text.Get("DeleteScopeResetMenu");
        DeleteSelectJunkButton.ToolTip = Text.Get("DeleteSelectJunkTooltip");
        RefreshDeleteScopeButton();

        if (!_isBusy && !_hasScannedDeleteApps && !_hasScannedLargeFiles)
        {
            DeleteStatusText.Text = Text.Get("DeleteReadyStatus");
            DeleteFooterText.Text = Text.Get("DeleteReadyFooter");
        }

        foreach (var app in _allDeletableApps) app.RefreshLocalization();
        foreach (var file in LargeFiles) file.RefreshLocalization();

        UpdateDeleteButtons();
        UpdateDeleteEmptyHint();
    }

    private void RefreshDeleteScopeButton()
    {
        if (string.IsNullOrWhiteSpace(_customLargeFilesFolder))
        {
            DeleteFolderScopeText.Text = Text.Get("DeleteScopeUserFolders");
            var roots = LargeFileScanner.GetDefaultUserRoots();
            DeleteFolderScopeButton.ToolTip = roots.Count > 0
                ? $"{Text.Get("DeleteScopePickTooltip")}\n{string.Join("\n", roots)}"
                : Text.Get("DeleteScopePickTooltip");
        }
        else
        {
            var leaf = Path.GetFileName(_customLargeFilesFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            DeleteFolderScopeText.Text = string.IsNullOrWhiteSpace(leaf) ? _customLargeFilesFolder : leaf;
            DeleteFolderScopeButton.ToolTip = $"{_customLargeFilesFolder}\n{Text.Get("DeleteScopePickTooltip")}";
        }
    }

    private void UpdateDeleteModeVisuals()
    {
        if (DeleteAppsTabButton is null) return;

        var isApps = _deleteSubMode == DeleteSubMode.Apps;
        DeleteAppsTabButton.Style = (Style)Resources[isApps ? "CompactToolbarActiveButton" : "CompactToolbarButton"];
        DeleteFilesTabButton.Style = (Style)Resources[isApps ? "CompactToolbarButton" : "CompactToolbarActiveButton"];

        DeleteAppsTools.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
        DeleteFilesTools.Visibility = isApps ? Visibility.Collapsed : Visibility.Visible;
        DeleteAppsList.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
        LargeFilesList.Visibility = isApps ? Visibility.Collapsed : Visibility.Visible;
        UpdateDeleteEmptyHint();
    }

    private void UpdateDeleteEmptyHint()
    {
        if (DeleteEmptyText is null) return;

        if (_isBusy)
        {
            DeleteEmptyText.Visibility = Visibility.Collapsed;
            return;
        }

        if (_deleteSubMode == DeleteSubMode.Apps)
        {
            if (FilteredDeletableApps.Count > 0)
            {
                DeleteEmptyText.Visibility = Visibility.Collapsed;
            }
            else
            {
                DeleteEmptyText.Text = _hasScannedDeleteApps && _allDeletableApps.Count > 0
                    ? Text.Get("DeleteNoFilterMatch")
                    : _hasScannedDeleteApps
                        ? Text.Get("DeleteAppsNone")
                        : Text.Get("DeleteEmptyAppsHint");
                DeleteEmptyText.Visibility = Visibility.Visible;
            }
        }
        else
        {
            if (LargeFiles.Count > 0)
            {
                DeleteEmptyText.Visibility = Visibility.Collapsed;
            }
            else
            {
                DeleteEmptyText.Text = _hasScannedLargeFiles
                    ? Text.Get("DeleteFilesNone")
                    : Text.Get("DeleteEmptyFilesHint");
                DeleteEmptyText.Visibility = Visibility.Visible;
            }
        }
    }

    private void UpdateDeleteButtons()
    {
        if (DeleteScanButton is null) return;

        var enabled = !_isBusy && !_isClosing;
        DeleteScanButton.IsEnabled = enabled;
        DeleteAppsTabButton.IsEnabled = enabled;
        DeleteFilesTabButton.IsEnabled = enabled;
        DeleteAppsSearchBox.IsEnabled = enabled;
        DeleteAppsSortButton.IsEnabled = enabled;
        DeleteFolderScopeButton.IsEnabled = enabled;
        DeleteSelectJunkButton.IsEnabled = enabled;
        DeleteAppsList.IsEnabled = enabled;
        LargeFilesList.IsEnabled = enabled;

        var junkCount = LargeFiles.Count(file => file.IsLikelyJunk);
        DeleteSelectJunkButton.Visibility = junkCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (junkCount > 0)
        {
            DeleteSelectJunkButton.Content = string.Format(Text.Get("DeleteSelectJunkButton"), junkCount);
        }

        if (_deleteSubMode == DeleteSubMode.Apps)
        {
            DeleteScanButton.Content = Text.Get("DeleteScanAppsButton");
            var selectedCount = FilteredDeletableApps.Count(app => app.IsSelected);
            DeleteExecuteButton.Content = selectedCount > 0
                ? string.Format(Text.Get("DeleteRemoveButtonCount"), selectedCount)
                : Text.Get("DeleteRemoveButton");
            DeleteExecuteButton.IsEnabled = enabled && selectedCount > 0;
        }
        else
        {
            DeleteScanButton.Content = Text.Get("DeleteScanFilesButton");
            var selectedCount = LargeFiles.Count(file => file.IsSelected);
            DeleteExecuteButton.Content = selectedCount > 0
                ? string.Format(Text.Get("DeleteFilesButtonCount"), selectedCount)
                : Text.Get("DeleteFilesButton");
            DeleteExecuteButton.IsEnabled = enabled && selectedCount > 0;
        }
    }

    private CancellationToken StartWorkForDeck(string status)
    {
        var token = StartWork(StatusText.Text);
        DeleteStatusText.Text = status;
        return token;
    }

    private void SetDeleteStatus(string status, string footer)
    {
        DeleteStatusText.Text = status;
        DeleteFooterText.Text = footer;
    }

    private void LogAndShowDeleteError(string status, Exception exception)
    {
        CrashLogger.Log(exception);
        DeleteStatusText.Text = status;
        DeleteFooterText.Text = exception.Message;
    }

    private static void SetAssistantState(SweepAssistantWindow? assistant, bool working, string target, string message)
    {
        if (assistant is null || assistant.IsClosedByUser) return;
        if (working) assistant.SetWorkingState();
        assistant.SetTarget(target);
        assistant.SetMessage(message);
    }

    private static void SetAssistantTarget(SweepAssistantWindow? assistant, string target)
    {
        if (assistant is null || assistant.IsClosedByUser) return;
        assistant.SetTarget(target);
    }

    private static void SetAssistantMessage(SweepAssistantWindow? assistant, string message)
    {
        if (assistant is null || assistant.IsClosedByUser) return;
        assistant.SetMessage(message);
    }

    private static void SetAssistantFailure(SweepAssistantWindow? assistant)
    {
        if (assistant is null || assistant.IsClosedByUser) return;
        assistant.SetFailureState();
    }
}
