using System.Collections.ObjectModel;
using System.Windows;
using ProperAppUpdater.Controls;
using ProperAppUpdater.Models;
using ProperAppUpdater.Services;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater;

public partial class PatchReviewWindow : Window
{
    public PatchReviewWindow(IReadOnlyList<PatchControlViewModel> controls)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Patch);
        var text = LocalizationService.Current;

        var needsExplorerRestart = false;
        foreach (var ctrl in controls)
        {
            if (ctrl.Spec.RequiresExplorerRestart) needsExplorerRestart = true;
            ReviewItems.Add(new PatchReviewRow(
                ctrl.Title,
                BuildControlTechnicalDetail(ctrl.Detected),
                ctrl.BadgeText,
                ctrl.CautionText));
        }

        Title = text.Get("PatchReviewControlsTitle");
        TitleText.Text = Title;
        IntroText.Text = string.Format(text.Get("PatchReviewControlsIntro"), controls.Count);
        BackupHintText.Text = text.Get("PatchReviewBackupHint");
        RestartExplorerCheckBox.Content = text.Get("PatchReviewRestartExplorer");
        RestartExplorerCheckBox.Visibility = needsExplorerRestart ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Content = text.Get("DeleteReviewCancel");
        ConfirmButton.Content = string.Format(text.Get("PatchReviewConfirmControls"), controls.Count);
        DataContext = this;
    }

    public PatchReviewWindow(IReadOnlyList<PatchAppViewModel> apps)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Patch);
        var text = LocalizationService.Current;

        var hasAppx = apps.Any(a => a.Spec.Kind is PatchAppKind.Appx or PatchAppKind.EdgeBrowser);
        foreach (var app in apps)
        {
            var detail = app.Spec.Kind switch
            {
                PatchAppKind.EdgeBrowser => string.IsNullOrWhiteSpace(app.Detected.UninstallerPath)
                    ? $"{app.PackageDetail}\n+ EdgeUpdate browser-only block (WebView2 kept)"
                    : $"{app.Detected.UninstallerPath}\n+ EdgeUpdate browser-only block (WebView2 kept)",
                PatchAppKind.OneDrive => !string.IsNullOrWhiteSpace(app.Detected.UninstallerPath)
                    ? app.Detected.UninstallerPath
                    : app.PackageDetail,
                _ => app.PackageDetail
            };

            ReviewItems.Add(new PatchReviewRow(
                app.DisplayName,
                detail,
                app.BadgeText,
                app.CautionText));
        }

        Title = text.Get("PatchReviewAppsTitle");
        TitleText.Text = Title;
        IntroText.Text = string.Format(text.Get("PatchReviewAppsIntro"), apps.Count);
        BackupHintText.Text = text.Get("PatchReviewAppsBackupHint");
        DeprovisionCheckBox.Content = text.Get("PatchReviewDeprovisionCheck");
        DeprovisionCheckBox.Visibility = hasAppx ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Content = text.Get("DeleteReviewCancel");
        ConfirmButton.Content = string.Format(text.Get("PatchReviewConfirmApps"), apps.Count);
        DataContext = this;
    }

    public PatchReviewWindow(IReadOnlyList<PatchRecord> recordsToRevert)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Patch);
        var text = LocalizationService.Current;

        var needsExplorerRestart = false;
        foreach (var record in recordsToRevert)
        {
            var spec = WindowsPatchCatalog.Controls.FirstOrDefault(c => c.Id.Equals(record.ItemId, StringComparison.OrdinalIgnoreCase));
            if (spec?.RequiresExplorerRestart == true) needsExplorerRestart = true;

            var detailParts = new List<string>(3);
            if (record.RegistrySnapshots.Count > 0)
                detailParts.Add(string.Format(text.Get("PatchScopeReg"), record.RegistrySnapshots.Count));
            if (record.ServiceSnapshots.Any(s => s.ExistedBefore))
                detailParts.Add(string.Format(text.Get("PatchScopeSvc"), record.ServiceSnapshots.Count(s => s.ExistedBefore)));
            if (record.TaskSnapshots.Any(t => t.ExistedBefore && t.WasEnabledBefore))
                detailParts.Add(string.Format(text.Get("PatchScopeTask"), record.TaskSnapshots.Count(t => t.ExistedBefore && t.WasEnabledBefore)));

            ReviewItems.Add(new PatchReviewRow(
                spec is not null ? text.Get(spec.TitleKey) : record.TargetName,
                string.Join(" · ", detailParts),
                text.Get("PatchRevertBadge"),
                string.Empty));
        }

        Title = text.Get("PatchReviewRevertTitle");
        TitleText.Text = Title;
        IntroText.Text = string.Format(text.Get("PatchReviewRevertIntro"), recordsToRevert.Count);
        BackupHintText.Text = text.Get("PatchReviewRevertHint");
        RestartExplorerCheckBox.Content = text.Get("PatchReviewRestartExplorer");
        RestartExplorerCheckBox.Visibility = needsExplorerRestart ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Content = text.Get("DeleteReviewCancel");
        ConfirmButton.Content = string.Format(text.Get("PatchReviewConfirmRevert"), recordsToRevert.Count);
        DataContext = this;
    }

    public PatchReviewWindow(DetectedPatchControl detected)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Patch);
        var text = LocalizationService.Current;

        var openLabel = text.Get("PatchStatusActive");
        var lockedLabel = text.Get("PatchStatusLockedOff");
        foreach (var check in detected.Checks.OrderBy(c => c.IsLocked ? 1 : 0))
        {
            ReviewItems.Add(new PatchReviewRow(
                $"[{check.Kind}] {check.Target}",
                string.Format(text.Get("PatchInspectCurrentValue"), check.CurrentValue),
                check.IsLocked ? lockedLabel : openLabel,
                string.Empty));
        }

        Title = text.Get(detected.Spec.TitleKey);
        TitleText.Text = Title;
        IntroText.Text = $"{text.Get(detected.Spec.SummaryKey)} ({detected.MatchedChecks}/{detected.TotalChecks})";
        OptionsPanel.Visibility = Visibility.Collapsed;
        ConfirmButton.Visibility = Visibility.Collapsed;
        CancelButton.Content = text.Get("Close");
        DataContext = this;
    }

    public ObservableCollection<PatchReviewRow> ReviewItems { get; } = new();

    public bool DeprovisionRequested => DeprovisionCheckBox.Visibility == Visibility.Visible && DeprovisionCheckBox.IsChecked == true;

    public bool RestartExplorerRequested => RestartExplorerCheckBox.Visibility == Visibility.Visible && RestartExplorerCheckBox.IsChecked == true;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        CancelButton.Focus();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private static string BuildControlTechnicalDetail(DetectedPatchControl detected)
    {
        var lines = new List<string>();
        var openChecks = detected.Checks.Where(c => !c.IsLocked).ToList();
        var lockedCount = detected.Checks.Count - openChecks.Count;

        foreach (var check in openChecks.Take(5))
        {
            lines.Add($"• [{check.Kind}] {check.Target} ({check.CurrentValue})");
        }

        if (openChecks.Count > 5)
        {
            lines.Add($"... (+{openChecks.Count - 5} more open checks)");
        }

        if (lockedCount > 0)
        {
            lines.Add($"✓ {lockedCount}/{detected.Checks.Count} already locked");
        }

        if (lines.Count == 0)
        {
            foreach (var rule in detected.Spec.RegistryRules.Take(4))
            {
                lines.Add(rule.FullDisplayPath);
            }
        }

        return string.Join("\n", lines);
    }

    public sealed record PatchReviewRow(
        string PrimaryTitle,
        string TechnicalDetail,
        string Badge,
        string CautionNote)
    {
        public Visibility CautionVisibility => string.IsNullOrWhiteSpace(CautionNote)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}
