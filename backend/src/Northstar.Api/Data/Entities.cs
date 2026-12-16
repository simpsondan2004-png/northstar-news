namespace Northstar.Api.Data;

public class Feed
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>primary | secondary | institutional</summary>
    public string Type { get; set; } = "secondary";
    /// <summary>Null when the publication is not rated.</summary>
    public Lean? Lean { get; set; }
    public string? LeanSource { get; set; }
    public bool Enabled { get; set; } = true;
    public bool? LastOk { get; set; }
    public DateTimeOffset? LastAt { get; set; }
    /// <summary>Number of parsed (kept) items in the last successful fetch; null when the last fetch failed.</summary>
    public int? LastItems { get; set; }
    public string? LastError { get; set; }
}

public class Article
{
    public long Id { get; set; }
    public string Url { get; set; } = "";
    public int FeedId { get; set; }
    public Feed Feed { get; set; } = null!;
    public string Title { get; set; } = "";
    /// <summary>Truncated to 280 characters at ingest.</summary>
    public string Summary { get; set; } = "";
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset RetrievedAt { get; set; }
    /// <summary>Wire service mentioned in feed text (Reuters, Associated Press, AFP, ...).</summary>
    public string? Wire { get; set; }
    /// <summary>The publisher's own image from the feed (https only, hot-linked, never copied); all three fields move together.</summary>
    public string? ImageUrl { get; set; }
    public string? ImageAlt { get; set; }
    public string? ImageCredit { get; set; }
    public List<HeadlineRevision> Revisions { get; set; } = [];
}

public class HeadlineRevision
{
    public long Id { get; set; }
    public long ArticleId { get; set; }
    public Article Article { get; set; } = null!;
    /// <summary>The previous title.</summary>
    public string Title { get; set; } = "";
    /// <summary>When this title was replaced.</summary>
    public DateTimeOffset Until { get; set; }
}

public class Story
{
    /// <summary>12 hex chars: sha256(first article url)[:12].</summary>
    public string Id { get; set; } = "";
    public DateTimeOffset FirstAt { get; set; }
    public DateTimeOffset LastAt { get; set; }
    public int PublisherCount { get; set; }
    /// <summary>Zero-based position in the clusterer output (the JS story order); the only reliable display order.</summary>
    public int Rank { get; set; }
    public long? LeadArticleId { get; set; }
    public Article? LeadArticle { get; set; }
    public string? ImageQueryHash { get; set; }
    public ImageCacheEntry? Image { get; set; }
    public List<StoryArticle> Articles { get; set; } = [];
    public List<StoryPlace> Places { get; set; } = [];
}

public class StoryArticle
{
    public string StoryId { get; set; } = "";
    public Story Story { get; set; } = null!;
    public long ArticleId { get; set; }
    public Article Article { get; set; } = null!;
    public int Position { get; set; }
}

public class StoryPlace
{
    public string StoryId { get; set; } = "";
    public Story Story { get; set; } = null!;
    public int M49Code { get; set; }
    public GeoArea Area { get; set; } = null!;
    /// <summary>"headline" | "summary mention"</summary>
    public string Confidence { get; set; } = "headline";
    /// <summary>Index in the clusterer's place list (headline matches, then summary matches, each in matcher order).</summary>
    public int Position { get; set; }
}

public class GeoArea
{
    public int Code { get; set; }
    public string Name { get; set; } = "";
    public int? ParentCode { get; set; }
    public GeoArea? Parent { get; set; }
    public bool IsCountry { get; set; }
    /// <summary>Row position in the M49 CSV; PlaceMatcher needs areas in this order for deterministic tie-breaking.</summary>
    public int LoadOrder { get; set; }
    public string[] Aliases { get; set; } = [];
}

public class ImageCacheEntry
{
    /// <summary>sha256 hex (64 chars) of the image query.</summary>
    public string QueryHash { get; set; } = "";
    public DateTimeOffset FetchedAt { get; set; }
    public bool Failed { get; set; }
    public string? Url { get; set; }
    public string? Source { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? License { get; set; }
    public string? LicenseUrl { get; set; }
}

public class AiOverview
{
    public string StoryId { get; set; } = "";
    public int ItemCount { get; set; }
    /// <summary>JSON array of overview points, stored as jsonb.</summary>
    public string Points { get; set; } = "[]";
    /// <summary>sha256 of the ordered first-20 article URLs the overview was generated from; a mismatch is a cache miss.</summary>
    public string ItemsHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public class AiCall
{
    public long Id { get; set; }
    public string? UserId { get; set; }
    public DateTimeOffset At { get; set; }
}

public class SavedStory
{
    public string UserId { get; set; } = "";
    public ApplicationUser User { get; set; } = null!;
    public string StoryId { get; set; } = "";
    public string TitleAtSave { get; set; } = "";
    public DateTimeOffset SavedAt { get; set; }
}

public class FollowedPlace
{
    public string UserId { get; set; } = "";
    public ApplicationUser User { get; set; } = null!;
    public int M49Code { get; set; }
    public GeoArea Area { get; set; } = null!;
}
