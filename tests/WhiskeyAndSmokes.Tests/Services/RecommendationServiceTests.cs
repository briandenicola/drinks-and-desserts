using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using WhiskeyAndSmokes.Api;
using WhiskeyAndSmokes.Api.Models;
using WhiskeyAndSmokes.Api.Services;
using Xunit;

namespace WhiskeyAndSmokes.Tests.Services;

public class RecommendationServiceTests
{
    private readonly ICosmosDbService _cosmosDb;
    private readonly IBlobStorageService _blobStorage;
    private readonly ILogger<RecommendationService> _logger;
    private readonly IOptions<AiFoundryOptions> _foundryOptions;
    private readonly RecommendationService _service;

    public RecommendationServiceTests()
    {
        _cosmosDb = Substitute.For<ICosmosDbService>();
        _blobStorage = Substitute.For<IBlobStorageService>();
        _logger = Substitute.For<ILogger<RecommendationService>>();
        
        // Configure foundry options to be unconfigured (so we don't try to call AI)
        _foundryOptions = Substitute.For<IOptions<AiFoundryOptions>>();
        _foundryOptions.Value.Returns(new AiFoundryOptions());
        
        var aiModels = Substitute.For<IAiModelSettingsService>();
        aiModels.Fallback.Returns(AiModelSelection.Empty);
        aiModels.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(AiModelSelection.Empty);
        _service = new RecommendationService(_cosmosDb, _blobStorage, _logger, _foundryOptions, aiModels);
    }

    [Fact]
    public async Task BuildUserProfile_WithNullItemType_NormalizesToCustom()
    {
        // Arrange
        var userId = "test-user";
        var items = new List<Item>
        {
            new()
            {
                Id = "item-1",
                UserId = userId,
                Name = "Legacy Item 1",
                Type = null!, // Null type - the bug scenario
                UserRating = 4.5
            },
            new()
            {
                Id = "item-2",
                UserId = userId,
                Name = "Legacy Item 2",
                Type = "", // Blank type - also should be normalized
                UserRating = 4.0
            },
            new()
            {
                Id = "item-3",
                UserId = userId,
                Name = "Normal Whiskey",
                Type = ItemType.Whiskey,
                UserRating = 5.0
            }
        };

        _cosmosDb.QueryAsync<Item>("items", userId, Arg.Any<string?>())
            .Returns((items, (string?)null));

        // Act - this used to throw ArgumentNullException when Type was null
        var profile = await _service.BuildUserProfileAsync(userId);

        // Assert
        profile.Should().NotBeNull();
        profile.UserId.Should().Be(userId);
        profile.TotalRatedItems.Should().Be(3);
        
        // Verify the null/blank types are grouped under Custom
        profile.ItemTypePreferences.Should().ContainKey(ItemType.Custom);
        profile.ItemTypePreferences[ItemType.Custom].Count.Should().Be(2);
        
        // Verify normal types are preserved
        profile.ItemTypePreferences.Should().ContainKey(ItemType.Whiskey);
        profile.ItemTypePreferences[ItemType.Whiskey].Count.Should().Be(1);
        
        // Verify top rated items have normalized types
        var topRatedCustomItems = profile.TopRatedItems.Where(i => i.Type == ItemType.Custom).ToList();
        topRatedCustomItems.Should().HaveCount(2);
        topRatedCustomItems.Should().Contain(i => i.Name == "Legacy Item 1");
        topRatedCustomItems.Should().Contain(i => i.Name == "Legacy Item 2");
    }

    [Fact]
    public async Task BuildUserProfile_WithOnlyNullTypes_DoesNotThrow()
    {
        // Arrange
        var userId = "test-user";
        var items = new List<Item>
        {
            new()
            {
                Id = "item-1",
                UserId = userId,
                Name = "Legacy Item 1",
                Type = null!, // All null types
                UserRating = 4.5
            },
            new()
            {
                Id = "item-2",
                UserId = userId,
                Name = "Legacy Item 2",
                Type = null!,
                UserRating = 4.0
            }
        };

        _cosmosDb.QueryAsync<Item>("items", userId, Arg.Any<string?>())
            .Returns((items, (string?)null));

        // Act
        var profile = await _service.BuildUserProfileAsync(userId);

        // Assert
        profile.Should().NotBeNull();
        profile.ItemTypePreferences.Should().ContainKey(ItemType.Custom);
        profile.ItemTypePreferences[ItemType.Custom].Count.Should().Be(2);
        profile.ItemTypePreferences[ItemType.Custom].TopRated.Should().Contain("Legacy Item 1");
        profile.ItemTypePreferences[ItemType.Custom].TopRated.Should().Contain("Legacy Item 2");
    }

