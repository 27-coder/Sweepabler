namespace ProperAppUpdater.Models;

public sealed class PatchRecord
{
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public string SessionId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty; // "Control", "App", "Revert"
    public string ItemId { get; set; } = string.Empty;
    public string TargetName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty; // "Apply", "Remove", "Revert"
    public string Outcome { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public bool Reversible { get; set; }
    public bool Reverted { get; set; }
    public List<string> BackupRegPaths { get; set; } = new();
    public List<RegistryValueSnapshot> RegistrySnapshots { get; set; } = new();
    public List<ServiceStartSnapshot> ServiceSnapshots { get; set; } = new();
    public List<ScheduledTaskSnapshot> TaskSnapshots { get; set; } = new();
}

public sealed class RegistryValueSnapshot
{
    public string Hive { get; set; } = string.Empty; // "LocalMachine" or "CurrentUser"
    public string View { get; set; } = "Registry64";
    public string SubKeyPath { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty; // "" for (Default)
    public bool KeyExistedBefore { get; set; }
    public bool ValueExistedBefore { get; set; }
    public string PreviousValueKind { get; set; } = string.Empty; // "DWord", "String", etc.
    public string? PreviousValueText { get; set; }
    public bool DeleteKeyOnRevert { get; set; }
}

public sealed class ServiceStartSnapshot
{
    public string ServiceName { get; set; } = string.Empty;
    public bool ExistedBefore { get; set; }
    public int? PreviousStartValue { get; set; } // 2=Automatic, 3=Manual, 4=Disabled
}

public sealed class ScheduledTaskSnapshot
{
    public string TaskPath { get; set; } = string.Empty;
    public bool ExistedBefore { get; set; }
    public bool WasEnabledBefore { get; set; }
}
