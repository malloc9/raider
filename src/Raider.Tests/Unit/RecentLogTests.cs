namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Ipc;
using Xunit;

/// <summary>The plugin's latest log lines, as a failure snapshot shows them.</summary>
public sealed class RecentLogTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 21, 21, 26, 46, 120, TimeSpan.FromHours(1));

    [Fact]
    public void Latest_ShowsTimeInUtcLevelAndMessage()
    {
        var log = new RecentLog();
        log.Add(At, "Warning", "the Portal is blocked");

        log.Latest(50).Should().Be("20:26:46.120Z [Warning] the Portal is blocked");
    }

    [Fact]
    public void Latest_GivesTheNewestEntriesOldestFirst()
    {
        var log = Filled(new RecentLog(), 5);

        Messages(log.Latest(2)).Should().Equal("4", "5");
    }

    [Fact]
    public void Add_DropsTheOldestEntriesPastTheCapacity()
    {
        var log = Filled(new RecentLog(capacity: 3), 5);

        Messages(log.Latest(50)).Should().Equal("3", "4", "5");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Latest_IsEmptyWhenNoEntriesAreWanted(int maxEntries) =>
        Filled(new RecentLog(), 3).Latest(maxEntries).Should().BeEmpty();

    [Fact]
    public void Latest_IsEmptyBeforeAnythingIsLogged() =>
        new RecentLog().Latest(50).Should().BeEmpty();

    private static RecentLog Filled(RecentLog log, int count)
    {
        for (var i = 1; i <= count; i++)
        {
            log.Add(At, "Info", i.ToString());
        }

        return log;
    }

    private static IEnumerable<string> Messages(string text) => text.Split('\n').Select(line => line.Split("] ")[1]);
}
