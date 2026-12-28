using System.Windows;
using ProperAppUpdater.Services;

namespace ProperAppUpdater.ViewModels;

public sealed class PatchAppViewModel : ObservableObject
{
    private bool _isSelected;
    private string _overrideStatus = string.Empty;
    private DetectedPatchApp _detected;

    public PatchAppViewModel(DetectedPatchApp detected)
    {
        _detected = detected;
    }

    public DetectedPatchApp Detected => _detected;
    public PatchAppSpec Spec => _detected.Spec;
    public string Id => Spec.Id;
    public string DisplayName => Spec.DisplayName;
    public PatchAppStatus LiveStatus => _detected.Status;
    public bool IsCaution => Spec.Risk == PatchRiskLevel.Caution || !string.IsNullOrWhiteSpace(_detected.ConflictNote);
    public bool CanSelect => LiveStatus is PatchAppStatus.Installed or PatchAppStatus.ProvisionedOnly;
    public bool IsSystemLocked => LiveStatus == PatchAppStatus.SystemLocked;
    public bool IsRemoved => LiveStatus == PatchAppStatus.Removed;

    public string Description => LocalizationService.Current.Get(Spec.DescriptionKey);
    public string CautionText => !string.IsNullOrWhiteSpace(_detected.ConflictNote)
        ? _detected.ConflictNote
        : string.IsNullOrWhiteSpace(Spec.CautionKey)
            ? string.Empty
            : LocalizationService.Current.Get(Spec.CautionKey);

    public string PackageDetail
    {
        get
        {
            if (_detected.InstalledPackages.Count > 0)
            {
                return string.Join(", ", _detected.InstalledPackages.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase));
            }

            if (_detected.ProvisionedPackages.Count > 0)
            {
                return string.Join(", ", _detected.ProvisionedPackages.Select(p => p.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(_detected.ExecutablePath))
            {
                return _detected.ExecutablePath;
            }

            return Spec.PackageNamePatterns.Count > 0
                ? string.Join(", ", Spec.PackageNamePatterns)
                : Spec.Kind.ToString();
        }
    }

    public string BadgeText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_overrideStatus)) return _overrideStatus;
            return LiveStatus switch
            {
                PatchAppStatus.Installed => LocalizationService.Current.Get("PatchAppInstalled"),
                PatchAppStatus.ProvisionedOnly => LocalizationService.Current.Get("PatchAppProvisioned"),
                PatchAppStatus.SystemLocked => LocalizationService.Current.Get("PatchAppSystemLocked"),
                PatchAppStatus.Removed => LocalizationService.Current.Get("PatchAppRemoved"),
                _ => string.Empty
            };
        }
    }

    public Visibility CautionVisibility => !string.IsNullOrWhiteSpace(CautionText) && !IsRemoved ? Visibility.Visible : Visibility.Collapsed;
    public string CopyPackageMenuText => LocalizationService.Current.Get("PatchCopyIdMenu");

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string Status
    {
        get => _overrideStatus;
        set
        {
            if (SetProperty(ref _overrideStatus, value))
            {
                OnPropertyChanged(nameof(BadgeText));
            }
        }
    }

    public void UpdateDetection(DetectedPatchApp detected)
    {
        _detected = detected;
        _overrideStatus = string.Empty;
        if (!CanSelect)
        {
            IsSelected = false;
        }

        OnPropertyChanged(nameof(Detected));
        OnPropertyChanged(nameof(LiveStatus));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(IsSystemLocked));
        OnPropertyChanged(nameof(IsRemoved));
        OnPropertyChanged(nameof(CautionText));
        OnPropertyChanged(nameof(PackageDetail));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(CautionVisibility));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(CautionText));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(CopyPackageMenuText));
    }
}
