using Microsoft.Extensions.Options;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Models.Entities;
using ToBeClarify.Api.Models.Media;
using ToBeClarify.Api.Repositories.Client.Media;

namespace ToBeClarify.Api.Services.Media;

public sealed record MediaFileResult(Stream Stream, string ContentType, string FileName, int Version);

public sealed class MediaFileService
{
    // This service is scoped. Share bounded locks so simultaneous requests cannot see partial files.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly IMediaRepository _repository;
    private readonly string _rootPath;
    private readonly MediaDiskStorage _disk;

    public MediaFileService(
        IMediaRepository repository,
        IOptions<MediaOptions> options,
        IWebHostEnvironment environment,
        MediaDiskStorage disk)
    {
        _repository = repository;
        _disk = disk;
        var configuredRoot = options.Value.RootPath?.Trim();
        if (string.IsNullOrWhiteSpace(configuredRoot))
            throw new InvalidOperationException("Media:RootPath must be configured.");
        _rootPath = Path.GetFullPath(configuredRoot, environment.ContentRootPath);
        Directory.CreateDirectory(_rootPath);
    }

    public async Task<MediaFileResult> OpenAsync(string id, string? variant, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new BusinessException("Media id is required.", "MEDIA_ID_REQUIRED");

        var asset = await _repository.GetByIdAsync(id.Trim(), cancellationToken)
            ?? throw new NotFoundException("Media asset not found.", "MEDIA_NOT_FOUND");
        var normalizedVariant = NormalizeVariant(variant);
        var sourcePath = ResolveSafePath(asset.StoragePath);
        if (!File.Exists(sourcePath))
            throw new NotFoundException("Media file not found on disk.", "MEDIA_FILE_NOT_FOUND");

        if (normalizedVariant == "original")
        {
            return new MediaFileResult(File.OpenRead(sourcePath), asset.MimeType, Path.GetFileName(sourcePath), asset.Version);
        }

        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        var artwork = stem.EndsWith(MediaVariants.ArtworkSuffix, StringComparison.Ordinal);
        var modern = artwork || stem.EndsWith(MediaVariants.PhotoSuffix, StringComparison.Ordinal);
        var profile = modern ? MediaVariants.ForUpload(normalizedVariant, asset.Category)
            : MediaVariants.Profiles[normalizedVariant];
        var versioned = normalizedVariant.EndsWith("-v2", StringComparison.Ordinal);
        var filename = $"{stem}_{normalizedVariant}.webp";
        var relative = Path.Combine(Path.GetDirectoryName(asset.StoragePath) ?? "", filename).Replace('\\', '/');
        var derivedPath = ResolveSafePath(relative);

        // Newly normalized masters and already public, compact legacy WebP photos can be served
        // at their native resolution. Keep the variant-specific ETag even when reusing bytes.
        if ((modern || normalizedVariant == "zoom-v2") && asset.MimeType == "image/webp"
            && asset.Width is > 0 && asset.Height is > 0 && asset.Width <= profile.Width && asset.Height <= profile.Height
            && (artwork || asset.FileSize is > 0 && asset.FileSize <= (profile.TargetBytes ?? MediaVariants.DisplayBudget)))
        {
            var source = _disk.OpenPublic(asset.StoragePath);
            if (modern || CanReuseLegacyWebp(source))
                return new MediaFileResult(source, "image/webp", filename, asset.Version);
            source.Dispose();
        }

        if (!File.Exists(derivedPath))
        {
            var gate = Gates[(int)((uint)StringComparer.OrdinalIgnoreCase.GetHashCode(derivedPath) % Gates.Length)];
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (!File.Exists(derivedPath))
                {
                    try
                    {
                        await GenerateAsync(asset, relative, profile, artwork, modern || versioned, cancellationToken);
                    }
                    catch (IOException) when (File.Exists(derivedPath)) { /* Atomic write won by another worker. */ }
                }
            }
            finally { gate.Release(); }
        }
        return new MediaFileResult(_disk.OpenPublic(relative), "image/webp", filename, asset.Version);
    }

    private static string NormalizeVariant(string? variant)
    {
        var value = string.IsNullOrWhiteSpace(variant) ? "original" : variant.Trim().ToLowerInvariant();
        if (value != "original" && !MediaVariants.Profiles.ContainsKey(value))
            throw new BusinessException("Unsupported media variant.", "MEDIA_VARIANT_INVALID");
        return value;
    }

    private string ResolveSafePath(string storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath) || Path.IsPathRooted(storagePath))
            throw new BusinessException("Invalid media storage path.", "MEDIA_PATH_INVALID");

        var root = Path.GetFullPath(_rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, storagePath));
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("Invalid media storage path.", "MEDIA_PATH_INVALID");
        return fullPath;
    }

    private static bool CanReuseLegacyWebp(Stream source)
    {
        if (source.Length < 30) return false;
        Span<byte> header = stackalloc byte[30];
        source.ReadExactly(header);
        source.Position = 0;
        // Exclude animation, EXIF and XMP from the legacy shortcut.
        return header[8..12].SequenceEqual("WEBP"u8) && (header[12..16].SequenceEqual("VP8 "u8)
            || header[12..16].SequenceEqual("VP8L"u8)
            || (header[12..16].SequenceEqual("VP8X"u8) && (header[20] & 0x0e) == 0));
    }

    private async Task GenerateAsync(MediaAssetRow asset, string target, MediaVariant profile,
        bool artwork, bool modern, CancellationToken ct)
    {
        await MediaImage.Slots.WaitAsync(ct);
        try
        {
            await using var input = _disk.OpenPublic(asset.StoragePath);
            using var image = modern ? await MediaImage.ReadStatic(input, null, ct) : await Image.LoadAsync(input, ct);
            if (modern)
            {
                image.Mutate(x => x.AutoOrient());
                var size = profile.Fit(image.Width, image.Height);
                if (size != image.Size) image.Mutate(x => x.Resize(size.Width, size.Height, KnownResamplers.Lanczos3));
            }
            else
            {
                image.Mutate(x => x.Resize(new ResizeOptions
                {
                    Size = new Size(profile.Width, profile.Height), Mode = ResizeMode.Max
                }));
            }
            var bytes = await MediaImage.Encode(image, artwork, profile, ct);
            await using var output = new MemoryStream(bytes, writable: false);
            await _disk.WritePublic(target, output, ct);
        }
        finally { MediaImage.Slots.Release(); }
    }
}
