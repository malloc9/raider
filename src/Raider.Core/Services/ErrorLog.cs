namespace Raider.Core.Services;

using Raider.Core.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Where the errors of every Run are collected, so they can be looked at together later.
/// </summary>
public interface IErrorLog
{
    /// <summary>
    /// Adds <paramref name="errors"/> to the log, each error once per Account per day: one already logged that day
    /// (same <see cref="CollectedError.Key"/>) is passed over. Never throws: a Run never fails for want of its log.
    /// </summary>
    Task CollectAsync(IReadOnlyList<CollectedError> errors, CancellationToken cancellationToken = default);
}

/// <summary>
/// The error log as a JSON Lines file, one <see cref="CollectedError"/> per line, appended to and never rewritten:
/// <c>%LOCALAPPDATA%\Raider\errors.jsonl</c> by default. Several Instances' Runs can write to it at once. An error
/// that comes back on every Run (a claim the server refuses each day, say) is written once per Account per UTC day, so
/// a new problem is not buried under repeats: 51 lines of the same refusal were logged in Dec 2026.
/// </summary>
public sealed class JsonLinesErrorLog : IErrorLog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    // One writer at a time across every log in this process; the file is opened for each write
    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    private readonly string _filePath;
    private readonly ILogger<JsonLinesErrorLog>? _logger;

    public JsonLinesErrorLog(string? filePath = null, ILogger<JsonLinesErrorLog>? logger = null)
    {
        _filePath = filePath ?? DefaultFilePath;
        _logger = logger;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Raider",
        "errors.jsonl");

    public string FilePath => _filePath;

    public async Task CollectAsync(IReadOnlyList<CollectedError> errors, CancellationToken cancellationToken = default)
    {
        if (errors.Count == 0)
        {
            return;
        }

        // Written whatever the Run's token says: a stopped Run's errors are still worth keeping
        await WriteLock.WaitAsync(CancellationToken.None);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var logged = await LoggedAsync(errors.Select(e => DayOf(e.At)).ToHashSet());
            var fresh = errors.Where(error => logged.Add(Repeat(error.AccountId, error.Key, error.At))).ToList();
            if (fresh.Count < errors.Count)
            {
                _logger?.LogDebug("{Count} error(s) already in the error log today were not written again", errors.Count - fresh.Count);
            }

            var lines = fresh.Select(error => JsonSerializer.Serialize(Line.From(error), JsonOptions));
            await File.AppendAllLinesAsync(_filePath, lines, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Could not write {Count} error(s) to the error log {Path}: {Error}", errors.Count, _filePath, ex.Message);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    /// <summary>What makes an error a repeat: the same Account, the same error and the same UTC day.</summary>
    private static string Repeat(string accountId, string key, DateTimeOffset at) => $"{accountId}|{DayOf(at)}|{key}";

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    /// <summary>
    /// The errors already in the log on <paramref name="days"/>, as <see cref="Repeat"/>s. The file is read again for each
    /// write (under the lock), so Runs of other Instances are seen too; lines that can't be read are passed over.
    /// </summary>
    private async Task<HashSet<string>> LoggedAsync(IReadOnlySet<DateOnly> days)
    {
        var logged = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(_filePath))
        {
            return logged;
        }

        foreach (var text in await File.ReadAllLinesAsync(_filePath, CancellationToken.None))
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(text) && JsonSerializer.Deserialize<Line>(text, JsonOptions) is { } line
                    && days.Contains(DayOf(line.At)))
                {
                    logged.Add(Repeat(line.AccountId, line.Key, line.At));
                }
            }
            catch (JsonException)
            {
                // A line cut short by a crash
            }
        }

        return logged;
    }

    /// <summary>Reads every error in the log, oldest first; lines that can't be read are passed over.</summary>
    public async Task<IReadOnlyList<CollectedError>> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return Array.Empty<CollectedError>();
        }

        var errors = new List<CollectedError>();
        foreach (var text in await File.ReadAllLinesAsync(_filePath, cancellationToken))
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(text) && JsonSerializer.Deserialize<Line>(text, JsonOptions) is { } line)
                {
                    errors.Add(line.ToError());
                }
            }
            catch (JsonException)
            {
                // A line cut short by a crash; the rest are still good
            }
        }

        return errors;
    }

    /// <summary>One line of the file: the error plus its <see cref="CollectedError.Key"/>, written out for grouping.</summary>
    private sealed record Line(
        DateTimeOffset At,
        CollectedErrorKind Kind,
        string Key,
        string RunId,
        string AccountId,
        string GameBuild,
        string? ChoreId,
        string? ChoreName,
        string Message,
        string? SnapshotPath)
    {
        public static Line From(CollectedError error) =>
            new(error.At, error.Kind, error.Key, error.RunId, error.AccountId, error.GameBuild, error.ChoreId,
                error.ChoreName, error.Message, error.SnapshotPath);

        public CollectedError ToError() =>
            new(At, Kind, RunId, AccountId, GameBuild, ChoreId, ChoreName, Message, SnapshotPath);
    }
}
