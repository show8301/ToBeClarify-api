namespace ToBeClarify.Api.Models.Dtos;

public sealed record GalleryLine(
    string Id,
    string? Label,
    string Text);

public sealed record GalleryBlock(
    string Id, string Kind, string Title, IReadOnlyList<GalleryLine> Lines);

// Dates received from the admin editor are Taiwan wall times, like EndsAt.
public sealed record GalleryEvent(
    int Version, bool Enabled, string Theme, string? Headline, string? Location,
    string? Capacity, DateTime? StartsAt, string? ActionLabel,
    string? ActionUrl, IReadOnlyList<GalleryBlock> Blocks);

public sealed record GalleryStatus(
    string Phase,
    DateTimeOffset? NextChangeAt, DateTimeOffset ServerTime);

// Optional external link. Submission and availability belong to the form provider.
public sealed record PublicGalleryEvent(
    string Theme, string? Headline, string? Location, string? Capacity,
    DateTimeOffset? StartsAt, string? ActionLabel, string? ActionUrl, IReadOnlyList<GalleryBlock> Blocks);

public sealed record GalleryOrderRequest(IReadOnlyList<string> Ids);
