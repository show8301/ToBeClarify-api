using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ToBeClarify.Api.Auth;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Models.Common;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Services.Bgm;

namespace ToBeClarify.Api.Controllers.Admin;

[ApiController, Authorize(Policy = AdminAuthConstants.AdminPolicy), Route("api/admin/bgm")]
public sealed class AdminBgmController(BgmService bgm) : ControllerBase
{
    [HttpGet("settings")]
    public async Task<ApiResponse<BgmAdminSettings>> Settings(CancellationToken ct)
        => ApiResponse<BgmAdminSettings>.Ok(await bgm.GetSettingsAsync(ct));

    [HttpPut("settings")]
    public async Task<ApiResponse<BgmAdminSettings>> Save(BgmSettingsUpdate input, CancellationToken ct)
        => ApiResponse<BgmAdminSettings>.Ok(await bgm.SaveSettingsAsync(input, AccountId(), ct));

    [HttpGet("tracks")]
    public async Task<ApiResponse<IReadOnlyList<BgmTrackDto>>> Tracks(CancellationToken ct)
        => ApiResponse<IReadOnlyList<BgmTrackDto>>.Ok(await bgm.ListAsync(ct));

    [HttpPost("tracks"), Consumes("multipart/form-data"), DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue), EnableRateLimiting("ordering-write")]
    public async Task<ApiResponse<BgmTrackDto>> Upload([FromForm] IFormFile file, [FromForm] string name, [FromForm] double? durationSeconds, CancellationToken ct)
        => ApiResponse<BgmTrackDto>.Ok(await bgm.UploadAsync(file, name, durationSeconds, AccountId(), ct));

    [HttpPatch("tracks/{id:guid}")]
    public async Task<ApiResponse<BgmTrackDto>> Rename(Guid id, BgmTrackRename input, CancellationToken ct)
        => ApiResponse<BgmTrackDto>.Ok(await bgm.RenameAsync(id, input.DisplayName, ct));

    [HttpDelete("tracks/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await bgm.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpGet("tracks/{id:guid}/content"), HttpHead("tracks/{id:guid}/content")]
    public async Task<IActionResult> Content(Guid id, CancellationToken ct)
    {
        var media = await bgm.OpenAsync(id, publishedOnly: false, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(media.Stream, media.Mime, enableRangeProcessing: true);
    }

    private string AccountId() => User.FindFirst(AdminAuthConstants.UserIdClaimType)?.Value
        ?? throw new UnauthorizedException("請重新登入後台。");
}
