using System.Text.Json.Serialization;

namespace WhiskeyAndSmokes.Api.Models;

public class User
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string Email { get; set; } = string.Empty;

    [JsonPropertyName("passwordHash")]
    public string PasswordHash { get; set; } = string.Empty;

    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("authProvider")]
    public string AuthProvider { get; set; } = "local";

    [JsonPropertyName("entraObjectId")]
    public string? EntraObjectId { get; set; }

    [JsonPropertyName("isDisabled")]
    public bool IsDisabled { get; set; } = false;

    [JsonPropertyName("preferences")]
    public UserPreferences Preferences { get; set; } = new();

    [JsonPropertyName("apiKeys")]
    public List<ApiKey> ApiKeys { get; set; } = [];

    [JsonPropertyName("refreshTokens")]
    public List<RefreshToken> RefreshTokens { get; set; } = [];

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("updatedAt")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("partitionKey")]
    public string PartitionKey => Id;

    public User Sanitized()
    {
        return new User
        {
            Id = Id,
            DisplayName = DisplayName,
            Email = Email,
            PasswordHash = "",
            Role = Role,
            AuthProvider = AuthProvider,
            IsDisabled = IsDisabled,
            Preferences = new UserPreferences
            {
                FavoriteTypes = Preferences.FavoriteTypes,
                DefaultView = Preferences.DefaultView,
                CollectionSort = Preferences.CollectionSort,
                CollectionSortDirection = Preferences.CollectionSortDirection,
                CollectionFilter = Preferences.CollectionFilter,
                VenueSort = Preferences.VenueSort,
                VenueSortDirection = Preferences.VenueSortDirection,
                VenueFilter = Preferences.VenueFilter,
                PushoverAppToken = !string.IsNullOrEmpty(Preferences.PushoverAppToken) ? "****" : null,
                PushoverUserKey = !string.IsNullOrEmpty(Preferences.PushoverUserKey) ? "****" : null,
                PushoverEnabled = Preferences.PushoverEnabled,
                PushoverSound = Preferences.PushoverSound,
                Theme = Preferences.Theme,
            },
            ApiKeys = [],
            RefreshTokens = [],
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt
        };
    }

    public User SanitizedForOwner()
    {
        return new User
        {
            Id = Id,
            DisplayName = DisplayName,
            Email = Email,
            PasswordHash = "",
            Role = Role,
            AuthProvider = AuthProvider,
            IsDisabled = IsDisabled,
            Preferences = Preferences,
            ApiKeys = [],
            RefreshTokens = [],
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt
        };
    }
}

public class UserPreferences
{
    [JsonPropertyName("favoriteTypes")]
    public List<string> FavoriteTypes { get; set; } = [];

    [JsonPropertyName("defaultView")]
    public string DefaultView { get; set; } = "recent";

    [JsonPropertyName("collectionSort")]
    public string CollectionSort { get; set; } = "rating";

    [JsonPropertyName("collectionSortDirection")]
    public string? CollectionSortDirection { get; set; }

    [JsonPropertyName("collectionFilter")]
    public string? CollectionFilter { get; set; }

    [JsonPropertyName("venueSort")]
    public string VenueSort { get; set; } = "rating";

    [JsonPropertyName("venueSortDirection")]
    public string? VenueSortDirection { get; set; }

    [JsonPropertyName("venueFilter")]
    public string? VenueFilter { get; set; }

    [JsonPropertyName("pushoverAppToken")]
    public string? PushoverAppToken { get; set; }

    [JsonPropertyName("pushoverUserKey")]
    public string? PushoverUserKey { get; set; }

    [JsonPropertyName("pushoverEnabled")]
    public bool PushoverEnabled { get; set; }

    [JsonPropertyName("pushoverSound")]
    public bool PushoverSound { get; set; } = true;

    [JsonPropertyName("theme")]
    public string? Theme { get; set; }

    /// <summary>
    /// Standing taste likes fed to the recommendation engine (e.g. "peated scotch").
    /// Null means "not sent by this client" so an update that omits it keeps the saved list.
    /// </summary>
    [JsonPropertyName("tasteLikes")]
    public List<string>? TasteLikes { get; set; }

    /// <summary>Standing dislikes the recommendation engine must steer away from (e.g. "coconut").</summary>
    [JsonPropertyName("tasteDislikes")]
    public List<string>? TasteDislikes { get; set; }

    public const int MaxTasteEntries = 25;
    public const int MaxTasteEntryLength = 100;

    /// <summary>Trims, drops blanks and case-insensitive duplicates. Null stays null.</summary>
    public static List<string>? NormalizeTasteList(List<string>? values) =>
        values?.Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

public static class AppThemes
{
    public static readonly IReadOnlyList<string> Ids =
        ["dark", "light", "british-museum", "louvre", "capitoline", "byzantine", "modern-greek"];

    public static bool IsValid(string? theme) => theme != null && Ids.Contains(theme, StringComparer.Ordinal);
}

public class ApiKey
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("prefix")]
    public string Prefix { get; set; } = string.Empty;

    [JsonPropertyName("keyHash")]
    public string KeyHash { get; set; } = string.Empty;

    [JsonPropertyName("isRevoked")]
    public bool IsRevoked { get; set; } = false;

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("lastUsedAt")]
    public DateTime? LastUsedAt { get; set; }

    /// <summary>
    /// What this key may do. "read" is the baseline (read-only MCP tools, the life
    /// store feed); "write" lets it change data, such as capturing from a Shortcut;
    /// "agentic" adds AI-pipeline MCP tools (e.g. get_recommendations). Unset/empty
    /// means ["read"]. Use <see cref="Effective"/>, not this list, to decide access.
    /// </summary>
    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = [ApiKeyCapability.Read];

    /// <summary>
    /// True once the key's access was chosen with write as its own option. Keys
    /// made before that could always capture, so they keep write until their
    /// access is changed on the Profile page.
    /// </summary>
    [JsonPropertyName("accessSet")]
    public bool AccessSet { get; set; }

    /// <summary>What the key may do now, in canonical order.</summary>
    public List<string> Effective()
    {
        var caps = Capabilities.Count > 0 ? Capabilities : [ApiKeyCapability.Read];
        return AccessSet ? ApiKeyCapability.Canonical(caps) : ApiKeyCapability.Canonical([.. caps, ApiKeyCapability.Write]);
    }
}

public static class ApiKeyCapability
{
    public const string Read = "read";
    public const string Write = "write";
    public const string Agentic = "agentic";

    public static readonly HashSet<string> All = [Read, Write, Agentic];

    /// <summary>"read", then "write" and "agentic" when present.</summary>
    public static List<string> Canonical(IEnumerable<string> capabilities)
    {
        var set = capabilities.Select(c => c.Trim().ToLowerInvariant()).ToHashSet();
        var canonical = new List<string> { Read };
        if (set.Contains(Write)) canonical.Add(Write);
        if (set.Contains(Agentic)) canonical.Add(Agentic);
        return canonical;
    }
}

public class ApiKeyResponse
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("prefix")]
    public string Prefix { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }

    [JsonPropertyName("lastUsedAt")]
    public DateTime? LastUsedAt { get; set; }

    [JsonPropertyName("isRevoked")]
    public bool IsRevoked { get; set; }

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = [];
}

public class CreateApiKeyResponse
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("prefix")]
    public string Prefix { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = [];
}

public class RefreshToken
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("tokenHash")]
    public string TokenHash { get; set; } = string.Empty;

    [JsonPropertyName("expiresAt")]
    public DateTime ExpiresAt { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}