    [Fact]
    public async Task BuildUserProfile_WithNoRatedItems_ReturnsEmptyProfile()
    {
        // Arrange
        var userId = "test-user";
        var items = new List<Item>
        {
            new()
            {
                Id = "item-1",
                UserId = userId,
                Name = "Unrated Item",
                Type = ItemType.Whiskey,
                UserRating = null // No rating
            }
        };

        _cosmosDb.QueryAsync<Item>("items", userId, Arg.Any<string?>())
            .Returns((items, (string?)null));

        // Act
        var profile = await _service.BuildUserProfileAsync(userId);

        // Assert
        profile.Should().NotBeNull();
        profile.TotalRatedItems.Should().Be(0);
        profile.ItemTypePreferences.Should().BeEmpty();
        profile.TopRatedItems.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildUserProfile_WithMixedTypes_GroupsCorrectly()
    {
        // Arrange
        var userId = "test-user";
        var items = new List<Item>
        {
            new()
            {
                Id = "item-1",
                UserId = userId,
                Name = "Whiskey 1",
                Type = ItemType.Whiskey,
                UserRating = 4.5
            },
            new()
            {
                Id = "item-2",
                UserId = userId,
                Name = "Whiskey 2",
                Type = ItemType.Whiskey,
                UserRating = 4.0
            },
            new()
            {
                Id = "item-3",
                UserId = userId,
                Name = "Cigar 1",
                Type = ItemType.Cigar,
                UserRating = 5.0
            },
            new()
            {
                Id = "item-4",
                UserId = userId,
                Name = "Legacy Item",
                Type = null!,
                UserRating = 3.5
            }
        };

        _cosmosDb.QueryAsync<Item>("items", userId, Arg.Any<string?>())
            .Returns((items, (string?)null));

        // Act
        var profile = await _service.BuildUserProfileAsync(userId);

        // Assert
        profile.Should().NotBeNull();
        profile.TotalRatedItems.Should().Be(4);
        
        profile.ItemTypePreferences.Should().HaveCount(3);
        profile.ItemTypePreferences[ItemType.Whiskey].Count.Should().Be(2);
        profile.ItemTypePreferences[ItemType.Cigar].Count.Should().Be(1);
        profile.ItemTypePreferences[ItemType.Custom].Count.Should().Be(1);
        
        // Verify average ratings per type
        profile.ItemTypePreferences[ItemType.Whiskey].AverageRating.Should().Be(4.25);
        profile.ItemTypePreferences[ItemType.Cigar].AverageRating.Should().Be(5.0);
        profile.ItemTypePreferences[ItemType.Custom].AverageRating.Should().Be(3.5);
    }

    [Fact]
    public async Task BuildUserProfile_IncludesLowestRatedItems()
    {
        var userId = "test-user";
        var items = new List<Item>
        {
            new() { Id = "1", UserId = userId, Name = "Loved", Type = ItemType.Whiskey, UserRating = 5.0 },
            new() { Id = "2", UserId = userId, Name = "Meh", Type = ItemType.Whiskey, UserRating = 3.0 },
            new() { Id = "3", UserId = userId, Name = "Disliked", Type = ItemType.Wine, UserRating = 2.0 },
            new() { Id = "4", UserId = userId, Name = "Hated", Type = ItemType.Wine, UserRating = 1.0 }
        };
        _cosmosDb.QueryAsync<Item>("items", userId, Arg.Any<string?>())
            .Returns((items, (string?)null));

        var profile = await _service.BuildUserProfileAsync(userId);

        profile.LowRatedItems.Select(i => i.Name).Should().Equal("Hated", "Disliked");
    }

    private static UserRatingProfile SampleProfile() => new()
    {
        UserId = "test-user",
        TotalRatedItems = 1,
        AverageRating = 4.5,
        TopRatedItems = [new RatedItemSummary { Name = "Lagavulin 16", Type = ItemType.Whiskey, Rating = 4.5 }]
    };

    [Fact]
    public void BuildPrompt_WithoutTasteOrMemory_OmitsThoseSections()
    {
        var prompt = RecommendationService.BuildPrompt(SampleProfile(), new RecommendationRequest(), null, new UserPreferences(), null);

        prompt.Should().NotContain("Standing Taste Preferences");
        prompt.Should().NotContain("Recommendation Memory");
        prompt.Should().NotContain("Lowest Rated Items");
    }

    [Fact]
    public void BuildPrompt_IncludesStandingLikesAndDislikes()
    {
        var taste = new UserPreferences { TasteLikes = ["peated scotch"], TasteDislikes = ["coconut", "anything too sweet"] };

        var prompt = RecommendationService.BuildPrompt(SampleProfile(), new RecommendationRequest(), null, taste, null);

        prompt.Should().Contain("## User's Standing Taste Preferences");
        prompt.Should().Contain("- peated scotch");
        prompt.Should().Contain("- coconut");
        prompt.Should().Contain("- anything too sweet");
        prompt.Should().Contain("do not recommend anything that matches");
    }

    [Fact]
    public void BuildPrompt_IncludesRememberedAndDismissedItems()
    {
        var memory = new RecommendationMemory
        {
            UserId = "test-user",
            Entries =
            [
                new() { Name = "Ardbeg 10", Type = "whiskey", Brand = "Ardbeg", TimesRecommended = 2, LastRecommendedAt = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc) },
                new() { Name = "Malibu", Type = "rum", Dismissed = true, DismissedAt = DateTime.UtcNow }
            ]
        };

        var prompt = RecommendationService.BuildPrompt(SampleProfile(), new RecommendationRequest(), null, null, memory);

        prompt.Should().Contain("- Ardbeg 10 (whiskey, Ardbeg) — last suggested 2026-11-20, suggested 2 times");
        prompt.Should().Contain("Do not repeat these.");
        prompt.Should().Contain("- Malibu (rum)");
        prompt.Should().Contain("Never recommend these again");
    }

