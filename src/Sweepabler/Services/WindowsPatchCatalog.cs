using Microsoft.Win32;

namespace ProperAppUpdater.Services;

public enum PatchCategory
{
    Privacy,
    Ai,
    Freedom,
    Bloat,
    Optimize
}

public enum PatchRiskLevel
{
    Safe,
    Caution
}

public enum PatchAppKind
{
    Appx,
    EdgeBrowser,
    OneDrive
}

public sealed record PatchRegistryRule(
    RegistryHive Hive,
    string SubKeyPath,
    string ValueName,
    RegistryValueKind ValueKind,
    object PatchedValue,
    bool DeleteKeyOnRevert = false,
    RegistryView View = RegistryView.Registry64)
{
    public string FullDisplayPath
    {
        get
        {
            var hivePrefix = Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
            var valLabel = string.IsNullOrEmpty(ValueName) ? "(Default)" : ValueName;
            return $@"{hivePrefix}\{SubKeyPath} :: {valLabel} = {PatchedValue}";
        }
    }
}

public sealed record PatchControlSpec(
    string Id,
    PatchCategory Category,
    PatchRiskLevel Risk,
    string TitleKey,
    string SummaryKey,
    string CautionKey,
    int MinWindowsBuild,
    bool RequiresExplorerRestart,
    IReadOnlyList<PatchRegistryRule> RegistryRules,
    IReadOnlyList<string> DisableServices,
    IReadOnlyList<string> DisableScheduledTasks,
    IReadOnlyList<string> CompanionAppxNames);

public sealed record PatchAppSpec(
    string Id,
    string DisplayName,
    PatchAppKind Kind,
    PatchRiskLevel Risk,
    string DescriptionKey,
    string CautionKey,
    IReadOnlyList<string> PackageNamePatterns);

/// <summary>
/// Declarative catalog of verified, reversible Windows controls and removable inbox bloat apps.
/// Every registry key, service, task, and package pattern is validated against PatchSafetyGuard.
/// </summary>
public static class WindowsPatchCatalog
{
    public const string EdgeBrowserAppGuid = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";

    public static IReadOnlyList<PatchControlSpec> Controls { get; } = BuildControls();

    public static IReadOnlyList<PatchAppSpec> Apps { get; } = BuildApps();

