namespace Raider.Core.Services;

using Raider.Core.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Where the errors of every Run are collected, so they can be looked at together later.
/// </summary>
public interface IErrorLog
{
    /// <summary>Adds <paramref name="errors"/> to the log. Never throws: a Run never fails for want of its log.</summary>
    Task CollectAsync(IReadOnlyList<CollectedError> errors, CancellationToken cancellationToken = default);
}

/// <summary>
/// The error log as a JSON Lines file, one <see cref="CollectedError"/> per line, appended to and never rewritten:
/// <c>%LOCALAPPDATA%\Raider\errors.jsonl</c> by default. Several Instances' Runs can write to it at once.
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
            var lines = errors.Select(error => JsonSerializer.Serialize(Line.From(error), JsonOptions));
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
