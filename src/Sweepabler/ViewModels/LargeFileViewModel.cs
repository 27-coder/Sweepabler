using ProperAppUpdater.Services;

namespace ProperAppUpdater.ViewModels;

public sealed class LargeFileViewModel : ObservableObject
{
    private bool _isSelected;
    private string _status = string.Empty;

    public LargeFileViewModel(LargeFileEntry entry, string iconSource, JunkRecommendation? junk = null)
    {
        Entry = entry;
        IconSource = iconSource;
        SizeDisplay = LargeFileScanner.FormatBytes(entry.SizeBytes);
        LocationDisplay = LargeFileScanner.BuildCompactLocation(entry.DirectoryPath, entry.RootPath);
        ModifiedDisplay = entry.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd");
        Junk = junk ?? JunkRecommendationRules.Evaluate(entry);
    }

    public LargeFileEntry Entry { get; }
    public JunkRecommendation Junk { get; }
    public bool IsLikelyJunk => Junk.IsSuggested;
    public System.Windows.Visibility JunkVisibility => IsLikelyJunk
        ? System.Windows.Visibility.Visible
        : System.Windows.Visibility.Collapsed;
    public string JunkHintText => IsLikelyJunk
        ? $"{LocalizationService.Current.Get("JunkBadgePrefix")} · {LocalizationService.Current.Get(Junk.ReasonKey)}"
        : string.Empty;
    public string FullPath => Entry.FullPath;
    public string FileName => Entry.FileName;
    public long SizeBytes => Entry.SizeBytes;
    public string SizeDisplay { get; }
    public string LocationDisplay { get; }
    public string ModifiedDisplay { get; }
    public string IconSource { get; }

    public string DetailLine => $"{LocationDisplay} · {ModifiedDisplay}";

    public string BadgeText => !string.IsNullOrWhiteSpace(Status) ? Status : SizeDisplay;

    public string OpenLocationMenuText => LocalizationService.Current.Get("FilePathCandidateMenu");
    public string CopyPathMenuText => LocalizationService.Current.Get("DeleteCopyPathMenu");

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(BadgeText));
            }
        }
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(OpenLocationMenuText));
        OnPropertyChanged(nameof(CopyPathMenuText));
        OnPropertyChanged(nameof(JunkHintText));
    }

    public override string ToString() => FileName;
}
