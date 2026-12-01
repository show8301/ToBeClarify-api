using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ToBeClarify.Api.Models.Common;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Services.Bgm;

namespace ToBeClarify.Api.Controllers.Client;

[ApiController, AllowAnonymous, Route("api/client/bgm")]
public sealed class BgmController(BgmService bgm) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<PublicBgmSettings>> Settings(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return ApiResponse<PublicBgmSettings>.Ok(await bgm.GetPublicAsync(ct));
    }

    [HttpGet("tracks/{id:guid}/content"), HttpHead("tracks/{id:guid}/content")]
    public async Task<IActionResult> Content(Guid id, CancellationToken ct)
    {
        var media = await bgm.OpenAsync(id, publishedOnly: true, ct);
        Response.Headers.CacheControl = "private, max-age=60";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(media.Stream, media.Mime, enableRangeProcessing: true);
    }
}
