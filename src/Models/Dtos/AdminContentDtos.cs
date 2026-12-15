using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace ToBeClarify.Api.Models.Dtos;

public sealed record AdminSiteSettingDto(
    string Id,
    string SettingKey,
    JsonElement SettingValue,
    string? Description,
    bool IsActive);

public sealed class SaveSiteSettingRequest
{
    public JsonElement SettingValue { get; init; }

    [StringLength(255)]
    public string? Description { get; init; }

    public bool IsActive { get; init; } = true;
}

public sealed record AdminNavigationItemDto(
    string Id,
    string Label,
    string RoutePath,
    string Placement,
    string? ParentItemId,
    int SortOrder,
    bool IsDropdown,
    bool IsEnabled);

public sealed class SaveNavigationItemRequest
{
    [Required, StringLength(40, MinimumLength = 1)]
    public string Label { get; init; } = string.Empty;

    [Required, StringLength(120)]
    public string RoutePath { get; init; } = string.Empty;

    [Required, StringLength(20)]
    public string Placement { get; init; } = "both";

    [StringLength(40)]
    public string? ParentItemId { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsDropdown { get; init; }
    public bool IsEnabled { get; init; } = true;
}

public sealed record AdminHomeCarouselDto(
    string Id,
    string? AlbumId,
    string OverrideTitle,
    string OverrideSummary,
    string? OverrideMediaId,
    string? OverrideImageUrl,
    string? EventTimeSnapshot,
    string? CtaLabel,
    int SortOrder,
    bool IsEnabled, int CustomFields);

public sealed class SaveHomeCarouselRequest
{
    [Range(0, 15)]
    public int? CustomFields { get; init; }

    [StringLength(40)]
    public string? AlbumId { get; init; }

    [StringLength(120)]
    public string OverrideTitle { get; init; } = string.Empty;

    [StringLength(255)]
    public string OverrideSummary { get; init; } = string.Empty;

    [StringLength(40)]
    public string? OverrideMediaId { get; init; }

    [StringLength(500)]
    public string? OverrideImageUrl { get; init; }

    [StringLength(80)]
    public string? EventTimeSnapshot { get; init; }

    [StringLength(40)]
    public string? CtaLabel { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsEnabled { get; init; } = true;
}

public sealed record AdminHomeSlideDto(
    string Id,
    string? MediaId,
    string? ImageUrl,
    int SortOrder,
    bool IsEnabled,
    int DisplaySeconds);

public sealed class SaveHomeSlideRequest
{
    [StringLength(40)]
    public string? MediaId { get; init; }

    [StringLength(500)]
    public string? ImageUrl { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsEnabled { get; init; } = true;

    [Range(1, 60)]
    public int DisplaySeconds { get; init; } = 10;
}

public sealed class UpdateStaffMemberStatusRequest
{
    public bool? IsWorkingToday { get; init; }
    public bool? IsActive { get; init; }
}

public sealed record AdminStaffDailyWorkModeDto(
    string BusinessDate,
    bool IsWorking,
    IReadOnlyList<string> ScheduledRoles,
    IReadOnlyList<string> ActiveRoles,
    bool StopAcceptingNewOrders = false,
    string? PayrollRole = null,
    IReadOnlyList<string>? AllowedSupportRoles = null);

public sealed class UpdateStaffDailyWorkModeRequest
{
    public bool? StopAcceptingNewOrders { get; init; }

    // Compatibility input only; duty status is derived from the approved plan.
    public bool IsWorking { get; init; }

    public List<string> ScheduledRoles { get; init; } = [];

    public List<string>? ActiveRoles { get; init; }

    [RegularExpression("^\\d{4}-\\d{2}-\\d{2}$")]
    public string? BusinessDate { get; init; }

    [RegularExpression("^(service|designated|backstage)$")]
    public string? SupportRole { get; init; }

    public bool? SupportEnabled { get; init; }
}

public sealed record AdminDutyPlanDto(
    string Id,
    string StaffId,
    string StaffName,
    string BusinessDate,
    bool IsWorking,
    string? StartTime,
    string? EndTime,
    IReadOnlyList<string> ScheduledRoles,
    string ApprovalStatus,
    DateTime SubmittedAt,
    string? SubmittedBy,
    DateTime? ApprovedAt,
    string? ApprovedBy,
    string? ApprovalNote,
    DateTimeOffset? StartsAt = null,
    DateTimeOffset? EndsAt = null,
    string? PayrollRole = null);

public sealed class SaveDutyPlanRequest
{
    [Required, StringLength(40)]
    public string StaffId { get; init; } = string.Empty;

