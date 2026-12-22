namespace Raider.Plugin.Ipc;

/// <summary>
/// The plugin's latest log lines, kept in memory so a failure snapshot can show what led up to the failure. Holds the
/// newest <c>capacity</c> entries; written and read from any thread.
/// </summary>
internal sealed class RecentLog
{
    private readonly object _lock = new();
    private readonly Queue<string> _entries = new();
    private readonly int _capacity;

    public RecentLog(int capacity = 500)
    {
        _capacity = capacity;
    }

    public void Add(DateTimeOffset at, string level, string? message)
    {
        var entry = $"{at.UtcDateTime:HH:mm:ss.fff}Z [{level}] {message}";
        lock (_lock)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity)
            {
                _entries.Dequeue();
            }
        }
    }

    /// <summary>The newest <paramref name="maxEntries"/> entries, oldest first, one per line; empty when there are none.</summary>
    public string Latest(int maxEntries)
    {
        lock (_lock)
        {
            return string.Join("\n", _entries.Skip(Math.Max(0, _entries.Count - Math.Max(0, maxEntries))));
        }
    }
}
