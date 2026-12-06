using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Azure.AI.Projects;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using WhiskeyAndSmokes.Api.Models;

namespace WhiskeyAndSmokes.Api.Services;

public class RecommendationService : IRecommendationService
{
    private readonly ICosmosDbService _cosmosDb;
    private readonly IBlobStorageService _blobStorage;
    private readonly ILogger<RecommendationService> _logger;
    private readonly AiFoundryOptions _foundryOptions;
    private readonly IAiModelSettingsService _aiModels;
    private readonly bool _isFoundryConfigured;

    public RecommendationService(
        ICosmosDbService cosmosDb,
        IBlobStorageService blobStorage,
        ILogger<RecommendationService> logger,
        IOptions<AiFoundryOptions> foundryOptions,
        IAiModelSettingsService aiModels)
    {
        _cosmosDb = cosmosDb;
        _blobStorage = blobStorage;
        _logger = logger;
        _foundryOptions = foundryOptions.Value;
        _aiModels = aiModels;
        _isFoundryConfigured = !string.IsNullOrEmpty(_foundryOptions.ProjectEndpoint);
    }

    private static readonly TimeSpan AiTimeout = TimeSpan.FromSeconds(90);
    private const string ThreadsContainerName = "recommendation-threads";
    private const string MemoryContainerName = "recommendation-memory";
    private const string UsersContainerName = "users";

    /// <summary>How many remembered / dismissed entries are put in front of the model.</summary>
    private const int MemoryPromptEntries = 40;

    private static string NormalizeItemType(string? type)
    {
        return string.IsNullOrWhiteSpace(type) ? ItemType.Custom : type;
    }

    public async Task<RecommendationResponse> GetRecommendationsAsync(string userId, RecommendationRequest request, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("GetRecommendations");
        activity?.SetTag("user.id", userId);
        activity?.SetTag("has_menu_photo", request.MenuPhoto != null);

        _logger.LogInformation(
            "Getting recommendations for user {UserId}, hasMenuPhoto={HasMenuPhoto}, preferences={Preferences}",
            userId, request.MenuPhoto != null, request.Preferences);

        if (!_isFoundryConfigured)
        {
            _logger.LogWarning("AI Foundry not configured — returning empty recommendations");
            return new RecommendationResponse
            {
                Reasoning = "AI Foundry is not configured. Please configure Azure AI Foundry to get personalized recommendations."
            };
        }

        // Build user profile from ratings
        var profile = await BuildUserProfileAsync(userId, cancellationToken);

        if (profile.TotalRatedItems == 0)
        {
            _logger.LogInformation("User {UserId} has no rated items yet", userId);
            return new RecommendationResponse
            {
                Reasoning = "You haven't rated any items yet. Rate some drinks or desserts to get personalized recommendations."
            };
        }

        // Extract menu items if photo provided
        List<string>? menuItems = null;
        if (!string.IsNullOrEmpty(request.MenuPhoto))
        {
            menuItems = await ExtractMenuItemsAsync(request.MenuPhoto, cancellationToken);
            _logger.LogInformation("Extracted {Count} menu items from photo", menuItems.Count);
        }

        // Standing taste preferences and the memory of earlier suggestions. Both are optional
        // context: a failure to load either must not block recommendations.
        var taste = await LoadTastePreferencesAsync(userId);
        var memory = await LoadMemoryAsync(userId);

        // Generate recommendations using AI
        var recommendations = await GenerateRecommendationsAsync(profile, request, menuItems, taste, memory, cancellationToken);

        ApplyMemory(recommendations.Recommendations, memory);
        await RememberAsync(userId, memory, recommendations.Recommendations);

        return new RecommendationResponse
        {
            Recommendations = recommendations.Recommendations,
            Reasoning = recommendations.Reasoning,
            BasedOnItems = profile.TopRatedItems.Select(i => i.Name).Take(5).ToList(),
            ExtractedMenuItems = menuItems
        };
    }

