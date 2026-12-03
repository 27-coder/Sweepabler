namespace ProperAppUpdater.Models;

public sealed class InstalledApp
{
    public string DisplayName { get; init; } = string.Empty;
    public string DisplayVersion { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string InstallLocation { get; init; } = string.Empty;
    public string UninstallString { get; init; } = string.Empty;
    public string QuietUninstallString { get; init; } = string.Empty;
    public long? EstimatedSizeBytes { get; init; }
    public bool IsWindowsInstaller { get; init; }
    public bool NoRemove { get; init; }
    public string ParentKeyName { get; init; } = string.Empty;
    public string RegistrySubKeyName { get; init; } = string.Empty;
    public string DisplayIcon { get; init; } = string.Empty;
    public string UrlInfoAbout { get; init; } = string.Empty;
    public string UrlUpdateInfo { get; init; } = string.Empty;
    public string HelpLink { get; init; } = string.Empty;
    public string RegistryPath { get; init; } = string.Empty;
}
