using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace ToBeClarify.Api.Models.Dtos;

public sealed record SiteSettingDto(string SettingKey, JsonElement SettingValue, string? Description);

public sealed record NavigationItemDto(
    string Id,
    string Label,
    string RoutePath,
    string Placement,
    bool IsDropdown,
    IReadOnlyList<NavigationItemDto> Children);

public sealed record HomeEventCarouselDto(
    string Id,
    string? AlbumId,
    string Title,
    string Summary,
    string? EventTime,
    string? CtaLabel,
    string? ImageUrl,
    bool AlbumExists, GalleryStatus? EventStatus = null);

public sealed record HomeSlideDto(
    string Id,
    string? ImageUrl,
    int DisplaySeconds);

public sealed record HomePageVisibilityDto(
    bool Home = true,
    bool Staff = true,
    bool Gallery = true,
    bool Menu = true,
    bool Rooms = true,
    bool Guestbook = true,
    bool LiveUpdate = true,
    bool StaffRanking = true,
    bool MonetaryRanking = true);

public sealed record ShopRuleDto(string Id, string RuleText, string? RuleNote);

public sealed record PricingRuleDto(string Id, string Title, string Description, string? PriceText)
{
    public PricingPolicy Policy { get; init; } = new();
}

public sealed record StaffListItemDto(
    string Id,
    string DisplayName,
    string? Nickname,
    string? AvatarUrl,
    string? SignatureUrl,
    string? RoleTitle,
    string? ShortBio,
    bool IsWorkingToday,
    string CurrentStatus,
    string? StatusText,
    string? TodayShift,
    bool IsNominatable,
    IReadOnlyList<StaffServiceDto> CommonServices,
    IReadOnlyList<StaffServiceDto> SpecialServices)
{
    public string? ProfileBio { get; init; }
    public string? ProfileLinkUrl { get; init; }
    public string? ProfileLinkText { get; init; }
}

public sealed record StaffServiceDto(
    string Id,
    string ServiceType,
    string ServiceName,
    string ServiceDescription,
    string? PriceText,
    int? Price,
    int? DurationMinutes,
    bool IsNominatable,
    int? AdditionalPersonPrice);

public sealed record PhotoSourceDto(string Url, int Width, int Height);

public sealed record StaffGalleryItemDto(string Id, string ImageUrl)
{
    public string? ThumbnailUrl { get; init; }
    public IReadOnlyList<PhotoSourceDto> Sources { get; init; } = [];
}

public sealed record StaffDetailDto(
    string Id,
    string DisplayName,
    string? Nickname,
    string? AvatarUrl,
    string? SignatureUrl,
    string? RoleTitle,
    string? ShortBio,
    string? ProfileBio,
    string? ProfileLinkUrl,
    string? ProfileLinkText,
    bool IsWorkingToday,
    string CurrentStatus,
    string? StatusText,
    string? TodayShift,
    bool IsNominatable,
    IReadOnlyList<StaffGalleryItemDto> Gallery,
    IReadOnlyList<StaffServiceDto> CommonServices,
    IReadOnlyList<StaffServiceDto> SpecialServices);

public sealed record GalleryAlbumDto(
    string Id,
    string AlbumTitle,
    string? AlbumDescription,
    string? CoverImageUrl,
    string? PeriodText,
    DateTimeOffset? EndsAt, int PhotoCount, GalleryStatus? EventStatus);

public sealed record GalleryItemDto(
    string Id,
    string ImageUrl,
    string? ThumbnailUrl,
    string? Title,
    string? Caption,
    DateTimeOffset? ShotAt)
{
    public IReadOnlyList<PhotoSourceDto> Sources { get; init; } = [];
}

public sealed record GalleryAlbumDetailDto(
    string Id,
    string AlbumTitle,
    string? AlbumDescription,
    string? CoverImageUrl,
    string? PeriodText,
    DateTimeOffset? EndsAt,
    IReadOnlyList<string> Details,
    IReadOnlyList<GalleryItemDto> Items, GalleryStatus? EventStatus, PublicGalleryEvent? EventContent);

