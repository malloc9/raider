namespace Raider.Tests.Unit;

using Raider.Core.Models;
using Xunit;
using FluentAssertions;

public sealed class ResourceChangesTests
{
    [Fact]
    public void Read_TakesTheResourcesObject()
    {
        var resources = ResourceChanges.Read("""{"isInGame":true,"resources":{"Energy":120,"Silver":5000.0}}""");

        resources.Should().BeEquivalentTo(new Dictionary<string, double> { ["Energy"] = 120, ["Silver"] = 5000 });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"resources":null}""")]
    [InlineData("not json")]
    public void Read_NoResources_IsNull(string? json)
    {
        ResourceChanges.Read(json).Should().BeNull();
    }

    [Fact]
    public void Between_KeepsOnlyWhatChanged()
    {
        var before = new Dictionary<string, double> { ["Energy"] = 200, ["Silver"] = 1000, ["Gem"] = 50, ["Token"] = 3 };
        var after = new Dictionary<string, double> { ["Energy"] = 40, ["Silver"] = 26000, ["Gem"] = 50, ["AutoBattleTicket"] = 2 };

        ResourceChanges.Between(before, after).Should().BeEquivalentTo(new Dictionary<string, double>
        {
            ["Energy"] = -160,
            ["Silver"] = 25000,
            ["Token"] = -3,
            ["AutoBattleTicket"] = 2,
        });
    }

    [Fact]
    public void Between_EitherSideUnknown_IsNull()
    {
        var some = new Dictionary<string, double> { ["Energy"] = 1 };

        ResourceChanges.Between(null, some).Should().BeNull();
        ResourceChanges.Between(some, null).Should().BeNull();
    }
}
