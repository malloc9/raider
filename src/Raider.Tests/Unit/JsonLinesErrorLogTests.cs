namespace Raider.Tests.Unit;

/// <summary>
/// The error log file: one JSON line per error, appended across Runs and Instances.
/// </summary>
public sealed class JsonLinesErrorLogTests
{
    private readonly string _filePath = Path.Combine(Path.GetTempPath(), "raider-error-log-tests", Guid.NewGuid().ToString(), "errors.jsonl");

    private static CollectedError Error(string message, CollectedErrorKind kind = CollectedErrorKind.Failed, string? snapshot = null) =>
        new(DateTimeOffset.Parse("2026-12-08T10:00:00Z"), kind, "run-1", "account-1", "7.20.0",
            "collect-gem-mine", "Collect Gem Mine", message, snapshot);

    [Fact]
    public async Task Collect_AppendsOneLinePerError_AcrossCalls()
    {
        var log = new JsonLinesErrorLog(_filePath);

        await log.CollectAsync(new[] { Error("first"), Error("second", CollectedErrorKind.Problem) });
        await log.CollectAsync(new[] { Error("third", snapshot: @"C:\logs\snap.json") });

        File.ReadAllLines(_filePath).Should().HaveCount(3);
        var read = await log.ReadAllAsync();
        read.Select(e => e.Message).Should().Equal("first", "second", "third");
        read[1].Kind.Should().Be(CollectedErrorKind.Problem);
        read[2].SnapshotPath.Should().Be(@"C:\logs\snap.json");
        read[0].Should().Be(Error("first"));
    }

    [Fact]
    public async Task EachLine_CarriesTheGroupingKey_AndReadableKind()
    {
        var log = new JsonLinesErrorLog(_filePath);

        await log.CollectAsync(new[] { Error("2 left", CollectedErrorKind.BrokenByGameUpdate) });

        using var line = JsonDocument.Parse(File.ReadAllLines(_filePath).Single());
        line.RootElement.GetProperty("kind").GetString().Should().Be("brokenByGameUpdate");
        line.RootElement.GetProperty("key").GetString().Should().Be("collect-gem-mine|BrokenByGameUpdate|# left");
        line.RootElement.TryGetProperty("snapshotPath", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrentRuns_LoseNoLines()
    {
        var log = new JsonLinesErrorLog(_filePath);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => log.CollectAsync(new[] { Error($"error {i}") })));

        (await log.ReadAllAsync()).Should().HaveCount(20);
    }

    [Fact]
    public async Task LogThatCannotBeWritten_DoesNotThrow()
    {
        // A folder where the file should be
        Directory.CreateDirectory(_filePath);
        var log = new JsonLinesErrorLog(_filePath);

        var act = () => log.CollectAsync(new[] { Error("lost") });

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task UnreadableLine_IsPassedOver()
    {
        var log = new JsonLinesErrorLog(_filePath);
        await log.CollectAsync(new[] { Error("good") });
        await File.AppendAllTextAsync(_filePath, "{\"at\":\"2026-12\n");

        (await log.ReadAllAsync()).Should().ContainSingle().Which.Message.Should().Be("good");
    }

    [Fact]
    public async Task NoLogYet_ReadsAsEmpty()
    {
        (await new JsonLinesErrorLog(_filePath).ReadAllAsync()).Should().BeEmpty();
    }
}
