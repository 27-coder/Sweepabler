using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ProperAppUpdater.Services;

/// <summary>
/// Enforces hard safety boundaries for the Patch deck: blocks critical Windows shell,
/// security, runtime, Store, WinGet, and WebView2 packages; restricts service/task/registry
/// mutations to explicitly safe allow-listed surfaces.
/// </summary>
public static partial class PatchSafetyGuard
{
    private static readonly string[] ProtectedPackageTokens =
    [
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SecHealthUI",
        "DesktopAppInstaller",
        "Microsoft.WindowsStore",
        "StorePurchaseApp",
        "EdgeWebView",
        "EdgeCore",
        "VCLibs",
        "UI.Xaml",
        "NET.Native",
        "WindowsAppRuntime",
        "WinAppRuntime",
        "Microsoft.Winget.",
        "Microsoft.WindowsTerminal",
        "Microsoft.WindowsCalculator",
        "Microsoft.WindowsNotepad",
        "Microsoft.ScreenSketch",
        "Microsoft.Windows.Photos",
        "Microsoft.Paint",
        "ImmersiveControlPanel",
        "Windows.CBSPreview",
        "Microsoft.AAD.BrokerPlugin",
        "Microsoft.AccountsControl",
        "Microsoft.AsyncTextService",
        "Microsoft.BioEnrollment",
        "Microsoft.CredDialogHost",
        "Microsoft.ECApp",
        "Microsoft.LockApp",
        "Microsoft.Win32WebViewHost",
        "Microsoft.Windows.Apprep.ChxApp",
        "Microsoft.Windows.AssignedAccessLockApp",
        "Microsoft.Windows.CloudExperienceHost",
        "Microsoft.Windows.ContentDeliveryManager",
        "Microsoft.Windows.OOBENetworkCaptivePortal",
        "Microsoft.Windows.OOBENetworkConnectionFlow",
        "Microsoft.Windows.PeopleExperienceHost",
        "Microsoft.Windows.PinningConfirmationDialog",
        "Microsoft.Windows.Search",
        "MicrosoftWindows.Client.CBS",
        "MicrosoftWindows.Client.Core",
        "MicrosoftWindows.UndockedDevKit",
        "Windows.PrintDialog",
        "Microsoft.Services.Store.Engagement"
    ];

    private static readonly HashSet<string> AllowedManagedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "DiagTrack",
        "dmwappushservice",
        "WerSvc"
    };

    private static readonly string[] AllowedRegistryPrefixes =
    [
        @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection",
        @"SOFTWARE\Policies\Microsoft\Windows\CloudContent",
        @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo",
        @"SOFTWARE\Policies\Microsoft\Windows\System",
        @"SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting",
        @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot",
        @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI",
        @"SOFTWARE\Policies\Microsoft\Edge",
        @"SOFTWARE\Policies\Microsoft\EdgeUpdate",
        @"SOFTWARE\Microsoft\EdgeUpdate",
        @"SOFTWARE\Policies\Microsoft\Windows\Explorer",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Attachments",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Search",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\SearchSettings",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\UserProfileEngagement",
        @"SOFTWARE\Microsoft\InputPersonalization",
        @"SOFTWARE\Microsoft\Personalization\Settings",
        @"SOFTWARE\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy",
        @"SOFTWARE\Policies\Microsoft\Dsh",
        @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate",
        @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization",
        @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications",
        @"SOFTWARE\Policies\Microsoft\Windows\GameDVR",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR",
        @"System\GameConfigStore",
        @"SYSTEM\CurrentControlSet\Control\BitLocker",
        @"SYSTEM\CurrentControlSet\Control\FileSystem",
        @"Control Panel\Accessibility\StickyKeys",
        @"Control Panel\Accessibility\ToggleKeys",
        @"Control Panel\Accessibility\Keyboard Response",
        @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}",
        @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}",
        @"SOFTWARE\Policies\Microsoft\Windows\OneDrive"
    ];

    public static bool IsProtectedWindowsPackage(string packageNameOrFullName)
    {
        if (string.IsNullOrWhiteSpace(packageNameOrFullName))
        {
            return true;
        }

        if (AppSelfIdentity.IsSelf(packageNameOrFullName))
        {
            return true;
        }

        return ProtectedPackageTokens.Any(token =>
            packageNameOrFullName.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    public static string RequireSafeAppxIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        var trimmed = value.Trim();
        if (!SafeAppxNameRegex().IsMatch(trimmed) || IsProtectedWindowsPackage(trimmed))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("PatchBlockedProtected"));
        }

        return trimmed;
    }

    public static bool IsAllowedManagedService(string serviceName)
    {
        return !string.IsNullOrWhiteSpace(serviceName) &&
               AllowedManagedServices.Contains(serviceName.Trim());
    }

    public static bool IsAllowedScheduledTaskPath(string taskPath)
    {
        if (string.IsNullOrWhiteSpace(taskPath))
        {
            return false;
        }

        var trimmed = taskPath.Trim();
        if (!trimmed.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            !SafeTaskPathRegex().IsMatch(trimmed))
        {
            return false;
        }

        return trimmed.StartsWith(@"\Microsoft\Windows\Application Experience\", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(@"\Microsoft\Windows\Customer Experience Improvement Program\", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(@"\Microsoft\Windows\Autochk\", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(@"\Microsoft\Windows\DiskDiagnostic\", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(@"\Microsoft\Windows\Feedback\Siuf\", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(@"\Microsoft\Windows\Windows Error Reporting\", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(@"\Microsoft\Windows\CloudExperienceHost\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedRegistryTarget(RegistryHive hive, string subKeyPath)
    {
        if (hive is not (RegistryHive.LocalMachine or RegistryHive.CurrentUser))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(subKeyPath) || subKeyPath.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var normalized = subKeyPath.Trim('\\');
        return AllowedRegistryPrefixes.Any(prefix =>
            normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith(prefix + @"\", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsProtectedEdgePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        return path.Contains("EdgeWebView", StringComparison.OrdinalIgnoreCase) ||
               path.Contains("EdgeCore", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]{1,220}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeAppxNameRegex();

    [GeneratedRegex(@"^\\[A-Za-z0-9\\ _.-]{5,240}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTaskPathRegex();
}
