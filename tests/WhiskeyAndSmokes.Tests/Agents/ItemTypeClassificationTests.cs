using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using WhiskeyAndSmokes.Api.Agents;
using WhiskeyAndSmokes.Api.Models;
using Xunit;

namespace WhiskeyAndSmokes.Tests.Agents;

public class ItemTypeClassificationTests
{
    [Fact]
    public void ItemTypeAll_IncludesOyster()
    {
        ItemType.All.Should().Contain(ItemType.Oyster);
        ItemType.Oyster.Should().Be("oyster");
    }

    [Theory]
    [InlineData("oyster", "oyster")]
    [InlineData("Oysters", "oyster")]
    [InlineData("Oysters Rockefeller", "oyster")]
    [InlineData("latte", "latte")]
    [InlineData("cold-brew", "cold-brew")]
    [InlineData("Cold Brew", "cold-brew")]
    [InlineData("pour over", "pour-over")]
    [InlineData("espresso", "espresso")]
    [InlineData("bourbon", "whiskey")]
    [InlineData("tiramisu", "dessert")]
    [InlineData("something else", "custom")]
    [InlineData(null, "custom")]
    public void NormalizeType_MapsToCanonicalType(string? input, string expected)
    {
        WorkflowAgentService.NormalizeType(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("Half dozen Kumamotos at the oyster bar, amazing")]
    [InlineData("Wellfleet on the half shell")]
    [InlineData("oysters!")]
    public void LocalExtraction_DetectsOysters(string note)
    {
        var capture = new Capture { UserId = "u1", UserNote = note };

        var items = LocalExtraction.Process(capture, NullLogger.Instance);

        items.Should().Contain(i => i.Type == ItemType.Oyster);
    }

    [Fact]
    public void LocalExtraction_DoesNotFlagUnrelatedNote()
    {
        var capture = new Capture { UserId = "u1", UserNote = "This belongs to my brother, a nice Lagavulin" };

        var items = LocalExtraction.Process(capture, NullLogger.Instance);

        items.Should().NotContain(i => i.Type == ItemType.Oyster);
    }
}