    [Required, RegularExpression("^\\d{4}-\\d{2}-\\d{2}$")]
    public string BusinessDate { get; init; } = string.Empty;

    public bool IsWorking { get; init; } = true;

    [RegularExpression("^(?:[0-2]?\\d):[0-5]\\d$")]
    public string? StartTime { get; init; }

    [RegularExpression("^(?:[0-2]?\\d):[0-5]\\d$")]
    public string? EndTime { get; init; }

    [Required]
    public List<string> ScheduledRoles { get; init; } = [];

    [RegularExpression("^(service|designated|manager|backstage)$")]
    public string? PayrollRole { get; init; }
}

public sealed class ReviewDutyPlanRequest
{
    [Required, RegularExpression("^(approve|reject)$")]
    public string Action { get; init; } = string.Empty;

    [StringLength(500)]
    public string? Note { get; init; }
}

public sealed record AdminShopRuleDto(
    string Id,
    string RuleText,
    string? RuleNote,
    int SortOrder,
    bool IsEnabled);

public sealed class SaveShopRuleRequest
{
    [Required, StringLength(500, MinimumLength = 1)]
    public string RuleText { get; init; } = string.Empty;

    [StringLength(255)]
    public string? RuleNote { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsEnabled { get; init; } = true;
}

public sealed record AdminStaffServiceDto(
    string Id,
    string StaffId,
    string ServiceType,
    string ServiceName,
    string ServiceDescription,
    string? PriceText,
    int? Price,
    int? DurationMinutes,
    bool IsNominatable,
    int? AdditionalPersonPrice,
    int SortOrder,
    bool IsEnabled);

public sealed record AdminStaffGalleryItemDto(
    string Id,
    string StaffId,
    string? MediaId,
    string? ImageUrl,
    int SortOrder,
    bool IsPublished);

public sealed record AdminStaffMemberDto(
    string Id,
    string DisplayName,
    string? Nickname,
    string? AvatarMediaId,
    string? AvatarUrl,
    string? SignatureMediaId,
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
    int? BufferMinutes,
    bool IsNominatable,
    int SortOrder,
    bool IsActive,
    IReadOnlyList<AdminStaffServiceDto> Services,
    IReadOnlyList<AdminStaffGalleryItemDto> Gallery,
    AdminStaffDailyWorkModeDto? TodayWorkMode = null,
    bool CanUseManagerPayrollRole = false,
    bool CanUseBackstage = false);

public sealed record AdminStaffMemberListItemDto(
    string Id,
    string DisplayName,
    string? AvatarMediaId,
    string? AvatarUrl,
    string? RoleTitle,
    bool IsWorkingToday,
    int? BufferMinutes,
    bool IsNominatable,
    int SortOrder,
    bool IsActive,
    AdminStaffDailyWorkModeDto? TodayWorkMode = null,
    string? TodayShift = null,
    bool CanUseManagerPayrollRole = false,
    bool CanUseBackstage = false);

public sealed class SaveStaffMemberRequest
{
    [Required, StringLength(60, MinimumLength = 1)]
    public string DisplayName { get; init; } = string.Empty;

    [StringLength(60)]
    public string? Nickname { get; init; }

    [StringLength(40)]
    public string? AvatarMediaId { get; init; }

    [StringLength(500)]
    public string? AvatarUrl { get; init; }

    [StringLength(40)]
    public string? SignatureMediaId { get; init; }

    [StringLength(500)]
    public string? SignatureUrl { get; init; }

    [StringLength(80)]
    public string? RoleTitle { get; init; }

    [Required, StringLength(255, MinimumLength = 1)]
    public string? ShortBio { get; init; }

    public string? ProfileBio { get; init; }

    // Older clients omit the link entirely. Only an explicit URL field replaces or clears it.
    internal bool ProfileLinkSpecified { get; private set; }

