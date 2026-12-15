using SixLabors.ImageSharp;

namespace ToBeClarify.Api.Services.Media;

internal sealed record MediaVariant(int Width, int Height, int Quality, int? TargetBytes = null)
{
    public Size Fit(int width, int height)
    {
        var scale = Math.Min(1d, Math.Min((double)Width / width, (double)Height / height));
        return new Size(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}

internal static class MediaVariants
{
    public const int DisplayBudget = 1536 * 1024;
    public const int ZoomBudget = 4 * 1024 * 1024;
    public const int MasterEdge = 4096;
    public const string ArtworkSuffix = "_art";
    public const string PhotoSuffix = "_photo";

    // Versioned names keep existing URLs, ETags and previously cached derivatives intact.
    public static readonly IReadOnlyDictionary<string, MediaVariant> Profiles = new Dictionary<string, MediaVariant>
    {
        ["thumbnail"] = new(480, 480, 82),
        ["card"] = new(960, 720, 82),
        ["hero"] = new(1600, 1000, 82),
        ["full"] = new(2048, 2048, 82),
        ["tile-v2"] = new(960, 960, 86),
        ["screen-v2"] = new(1600, 1600, 91, DisplayBudget),
        ["photo-v2"] = new(2048, 2048, 93, DisplayBudget),
        ["zoom-v2"] = new(MasterEdge, MasterEdge, 95, ZoomBudget),
    };

    // Only newly uploaded assets use these sizes for legacy consumers.
    public static MediaVariant ForUpload(string name, string category) => name switch
    {
        "card" when category == "staff" => new(1200, 1500, 92),
        "card" when category == "menu" => new(1200, 900, 91),
        "card" => new(1440, 1080, 90),
        "hero" => new(2560, 2560, 91, DisplayBudget),
        "full" => Profiles["photo-v2"],
        _ => Profiles[name]
    };
}
