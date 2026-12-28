using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using ProperAppUpdater.Controls;
using ProperAppUpdater.Services;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater;

public partial class DeleteReviewWindow : Window
{
    private readonly bool _isFileReview;
    private readonly bool _isForceCleanReview;
    private readonly int _itemCount;

    public DeleteReviewWindow(IReadOnlyList<DeletableAppViewModel> apps)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Delete);
        _isFileReview = false;
        _itemCount = apps.Count;

        var text = LocalizationService.Current;
        var cautionText = text.Get("DeleteRuntimeCaution");
        var brokenText = text.Get("DeleteForceCleanBrokenNote");
        foreach (var app in apps)
        {
            var detailParts = new[] { app.SubtitleLine, app.SourceLine, app.Plan.InstallLocation }
                .Where(part => !string.IsNullOrWhiteSpace(part));
            var notes = new List<string>(2);
            if (app.Plan.Method == AppRemovalMethod.ForceCleanOnly) notes.Add(brokenText);
            if (app.IsRuntimeOrDriverCaution) notes.Add(cautionText);
            ReviewItems.Add(new DeleteReviewRow(
                app.DisplayName,
                string.Join(" · ", detailParts),
                !string.IsNullOrWhiteSpace(app.SizeDisplay) ? app.SizeDisplay : app.MethodLabel,
                app.IconSource,
                string.Join("\n", notes)));
        }

        Title = text.Get("DeleteReviewAppsTitle");
        TitleText.Text = text.Get("DeleteReviewAppsTitle");
        IntroText.Text = string.Format(text.Get("DeleteReviewAppsIntro"), apps.Count);
        CancelButton.Content = text.Get("DeleteReviewCancel");
        ConfirmButton.Content = string.Format(text.Get("DeleteReviewConfirmApps"), apps.Count);
        FileModePanel.Visibility = Visibility.Collapsed;
        DataContext = this;
    }

    public DeleteReviewWindow(IReadOnlyList<LargeFileViewModel> files)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Delete);
        _isFileReview = true;
        _itemCount = files.Count;

        var text = LocalizationService.Current;
        long totalBytes = 0;
        foreach (var file in files)
        {
            totalBytes += file.SizeBytes;
            ReviewItems.Add(new DeleteReviewRow(
                file.FileName,
                $"{file.FullPath}  ({file.ModifiedDisplay})",
                file.SizeDisplay,
                file.IconSource,
                string.Empty));
        }

        Title = text.Get("DeleteReviewFilesTitle");
        TitleText.Text = text.Get("DeleteReviewFilesTitle");
        IntroText.Text = string.Format(
            text.Get("DeleteReviewFilesIntro"),
            files.Count,
            LargeFileScanner.FormatBytes(totalBytes));
        CancelButton.Content = text.Get("DeleteReviewCancel");
        PermanentDeleteCheckBox.Content = text.Get("DeleteReviewPermanentCheck");
        FileModePanel.Visibility = Visibility.Visible;
        RefreshFileModeLabels();
        DataContext = this;
    }

    public DeleteReviewWindow(ForceCleanPlan plan)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Delete);
        _isFileReview = !string.IsNullOrWhiteSpace(plan.DedicatedInstallFolder);
        _isForceCleanReview = true;

        var text = LocalizationService.Current;
        var icon = AppIconService.ResolveAppIconSource(plan.App.DisplayIcon, plan.App.UninstallString);

        if (!string.IsNullOrWhiteSpace(plan.DedicatedInstallFolder))
        {
            ReviewItems.Add(new DeleteReviewRow(
                Path.GetFileName(plan.DedicatedInstallFolder),
                plan.DedicatedInstallFolder,
                LargeFileScanner.FormatBytes(plan.InstallFolderSizeBytes),
                icon,
                plan.App.IsRuntimeOrDriverCaution ? text.Get("DeleteRuntimeCaution") : string.Empty));
        }
        else if (plan.InstallFolderSkippedBecauseShared)
        {
            ReviewItems.Add(new DeleteReviewRow(
                plan.App.DisplayName,
                plan.App.InstallLocation,
                text.Get("DeleteSkippedStatus"),
                icon,
                text.Get("DeleteForceCleanSharedSkip")));
        }

        if (plan.UninstallRegistryKey is not null)
        {
            ReviewItems.Add(new DeleteReviewRow(
                text.Get("LeftoversKindRegistry"),
                plan.UninstallRegistryKey.FullDisplayPath,
                ".reg",
                icon,
                text.Get("LeftoverReasonRegistryUninstall")));
        }

        _itemCount = ReviewItems.Count;
        Title = text.Get("DeleteForceCleanTitle");
        TitleText.Text = text.Get("DeleteForceCleanTitle");
        IntroText.Text = string.Format(text.Get("DeleteForceCleanIntro"), plan.App.DisplayName);
        CancelButton.Content = text.Get("DeleteReviewCancel");
        PermanentDeleteCheckBox.Content = text.Get("LeftoversPermanentCheck");
        FileModePanel.Visibility = _isFileReview ? Visibility.Visible : Visibility.Collapsed;
        if (_isFileReview)
        {
            RefreshFileModeLabels();
        }
        else
        {
            ConfirmButton.Content = text.Get("DeleteForceCleanConfirm");
        }

        DataContext = this;
    }

    public ObservableCollection<DeleteReviewRow> ReviewItems { get; } = new();

    public bool PermanentDeleteRequested => _isFileReview && PermanentDeleteCheckBox.IsChecked == true;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // Keep Cancel focused by default so accidental Enter/Space cannot start deletion.
        CancelButton.Focus();
    }

    private void PermanentDeleteCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        RefreshFileModeLabels();
    }

    private void RefreshFileModeLabels()
    {
        var text = LocalizationService.Current;
        if (PermanentDeleteRequested)
        {
            DeleteModeHintText.Text = text.Get("DeleteReviewPermanentWarn");
            DeleteModeHintText.Foreground = (Brush)Resources["CautionTextBrush"];
            ConfirmButton.Style = (Style)Resources["DangerConfirmButton"];
            ConfirmButton.Content = _isForceCleanReview
                ? text.Get("DeleteForceCleanConfirm")
                : string.Format(text.Get("DeleteReviewConfirmPermanent"), _itemCount);
        }
        else
        {
            DeleteModeHintText.Text = _isForceCleanReview
                ? text.Get("LeftoversRecycleHint")
                : text.Get("DeleteReviewRecycleHint");
            DeleteModeHintText.SetResourceReference(ForegroundProperty, "InkBrush");
            ConfirmButton.Style = (Style)Resources["ConfirmButton"];
            ConfirmButton.Content = _isForceCleanReview
                ? text.Get("DeleteForceCleanConfirm")
                : string.Format(text.Get("DeleteReviewConfirmRecycle"), _itemCount);
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    public sealed record DeleteReviewRow(
        string PrimaryTitle,
        string ExactDetail,
        string Badge,
        string IconSource,
        string CautionNote)
    {
        public Visibility CautionVisibility => string.IsNullOrWhiteSpace(CautionNote)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}