    [StringLength(2048)]
    public string? ProfileLinkUrl
    {
        get;
        init
        {
            ProfileLinkSpecified = true;
            field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }

    [StringLength(80)]
    public string? ProfileLinkText
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    // Legacy profile input only; ignored. Approved duty plans determine status.
    public bool IsWorkingToday { get; init; } = true;

    [Range(0, 1440)]
    public int? BufferMinutes { get; init; }

    public bool IsNominatable { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; set; }

    public bool IsActive { get; init; } = true;
    public List<SaveStaffServiceRequest> Services { get; init; } = [];
    public List<SaveStaffGalleryItemRequest> Gallery { get; init; } = [];
}

public sealed class ReorderStaffMembersRequest
{
    [Required, MinLength(1)]
    public List<ReorderStaffMemberItem> Items { get; init; } = [];
}

public sealed class ReorderStaffMemberItem
{
    [Required, StringLength(40)]
    public string Id { get; init; } = string.Empty;

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }
}

public sealed class SaveStaffServiceRequest
{
    [StringLength(40)]
    public string? Id { get; init; }

    [Required, StringLength(20)]
    public string ServiceType { get; init; } = "special";

    [Required, StringLength(80, MinimumLength = 1)]
    public string ServiceName { get; init; } = string.Empty;

    [Required, StringLength(500, MinimumLength = 1)]
    public string ServiceDescription { get; init; } = string.Empty;

    [StringLength(80)]
    public string? PriceText { get; init; }

    [Range(0, int.MaxValue)]
    public int? Price { get; init; }

    [Range(0, 1440)]
    public int? DurationMinutes { get; init; }

    // Accepted for legacy clients only. The staff record controls nomination.
    public bool IsNominatable { get; init; } = true;

    [Range(0, int.MaxValue)]
    public int? AdditionalPersonPrice { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsEnabled { get; init; } = true;
}

public sealed class SaveStaffGalleryItemRequest
{
    [StringLength(40)]
    public string? Id { get; init; }

    [Required, StringLength(40)]
    public string? MediaId { get; init; }

    [StringLength(500)]
    public string? ImageUrl { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsPublished { get; init; } = true;
}

public sealed record AdminGalleryAlbumDto(
    string Id,
    string AlbumTitle,
    string? AlbumDescription,
    string? CoverMediaId,
    string? CoverImageUrl,
    string? PeriodText,
    DateTime? EndsAt,
    string? DetailContent,
    IReadOnlyList<AdminGalleryItemDto> Items,
    int SortOrder,
    bool IsPublished, GalleryEvent? EventContent, bool OnHome);

public sealed record AdminGalleryItemDto(
    string Id,
    string? MediaId,
    string? ImageUrl,
    string? ThumbnailUrl,
    string? Title,
    string? Caption,
    DateTime? ShotAt,
    int SortOrder,
    bool IsPublished);

public sealed class SaveGalleryAlbumRequest
{
    // Absent on older clients. Never clear an existing event implicitly.
    public GalleryEvent? EventContent { get; init; }
    public bool? OnHome { get; init; }

    [Required, StringLength(100, MinimumLength = 1)]
    public string AlbumTitle { get; init; } = string.Empty;

    [StringLength(500)]
    public string? AlbumDescription { get; init; }

    [StringLength(40)]
    public string? CoverMediaId { get; init; }

    [StringLength(500)]
    public string? CoverImageUrl { get; init; }

    [StringLength(80)]
    public string? PeriodText { get; init; }

    public DateTime? EndsAt { get; init; }

    public string? DetailContent { get; init; }

    public List<SaveGalleryItemRequest> Items { get; init; } = [];

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsPublished { get; init; }
}

public sealed class SaveGalleryItemRequest
{
    [StringLength(40)]
    public string? Id { get; init; }

    [StringLength(40)]
    public string? MediaId { get; init; }

    [StringLength(500)]
    public string? ImageUrl { get; init; }

    [StringLength(500)]
    public string? ThumbnailUrl { get; init; }

    [StringLength(100)]
    public string? Title { get; init; }

    [StringLength(500)]
    public string? Caption { get; init; }

