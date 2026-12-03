using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using ProperAppUpdater.Controls;
using ProperAppUpdater.Services;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater;

public partial class LeftoversReviewWindow : Window
{
    private readonly bool _hasFileOrFolderItems;

    public LeftoversReviewWindow(string removedSummaryLabel, IReadOnlyList<AppLeftoverItem> items)
    {
        InitializeComponent();
        WorkspacePalette.ApplyDeckResources(Resources, WorkspaceDeck.Delete);

        var text = LocalizationService.Current;
        long totalBytes = 0;
        foreach (var item in items)
        {
            totalBytes += item.SizeBytes;
            Leftovers.Add(new LeftoverItemViewModel(item));
        }

        _hasFileOrFolderItems = items.Any(item => item.Kind != LeftoverKind.RegistryKey);

        Title = text.Get("LeftoversTitle");
        TitleText.Text = text.Get("LeftoversTitle");
        IntroText.Text = string.Format(
            text.Get("LeftoversIntro"),
            items.Count,
            LargeFileScanner.FormatBytes(totalBytes),
            removedSummaryLabel);

        SelectAllButton.Content = text.Get("LeftoversSelectAll");
        SelectNoneButton.Content = text.Get("LeftoversSelectNone");
        SkipButton.Content = text.Get("LeftoversSkipButton");
        PermanentDeleteCheckBox.Content = text.Get("LeftoversPermanentCheck");
        PermanentDeleteCheckBox.Visibility = _hasFileOrFolderItems ? Visibility.Visible : Visibility.Collapsed;

        RefreshActionState();
        DataContext = this;
    }

    public ObservableCollection<LeftoverItemViewModel> Leftovers { get; } = new();

    public IReadOnlyList<AppLeftoverItem> SelectedLeftovers =>
        Leftovers.Where(row => row.IsSelected).Select(row => row.Item).ToList();

    public bool PermanentDeleteRequested => _hasFileOrFolderItems && PermanentDeleteCheckBox.IsChecked == true;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SkipButton.Focus();
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Leftovers) item.IsSelected = true;
        RefreshActionState();
    }

    private void SelectNoneButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Leftovers) item.IsSelected = false;
        RefreshActionState();
    }

    private void LeftoverCheckBox_Click(object sender, RoutedEventArgs e)
    {
        RefreshActionState();
    }

    private void PermanentDeleteCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        RefreshActionState();
    }

    private void OpenLeftoverLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LeftoverItemViewModel row } || !row.CanOpenInExplorer)
        {
            return;
        }

        try
        {
            AppPathResolver.OpenInExplorer(row.FullPath);
        }
        catch (Exception exception)
        {
            CrashLogger.Log(exception);
        }
    }

    private void CleanButton_Click(object sender, RoutedEventArgs e)
    {
        if (Leftovers.Any(row => row.IsSelected))
        {
            DialogResult = true;
        }
    }

    private void SkipButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void RefreshActionState()
    {
        var text = LocalizationService.Current;
        var count = Leftovers.Count(row => row.IsSelected);
        CleanButton.IsEnabled = count > 0;
        CleanButton.Content = count > 0
            ? string.Format(text.Get("LeftoversCleanButtonCount"), count)
            : text.Get("LeftoversCleanButton");

        if (PermanentDeleteRequested)
        {
            RecycleHintText.Text = text.Get("DeleteReviewPermanentWarn");
            RecycleHintText.Foreground = (Brush)Resources["CautionTextBrush"];
            CleanButton.Style = (Style)Resources["DangerConfirmButton"];
        }
        else
        {
            RecycleHintText.Text = text.Get("LeftoversRecycleHint");
            RecycleHintText.SetResourceReference(ForegroundProperty, "InkBrush");
            CleanButton.Style = (Style)Resources["ConfirmButton"];
        }
    }

    public sealed class LeftoverItemViewModel : ObservableObject
    {
        private bool _isSelected;

        public LeftoverItemViewModel(AppLeftoverItem item)
        {
            Item = item;
            _isSelected = item.RecommendedByDefault;
        }

        public AppLeftoverItem Item { get; }
        public string DisplayTitle => Item.DisplayTitle;
        public string FullPath => Item.FullPath;
        public string ReasonText => LocalizationService.Current.Get(Item.ReasonKey);
        public bool CanOpenInExplorer => Item.Kind != LeftoverKind.RegistryKey;
        public string OpenLocationMenuText => LocalizationService.Current.Get("FilePathCandidateMenu");

        public string KindLabel => Item.Kind switch
        {
            LeftoverKind.InstallFolder => LocalizationService.Current.Get("LeftoversKindInstallFolder"),
            LeftoverKind.AppDataFolder => LocalizationService.Current.Get("LeftoversKindAppData"),
            LeftoverKind.Shortcut => LocalizationService.Current.Get("LeftoversKindShortcut"),
            LeftoverKind.RegistryKey => LocalizationService.Current.Get("LeftoversKindRegistry"),
            _ => string.Empty
        };

        public string SizeDisplay => Item.SizeBytes > 0 ? LargeFileScanner.FormatBytes(Item.SizeBytes) : string.Empty;
        public Visibility SizeVisibility => Item.SizeBytes > 0 ? Visibility.Visible : Visibility.Collapsed;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }
}