    public async Task<UserRatingProfile> BuildUserProfileAsync(string userId, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("BuildUserProfile");
        activity?.SetTag("user.id", userId);

        _logger.LogDebug("Building rating profile for user {UserId}", userId);

        var allItems = new List<Item>();
        string? token = null;
        const int maxItems = 1000;

        // Fetch user items (bounded to prevent memory exhaustion)
        do
        {
            var (items, nextToken) = await _cosmosDb.QueryAsync<Item>("items", userId, token);
            allItems.AddRange(items);
            token = nextToken;
        } while (token != null && allItems.Count < maxItems);

        // Filter to only rated items
        var ratedItems = allItems
            .Where(i => i.UserRating.HasValue && i.UserRating.Value > 0)
            .OrderByDescending(i => i.UserRating!.Value)
            .ToList();

        if (ratedItems.Count == 0)
        {
            return new UserRatingProfile
            {
                UserId = userId,
                TotalRatedItems = 0
            };
        }

        // Calculate average rating
        var avgRating = ratedItems.Average(i => i.UserRating!.Value);

        // Build type preferences
        var typePreferences = ratedItems
            .GroupBy(i => NormalizeItemType(i.Type))
            .ToDictionary(
                g => g.Key,
                g => new TypePreference
                {
                    Count = g.Count(),
                    AverageRating = g.Average(i => i.UserRating!.Value),
                    TopRated = g.OrderByDescending(i => i.UserRating!.Value)
                        .Take(3)
                        .Select(i => i.Name)
                        .ToList()
                });

        // Get top rated items (4.0+)
        var topRated = ratedItems
            .Where(i => i.UserRating!.Value >= 4.0)
            .Take(10)
            .Select(i => new RatedItemSummary
            {
                ItemId = i.Id,
                Name = i.Name,
                Type = NormalizeItemType(i.Type),
                Brand = i.Brand,
                Category = i.Category,
                Rating = i.UserRating!.Value,
                Details = i.Details.HasValue ? i.Details.Value.ToString() : null,
                AiSummary = i.AiSummary
            })
            .ToList();

        // Lowest rated items (2.0 and below), worst first — what to steer away from
        var lowRated = ratedItems
            .Where(i => i.UserRating!.Value <= 2.0)
            .OrderBy(i => i.UserRating!.Value)
            .Take(10)
            .Select(i => new RatedItemSummary
            {
                ItemId = i.Id,
                Name = i.Name,
                Type = NormalizeItemType(i.Type),
                Brand = i.Brand,
                Category = i.Category,
                Rating = i.UserRating!.Value
            })
            .ToList();

        _logger.LogInformation(
            "Built profile for user {UserId}: {TotalRated} rated items, avg={AvgRating:F2}, topRated={TopRatedCount}",
            userId, ratedItems.Count, avgRating, topRated.Count);

        return new UserRatingProfile
        {
            UserId = userId,
            TopRatedItems = topRated,
            LowRatedItems = lowRated,
            ItemTypePreferences = typePreferences,
            AverageRating = avgRating,
            TotalRatedItems = ratedItems.Count
        };
    }

