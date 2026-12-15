using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using ToBeClarify.Api.Models.Media;
using ToBeClarify.Api.Models.Dtos;

namespace ToBeClarify.Api.Services.Media;

public sealed class MediaUrlService
{
    private readonly MediaOptions _options;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public MediaUrlService(IOptions<MediaOptions> options, IHttpContextAccessor httpContextAccessor)
    {
        _options = options.Value;
        _httpContextAccessor = httpContextAccessor;
    }

    public IReadOnlyList<PhotoSourceDto> PhotoSources(string? id, int? width, int? height, long? bytes)
    {
        if (string.IsNullOrWhiteSpace(id) || width is not > 0 || height is not > 0) return [];
        var edge = Math.Max(width.Value, height.Value);
        // Compact existing albums (typically 2400px WebP) can skip the lossy display pass.
        var compact = edge <= 2560 && bytes is > 0 and <= MediaVariants.DisplayBudget;
        var sources = new List<PhotoSourceDto>();
        void Add(string variant)
        {
            var size = MediaVariants.Profiles[variant].Fit(width.Value, height.Value);
            sources.Add(new PhotoSourceDto(BuildUrl(id, variant)!, size.Width, size.Height));
        }
        if (edge > 960) Add("tile-v2");
        if (!compact && edge > 1600) Add("screen-v2");
        if (!compact && edge > 2048) Add("photo-v2");
        Add("zoom-v2");
        return sources;
    }

    public string? BuildUrl(string? mediaId, string variant = "original")
        => BuildUrl(mediaId, null, variant);

    public string? BuildUrl(string? mediaId, string? legacyUrl, string variant = "original")
    {
        if (string.IsNullOrWhiteSpace(mediaId))
            return string.IsNullOrWhiteSpace(legacyUrl) ? null : legacyUrl;

        var path = $"{_options.RoutePrefix.TrimEnd('/')}/{Uri.EscapeDataString(mediaId)}";
        var url = QueryHelpers.AddQueryString(path, "variant", variant);
        var baseUrl = _options.PublicBaseUrl?.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(baseUrl)) return $"{baseUrl}{url}";

        var request = _httpContextAccessor.HttpContext?.Request;
        if (request is null) return url;
        return $"{request.Scheme}://{request.Host}{url}";
    }
}
