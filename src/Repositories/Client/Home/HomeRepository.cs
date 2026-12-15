using ToBeClarify.Api.Infrastructure;
using ToBeClarify.Api.Models.Entities;
using ToBeClarify.Api.Repositories.Shared;

namespace ToBeClarify.Api.Repositories.Client.Home;

public sealed class HomeRepository : DapperRepositoryBase, IHomeRepository
{
    public HomeRepository(AppDbContext dbContext) : base(dbContext)
    {
    }

    public async Task<IReadOnlyList<HomeEventCarouselRow>> GetHomeEventCarouselsAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT C.`ID` AS Id, C.`ALBUM_ID` AS AlbumId,
                   IF(C.`CUSTOM_FIELDS` & 1, COALESCE(NULLIF(C.`OVERRIDE_TITLE`, ''), A.`ALBUM_TITLE`), A.`ALBUM_TITLE`) AS Title,
                   COALESCE(IF(C.`CUSTOM_FIELDS` & 2, C.`OVERRIDE_SUMMARY`, A.`ALBUM_DESCRIPTION`), '') AS Summary,
                   COALESCE(IF(C.`CUSTOM_FIELDS` & 8, C.`OVERRIDE_MEDIA_ID`, NULL), A.`COVER_MEDIA_ID`) AS MediaId,
                   IF(C.`CUSTOM_FIELDS` & 4, C.`EVENT_TIME_SNAPSHOT`, A.`PERIOD_TEXT`) AS EventTimeSnapshot,
                   A.`EVENT_CONTENT` AS EventJson, A.`ENDS_AT` AS EndsAt,
                   C.`CTA_LABEL` AS CtaLabel, TRUE AS AlbumExists
            FROM `HOME_EVENT_CAROUSELS` C
            INNER JOIN `GALLERY_ALBUMS` A ON A.`ID` = C.`ALBUM_ID` AND A.`IS_PUBLISHED` = TRUE
            WHERE C.`IS_ENABLED` = TRUE
            ORDER BY C.`SORT_ORDER`, C.`CREATED_AT` DESC;
            """;
        return await QueryAsync<HomeEventCarouselRow>(sql, null, cancellationToken);
    }

    public Task<IReadOnlyList<HomeSlideRow>> GetHomeSlidesAsync(CancellationToken cancellationToken)
        => QueryAsync<HomeSlideRow>("""
            SELECT `ID` AS Id, `MEDIA_ID` AS MediaId,
                   COALESCE(`DISPLAY_SECONDS`, 10) AS DisplaySeconds
            FROM `HOME_SLIDES`
            WHERE `IS_ENABLED` = TRUE
            ORDER BY `SORT_ORDER`, `CREATED_AT`;
            """, null, cancellationToken);
}
