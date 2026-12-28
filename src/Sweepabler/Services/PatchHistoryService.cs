using System.Text.Json;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public sealed class PatchHistoryService
{
    private const int MaxEntries = 500;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _historyPath;

    public PatchHistoryService(string? historyPath = null)
    {
        _historyPath = historyPath ?? AppPaths.PatchHistoryPath;
    }

    public async Task<IReadOnlyList<PatchRecord>> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_historyPath))
        {
            return Array.Empty<PatchRecord>();
        }

        try
        {
            SafePath.RejectReparsePoints(_historyPath);
            await using var stream = File.OpenRead(_historyPath);
            return await JsonSerializer.DeserializeAsync<List<PatchRecord>>(stream, JsonOptions, cancellationToken)
                   ?? new List<PatchRecord>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Array.Empty<PatchRecord>();
        }
    }

    public async Task AppendAsync(PatchRecord record, CancellationToken cancellationToken)
    {
        EnsureDirectory();
        var existing = (await LoadAsync(cancellationToken)).ToList();
        existing.Add(record);
        if (existing.Count > MaxEntries)
        {
            existing = existing.Skip(existing.Count - MaxEntries).ToList();
        }

        await AtomicJsonFile.WriteAsync(_historyPath, existing, JsonOptions, cancellationToken);
    }

    public async Task MarkRevertedAsync(string itemId, string sessionId, CancellationToken cancellationToken)
    {
        EnsureDirectory();
        var existing = (await LoadAsync(cancellationToken)).ToList();
        var changed = false;
        foreach (var entry in existing)
        {
            if (entry.Reversible &&
                !entry.Reverted &&
                entry.ItemId.Equals(itemId, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(sessionId) || entry.SessionId.Equals(sessionId, StringComparison.OrdinalIgnoreCase)))
            {
                entry.Reverted = true;
                changed = true;
            }
        }

        if (changed)
        {
            await AtomicJsonFile.WriteAsync(_historyPath, existing, JsonOptions, cancellationToken);
        }
    }

    public async Task<PatchRecord?> FindLatestReversibleForItemAsync(string itemId, CancellationToken cancellationToken)
    {
        var all = await LoadAsync(cancellationToken);
        return all.LastOrDefault(record =>
            record.Reversible &&
            !record.Reverted &&
            record.Action.Equals("Apply", StringComparison.OrdinalIgnoreCase) &&
            record.ItemId.Equals(itemId, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<IReadOnlyList<PatchRecord>> FindLatestReversibleSessionAsync(CancellationToken cancellationToken)
    {
        var all = await LoadAsync(cancellationToken);
        var last = all.LastOrDefault(record =>
            record.Reversible &&
            !record.Reverted &&
            record.Action.Equals("Apply", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(record.SessionId));

        if (last is null)
        {
            return Array.Empty<PatchRecord>();
        }

        return all
            .Where(record =>
                record.Reversible &&
                !record.Reverted &&
                record.Action.Equals("Apply", StringComparison.OrdinalIgnoreCase) &&
                record.SessionId.Equals(last.SessionId, StringComparison.OrdinalIgnoreCase))
            .Reverse()
            .ToList();
    }

    private void EnsureDirectory()
    {
        if (_historyPath == AppPaths.PatchHistoryPath)
        {
            AppPaths.EnsureCreated();
        }
        else
        {
            var directory = Path.GetDirectoryName(_historyPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
    }
}
