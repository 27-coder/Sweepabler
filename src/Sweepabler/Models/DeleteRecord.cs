namespace ProperAppUpdater.Models;

public sealed class DeleteRecord
{
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public string Kind { get; init; } = string.Empty; // "App" or "File"
    public string TargetName { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public long? SizeBytes { get; init; }
    public string Method { get; init; } = string.Empty;
    public int? ExitCode { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}