    public async Task<List<string>> ExtractMenuItemsAsync(string photoUrl, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("ExtractMenuItems");
        activity?.SetTag("photo.url", photoUrl);

        if (!_isFoundryConfigured)
        {
            _logger.LogWarning("AI Foundry not configured — cannot extract menu items");
            return [];
        }

        try
        {
            _logger.LogInformation("Extracting menu items from photo: {PhotoUrl}", photoUrl);

            var models = await _aiModels.GetEffectiveAsync();
            if (string.IsNullOrEmpty(models.VisionModel))
            {
                _logger.LogWarning("No vision model configured (Admin → Foundry) — cannot extract menu items");
                return [];
            }

            var credential = CredentialFactory.Create();
            var projectClient = new AIProjectClient(new Uri(_foundryOptions.ProjectEndpoint), credential);
            var chatClient = projectClient.OpenAI.GetChatClient(models.VisionModel).AsIChatClient();

            // Download the photo
            var photoBytes = await _blobStorage.DownloadAsync(photoUrl);
            if (photoBytes == null)
            {
                _logger.LogWarning("Could not download photo from {PhotoUrl}", photoUrl);
                return [];
            }

            var prompt = @"You are a menu analyst. Analyze this photo of a menu and extract all drink and dessert items listed.

For each item, provide:
1. The exact name as it appears on the menu
2. The type (whiskey, wine, cocktail, vodka, gin, cigar, dessert, oyster, coffee, espresso, latte, etc.)
3. Any visible brand, vintage, or category information

Return ONLY a JSON array of strings, where each string is the full item listing as it appears on the menu.
Example: [""Macallan 18 Year Whiskey"", ""Cabernet Sauvignon 2019"", ""Espresso Martini""]

If no items are visible or the photo is not of a menu, return an empty array: []";

            var messages = new List<ChatMessage>
            {
                new(ChatRole.User, [
                    new TextContent(prompt),
                    new DataContent(photoBytes, "image/jpeg")
                ])
            };

            var response = await chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);
            var content = response.Text ?? "[]";
            _logger.LogDebug("Menu extraction response: {Response}", content);

            // Parse JSON response (strip markdown code fences if present)
            var items = JsonSerializer.Deserialize<List<string>>(StripMarkdownCodeFences(content)) ?? [];

            activity?.SetTag("items.count", items.Count);
            _logger.LogInformation("Extracted {Count} menu items", items.Count);

            return items;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract menu items from photo");
            return [];
        }
    }

    public async Task<RecommendationThread> SaveRecommendationThreadAsync(
        string userId, RecommendationRequest request, RecommendationResponse response, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("SaveRecommendationThread");
        activity?.SetTag("user.id", userId);

        var thread = new RecommendationThread
        {
            UserId = userId,
            Request = request,
            Recommendations = response.Recommendations,
            Reasoning = response.Reasoning,
            BasedOnItems = response.BasedOnItems,
            ExtractedMenuItems = response.ExtractedMenuItems
        };

        await _cosmosDb.CreateAsync(ThreadsContainerName, thread, thread.PartitionKey);

        _logger.LogInformation("Saved recommendation thread {ThreadId} for user {UserId}", thread.Id, userId);
        return thread;
    }

    public async Task<List<RecommendationThread>> GetRecommendationThreadsAsync(string userId, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("GetRecommendationThreads");
        activity?.SetTag("user.id", userId);

        var (threads, _) = await _cosmosDb.QueryAsync<RecommendationThread>(
            ThreadsContainerName, userId, maxItems: 100, orderBy: t => t.CreatedAt, orderDescending: true);

        return threads;
    }

    public async Task<RecommendationThread?> GetRecommendationThreadAsync(string userId, string id, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("GetRecommendationThread");
        activity?.SetTag("user.id", userId);
        activity?.SetTag("thread.id", id);

        return await _cosmosDb.GetAsync<RecommendationThread>(ThreadsContainerName, id, userId);
    }

    public async Task DeleteRecommendationThreadAsync(string userId, string id, CancellationToken cancellationToken = default)
    {
        using var activity = Diagnostics.General.StartActivity("DeleteRecommendationThread");
        activity?.SetTag("user.id", userId);
        activity?.SetTag("thread.id", id);

        var existing = await _cosmosDb.GetAsync<RecommendationThread>(ThreadsContainerName, id, userId);
        if (existing == null) return;

        await _cosmosDb.DeleteAsync(ThreadsContainerName, id, userId);
    }

    /// <summary>
    /// Builds the single prompt sent to the reasoning model. Pure (no I/O) so the way taste
    /// preferences and memory reach the model can be unit tested.
    /// </summary>
    internal static string BuildPrompt(
        UserRatingProfile profile,
        RecommendationRequest request,
        List<string>? menuItems,
        UserPreferences? taste,
        RecommendationMemory? memory)
    {
        var promptBuilder = new StringBuilder();
        promptBuilder.AppendLine("You are a personalized recommendation engine for drinks and desserts.");
        promptBuilder.AppendLine();
        promptBuilder.AppendLine("## User's Rating History");
        promptBuilder.AppendLine($"Total rated items: {profile.TotalRatedItems}");
        promptBuilder.AppendLine($"Average rating: {profile.AverageRating:F2}/5.0");
        promptBuilder.AppendLine();
        promptBuilder.AppendLine("### Top Rated Items (4.0+):");
        foreach (var item in profile.TopRatedItems)
        {
            promptBuilder.AppendLine($"- {item.Name} ({item.Type}) - {item.Rating:F1} stars");
            if (!string.IsNullOrEmpty(item.Brand))
                promptBuilder.AppendLine($"  Brand: {item.Brand}");
            if (!string.IsNullOrEmpty(item.Category))
                promptBuilder.AppendLine($"  Category: {item.Category}");
            if (!string.IsNullOrEmpty(item.AiSummary))
                promptBuilder.AppendLine($"  Notes: {item.AiSummary}");
        }

        if (profile.LowRatedItems.Count > 0)
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("### Lowest Rated Items (2.0 and below) — the user did not enjoy these:");
            foreach (var item in profile.LowRatedItems)
                promptBuilder.AppendLine($"- {DescribeItem(item.Name, item.Type, item.Brand)} - {item.Rating:F1} stars");
        }

        promptBuilder.AppendLine();
        promptBuilder.AppendLine("### Type Preferences:");
        foreach (var (type, pref) in profile.ItemTypePreferences.OrderByDescending(kvp => kvp.Value.AverageRating))
        {
            promptBuilder.AppendLine($"- {type}: {pref.Count} rated, avg {pref.AverageRating:F2} stars");
            if (pref.TopRated.Any())
                promptBuilder.AppendLine($"  Favorites: {string.Join(", ", pref.TopRated)}");
        }

        if (menuItems != null && menuItems.Any())
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("## Available Menu Items:");
            foreach (var item in menuItems)
            {
                promptBuilder.AppendLine($"- {item}");
            }
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("Task: Recommend items from the menu above that match the user's preferences.");
        }
        else
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("Task: Recommend new items the user might enjoy based on their rating history.");
        }

        if (!string.IsNullOrEmpty(request.Preferences))
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine($"## User's Additional Preferences:");
            promptBuilder.AppendLine(request.Preferences);
        }

        if (request.ItemTypes != null && request.ItemTypes.Any())
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine($"## Focus on these types: {string.Join(", ", request.ItemTypes)}");
        }

        AppendTastePreferences(promptBuilder, taste);
        AppendMemory(promptBuilder, memory, hasMenu: menuItems != null && menuItems.Count > 0);

        promptBuilder.AppendLine();
        promptBuilder.AppendLine($"## Instructions:");
        promptBuilder.AppendLine($"Provide {request.Limit} recommendations in JSON format:");
        promptBuilder.AppendLine(@"{
  ""recommendations"": [
{
  ""name"": ""Item Name"",
  ""type"": ""whiskey"",
  ""brand"": ""Brand Name"",
  ""category"": ""Category"",
  ""confidence"": 0.95,
  ""reason"": ""Why you're recommending this based on user's history"",
  ""matchedFromMenu"": false
}
  ],
  ""reasoning"": ""Overall explanation of recommendation strategy""
}");

        return promptBuilder.ToString();
    }

    private static string DescribeItem(string name, string? type, string? brand)
    {
        var details = new[] { type, brand }.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        return details.Count > 0 ? $"{name} ({string.Join(", ", details)})" : name;
    }

    private static void AppendTastePreferences(StringBuilder prompt, UserPreferences? taste)
    {
        var likes = taste?.TasteLikes ?? [];
        var dislikes = taste?.TasteDislikes ?? [];
        if (likes.Count == 0 && dislikes.Count == 0) return;

        prompt.AppendLine();
        prompt.AppendLine("## User's Standing Taste Preferences");
        prompt.AppendLine("The user saved these to their profile; they apply to every request.");
        if (likes.Count > 0)
        {
            prompt.AppendLine("Likes (favor items that fit):");
            foreach (var like in likes) prompt.AppendLine($"- {like}");
        }
        if (dislikes.Count > 0)
        {
            prompt.AppendLine("Dislikes (do not recommend anything that matches, even if the rating history suggests it):");
            foreach (var dislike in dislikes) prompt.AppendLine($"- {dislike}");
        }
        prompt.AppendLine("If the additional preferences for this request explicitly ask for something listed above as a dislike, the request wins for this one answer.");
    }

    private static void AppendMemory(StringBuilder prompt, RecommendationMemory? memory, bool hasMenu)
    {
        if (memory == null || memory.Entries.Count == 0) return;

        var remembered = memory.Entries.Where(e => !e.Dismissed)
            .OrderByDescending(e => e.LastRecommendedAt).Take(MemoryPromptEntries).ToList();
        var dismissed = memory.Entries.Where(e => e.Dismissed)
            .OrderByDescending(e => e.DismissedAt ?? e.LastRecommendedAt).Take(MemoryPromptEntries).ToList();

        prompt.AppendLine();
        prompt.AppendLine("## Recommendation Memory");
        if (remembered.Count > 0)
        {
            prompt.AppendLine("### Already recommended to this user (most recent first):");
            foreach (var entry in remembered)
            {
                var times = entry.TimesRecommended > 1 ? $", suggested {entry.TimesRecommended} times" : string.Empty;
                prompt.AppendLine($"- {DescribeItem(entry.Name, entry.Type, entry.Brand)} — last suggested {entry.LastRecommendedAt:yyyy-MM-dd}{times}");
            }
            prompt.AppendLine(hasMenu
                ? "The menu limits the choices, so repeating one of these is fine when it is on the menu and among the best fits. Otherwise prefer something new."
                : "Do not repeat these. Recommend items the user has not been shown before.");
        }
        if (dismissed.Count > 0)
        {
            prompt.AppendLine("### Dismissed by the user (\"not for me\"):");
            foreach (var entry in dismissed)
                prompt.AppendLine($"- {DescribeItem(entry.Name, entry.Type, entry.Brand)}");
            prompt.AppendLine("Never recommend these again, and read them as evidence of what the user does not want.");
        }
    }

    private static string MemoryKey(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// Enforces memory on the model's answer instead of trusting it: drops anything the user
    /// dismissed and flags items that were suggested before.
    /// </summary>
    internal static void ApplyMemory(List<RecommendedItem> recommendations, RecommendationMemory? memory)
    {
        if (memory == null || memory.Entries.Count == 0) return;

        var byKey = memory.Entries
            .GroupBy(e => MemoryKey(e.Name))
            .ToDictionary(g => g.Key, g => g.First());

        recommendations.RemoveAll(r => byKey.TryGetValue(MemoryKey(r.Name), out var entry) && entry.Dismissed);
        foreach (var rec in recommendations)
            rec.PreviouslyRecommended = byKey.TryGetValue(MemoryKey(rec.Name), out var entry) && entry.TimesRecommended > 0;
    }

    /// <summary>Adds the given recommendations to memory (or bumps existing entries) and trims it to size.</summary>
    internal static void Remember(RecommendationMemory memory, IEnumerable<RecommendedItem> recommendations, DateTime now)
    {
        foreach (var rec in recommendations)
        {
            if (string.IsNullOrWhiteSpace(rec.Name)) continue;

            var key = MemoryKey(rec.Name);
            var entry = memory.Entries.FirstOrDefault(e => MemoryKey(e.Name) == key);
            if (entry == null)
            {
                entry = new RecommendationMemoryEntry
                {
                    Name = rec.Name.Trim(),
                    Type = rec.Type,
                    Brand = rec.Brand,
                    FirstRecommendedAt = now
                };
                memory.Entries.Add(entry);
            }

            entry.LastRecommendedAt = now;
            entry.TimesRecommended++;
        }

        Trim(memory);
        memory.UpdatedAt = now;
    }

    // Dismissals are the more valuable signal, so plain "already suggested" entries age out first.
    private static void Trim(RecommendationMemory memory)
    {
        if (memory.Entries.Count <= RecommendationMemory.MaxEntries) return;

        memory.Entries = memory.Entries
            .OrderByDescending(e => e.Dismissed)
            .ThenByDescending(e => e.Dismissed ? e.DismissedAt ?? e.LastRecommendedAt : e.LastRecommendedAt)
            .Take(RecommendationMemory.MaxEntries)
            .ToList();
    }

    private async Task<UserPreferences?> LoadTastePreferencesAsync(string userId)
    {
        try
        {
            var user = await _cosmosDb.GetAsync<User>(UsersContainerName, userId, userId);
            return user?.Preferences;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load taste preferences for user {UserId}; continuing without them", userId);
            return null;
        }
    }

    private async Task<RecommendationMemory?> LoadMemoryAsync(string userId)
    {
        try
        {
            return await _cosmosDb.GetAsync<RecommendationMemory>(MemoryContainerName, userId, userId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load recommendation memory for user {UserId}; continuing without it", userId);
            return null;
        }
    }

    private async Task RememberAsync(string userId, RecommendationMemory? memory, List<RecommendedItem> recommendations)
    {
        if (recommendations.Count == 0) return;

        try
        {
            memory ??= new RecommendationMemory { Id = userId, UserId = userId };
            Remember(memory, recommendations, DateTime.UtcNow);
            await _cosmosDb.UpsertAsync(MemoryContainerName, memory, memory.PartitionKey);
        }
        catch (Exception ex)
        {
            // Memory is best-effort: the user still gets the recommendations they asked for.
            _logger.LogWarning(ex, "Could not save recommendation memory for user {UserId}", userId);
        }
    }

    public async Task<RecommendationMemory> GetRecommendationMemoryAsync(string userId, CancellationToken cancellationToken = default)
    {
        var memory = await _cosmosDb.GetAsync<RecommendationMemory>(MemoryContainerName, userId, userId)
            ?? new RecommendationMemory { Id = userId, UserId = userId };

        memory.Entries = memory.Entries.OrderByDescending(e => e.DismissedAt ?? e.LastRecommendedAt).ToList();
        return memory;
    }

    public async Task<RecommendationMemory> DismissRecommendationAsync(string userId, DismissRecommendationRequest request, CancellationToken cancellationToken = default)
    {
        var memory = await _cosmosDb.GetAsync<RecommendationMemory>(MemoryContainerName, userId, userId)
            ?? new RecommendationMemory { Id = userId, UserId = userId };

        var now = DateTime.UtcNow;
        var key = MemoryKey(request.Name);
        var entry = memory.Entries.FirstOrDefault(e => MemoryKey(e.Name) == key);
        if (entry == null)
        {
            entry = new RecommendationMemoryEntry
            {
                Name = request.Name.Trim(),
                Type = request.Type,
                Brand = request.Brand,
                FirstRecommendedAt = now,
                LastRecommendedAt = now
            };
            memory.Entries.Add(entry);
        }

        entry.Dismissed = true;
        entry.DismissedAt = now;
        Trim(memory);
        memory.UpdatedAt = now;

        await _cosmosDb.UpsertAsync(MemoryContainerName, memory, memory.PartitionKey);
        _logger.LogInformation("User {UserId} dismissed a recommendation; memory now holds {Count} entries", userId, memory.Entries.Count);
        return memory;
    }

    public async Task RemoveRecommendationMemoryEntryAsync(string userId, string entryId, CancellationToken cancellationToken = default)
    {
        var memory = await _cosmosDb.GetAsync<RecommendationMemory>(MemoryContainerName, userId, userId);
        if (memory == null || memory.Entries.RemoveAll(e => e.Id == entryId) == 0) return;

        memory.UpdatedAt = DateTime.UtcNow;
        await _cosmosDb.UpsertAsync(MemoryContainerName, memory, memory.PartitionKey);
    }

    public async Task ClearRecommendationMemoryAsync(string userId, CancellationToken cancellationToken = default)
    {
        var memory = await _cosmosDb.GetAsync<RecommendationMemory>(MemoryContainerName, userId, userId);
        if (memory == null) return;

        await _cosmosDb.DeleteAsync(MemoryContainerName, userId, userId);
        _logger.LogInformation("Cleared recommendation memory for user {UserId}", userId);
    }

    private static string StripMarkdownCodeFences(string text)
    {
        var json = text.Trim();
        if (json.StartsWith("```"))
        {
            var firstNewline = json.IndexOf('\n');
            if (firstNewline > 0) json = json[(firstNewline + 1)..];
            var lastFence = json.LastIndexOf("```");
            if (lastFence > 0) json = json[..lastFence];
        }
        return json.Trim();
    }

    private async Task<RecommendationResponse> GenerateRecommendationsAsync(
        UserRatingProfile profile,
        RecommendationRequest request,
        List<string>? menuItems,
        UserPreferences? taste,
        RecommendationMemory? memory,
        CancellationToken cancellationToken)
    {
        using var activity = Diagnostics.General.StartActivity("GenerateRecommendations");

        try
        {
            var models = await _aiModels.GetEffectiveAsync(cancellationToken);
            if (string.IsNullOrEmpty(models.ReasoningModel))
                throw new InvalidOperationException("No reasoning model configured. Set it in Admin → Foundry.");

            var credential = CredentialFactory.Create();
            var projectClient = new AIProjectClient(new Uri(_foundryOptions.ProjectEndpoint), credential);
            var chatClient = projectClient.OpenAI.GetChatClient(models.ReasoningModel).AsIChatClient();

            var prompt = BuildPrompt(profile, request, menuItems, taste, memory);

            var messages = new List<ChatMessage>
            {
                new(ChatRole.User, prompt)
            };

            var response = await chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);
            var content = response.Text ?? "{}";
            _logger.LogDebug("Recommendation response: {Response}", content);

            // Parse JSON response (strip markdown code fences if present)
            var result = JsonSerializer.Deserialize<RecommendationResponse>(StripMarkdownCodeFences(content),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new RecommendationResponse();

            // Don't trust the model's self-reported "matchedFromMenu" — it has been observed to
            // echo the `true` shown in the example schema even when no menu was ever provided.
            // Recompute it from the actual extracted menu items instead.
            foreach (var rec in result.Recommendations)
            {
                rec.MatchedFromMenu = menuItems != null && menuItems.Count > 0 && menuItems.Any(m =>
                    m.Contains(rec.Name, StringComparison.OrdinalIgnoreCase) ||
                    rec.Name.Contains(m, StringComparison.OrdinalIgnoreCase));
            }

            activity?.SetTag("recommendations.count", result.Recommendations.Count);
            _logger.LogInformation("Generated {Count} recommendations", result.Recommendations.Count);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate recommendations");
            return new RecommendationResponse
            {
                Reasoning = "Failed to generate recommendations. Please try again."
            };
        }
    }
}
