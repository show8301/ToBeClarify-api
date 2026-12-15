using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Repositories.Client.Staff;
using ToBeClarify.Api.Services.Client.Shared;
using ToBeClarify.Api.Services.Media;

namespace ToBeClarify.Api.Services.Client.Staff;

public sealed class StaffService : IStaffService
{
    private readonly IStaffRepository _repository;
    private readonly MediaUrlService _mediaUrls;

    public StaffService(IStaffRepository repository, MediaUrlService mediaUrls)
    {
        _repository = repository;
        _mediaUrls = mediaUrls;
    }

    public async Task<IReadOnlyList<StaffListItemDto>> GetStaffAsync(int? limit, CancellationToken cancellationToken, DateOnly? businessDate = null)
    {
        if (limit is < 1 or > 100) throw new BusinessException("Limit must be between 1 and 100.", "INVALID_LIMIT");
        var rows = await _repository.GetStaffMembersAsync(limit, cancellationToken, businessDate);
        var services = await _repository.GetStaffServicesAsync(rows.Select(row => row.Id).ToArray(), cancellationToken);
        return rows.Select(row => ClientContentMappings.MapStaffListItem(row,
            services.Where(service => service.StaffId == row.Id), _mediaUrls)).ToArray();
    }

    public async Task<StaffDetailDto> GetStaffDetailAsync(string id, CancellationToken cancellationToken)
    {
        var staffId = ClientContentMappings.RequiredId(id);
        var row = await _repository.GetStaffMemberAsync(staffId, cancellationToken)
            ?? throw new NotFoundException("Staff member not found.", "STAFF_NOT_FOUND");
        var servicesTask = _repository.GetStaffServicesAsync(staffId, cancellationToken);
        var galleryTask = _repository.GetStaffGalleryItemsAsync([staffId], cancellationToken);
        await Task.WhenAll(servicesTask, galleryTask);
        var services = await servicesTask;
        var gallery = await galleryTask;
        return new StaffDetailDto(row.Id, row.DisplayName, row.Nickname,
            _mediaUrls.BuildUrl(row.AvatarMediaId, "card"), _mediaUrls.BuildUrl(row.SignatureMediaId, "card"), row.RoleTitle,
            row.ShortBio, row.ProfileBio, row.ProfileLinkUrl, row.ProfileLinkText,
            row.IsWorkingToday, row.CurrentStatus, row.StatusText, row.TodayShift,
            row.IsNominatable,
            gallery.Select(item => new StaffGalleryItemDto(item.Id,
                _mediaUrls.BuildUrl(item.MediaId, "full") ?? string.Empty)
            {
                ThumbnailUrl = _mediaUrls.BuildUrl(item.MediaId, "thumbnail"),
                Sources = _mediaUrls.PhotoSources(item.MediaId, item.ImageWidth, item.ImageHeight, item.ImageBytes)
            }).ToArray(),
            services.Where(service => service.ServiceType == "common").Select(service => ClientContentMappings.MapStaffService(service, row.IsNominatable)).ToArray(),
            services.Where(service => service.ServiceType == "special").Select(service => ClientContentMappings.MapStaffService(service, row.IsNominatable)).ToArray());
    }

    public async Task<IReadOnlyList<StaffServiceDto>> GetStaffServicesAsync(string id, CancellationToken cancellationToken, DateOnly? businessDate = null)
    {
        var staffId = ClientContentMappings.RequiredId(id);
        var row = await _repository.GetStaffMemberAsync(staffId, cancellationToken, businessDate)
            ?? throw new NotFoundException("Staff member not found.", "STAFF_NOT_FOUND");
        var rows = await _repository.GetStaffServicesAsync(staffId, cancellationToken);
        return rows.Select(service => ClientContentMappings.MapStaffService(service, row.IsNominatable)).ToArray();
    }
}
