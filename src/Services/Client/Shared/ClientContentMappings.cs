using ToBeClarify.Api.Services.Menu;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Models.Entities;
using ToBeClarify.Api.Services.Media;

namespace ToBeClarify.Api.Services.Client.Shared;

internal static class ClientContentMappings
{
    internal static readonly TimeSpan TaiwanOffset = TimeSpan.FromHours(8);
    internal static readonly HashSet<string> NavigationPlacements = new(StringComparer.OrdinalIgnoreCase) { "navbar", "footer" };
    internal static readonly HashSet<string> RankingTypes = new(StringComparer.Ordinal) { "staffRanking", "monetaryRanking" };

    internal static SiteSettingDto MapSetting(SiteSettingRow row)
        => new(row.SettingKey, ParseJson(row.SettingValue) ?? ParseJson("{}")!.Value, row.Description);

    internal static NavigationItemDto BuildNavigation(
        NavigationItemRow row,
        IReadOnlyDictionary<string, NavigationItemRow[]> childrenByParent,
        HashSet<string> path)
    {
        if (!path.Add(row.Id))
            return new NavigationItemDto(row.Id, row.Label, row.RoutePath, row.Placement, row.IsDropdown, Array.Empty<NavigationItemDto>());

        var nextPath = new HashSet<string>(path, StringComparer.Ordinal);
        var children = childrenByParent.TryGetValue(row.Id, out var rows)
            ? rows.Select(child => BuildNavigation(child, childrenByParent, nextPath)).ToArray()
            : Array.Empty<NavigationItemDto>();
        return new NavigationItemDto(row.Id, row.Label, row.RoutePath, row.Placement, row.IsDropdown, children);
    }

    internal static PricingRuleDto MapPricingRule(PricingRuleRow row)
        => new(row.Id, row.Title, row.Description, row.PriceText) { Policy = MenuPolicies.Read<PricingPolicy>(row.PolicyJson) };

    internal static StaffListItemDto MapStaffListItem(StaffRow row, IEnumerable<StaffServiceRow> services, MediaUrlService mediaUrls)
    {
        var serviceRows = services.ToArray();
        return new StaffListItemDto(row.Id, row.DisplayName, row.Nickname,
            mediaUrls.BuildUrl(row.AvatarMediaId, "card"), mediaUrls.BuildUrl(row.SignatureMediaId, "card"), row.RoleTitle,
            row.ShortBio, row.IsWorkingToday, row.CurrentStatus, row.StatusText, row.TodayShift,
            row.IsNominatable,
            serviceRows.Where(service => service.ServiceType == "common").Select(service => MapStaffService(service, row.IsNominatable)).ToArray(),
            serviceRows.Where(service => service.ServiceType == "special").Select(service => MapStaffService(service, row.IsNominatable)).ToArray())
        {
            ProfileBio = row.ProfileBio,
            ProfileLinkUrl = row.ProfileLinkUrl,
            ProfileLinkText = row.ProfileLinkText
        };
    }

    internal static StaffServiceDto MapStaffService(StaffServiceRow row, bool staffIsNominatable)
        => new(row.Id, row.ServiceType, row.ServiceName, row.ServiceDescription, row.PriceText,
            row.Price, row.DurationMinutes, staffIsNominatable, row.AdditionalPersonPrice);

    internal static GalleryAlbumDto MapGalleryAlbum(GalleryAlbumRow row, MediaUrlService mediaUrls, DateTime now)
    {
        var content = GalleryEvents.Read(row.EventJson);
        return new(row.Id, row.AlbumTitle, row.AlbumDescription,
            mediaUrls.BuildUrl(row.CoverMediaId, "card"), GalleryEvents.Period(row.PeriodText, content, row.EndsAt),
            row.EndsAt.HasValue ? ToTaiwanOffset(row.EndsAt.Value) : null, row.PhotoCount,
            GalleryEvents.Status(content, row.EndsAt, now));
    }

    internal static GalleryItemDto MapGalleryItem(GalleryItemRow row, MediaUrlService mediaUrls)
        => new(row.Id,
            mediaUrls.BuildUrl(row.MediaId, "full") ?? string.Empty,
            mediaUrls.BuildUrl(row.MediaId, "thumbnail"),
            row.Title, row.Caption,
            row.ShotAt.HasValue ? ToTaiwanOffset(row.ShotAt.Value) : null)
        {
            Sources = mediaUrls.PhotoSources(row.MediaId, row.ImageWidth, row.ImageHeight, row.ImageBytes)
        };

    internal static MenuItemDto MapMenuItem(MenuItemRow row, MediaUrlService mediaUrls)
        => new(row.Id, row.CategoryId, row.ItemName, row.ItemDescription, row.Price,
            mediaUrls.BuildUrl(row.MediaId, "card"), ParseJson(row.Tags)) { Policy = MenuPolicies.Read<ProductPolicy>(row.PolicyJson) };

    internal static MenuSetItemDto MapMenuSetItem(MenuSetItemRow row)
        => new(row.Id, row.MenuItemId, row.ItemName, row.ItemRole, row.Quantity) { IsAvailable = row.IsAvailable, EventCategories = MenuPolicies.Read<ProductPolicy>(row.PolicyJson).EventCategories };

    internal static IReadOnlyList<GuestbookCommentDto> MapGuestbookComments(
        IReadOnlyList<GuestbookCommentRow> comments,
        IReadOnlyList<GuestbookReplyRow> replies)
        => comments.Select(comment => new GuestbookCommentDto(comment.Id, comment.DisplayName, comment.Content,
            comment.IsPinned, ToTaiwanOffset(comment.CreatedAt), replies.Where(reply => reply.CommentId == comment.Id)
                .Select(reply => new GuestbookReplyDto(reply.Id, reply.DisplayName, reply.Content, ToTaiwanOffset(reply.CreatedAt)))
                .ToArray())).ToArray();

    internal static JsonElement? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    internal static IReadOnlyList<string> ParseStringArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<string>();
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();
        }
        catch (JsonException)
        {
            return json.Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
    }

    internal static DateTimeOffset ToTaiwanOffset(DateTime value)
        => new(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TaiwanOffset);

    internal static DateTime? ToTaiwanDateTime(DateTimeOffset? value)
        => value?.ToOffset(TaiwanOffset).DateTime;

    internal static string RequiredId(string value)
        => RequiredValue(value, "ID_REQUIRED", "ID is required.");

    internal static string RequiredValue(string value, string errorCode, string message)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new BusinessException(message, errorCode);
        return value.Trim();
    }

    internal static string CleanUserText(string value, int maxLength, string errorCode)
    {
        var cleaned = RequiredValue(value, errorCode, "Value is required.");
        if (cleaned.Length > maxLength || cleaned.Contains('\0') || cleaned.Contains("<script", StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("Invalid text content.", errorCode);
        return cleaned;
    }

    internal static string? OptionalUserText(string? value, int maxLength, string errorCode)
        => string.IsNullOrWhiteSpace(value) ? null : CleanUserText(value, maxLength, errorCode);

    internal static string? HashUserToken(string? value)
        => value is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
