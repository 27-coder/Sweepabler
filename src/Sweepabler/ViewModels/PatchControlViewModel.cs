using System.Windows;
using ProperAppUpdater.Services;

namespace ProperAppUpdater.ViewModels;

public sealed class PatchControlViewModel : ObservableObject
{
    private bool _isSelected;
    private string _overrideStatus = string.Empty;
    private DetectedPatchControl _detected;
    private bool _hasReversibleHistory;

    public PatchControlViewModel(DetectedPatchControl detected, bool hasReversibleHistory)
    {
        _detected = detected;
        _hasReversibleHistory = hasReversibleHistory;
    }

    public DetectedPatchControl Detected => _detected;
    public PatchControlSpec Spec => _detected.Spec;
    public string Id => Spec.Id;
    public PatchCategory Category => Spec.Category;
    public PatchControlStatus LiveStatus => _detected.Status;
    public bool IsCaution => Spec.Risk == PatchRiskLevel.Caution;
    public bool CanSelect => LiveStatus is PatchControlStatus.Active or PatchControlStatus.Drifted;
    public bool CanRevert => _hasReversibleHistory;
    public bool IsDrifted => LiveStatus == PatchControlStatus.Drifted;
    public bool IsLockedOff => LiveStatus == PatchControlStatus.LockedOff;

    public string Title => LocalizationService.Current.Get(Spec.TitleKey);
    public string Summary => LocalizationService.Current.Get(Spec.SummaryKey);
    public string CautionText => !string.IsNullOrWhiteSpace(_detected.ConflictNote)
        ? _detected.ConflictNote
        : string.IsNullOrWhiteSpace(Spec.CautionKey)
            ? string.Empty
            : LocalizationService.Current.Get(Spec.CautionKey);
    public Visibility ConflictVisibility => !IsDrifted && !string.IsNullOrWhiteSpace(CautionText) && CanSelect
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string CategoryLabel => Category switch
    {
        PatchCategory.Privacy => LocalizationService.Current.Get("PatchCatPrivacy"),
        PatchCategory.Ai => LocalizationService.Current.Get("PatchCatAi"),
        PatchCategory.Freedom => LocalizationService.Current.Get("PatchCatFreedom"),
        PatchCategory.Bloat => LocalizationService.Current.Get("PatchCatBloat"),
        PatchCategory.Optimize => LocalizationService.Current.Get("PatchCatOptimize"),
        _ => string.Empty
    };

    public string ScopeSummary
    {
        get
        {
            var parts = new List<string>(4);
            if (Spec.RegistryRules.Count > 0)
                parts.Add(string.Format(LocalizationService.Current.Get("PatchScopeReg"), Spec.RegistryRules.Count));
            if (Spec.DisableServices.Count > 0)
                parts.Add(string.Format(LocalizationService.Current.Get("PatchScopeSvc"), Spec.DisableServices.Count));
            if (Spec.DisableScheduledTasks.Count > 0)
                parts.Add(string.Format(LocalizationService.Current.Get("PatchScopeTask"), Spec.DisableScheduledTasks.Count));
            if (Spec.CompanionAppxNames.Count > 0)
                parts.Add("Appx");
            return $"{CategoryLabel} · {string.Join(", ", parts)}";
        }
    }

    public string BadgeText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_overrideStatus)) return _overrideStatus;
            return LiveStatus switch
            {
                PatchControlStatus.Active => LocalizationService.Current.Get("PatchStatusActive"),
                PatchControlStatus.LockedOff => LocalizationService.Current.Get("PatchStatusLockedOff"),
                PatchControlStatus.Drifted => string.Format(
                    LocalizationService.Current.Get("PatchStatusDrifted"),
                    _detected.MatchedChecks,
                    _detected.TotalChecks),
                PatchControlStatus.NotApplicable => LocalizationService.Current.Get("PatchStatusNA"),
                _ => string.Empty
            };
        }
    }

    public Visibility DriftWarningVisibility => IsDrifted ? Visibility.Visible : Visibility.Collapsed;
    public string DriftHintText => LocalizationService.Current.Get("PatchDriftedHint");
    public string InspectMenuText => LocalizationService.Current.Get("PatchInspectMenu");
    public string RevertMenuText => LocalizationService.Current.Get("PatchRevertMenu");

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

    public void UpdateDetection(DetectedPatchControl detected, bool hasReversibleHistory)
    {
        _detected = detected;
        _hasReversibleHistory = hasReversibleHistory;
        _overrideStatus = string.Empty;
        if (!CanSelect)
        {
            IsSelected = false;
        }

        OnPropertyChanged(nameof(Detected));
        OnPropertyChanged(nameof(LiveStatus));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(CanRevert));
        OnPropertyChanged(nameof(IsDrifted));
        OnPropertyChanged(nameof(IsLockedOff));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(DriftWarningVisibility));
        OnPropertyChanged(nameof(CautionText));
        OnPropertyChanged(nameof(ConflictVisibility));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CautionText));
        OnPropertyChanged(nameof(ConflictVisibility));
        OnPropertyChanged(nameof(CategoryLabel));
        OnPropertyChanged(nameof(ScopeSummary));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(DriftHintText));
        OnPropertyChanged(nameof(InspectMenuText));
        OnPropertyChanged(nameof(RevertMenuText));
    }
}