    private static IReadOnlyList<PatchControlSpec> BuildControls() =>
    [
        new PatchControlSpec(
            Id: "telemetry-hard-off",
            Category: PatchCategory.Privacy,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlTelemetryTitle",
            SummaryKey: "PatchCtrlTelemetrySummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DisableOneSettingsDownloads", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowDeviceNameInDiagnosticData", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "LimitDiagnosticLogCollection", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "LimitDumpCollection", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "MaxTelemetryAllowed", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", RegistryValueKind.DWord, 0)
            ],
            DisableServices:
            [
                "DiagTrack",
                "dmwappushservice"
            ],
            DisableScheduledTasks:
            [
                @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
                @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser Exp",
                @"\Microsoft\Windows\Application Experience\MareBackup",
                @"\Microsoft\Windows\Application Experience\PcaPatchDbTask",
                @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
                @"\Microsoft\Windows\Application Experience\StartupAppTask",
                @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
                @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
                @"\Microsoft\Windows\Autochk\Proxy",
                @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector",
                @"\Microsoft\Windows\Feedback\Siuf\DmClient",
                @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload",
                @"\Microsoft\Windows\CloudExperienceHost\CreateObjectTask"
            ],
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "kill-wer",
            Category: PatchCategory.Privacy,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlWerTitle",
            SummaryKey: "PatchCtrlWerSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting", "Disabled", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting", "DontSendAdditionalData", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting", "LoggingDisabled", RegistryValueKind.DWord, 1)
            ],
            DisableServices:
            [
                "WerSvc"
            ],
            DisableScheduledTasks:
            [
                @"\Microsoft\Windows\Windows Error Reporting\QueueReporting"
            ],
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-input-telemetry",
            Category: PatchCategory.Privacy,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlInputTelemetryTitle",
            SummaryKey: "PatchCtrlInputTelemetrySummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "kill-copilot",
            Category: PatchCategory.Ai,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlCopilotTitle",
            SummaryKey: "PatchCtrlCopilotSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "HubsSidebarEnabled", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames:
            [
                "Microsoft.Copilot",
                "Microsoft.Windows.Copilot"
            ]),

        new PatchControlSpec(
            Id: "kill-recall",
            Category: PatchCategory.Ai,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlRecallTitle",
            SummaryKey: "PatchCtrlRecallSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 26100,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "AllowRecallEnablement", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "edge-block-reinstall",
            Category: PatchCategory.Bloat,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlEdgeLockTitle",
            SummaryKey: "PatchCtrlEdgeLockSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\EdgeUpdate", $"Install{EdgeBrowserAppGuid}", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\EdgeUpdate", $"Update{EdgeBrowserAppGuid}", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\EdgeUpdate", "DoNotUpdateToEdgeWithChromium", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "HubsSidebarEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "EdgeShoppingAssistantEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "CreateDesktopShortcutDefault", RegistryValueKind.DWord, 0),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "HideFirstRunExperience", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "app-source-freedom",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlAppFreedomTitle",
            SummaryKey: "PatchCtrlAppFreedomSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "AicEnabled", RegistryValueKind.String, "Anywhere"),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", "AllowAllTrustedApps", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Explorer", "NoUseStoreOpenWith", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "disable-zone-block",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Caution,
            TitleKey: "PatchCtrlZoneBlockTitle",
            SummaryKey: "PatchCtrlZoneBlockSummary",
            CautionKey: "PatchCtrlZoneBlockCaution",
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Attachments", "SaveZoneInformation", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "explorer-transparency",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlExplorerExtTitle",
            SummaryKey: "PatchCtrlExplorerExtSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "explorer-hidden-files",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Caution,
            TitleKey: "PatchCtrlExplorerHiddenTitle",
            SummaryKey: "PatchCtrlExplorerHiddenSummary",
            CautionKey: "PatchCtrlExplorerHiddenCaution",
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-bing-search",
            Category: PatchCategory.Bloat,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlBingTitle",
            SummaryKey: "PatchCtrlBingSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-windows-ads",
            Category: PatchCategory.Bloat,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlAdsTitle",
            SummaryKey: "PatchCtrlAdsSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", RegistryValueKind.DWord, 1),
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableCloudOptimizedContent", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338388Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-310093Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353694Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353696Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_IrisRecommendations", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSyncProviderNotifications", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-widgets",
            Category: PatchCategory.Bloat,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlWidgetsTitle",
            SummaryKey: "PatchCtrlWidgetsSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-forced-reboot",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlNoRebootTitle",
            SummaryKey: "PatchCtrlNoRebootSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-wu-drivers",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Caution,
            TitleKey: "PatchCtrlNoWuDriversTitle",
            SummaryKey: "PatchCtrlNoWuDriversSummary",
            CautionKey: "PatchCtrlNoWuDriversCaution",
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-bitlocker-auto",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlBitLockerTitle",
            SummaryKey: "PatchCtrlBitLockerSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\BitLocker", "PreventDeviceEncryption", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-oobe-nags",
            Category: PatchCategory.Bloat,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlOobeNagsTitle",
            SummaryKey: "PatchCtrlOobeNagsSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338387Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338393Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenOverlayEnabled", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "block-onedrive-sync",
            Category: PatchCategory.Bloat,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlOneDriveLockTitle",
            SummaryKey: "PatchCtrlOneDriveLockSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\OneDrive", "DisableFileSyncNGSC", RegistryValueKind.DWord, 1),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSyncProviderNotifications", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}", "System.IsPinnedToNameSpaceTree", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "enable-long-paths",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlLongPathsTitle",
            SummaryKey: "PatchCtrlLongPathsSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-sticky-keys",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlStickyKeysTitle",
            SummaryKey: "PatchCtrlStickyKeysSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"Control Panel\Accessibility\StickyKeys", "Flags", RegistryValueKind.String, "506"),
                new(RegistryHive.CurrentUser, @"Control Panel\Accessibility\ToggleKeys", "Flags", RegistryValueKind.String, "58"),
                new(RegistryHive.CurrentUser, @"Control Panel\Accessibility\Keyboard Response", "Flags", RegistryValueKind.String, "122")
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "classic-context-menu",
            Category: PatchCategory.Freedom,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlContextMenuTitle",
            SummaryKey: "PatchCtrlContextMenuSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 22000,
            RequiresExplorerRestart: true,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", RegistryValueKind.String, "", DeleteKeyOnRevert: true)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-p2p-delivery",
            Category: PatchCategory.Optimize,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlDeliveryOptTitle",
            SummaryKey: "PatchCtrlDeliveryOptSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-background-uwp",
            Category: PatchCategory.Optimize,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlBackgroundUwpTitle",
            SummaryKey: "PatchCtrlBackgroundUwpSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsRunInBackground", RegistryValueKind.DWord, 2),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", RegistryValueKind.DWord, 1)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-game-dvr",
            Category: PatchCategory.Optimize,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlGameDvrTitle",
            SummaryKey: "PatchCtrlGameDvrSummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", RegistryValueKind.DWord, 0),
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>()),

        new PatchControlSpec(
            Id: "no-startup-delay",
            Category: PatchCategory.Optimize,
            Risk: PatchRiskLevel.Safe,
            TitleKey: "PatchCtrlStartupDelayTitle",
            SummaryKey: "PatchCtrlStartupDelaySummary",
            CautionKey: string.Empty,
            MinWindowsBuild: 0,
            RequiresExplorerRestart: false,
            RegistryRules:
            [
                new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", RegistryValueKind.DWord, 0)
            ],
            DisableServices: Array.Empty<string>(),
            DisableScheduledTasks: Array.Empty<string>(),
            CompanionAppxNames: Array.Empty<string>())
    ];

    private static IReadOnlyList<PatchAppSpec> BuildApps() =>
    [
        new("edge-browser", "Microsoft Edge", PatchAppKind.EdgeBrowser, PatchRiskLevel.Caution, "PatchAppEdgeDesc", "PatchAppEdgeCaution", ["Microsoft.MicrosoftEdge.Stable"]),
        new("copilot", "Microsoft Copilot", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppCopilotDesc", string.Empty, ["Microsoft.Copilot", "Microsoft.Windows.Copilot"]),
        new("onedrive", "Microsoft OneDrive", PatchAppKind.OneDrive, PatchRiskLevel.Caution, "PatchAppOneDriveDesc", "PatchAppOneDriveCaution", ["Microsoft.OneDriveSync", "Microsoft.OneDrive.Photos"]),
        new("widgets", "Windows Widgets", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppWidgetsDesc", string.Empty, ["MicrosoftWindows.Client.WebExperience", "Microsoft.WidgetsPlatformRuntime"]),
        new("outlook-new", "Outlook (New)", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppOutlookDesc", string.Empty, ["Microsoft.OutlookForWindows"]),
        new("power-automate", "Power Automate Desktop", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.PowerAutomateDesktop"]),
        new("start-experiences", "Start Experiences", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.StartExperiencesApp"]),
        new("cortana", "Cortana", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.549981C3F5F10"]),
        new("teams", "Microsoft Teams / Chat", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["MSTeams", "MicrosoftTeams"]),
        new("clipchamp", "Clipchamp", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Clipchamp.Clipchamp"]),
        new("bing-news", "Microsoft News", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.BingNews"]),
        new("bing-weather", "MSN Weather", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.BingWeather"]),
        new("bing-search", "Bing Search", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.BingSearch"]),
        new("bing-finance", "MSN Finance / Sports", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.BingFinance", "Microsoft.BingSports"]),
        new("feedback-hub", "Feedback Hub", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.WindowsFeedbackHub"]),
        new("get-help", "Get Help & Tips", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.GetHelp", "Microsoft.Getstarted"]),
        new("office-hub", "Microsoft 365 / Office Hub", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.MicrosoftOfficeHub"]),
        new("solitaire", "Microsoft Solitaire Collection", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.MicrosoftSolitaireCollection"]),
        new("people", "People", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.People"]),
        new("mixed-reality", "Mixed Reality Portal", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.MixedReality.Portal"]),
        new("paint3d", "Paint 3D / 3D Viewer", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.MSPaint", "Microsoft.Microsoft3DViewer"]),
        new("dev-home", "Dev Home", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["Microsoft.Windows.DevHome"]),
        new("quick-assist", "Quick Assist", PatchAppKind.Appx, PatchRiskLevel.Safe, "PatchAppBloatDesc", string.Empty, ["MicrosoftCorporationII.QuickAssist"]),
        new("phone-link", "Phone Link & Cross Device", PatchAppKind.Appx, PatchRiskLevel.Caution, "PatchAppCautionDesc", "PatchAppPhoneLinkCaution", ["Microsoft.YourPhone", "MicrosoftWindows.CrossDevice"]),
        new("xbox-apps", "Xbox Apps & Game Bar", PatchAppKind.Appx, PatchRiskLevel.Caution, "PatchAppCautionDesc", "PatchAppXboxCaution", ["Microsoft.XboxApp", "Microsoft.XboxGamingOverlay", "Microsoft.XboxGameOverlay", "Microsoft.XboxSpeechToTextOverlay", "Microsoft.GamingApp"])
    ];
}
