using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Infrastructure;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Repositories.Client.Gallery;
using ToBeClarify.Api.Services.Client.Shared;
using ToBeClarify.Api.Services.Media;

namespace ToBeClarify.Api.Services.Client.Gallery;

public sealed class GalleryService : IGalleryService
{
    private readonly IGalleryRepository _repository;
    private readonly MediaUrlService _mediaUrls;

    private readonly IAppClock _clock;

    public GalleryService(IGalleryRepository repository, MediaUrlService mediaUrls, IAppClock clock)
    {
        _clock = clock;
        _repository = repository;
        _mediaUrls = mediaUrls;
    }

    public async Task<IReadOnlyList<GalleryAlbumDto>> GetGalleryAlbumsAsync(CancellationToken cancellationToken)
    {
        var rows = await _repository.GetGalleryAlbumsAsync(cancellationToken);
        var now = _clock.LocalDateTime;
        return rows.Select(row => ClientContentMappings.MapGalleryAlbum(row, _mediaUrls, now)).ToArray();
    }

    public async Task<GalleryAlbumDetailDto> GetGalleryAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var albumId = ClientContentMappings.RequiredId(id);
        var album = await _repository.GetGalleryAlbumAsync(albumId, cancellationToken)
            ?? throw new NotFoundException("Gallery album not found.", "GALLERY_ALBUM_NOT_FOUND");
        var items = await _repository.GetGalleryItemsAsync(albumId, cancellationToken);
        var content = GalleryEvents.Read(album.EventJson);
        var status = GalleryEvents.Status(content, album.EndsAt, _clock.LocalDateTime);
        var publicContent = GalleryEvents.Public(content);
        var paragraphs = publicContent is null
            ? ClientContentMappings.ParseStringArray(album.DetailContent)
            : GalleryEvents.Paragraphs(publicContent, album.AlbumTitle);
        return new GalleryAlbumDetailDto(album.Id, album.AlbumTitle, album.AlbumDescription,
            _mediaUrls.BuildUrl(album.CoverMediaId, "hero"), GalleryEvents.Period(album.PeriodText, content, album.EndsAt),
            album.EndsAt.HasValue ? ClientContentMappings.ToTaiwanOffset(album.EndsAt.Value) : null,
            paragraphs,
            items.Select(item => ClientContentMappings.MapGalleryItem(item, _mediaUrls)).ToArray(),
            status, publicContent);
    }

    public async Task<IReadOnlyList<GalleryItemDto>> GetGalleryItemsAsync(string id, CancellationToken cancellationToken)
        => (await GetGalleryAlbumAsync(id, cancellationToken)).Items;
}