    [Fact]
    public void BuildPrompt_WithMenu_AllowsRepeatsFromTheMenu()
    {
        var memory = new RecommendationMemory { Entries = [new() { Name = "Ardbeg 10", TimesRecommended = 1 }] };

        var prompt = RecommendationService.BuildPrompt(SampleProfile(), new RecommendationRequest(), ["Ardbeg 10", "Oban 14"], null, memory);

        prompt.Should().Contain("repeating one of these is fine when it is on the menu");
        prompt.Should().NotContain("Do not repeat these.");
    }

    [Fact]
    public void ApplyMemory_DropsDismissedAndFlagsRepeats()
    {
        var memory = new RecommendationMemory
        {
            Entries =
            [
                new() { Name = "Ardbeg 10", TimesRecommended = 1 },
                new() { Name = "Malibu", Dismissed = true }
            ]
        };
        var recs = new List<RecommendedItem>
        {
            new() { Name = " ardbeg 10 " },
            new() { Name = "MALIBU" },
            new() { Name = "Talisker 10" }
        };

        RecommendationService.ApplyMemory(recs, memory);

        recs.Select(r => r.Name).Should().Equal(" ardbeg 10 ", "Talisker 10");
        recs[0].PreviouslyRecommended.Should().BeTrue();
        recs[1].PreviouslyRecommended.Should().BeFalse();
    }

    [Fact]
    public void Remember_AddsNewEntriesAndBumpsExistingOnes()
    {
        var first = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var memory = new RecommendationMemory
        {
            Entries = [new() { Name = "Ardbeg 10", TimesRecommended = 1, FirstRecommendedAt = first, LastRecommendedAt = first }]
        };
        var now = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);

        RecommendationService.Remember(memory,
            [new RecommendedItem { Name = "ardbeg 10" }, new RecommendedItem { Name = "Talisker 10", Type = "whiskey", Brand = "Talisker" }], now);

