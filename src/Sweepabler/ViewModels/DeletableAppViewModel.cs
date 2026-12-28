using ProperAppUpdater.Services;

namespace ProperAppUpdater.ViewModels;

public sealed class DeletableAppViewModel : ObservableObject
{
    private bool _isSelected;
    private string _status = string.Empty;

    public DeletableAppViewModel(AppRemovalPlan plan, string iconSource)
    {
        Plan = plan;
        IconSource = iconSource;
        SizeDisplay = plan.EstimatedSizeBytes is > 0
            ? LargeFileScanner.FormatBytes(plan.EstimatedSizeBytes.Value)
            : string.Empty;
    }

    public AppRemovalPlan Plan { get; }
    public string DisplayName => Plan.DisplayName;
    public string DisplayVersion => Plan.DisplayVersion;
    public string Publisher => Plan.Publisher;
    public long? EstimatedSizeBytes => Plan.EstimatedSizeBytes;
    public string SizeDisplay { get; }
    public string IconSource { get; }
    public bool IsRuntimeOrDriverCaution => Plan.IsRuntimeOrDriverCaution;

    public string SubtitleLine
    {
        get
        {
            var parts = new[] { DisplayVersion, Publisher }
                .Where(part => !string.IsNullOrWhiteSpace(part));
            return string.Join(" · ", parts);
        }
    }

    public System.Windows.Visibility SubtitleVisibility => string.IsNullOrWhiteSpace(SubtitleLine)
        ? System.Windows.Visibility.Collapsed
        : System.Windows.Visibility.Visible;

    public string MethodLabel => Plan.Method switch
    {
        AppRemovalMethod.Scoop => "Scoop",
        AppRemovalMethod.Chocolatey => "Chocolatey",
        AppRemovalMethod.WinGet => "WinGet",
        AppRemovalMethod.Msi => "MSI",
        AppRemovalMethod.QuietRegistry => LocalizationService.Current.Get("DeleteMethodQuiet"),
        AppRemovalMethod.Registry => LocalizationService.Current.Get("DeleteMethodUninstaller"),
        AppRemovalMethod.ForceCleanOnly => LocalizationService.Current.Get("DeleteMethodBroken"),
        _ => string.Empty
    };

    public string SourceLine => string.IsNullOrWhiteSpace(Plan.PackageId)
        ? MethodLabel
        : $"{MethodLabel} · {Plan.PackageId}";

    public string BadgeText => !string.IsNullOrWhiteSpace(Status)
        ? Status
        : !string.IsNullOrWhiteSpace(SizeDisplay)
            ? SizeDisplay
            : MethodLabel;

    public string OpenLocationMenuText => LocalizationService.Current.Get("FilePathCandidateMenu");
    public string SystemUninstallerMenuText => LocalizationService.Current.Get("DeleteOpenWindowsApps");
    public string ForceCleanMenuText => LocalizationService.Current.Get("DeleteForceCleanMenu");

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
        OnPropertyChanged(nameof(MethodLabel));
        OnPropertyChanged(nameof(SourceLine));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(OpenLocationMenuText));
        OnPropertyChanged(nameof(SystemUninstallerMenuText));
        OnPropertyChanged(nameof(ForceCleanMenuText));
    }

    public override string ToString() => DisplayName;
}