    public DateTime? ShotAt { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsPublished { get; init; } = true;
}

public sealed record AdminPricingRuleDto(
    string Id,
    string Title,
    string Description,
    string? PriceText,
    int SortOrder,
    bool IsEnabled)
{
    public PricingPolicy Policy { get; init; } = new();
}

public sealed class SavePricingRuleRequest
{
    public PricingPolicy? Policy { get; init; }
    [Required, StringLength(80, MinimumLength = 1)]
    public string Title { get; init; } = string.Empty;

    [Required, StringLength(500, MinimumLength = 1)]
    public string Description { get; init; } = string.Empty;

    [StringLength(80)]
    public string? PriceText { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsEnabled { get; init; } = true;
}

public sealed record AdminMenuCategoryDto(
    string Id,
    string CategoryName,
    string? CategoryDescription,
    int SortOrder,
    bool IsEnabled,
    IReadOnlyList<AdminMenuItemDto> Items);

public sealed record AdminMenuItemDto(
    string Id,
    string CategoryId,
    string ItemName,
    string? ItemDescription,
    int Price,
    string? MediaId,
    string? ImageUrl,
    JsonElement? Tags,
    int SortOrder,
    bool IsAvailable)
{
    public string? GameItemName { get; init; }
    public ProductPolicy Policy { get; init; } = new();
}

public sealed class SaveMenuCategoryRequest
{
    [Required, StringLength(60, MinimumLength = 1)]
    public string CategoryName { get; init; } = string.Empty;

    [StringLength(255)]
    public string? CategoryDescription { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsEnabled { get; init; } = true;
}

public sealed class SaveMenuItemRequest
{
    [StringLength(100)]
    public string? GameItemName { get; init; }
    public ProductPolicy? Policy { get; init; }
    [Required, StringLength(40)]
    public string CategoryId { get; init; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 1)]
    public string ItemName { get; init; } = string.Empty;

    [StringLength(500)]
    public string? ItemDescription { get; init; }

    [Range(0, int.MaxValue)]
    public int Price { get; init; }

    [StringLength(40)]
    public string? MediaId { get; init; }

    [StringLength(500)]
    public string? ImageUrl { get; init; }

    public JsonElement? Tags { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsAvailable { get; init; } = true;
}

public sealed record AdminMenuSetItemDto(
    string Id,
    string MenuItemId,
    string ItemName,
    string ItemRole,
    int Quantity,
    int SortOrder);

public sealed record AdminMenuSetDto(
    string Id,
    string SetName,
    string? SetDescription,
    int SetPrice,
    string? MediaId,
    string? ImageUrl,
    int SortOrder,
    bool IsAvailable,
    IReadOnlyList<AdminMenuSetItemDto> Items)
{
    public ProductPolicy Policy { get; init; } = new();
}

public sealed class SaveMenuSetRequest
{
    public ProductPolicy? Policy { get; init; }
    [Required, StringLength(100, MinimumLength = 1)]
    public string SetName { get; init; } = string.Empty;

    [StringLength(500)]
    public string? SetDescription { get; init; }

    [Range(0, int.MaxValue)]
    public int SetPrice { get; init; }

    [StringLength(40)]
    public string? MediaId { get; init; }

    [StringLength(500)]
    public string? ImageUrl { get; init; }

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }

    public bool IsAvailable { get; init; } = true;
    public List<SaveMenuSetItemRequest> Items { get; init; } = [];
}

public sealed class SaveMenuSetItemRequest
{
    [StringLength(40)]
    public string? Id { get; init; }

    [Required, StringLength(40)]
    public string MenuItemId { get; init; } = string.Empty;

    [Required, StringLength(20)]
    public string ItemRole { get; init; } = "main";

    [Range(1, int.MaxValue)]
    public int Quantity { get; init; } = 1;

    [Range(0, int.MaxValue)]
    public int SortOrder { get; init; }
}

public sealed record AdminMenuDto(
    IReadOnlyList<AdminPricingRuleDto> PricingRules,
    IReadOnlyList<AdminMenuCategoryDto> Categories,
    IReadOnlyList<AdminMenuSetDto> Sets)
{
    public string Revision { get; init; } = "";
    public int ContractVersion { get; init; } = 2;
}

public sealed record AdminMediaUploadDto(
    string Id,
    string Category,
    string FileName,
    string ContentType,
    string Url);

public sealed class CleanupMediaRequest
{
    public List<string> MediaIds { get; init; } = [];
}
