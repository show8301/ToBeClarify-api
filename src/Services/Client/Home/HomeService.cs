using ToBeClarify.Api.Infrastructure;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Repositories.Client.Home;
using ToBeClarify.Api.Services.Client.Shared;
using ToBeClarify.Api.Services.Client.Site;
using ToBeClarify.Api.Services.Media;
using System.Text.Json;
using ToBeClarify.Api.Repositories.Ordering;

namespace ToBeClarify.Api.Services.Client.Home;

public sealed class HomeService : IHomeService
{
    private readonly IHomeRepository _repository;
    private readonly ISiteService _siteService;
    private readonly MediaUrlService _mediaUrls;
    private readonly IOrderingRepository _ordering;
    private readonly IAppClock _clock;

    public HomeService(
        IHomeRepository repository,
        ISiteService siteService,
        MediaUrlService mediaUrls, IOrderingRepository ordering, IAppClock clock)
    {
        _repository = repository;
        _siteService = siteService;
        _mediaUrls = mediaUrls;
        _ordering = ordering;
        _clock = clock;
    }

    public async Task<IReadOnlyList<HomeEventCarouselDto>> GetCarouselsAsync(CancellationToken cancellationToken)
    {
        var rows = await _repository.GetHomeEventCarouselsAsync(cancellationToken);
        var now = _clock.LocalDateTime;
        return rows.Select(row =>
        {
            var content = GalleryEvents.Read(row.EventJson);
            return new HomeEventCarouselDto(row.Id, row.AlbumId, row.Title, row.Summary,
                GalleryEvents.Period(row.EventTimeSnapshot, content, row.EndsAt), row.CtaLabel,
                _mediaUrls.BuildUrl(row.MediaId, "hero"), row.AlbumExists,
                GalleryEvents.Status(content, row.EndsAt, now));
        }).ToArray();
    }

    public async Task<IReadOnlyList<HomeSlideDto>> GetSlidesAsync(CancellationToken cancellationToken)
    {
        var rows = await _repository.GetHomeSlidesAsync(cancellationToken);
        return rows.Select(row => new HomeSlideDto(row.Id,
            _mediaUrls.BuildUrl(row.MediaId, "hero"), Math.Clamp(row.DisplaySeconds, 1, 60))).ToArray();
    }

    public async Task<HomeDto> GetHomeAsync(CancellationToken cancellationToken)
    {
        var settingsTask = _siteService.GetSiteSettingsAsync(cancellationToken);
        var navigationTask = _siteService.GetNavigationAsync("navbar", cancellationToken);
        var carouselsTask = GetCarouselsAsync(cancellationToken);
        var slidesTask = GetSlidesAsync(cancellationToken);
        var rulesTask = _siteService.GetShopRulesAsync(cancellationToken);
        var periodTask = _ordering.GetActiveBusinessPeriodAsync(_clock.LocalDateTime, cancellationToken);
        await Task.WhenAll(settingsTask, navigationTask, carouselsTask, slidesTask, rulesTask, periodTask);
        var period = await periodTask;
        var open = period?.PeriodStatus == "open";
        static DateTimeOffset Offset(DateTime date) => new(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), TimeSpan.FromHours(8));
        var status = new PublicBusinessStatusDto(open ? "open" : "closed",
            open ? Offset(period!.ActualOpenedAt ?? period.StartsAt) : null,
            open ? Offset(period!.ProjectedCloseAt ?? period.EndsAt) : null, Offset(_clock.LocalDateTime));
        return new HomeDto(await settingsTask, await navigationTask, await carouselsTask, await slidesTask,
            await rulesTask, ResolvePageVisibility(await settingsTask), status);
    }

    private static HomePageVisibilityDto ResolvePageVisibility(IReadOnlyList<SiteSettingDto> settings)
    {
        var setting = settings.FirstOrDefault(item => string.Equals(item.SettingKey, "siteVisibility", StringComparison.OrdinalIgnoreCase));
        if (setting is null || setting.SettingValue.ValueKind != JsonValueKind.Object)
            return new HomePageVisibilityDto();

        var value = setting.SettingValue;
        var legacyMenuHidden = ReadBoolean(value, "menuHidden", false);
        return new HomePageVisibilityDto(
            ReadBoolean(value, "home", true),
            ReadBoolean(value, "staff", true),
            ReadBoolean(value, "gallery", true),
            value.TryGetProperty("menu", out _) ? ReadBoolean(value, "menu", true) : !legacyMenuHidden,
            ReadBoolean(value, "rooms", true),
            ReadBoolean(value, "guestbook", true),
            ReadBoolean(value, "liveUpdate", true),
            ReadBoolean(value, "staffRanking", true),
            ReadBoolean(value, "monetaryRanking", true));
    }

    private static bool ReadBoolean(JsonElement value, string propertyName, bool fallback)
        => value.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.True
            ? true
            : value.TryGetProperty(propertyName, out property) && property.ValueKind == JsonValueKind.False
                ? false
                : fallback;
}
