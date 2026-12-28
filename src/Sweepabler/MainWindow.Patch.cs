using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ProperAppUpdater.Models;
using ProperAppUpdater.Services;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater;

public partial class MainWindow
{
    private enum PatchSubMode
    {
        Controls,
        Apps
    }

    private enum PatchControlsFilter
    {
        All,
        Unpatched,
        Patched
    }

    private readonly WindowsPatchScanner _patchScanner = new();
    private readonly PatchHistoryService _patchHistoryService = new();
    private readonly WindowsPatchExecutor _patchExecutor = new();

    private readonly List<PatchControlViewModel> _allPatchControls = new();
    private readonly List<PatchAppViewModel> _allPatchApps = new();
    private PatchSubMode _patchSubMode = PatchSubMode.Controls;
    private PatchControlsFilter _patchControlsFilter = PatchControlsFilter.All;
    private bool _hasScannedPatchControls;
    private bool _hasScannedPatchApps;
    private bool _hasUndoablePatchSession;

    public ObservableCollection<PatchControlViewModel> FilteredPatchControls { get; } = new();
    public ObservableCollection<PatchAppViewModel> FilteredPatchApps { get; } = new();

    private void PatchControlsTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing || _patchSubMode == PatchSubMode.Controls) return;
        _patchSubMode = PatchSubMode.Controls;
        RefreshPatchLocalization();
        UpdatePatchModeVisuals();
        UpdatePatchButtons();
    }

    private void PatchAppsTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing || _patchSubMode == PatchSubMode.Apps) return;
        _patchSubMode = PatchSubMode.Apps;
        RefreshPatchLocalization();
        UpdatePatchModeVisuals();
        UpdatePatchButtons();
    }

    private void PatchControlsFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        _patchControlsFilter = (PatchControlsFilter)(((int)_patchControlsFilter + 1) % 3);
        RefreshPatchFilterButton();
        RebuildFilteredPatchControls();
        UpdatePatchButtons();
    }

    private void PatchAppsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PatchSearchPlaceholderText.Visibility = string.IsNullOrEmpty(PatchAppsSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RebuildFilteredPatchApps();
        UpdatePatchButtons();
    }

    private void PatchItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        UpdatePatchButtons();
    }

    private async void PatchScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (_patchSubMode == PatchSubMode.Controls)
        {
            await ScanPatchControlsAsync();
        }
        else
        {
            await ScanPatchAppsAsync();
        }
    }

    private async void PatchExecuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (_patchSubMode == PatchSubMode.Controls)
        {
            await ApplySelectedPatchControlsAsync();
        }
        else
        {
            await RemoveSelectedPatchAppsAsync();
        }
    }

    private void PatchSelectDriftedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        foreach (var ctrl in FilteredPatchControls)
        {
            if (ctrl.IsDrifted && ctrl.CanSelect)
            {
                ctrl.IsSelected = true;
            }
        }

        UpdatePatchButtons();
    }

    private void PatchControlInspectMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (sender is not FrameworkElement { DataContext: PatchControlViewModel vm }) return;
        var window = new PatchReviewWindow(vm.Detected) { Owner = this };
        window.ShowDialog();
    }

    private async Task RefreshPatchUndoAvailabilityAsync()
    {
        try
        {
            var session = await _patchHistoryService.FindLatestReversibleSessionAsync(_appCts.Token);
            if (_isClosing) return;
            var hasUndo = session.Count > 0;
            if (_hasUndoablePatchSession != hasUndo)
            {
                _hasUndoablePatchSession = hasUndo;
                UpdatePatchButtons();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private async void PatchUndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;

        IReadOnlyList<PatchRecord> sessionRecords;
        try
        {
            sessionRecords = await _patchHistoryService.FindLatestReversibleSessionAsync(_appCts.Token);
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("Error"), exception);
            return;
        }

        if (sessionRecords.Count == 0)
        {
            _hasUndoablePatchSession = false;
            UpdatePatchButtons();
            return;
        }

        await RevertPatchRecordsAsync(sessionRecords);
    }

    private async void PatchControlRevertMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isClosing) return;
        if (sender is not FrameworkElement { DataContext: PatchControlViewModel vm }) return;

        try
        {
            var record = await _patchHistoryService.FindLatestReversibleForItemAsync(vm.Id, _appCts.Token);
            if (record is null)
            {
                SetPatchStatus(Text.Get("PatchRevertUnavailable"), Text.Get("PatchRevertUnavailable"));
                return;
            }

            await RevertPatchRecordsAsync(new[] { record });
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("Error"), exception);
        }
    }

    private void PatchAppCopyIdMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PatchAppViewModel app }) return;
        try
        {
            Clipboard.SetText(app.PackageDetail);
            PatchFooterText.Text = Text.Get("PatchIdCopied");
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("Error"), exception);
        }
    }

    private async Task ScanPatchControlsAsync()
    {
        var cancellationToken = StartWorkForPatch(Text.Get("PatchScanningControls"));
        PatchFooterText.Text = Text.Get("PatchScanningControlsFooter");
        UpdatePatchEmptyHint();

        try
        {
            var detectedTask = _patchScanner.ScanControlsAsync(cancellationToken);
            var historyTask = _patchHistoryService.LoadAsync(cancellationToken);
            await Task.WhenAll(detectedTask, historyTask);

            var detected = await detectedTask;
            var history = await historyTask;
            var reversibleIds = history
                .Where(r => r.Reversible && !r.Reverted && r.Action.Equals("Apply", StringComparison.OrdinalIgnoreCase))
                .Select(r => r.ItemId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var existing in _allPatchControls)
            {
                existing.PropertyChanged -= PatchItem_PropertyChanged;
            }

            _allPatchControls.Clear();
            foreach (var item in detected)
            {
                var vm = new PatchControlViewModel(item, reversibleIds.Contains(item.Spec.Id));
                vm.PropertyChanged += PatchItem_PropertyChanged;
                _allPatchControls.Add(vm);
            }

            _hasUndoablePatchSession = reversibleIds.Count > 0;
            _hasScannedPatchControls = true;
            RebuildFilteredPatchControls();

            var drifted = detected.Count(d => d.Status == PatchControlStatus.Drifted);
            var active = detected.Count(d => d.Status == PatchControlStatus.Active);
            var locked = detected.Count(d => d.Status == PatchControlStatus.LockedOff);

            var status = drifted > 0
                ? string.Format(Text.Get("PatchControlsFoundDrifted"), active + drifted, drifted)
                : active > 0
                    ? string.Format(Text.Get("PatchControlsFound"), active, locked)
                    : Text.Get("PatchControlsAllLocked");
            SetPatchStatus(status, string.Format(Text.Get("PatchControlsFooterSummary"), locked, active, drifted));
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("CheckCrashed"), exception);
        }
        finally
        {
            EndWork();
            UpdatePatchEmptyHint();
        }
    }

    private async Task ScanPatchAppsAsync()
    {
        var cancellationToken = StartWorkForPatch(Text.Get("PatchScanningApps"));
        PatchFooterText.Text = Text.Get("PatchScanningAppsFooter");
        UpdatePatchEmptyHint();

        try
        {
            var detected = await _patchScanner.ScanAppsAsync(cancellationToken);

            foreach (var existing in _allPatchApps)
            {
                existing.PropertyChanged -= PatchItem_PropertyChanged;
            }

            _allPatchApps.Clear();
            foreach (var item in detected)
            {
                var vm = new PatchAppViewModel(item);
                vm.PropertyChanged += PatchItem_PropertyChanged;
                _allPatchApps.Add(vm);
            }

            _hasScannedPatchApps = true;
            RebuildFilteredPatchApps();

            var installedCount = detected.Count(d => d.Status is PatchAppStatus.Installed or PatchAppStatus.ProvisionedOnly);
            var lockedCount = detected.Count(d => d.Status == PatchAppStatus.SystemLocked);
            var status = installedCount == 0
                ? Text.Get("PatchAppsNone")
                : string.Format(Text.Get("PatchAppsFound"), installedCount);
            var footer = lockedCount > 0
                ? string.Format(Text.Get("PatchAppsFooterWithLocked"), installedCount, lockedCount, detected.Count - installedCount - lockedCount)
                : string.Format(Text.Get("PatchAppsFooterSummary"), installedCount, detected.Count - installedCount);
            SetPatchStatus(status, footer);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("CheckCrashed"), exception);
        }
        finally
        {
            EndWork();
            UpdatePatchEmptyHint();
        }
    }

    private async Task ApplySelectedPatchControlsAsync()
    {
        var selected = FilteredPatchControls
            .Where(ctrl => ctrl.IsSelected && ctrl.CanSelect)
            .ToList();

        if (selected.Count == 0) return;

        var review = new PatchReviewWindow(selected) { Owner = this };
        if (review.ShowDialog() != true) return;

        var restartExplorer = review.RestartExplorerRequested;
        var sessionId = Guid.NewGuid().ToString("N");
        var cancellationToken = StartWorkForPatch(Text.Get("PatchApplyingStatus"));
        SweepAssistantWindow? assistant = null;

        try
        {
            assistant = AcquireWorkAssistant(AssistantSceneMode.FightWindow);

            var appliedCount = 0;
            var failedCount = 0;

            foreach (var ctrl in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SetAssistantState(assistant, working: true, target: ctrl.Title, message: ctrl.Title);

                var progress = new Progress<string>(message =>
                {
                    if (_isClosing) return;
                    ctrl.Status = message;
                    PatchStatusText.Text = $"{ctrl.Title}: {message}";
                    SetAssistantMessage(assistant, PatchStatusText.Text);
                });

                var outcome = await _patchExecutor.ApplyControlAsync(ctrl.Spec, sessionId, progress, cancellationToken);
                var refreshed = await _patchScanner.ScanSingleControlAsync(ctrl.Spec, cancellationToken);
                var hasHistory = await _patchHistoryService.FindLatestReversibleForItemAsync(ctrl.Id, cancellationToken) is not null;
                ctrl.UpdateDetection(refreshed, hasHistory);

                if (outcome.Succeeded)
                {
                    appliedCount++;
                    PatchFooterText.Text = $"{ctrl.Title}: {Text.Get("PatchStatusLockedOff")}";
                }
                else
                {
                    failedCount++;
                    PatchFooterText.Text = string.IsNullOrWhiteSpace(outcome.ErrorMessage)
                        ? outcome.Record.Outcome
                        : outcome.ErrorMessage;
                }
            }

            if (appliedCount > 0 && restartExplorer)
            {
                await Task.Run(WindowsPatchExecutor.RestartExplorerSafe, cancellationToken);
            }

            _hasUndoablePatchSession = (await _patchHistoryService.FindLatestReversibleSessionAsync(cancellationToken)).Count > 0;
            RebuildFilteredPatchControls();

            var hasIssues = failedCount > 0;
            PatchStatusText.Text = hasIssues
                ? Text.Get("DoneWithIssues")
                : string.Format(Text.Get("PatchControlsAppliedDone"), appliedCount);
            PatchFooterText.Text = string.Format(Text.Get("PatchControlsSummary"), appliedCount, failedCount);

            if (hasIssues) SetAssistantFailure(assistant);
            SetAssistantTarget(assistant, Text.Get(hasIssues ? "AssistantDoneWithIssues" : "AssistantDone"));
            SetAssistantMessage(assistant, PatchFooterText.Text);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("Error"), exception);
        }
        finally
        {
            ReleaseWorkAssistant(assistant);
            EndWork();
            UpdatePatchEmptyHint();
        }
    }

    private async Task RemoveSelectedPatchAppsAsync()
    {
        var selected = FilteredPatchApps
            .Where(app => app.IsSelected && app.CanSelect)
            .ToList();

        if (selected.Count == 0) return;

        var review = new PatchReviewWindow(selected) { Owner = this };
        if (review.ShowDialog() != true) return;

        var deprovision = review.DeprovisionRequested;
        var sessionId = Guid.NewGuid().ToString("N");
        var cancellationToken = StartWorkForPatch(Text.Get("DeleteRemovingStatus"));
        SweepAssistantWindow? assistant = null;

        try
        {
            assistant = AcquireWorkAssistant(AssistantSceneMode.FightWindow);

            var removedCount = 0;
            var failedCount = 0;
            var skippedCount = 0;

            foreach (var app in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SetAssistantState(assistant, working: true, target: app.DisplayName, message: app.DisplayName);

                if (!await TryCloseBlockingPatchAppAsync(app, cancellationToken))
                {
                    skippedCount++;
                    continue;
                }

                var progress = new Progress<string>(message =>
                {
                    if (_isClosing) return;
                    app.Status = message;
                    PatchStatusText.Text = $"{app.DisplayName}: {message}";
                    SetAssistantMessage(assistant, PatchStatusText.Text);
                });

                var outcome = await _patchExecutor.RemoveAppAsync(app.Detected, deprovision, sessionId, progress, cancellationToken);
                var refreshed = await _patchScanner.ScanSingleAppAsync(app.Spec, cancellationToken);
                app.UpdateDetection(refreshed);

                if (outcome.Succeeded)
                {
                    removedCount++;
                    PatchFooterText.Text = $"{app.DisplayName}: {Text.Get("PatchAppRemoved")}";
                }
                else
                {
                    failedCount++;
                    PatchFooterText.Text = string.IsNullOrWhiteSpace(outcome.ErrorMessage)
                        ? outcome.Record.Outcome
                        : outcome.ErrorMessage;
                }
            }

            RebuildFilteredPatchApps();
            var hasIssues = failedCount > 0 || skippedCount > 0;
            PatchStatusText.Text = hasIssues
                ? Text.Get("DoneWithIssues")
                : string.Format(Text.Get("DeleteAppsDone"), removedCount);
            PatchFooterText.Text = string.Format(Text.Get("DeleteAppsSummary"), removedCount, failedCount, skippedCount);

            if (failedCount > 0) SetAssistantFailure(assistant);
            SetAssistantTarget(assistant, Text.Get(hasIssues ? "AssistantDoneWithIssues" : "AssistantDone"));
            SetAssistantMessage(assistant, PatchFooterText.Text);
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("Error"), exception);
        }
        finally
        {
            ReleaseWorkAssistant(assistant);
            EndWork();
            UpdatePatchEmptyHint();
        }
    }

    private async Task RevertPatchRecordsAsync(IReadOnlyList<PatchRecord> records)
    {
        var review = new PatchReviewWindow(records) { Owner = this };
        if (review.ShowDialog() != true) return;

        var restartExplorer = review.RestartExplorerRequested;
        var cancellationToken = StartWorkForPatch(Text.Get("PatchRevertingStatus"));
        SweepAssistantWindow? assistant = null;

        try
        {
            assistant = AcquireWorkAssistant(AssistantSceneMode.FightWindow, Text.Get("PatchRevertingStatus"));
            var revertedCount = 0;
            var failedCount = 0;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SetAssistantState(assistant, working: true, target: record.TargetName, message: record.TargetName);
                var progress = new Progress<string>(message =>
                {
                    if (_isClosing) return;
                    PatchFooterText.Text = $"{record.TargetName}: {message}";
                    SetAssistantMessage(assistant, PatchFooterText.Text);
                });

                var outcome = await _patchExecutor.RevertRecordAsync(record, progress, cancellationToken);
                if (outcome.Succeeded) revertedCount++;
                else failedCount++;

                var vm = _allPatchControls.FirstOrDefault(c => c.Id.Equals(record.ItemId, StringComparison.OrdinalIgnoreCase));
                if (vm is not null)
                {
                    var refreshed = await _patchScanner.ScanSingleControlAsync(vm.Spec, cancellationToken);
                    var hasMore = await _patchHistoryService.FindLatestReversibleForItemAsync(vm.Id, cancellationToken) is not null;
                    vm.UpdateDetection(refreshed, hasMore);
                }
            }

            if (revertedCount > 0 && restartExplorer)
            {
                await Task.Run(WindowsPatchExecutor.RestartExplorerSafe, cancellationToken);
            }

            _hasUndoablePatchSession = (await _patchHistoryService.FindLatestReversibleSessionAsync(cancellationToken)).Count > 0;
            RebuildFilteredPatchControls();

            SetPatchStatus(
                failedCount > 0 ? Text.Get("DoneWithIssues") : string.Format(Text.Get("PatchRevertDone"), revertedCount),
                string.Format(Text.Get("PatchControlsSummary"), revertedCount, failedCount));
        }
        catch (OperationCanceledException) when (_isClosing)
        {
        }
        catch (Exception exception)
        {
            LogAndShowPatchError(Text.Get("Error"), exception);
        }
        finally
        {
            ReleaseWorkAssistant(assistant);
            EndWork();
            UpdatePatchEmptyHint();
        }
    }

    private async Task<bool> TryCloseBlockingPatchAppAsync(PatchAppViewModel app, CancellationToken cancellationToken)
    {
        var processNames = app.Spec.Kind switch
        {
            PatchAppKind.EdgeBrowser => new[] { "msedge" },
            PatchAppKind.OneDrive => new[] { "OneDrive" },
            _ => Array.Empty<string>()
        };

        if (processNames.Length == 0) return true;

        var running = new List<Process>();
        foreach (var procName in processNames)
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                if (proc.Id != Environment.ProcessId && !FileLockInspector.IsCriticalOrSelfProcess(proc.Id, proc.ProcessName))
                {
                    running.Add(proc);
                }
                else
                {
                    proc.Dispose();
                }
            }
        }

        if (running.Count == 0) return true;

        var wantsClose = RunningAppPromptService.ConfirmClose(
            this,
            string.Format(Text.Get("AppOpenAskCloseDelete"), app.DisplayName),
            Text.AppName);

        if (!wantsClose)
        {
            foreach (var proc in running) proc.Dispose();
            app.Status = Text.Get("DeleteSkippedStatus");
            app.IsSelected = false;
            PatchFooterText.Text = string.Format(Text.Get("DeleteAppOpenStatus"), processNames[0]);
            return false;
        }

        app.Status = string.Format(Text.Get("ClosingApp"), app.DisplayName);
        PatchStatusText.Text = app.Status;
        var closed = await RunningAppGuard.TryForceCloseAsync(running, cancellationToken);
        if (!closed)
        {
            app.Status = Text.Get("DeleteSkippedStatus");
            app.IsSelected = false;
            PatchFooterText.Text = string.Format(Text.Get("DeleteAppCloseFailed"), app.DisplayName);
            return false;
        }

        return true;
    }

    private void PatchItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PatchControlViewModel.IsSelected) or nameof(PatchAppViewModel.IsSelected))
        {
            UpdatePatchButtons();
        }
    }

    private void RebuildFilteredPatchControls()
    {
        IEnumerable<PatchControlViewModel> items = _allPatchControls;
        items = _patchControlsFilter switch
        {
            PatchControlsFilter.Unpatched => items.Where(c => c.LiveStatus is PatchControlStatus.Active or PatchControlStatus.Drifted),
            PatchControlsFilter.Patched => items.Where(c => c.LiveStatus == PatchControlStatus.LockedOff),
            _ => items
        };

        // Surface drifted items first so Windows Update rollbacks are immediately obvious.
        items = items.OrderBy(c => c.LiveStatus switch
        {
            PatchControlStatus.Drifted => 0,
            PatchControlStatus.Active => 1,
            PatchControlStatus.LockedOff => 2,
            _ => 3
        });

        FilteredPatchControls.Clear();
        foreach (var item in items)
        {
            FilteredPatchControls.Add(item);
        }

        UpdatePatchEmptyHint();
    }

    private void RebuildFilteredPatchApps()
    {
        var query = PatchAppsSearchBox?.Text?.Trim() ?? string.Empty;
        IEnumerable<PatchAppViewModel> items = _allPatchApps;

        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(a =>
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.PackageDetail.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        items = items
            .OrderBy(a => a.LiveStatus switch
            {
                PatchAppStatus.Installed => 0,
                PatchAppStatus.ProvisionedOnly => 1,
                PatchAppStatus.SystemLocked => 2,
                _ => 3
            })
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase);

        FilteredPatchApps.Clear();
        foreach (var item in items)
        {
            FilteredPatchApps.Add(item);
        }

        UpdatePatchEmptyHint();
    }

    private void RefreshPatchLocalization()
    {
        if (PatchControlsTabButton is null) return;

        PatchControlsTabButton.Content = Text.Get("PatchModeControls");
        PatchAppsTabButton.Content = Text.Get("PatchModeApps");
        PatchSearchPlaceholderText.Text = Text.Get("DeleteSearchPlaceholder");
        PatchUndoButton.Content = Text.Get("PatchUndoButton");
        PatchUndoButton.ToolTip = Text.Get("PatchUndoTooltip");
        PatchSelectDriftedButton.ToolTip = Text.Get("PatchSelectDriftedTooltip");
        RefreshPatchFilterButton();

        if (!_isBusy && !_hasScannedPatchControls && !_hasScannedPatchApps)
        {
            PatchStatusText.Text = Text.Get("PatchReadyStatus");
            PatchFooterText.Text = Text.Get("PatchReadyFooter");
        }

        foreach (var ctrl in _allPatchControls) ctrl.RefreshLocalization();
        foreach (var app in _allPatchApps) app.RefreshLocalization();

        UpdatePatchButtons();
        UpdatePatchEmptyHint();
    }

    private void RefreshPatchFilterButton()
    {
        if (PatchControlsFilterButton is null) return;
        PatchControlsFilterButton.Content = _patchControlsFilter switch
        {
            PatchControlsFilter.Unpatched => Text.Get("PatchFilterUnpatched"),
            PatchControlsFilter.Patched => Text.Get("PatchFilterPatched"),
            _ => Text.Get("PatchFilterAll")
        };
    }

    private void UpdatePatchModeVisuals()
    {
        if (PatchControlsTabButton is null) return;

        var isControls = _patchSubMode == PatchSubMode.Controls;
        PatchControlsTabButton.Style = (Style)Resources[isControls ? "CompactToolbarActiveButton" : "CompactToolbarButton"];
        PatchAppsTabButton.Style = (Style)Resources[isControls ? "CompactToolbarButton" : "CompactToolbarActiveButton"];

        PatchControlsTools.Visibility = isControls ? Visibility.Visible : Visibility.Collapsed;
        PatchAppsTools.Visibility = isControls ? Visibility.Collapsed : Visibility.Visible;
        PatchControlsList.Visibility = isControls ? Visibility.Visible : Visibility.Collapsed;
        PatchAppsList.Visibility = isControls ? Visibility.Collapsed : Visibility.Visible;
        UpdatePatchEmptyHint();
    }

    private void UpdatePatchEmptyHint()
    {
        if (PatchEmptyText is null) return;

        if (_isBusy)
        {
            PatchEmptyText.Visibility = Visibility.Collapsed;
            return;
        }

        if (_patchSubMode == PatchSubMode.Controls)
        {
            if (FilteredPatchControls.Count > 0)
            {
                PatchEmptyText.Visibility = Visibility.Collapsed;
            }
            else
            {
                PatchEmptyText.Text = _hasScannedPatchControls
                    ? Text.Get("PatchNoFilterMatch")
                    : Text.Get("PatchEmptyControlsHint");
                PatchEmptyText.Visibility = Visibility.Visible;
            }
        }
        else
        {
            if (FilteredPatchApps.Count > 0)
            {
                PatchEmptyText.Visibility = Visibility.Collapsed;
            }
            else
            {
                PatchEmptyText.Text = _hasScannedPatchApps
                    ? Text.Get("DeleteNoFilterMatch")
                    : Text.Get("PatchEmptyAppsHint");
                PatchEmptyText.Visibility = Visibility.Visible;
            }
        }
    }

    private void UpdatePatchButtons()
    {
        if (PatchScanButton is null) return;

        var enabled = !_isBusy && !_isClosing;
        PatchScanButton.IsEnabled = enabled;
        PatchControlsTabButton.IsEnabled = enabled;
        PatchAppsTabButton.IsEnabled = enabled;
        PatchControlsFilterButton.IsEnabled = enabled;
        PatchSelectDriftedButton.IsEnabled = enabled;
        PatchUndoButton.IsEnabled = enabled;
        PatchUndoButton.Visibility = _hasUndoablePatchSession ? Visibility.Visible : Visibility.Collapsed;
        var driftedCount = FilteredPatchControls.Count(c => c.IsDrifted);
        PatchSelectDriftedButton.Visibility = driftedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (driftedCount > 0)
        {
            PatchSelectDriftedButton.Content = string.Format(Text.Get("PatchSelectDriftedButton"), driftedCount);
        }
        PatchAppsSearchBox.IsEnabled = enabled;
        PatchControlsList.IsEnabled = enabled;
        PatchAppsList.IsEnabled = enabled;

        PatchScanButton.Content = Text.Get("DeckPatchFind");

        if (_patchSubMode == PatchSubMode.Controls)
        {
            var selectedCount = FilteredPatchControls.Count(c => c.IsSelected && c.CanSelect);
            PatchExecuteButton.Content = selectedCount > 0
                ? string.Format(Text.Get("PatchApplyButtonCount"), selectedCount)
                : Text.Get("DeckPatchAction");
            PatchExecuteButton.IsEnabled = enabled && selectedCount > 0;
        }
        else
        {
            var selectedCount = FilteredPatchApps.Count(a => a.IsSelected && a.CanSelect);
            PatchExecuteButton.Content = selectedCount > 0
                ? string.Format(Text.Get("DeleteRemoveButtonCount"), selectedCount)
                : Text.Get("DeleteRemoveButton");
            PatchExecuteButton.IsEnabled = enabled && selectedCount > 0;
        }
    }

    private CancellationToken StartWorkForPatch(string status)
    {
        var token = StartWork(StatusText.Text);
        PatchStatusText.Text = status;
        return token;
    }

    private void SetPatchStatus(string status, string footer)
    {
        PatchStatusText.Text = status;
        PatchFooterText.Text = footer;
    }

    private void LogAndShowPatchError(string status, Exception exception)
    {
        CrashLogger.Log(exception);
        PatchStatusText.Text = status;
        PatchFooterText.Text = exception.Message;
    }
}
