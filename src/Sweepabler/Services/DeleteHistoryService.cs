using System.Text.Json;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public sealed class DeleteHistoryService
{
    private const int MaxEntries = 500;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _historyPath;

    public DeleteHistoryService(string? historyPath = null)
    {
        _historyPath = historyPath ?? AppPaths.DeleteHistoryPath;
    }

    public async Task<IReadOnlyList<DeleteRecord>> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_historyPath))
        {
            return Array.Empty<DeleteRecord>();
        }

        try
        {
            SafePath.RejectReparsePoints(_historyPath);
            await using var stream = File.OpenRead(_historyPath);
            return await JsonSerializer.DeserializeAsync<List<DeleteRecord>>(stream, JsonOptions, cancellationToken)
                   ?? new List<DeleteRecord>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Array.Empty<DeleteRecord>();
        }
    }

    public async Task AppendAsync(DeleteRecord record, CancellationToken cancellationToken)
    {
        if (_historyPath == AppPaths.DeleteHistoryPath)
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

        var existing = (await LoadAsync(cancellationToken)).ToList();
        existing.Add(record);
        if (existing.Count > MaxEntries)
        {
            existing = existing.Skip(existing.Count - MaxEntries).ToList();
        }

        await AtomicJsonFile.WriteAsync(_historyPath, existing, JsonOptions, cancellationToken);
    }
}