        memory.Entries.Should().HaveCount(2);
        var ardbeg = memory.Entries.Single(e => e.Name == "Ardbeg 10");
        ardbeg.TimesRecommended.Should().Be(2);
        ardbeg.FirstRecommendedAt.Should().Be(first);
        ardbeg.LastRecommendedAt.Should().Be(now);
        memory.Entries.Single(e => e.Name == "Talisker 10").TimesRecommended.Should().Be(1);
    }

    [Fact]
    public void Remember_OverCapacity_DropsOldestSuggestionsButKeepsDismissals()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var memory = new RecommendationMemory
        {
            Entries = Enumerable.Range(0, RecommendationMemory.MaxEntries)
                .Select(i => new RecommendationMemoryEntry { Name = $"Item {i}", TimesRecommended = 1, LastRecommendedAt = start.AddMinutes(i) })
                .ToList()
        };
        memory.Entries[0].Dismissed = true; // the oldest entry, but dismissed
        memory.Entries[0].DismissedAt = start;

        RecommendationService.Remember(memory, [new RecommendedItem { Name = "Brand New" }], start.AddDays(30));

        memory.Entries.Should().HaveCount(RecommendationMemory.MaxEntries);
        memory.Entries.Should().Contain(e => e.Name == "Item 0");
        memory.Entries.Should().Contain(e => e.Name == "Brand New");
        memory.Entries.Should().NotContain(e => e.Name == "Item 1");
    }

    [Fact]
    public async Task DismissRecommendation_NewItem_IsStoredAsDismissed()
    {
        RecommendationMemory? saved = null;
        _cosmosDb.UpsertAsync("recommendation-memory", Arg.Any<RecommendationMemory>(), "test-user")
            .Returns(call => saved = call.ArgAt<RecommendationMemory>(1));

        var memory = await _service.DismissRecommendationAsync("test-user", new DismissRecommendationRequest { Name = " Malibu ", Type = "rum" });

        saved.Should().NotBeNull();
        saved!.Id.Should().Be("test-user");
        saved.PartitionKey.Should().Be("test-user");
        var entry = memory.Entries.Should().ContainSingle().Subject;
        entry.Name.Should().Be("Malibu");
        entry.Dismissed.Should().BeTrue();
        entry.TimesRecommended.Should().Be(0);
    }

    [Fact]
    public async Task DismissRecommendation_ExistingItem_MarksItInsteadOfDuplicating()
    {
        var existing = new RecommendationMemory
        {
            Id = "test-user",
            UserId = "test-user",
            Entries = [new() { Name = "Malibu", TimesRecommended = 3 }]
        };
        _cosmosDb.GetAsync<RecommendationMemory>("recommendation-memory", "test-user", "test-user").Returns(existing);

        var memory = await _service.DismissRecommendationAsync("test-user", new DismissRecommendationRequest { Name = "malibu" });

        var entry = memory.Entries.Should().ContainSingle().Subject;
        entry.Dismissed.Should().BeTrue();
        entry.TimesRecommended.Should().Be(3);
    }

    [Fact]
    public async Task RemoveRecommendationMemoryEntry_RemovesOnlyThatEntry()
    {
        var existing = new RecommendationMemory
        {
            Id = "test-user",
            UserId = "test-user",
            Entries = [new() { Id = "a", Name = "Keep" }, new() { Id = "b", Name = "Forget" }]
        };
        _cosmosDb.GetAsync<RecommendationMemory>("recommendation-memory", "test-user", "test-user").Returns(existing);

        await _service.RemoveRecommendationMemoryEntryAsync("test-user", "b");

        await _cosmosDb.Received(1).UpsertAsync("recommendation-memory",
            Arg.Is<RecommendationMemory>(m => m.Entries.Count == 1 && m.Entries[0].Name == "Keep"), "test-user");
    }

    [Fact]
    public async Task ClearRecommendationMemory_DeletesTheDocument()
    {
        _cosmosDb.GetAsync<RecommendationMemory>("recommendation-memory", "test-user", "test-user")
            .Returns(new RecommendationMemory { Id = "test-user", UserId = "test-user" });

        await _service.ClearRecommendationMemoryAsync("test-user");

        await _cosmosDb.Received(1).DeleteAsync("recommendation-memory", "test-user", "test-user");
    }
}