public sealed record GuestbookReplyDto(
    string Id,
    string DisplayName,
    string Content,
    DateTimeOffset CreatedAt);

public sealed record GuestbookCommentDto(
    string Id,
    string DisplayName,
    string Content,
    bool IsPinned,
    DateTimeOffset CreatedAt,
    IReadOnlyList<GuestbookReplyDto> Replies);

public sealed record GuestbookPageDto(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<GuestbookCommentDto> Items);

public sealed class CreateGuestbookCommentRequest
{
    [StringLength(200)] public string Website { get; init; } = "";
    [Required, StringLength(60, MinimumLength = 1)]
    public string DisplayName { get; init; } = string.Empty;

    [Required, StringLength(5000, MinimumLength = 1)]
    public string Content { get; init; } = string.Empty;

    [StringLength(120)]
    public string? UserToken { get; init; }
}

public sealed class CreateGuestbookReplyRequest
{
    [StringLength(200)] public string Website { get; init; } = "";
    [Required, StringLength(60, MinimumLength = 1)]
    public string DisplayName { get; init; } = string.Empty;

    [Required, StringLength(5000, MinimumLength = 1)]
    public string Content { get; init; } = string.Empty;

    [StringLength(120)]
    public string? UserToken { get; init; }
}

public sealed record MenuItemDto(
    string Id,
    string CategoryId,
    string ItemName,
    string? ItemDescription,
    int Price,
    string? ImageUrl,
    JsonElement? Tags)
{
    public ProductPolicy Policy { get; init; } = new();
}

public sealed record MenuCategoryDto(
    string Id,
    string CategoryName,
    string? CategoryDescription,
    IReadOnlyList<MenuItemDto> Items);

public sealed record MenuSetItemDto(
    string Id,
    string MenuItemId,
    string ItemName,
    string ItemRole,
    int Quantity)
{
    public bool IsAvailable { get; init; } = true;
    public string[] EventCategories { get; init; } = [];
}

public sealed record MenuSetDto(
    string Id,
    string SetName,
    string? SetDescription,
    int SetPrice,
    string? ImageUrl,
    IReadOnlyList<MenuSetItemDto> Items)
{
    public ProductPolicy Policy { get; init; } = new();
    public bool IsOrderable { get; init; } = true;
    public string? UnavailableReason { get; init; }
    public string[] EffectiveEventCategories { get; init; } = [];
}

public sealed record MenuDto(
    IReadOnlyList<PricingRuleDto> PricingRules,
    IReadOnlyList<MenuCategoryDto> Categories,
    IReadOnlyList<MenuSetDto> Sets,
    bool ShowSets)
{
    public int ChampagnePolicyVersion { get; init; } = 1;
    public int ContractVersion { get; init; } = 2;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record StaffReservationDto(
    string Id,
    string StaffId,
    string StaffName,
    string? StaffAvatar,
    string Status,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? ServiceLabel,
    string? CustomerName);

public sealed record RankingDto(
    string Id,
    string RankingType,
    string? TargetId,
    string DisplayName,
    string? Avatar,
    string? TitleBadge,
    int RankPosition,
    int ScoreValue,
    string? ScoreLabel,
    string? PeriodLabel);

public sealed record PublicBusinessStatusDto(string State, DateTimeOffset? StartsAt,
    DateTimeOffset? ProjectedCloseAt, DateTimeOffset CheckedAt);

public sealed record HomeDto(
    IReadOnlyList<SiteSettingDto> SiteSettings,
    IReadOnlyList<NavigationItemDto> Navigation,
    IReadOnlyList<HomeEventCarouselDto> Carousels,
    IReadOnlyList<HomeSlideDto> Slides,
    IReadOnlyList<ShopRuleDto> ShopRules,
    HomePageVisibilityDto PageVisibility,
    PublicBusinessStatusDto BusinessStatus);
