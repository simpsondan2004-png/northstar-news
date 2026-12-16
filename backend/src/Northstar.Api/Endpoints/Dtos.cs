using System.Text.Json.Serialization;
using Northstar.Api.Data;

namespace Northstar.Api.Endpoints;

/// <summary>Leaning as the API reports it, in display order: the stored <see cref="Lean"/> values plus Unrated.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LeanBucket>))]
public enum LeanBucket
{
    Left = Lean.Left,
    [JsonStringEnumMemberName("Centre-left")] CentreLeft = Lean.CentreLeft,
    Centre = Lean.Centre,
    [JsonStringEnumMemberName("Centre-right")] CentreRight = Lean.CentreRight,
    Right = Lean.Right,
    Unrated,
}

public sealed record PlaceRef(int Code, string Name);

public sealed record PlaceDetail(int Code, string Name, string Confidence);

public sealed record ImageDto(string Url, string? Source, string? Title, string? Artist, string? License, string? LicenseUrl, string? Publisher);

/// <summary>Distinct publishers in one leaning bucket. Buckets with no publishers are omitted.</summary>
public sealed record LeanCountDto(LeanBucket Lean, int Publications);

/// <summary>Leans follow StoryQueries.LeanOrder and match the detail endpoint's Leans counts.</summary>
public sealed record StoryCard(
    string Id, string Title, string Summary, DateTimeOffset Last, int Publishers,
    IReadOnlyList<PlaceRef> Places, ImageDto? Image, IReadOnlyList<LeanCountDto> Leans);

public sealed record FrontDto(
    StoryCard? JustIn, IReadOnlyList<StoryCard> Lead, IReadOnlyList<StoryCard> Latest,
    IReadOnlyList<StoryCard> MostCovered, IReadOnlyList<StoryCard> LimitedCoverage);

public sealed record StoryListDto(IReadOnlyList<StoryCard> Items);

public sealed record RevisionDto(string Title, DateTimeOffset Until);

public sealed record StoryItemDto(
    string Url, string Title, string Summary, string Publisher, string FeedType, LeanBucket Lean, string? LeanSource,
    DateTimeOffset? Published, DateTimeOffset? Retrieved, string? Wire, IReadOnlyList<RevisionDto> History);

public sealed record LeanItemDto(string Publisher, string? LeanSource, string Url, string Title);

public sealed record LeanGroupDto(LeanBucket Lean, int Publications, IReadOnlyList<LeanItemDto> Items);

/// <summary>Publisher and URL of one source item, for display next to a point.</summary>
public sealed record OverviewRefDto(string Publisher, string Url);

/// <summary>Sources are zero-based indexes into the story's items; Refs mirrors them for convenience.</summary>
public sealed record OverviewPointDto(string Text, IReadOnlyList<int> Sources, IReadOnlyList<OverviewRefDto> Refs);

/// <summary>Points is null when no cached overview exists for the current item count.</summary>
public sealed record OverviewDto(bool Enabled, IReadOnlyList<OverviewPointDto>? Points);

public sealed record StoryDetailDto(
    string Id, string Title, string Summary, DateTimeOffset First, DateTimeOffset Last, int Publishers,
    ImageDto? Image, IReadOnlyList<PlaceDetail> Places, IReadOnlyList<StoryItemDto> Items,
    IReadOnlyList<LeanGroupDto> Leans, IReadOnlyList<StoryItemDto> PrimarySources,
    IReadOnlyList<StoryItemDto> OtherSources, IReadOnlyList<string> Wires, OverviewDto Overview);

public sealed record GeoRef(int Code, string Name);

public sealed record AreaDto(int Code, string Name, bool IsCountry, string M49);

public sealed record GeoAreaDto(AreaDto Area, IReadOnlyList<GeoRef> Chain, IReadOnlyList<GeoRef> Children, FrontDto Front);

public sealed record GeoNodeDto(int Code, string Name, bool IsCountry, IReadOnlyList<GeoNodeDto> Children);

public sealed record FeedStatusDto(string Name, bool Enabled, bool? Ok, DateTimeOffset? At, int? Items, string? Error);

/// <summary>Status is "ok", "degraded" (an enabled feed's last fetch failed; HTTP 200) or "unavailable" (database down; HTTP 503).</summary>
public sealed record HealthDto(
    string Status, bool Database, int Articles, int Stories, int M49Entries, IReadOnlyList<FeedStatusDto> Feeds);

public sealed record MeDto(string Id, string? Email, string? DisplayName, DateTimeOffset CreatedAt, bool EmailConfirmed);

public sealed record DeleteMeRequest(string? Password);

/// <summary>Available is false once the story has expired; Title then falls back to the title at save time and Card is null.</summary>
public sealed record SavedStoryDto(string StoryId, string Title, DateTimeOffset SavedAt, bool Available, StoryCard? Card);

public sealed record FollowDto(int Code, string Name, bool IsCountry, IReadOnlyList<GeoRef> Chain);
