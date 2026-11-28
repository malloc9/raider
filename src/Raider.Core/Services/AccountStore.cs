namespace Raider.Core.Services;

using System.Text.Json;
using System.Text.Json.Serialization;
using Raider.Core.Models;

/// <summary>
/// Persists the player's Accounts and their Routines.
/// </summary>
public interface IAccountStore
{
    Task<IReadOnlyList<Account>> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(IReadOnlyList<Account> accounts, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stores Accounts as JSON in roaming app data (ADR 0002): %APPDATA%\Raider\raider-settings.json.
/// Only the Plarium login (an email/username used to pick a remembered login) is stored, never a password.
/// </summary>
public sealed class JsonAccountStore : IAccountStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new RoutineConverter(), new JsonStringEnumConverter() }
    };

    private readonly string _filePath;

    public JsonAccountStore(string? filePath = null)
    {
        _filePath = filePath ?? DefaultFilePath;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Raider",
        "raider-settings.json");

    public async Task<IReadOnlyList<Account>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return Array.Empty<Account>();
        }

        await using var stream = File.OpenRead(_filePath);
        var settings = await JsonSerializer.DeserializeAsync<SettingsFile>(stream, JsonOptions, cancellationToken);
        return settings?.Accounts ?? new List<Account>();
    }

    public async Task SaveAsync(IReadOnlyList<Account> accounts, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);

        // Write to a temp file then replace, so a crash never leaves a half-written settings file
        var tempPath = _filePath + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, new SettingsFile { Accounts = accounts.ToList() }, JsonOptions, cancellationToken);
        }

        File.Move(tempPath, _filePath, overwrite: true);
    }

    private sealed class SettingsFile
    {
        public List<Account> Accounts { get; set; } = new();
    }

    /// <summary>
    /// Reads a saved Routine, leaving out any Chore whose type Raider no longer has, so removing a Chore never makes
    /// the saved Accounts unreadable; the Routine is written back without it on the next save.
    /// </summary>
    private sealed class RoutineConverter : JsonConverter<Routine>
    {
        public override Routine Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var saved = JsonSerializer.Deserialize<SavedRoutine>(ref reader, options);
            var chores = (saved?.Chores ?? new List<SavedChore>())
                .Where(c => Enum.TryParse<ChoreType>(c.Type, ignoreCase: false, out var type) && Enum.IsDefined(type))
                .Select(c => new Chore(c.Id, c.Name, Enum.Parse<ChoreType>(c.Type!)))
                .ToList();
            return new Routine(chores);
        }

        public override void Write(Utf8JsonWriter writer, Routine value, JsonSerializerOptions options)
        {
            var saved = new SavedRoutine
            {
                Chores = value.Chores.Select(c => new SavedChore { Id = c.Id, Name = c.Name, Type = c.Type.ToString() }).ToList()
            };
            JsonSerializer.Serialize(writer, saved, options);
        }

        private sealed class SavedRoutine
        {
            public List<SavedChore> Chores { get; set; } = new();
        }

        private sealed class SavedChore
        {
            public string Id { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string? Type { get; set; }
        }
    }
}
