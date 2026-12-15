using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;
using ToBeClarify.Api.Exceptions;

namespace ToBeClarify.Api.Services.Media;

internal sealed record StoredMaster(byte[] Bytes, int Width, int Height);

internal static class MediaImage
{
    private const int MaxUploadBytes = 9 * 1024 * 1024;
    private const long MaxPixels = 32_000_000;
    private const int MaxEdge = 16384;
    // Bound simultaneous large decodes across request-scoped services.
    internal static readonly SemaphoreSlim Slots = new(2, 2);

    public static async Task<Image> ReadStatic(Stream input, string? contentType, CancellationToken ct)
    {
        try
        {
            var options = new DecoderOptions { MaxFrames = 2 };
            var info = await Image.IdentifyAsync(options, input, ct);
            if (info.Width > MaxEdge || info.Height > MaxEdge || (long)info.Width * info.Height > MaxPixels)
                throw new BusinessException("圖片超過 3200 萬畫素或單邊 16384 px，請縮小後再上傳。", "MEDIA_DIMENSIONS");
            if (info.FrameMetadataCollection.Count > 1) throw Animated();
            var mime = info.Metadata.DecodedImageFormat?.DefaultMimeType;
            if (mime is not ("image/jpeg" or "image/png" or "image/webp" or "image/gif")
                || (contentType != null && !string.Equals(contentType, mime, StringComparison.OrdinalIgnoreCase)))
                throw Invalid();
            input.Position = 0;
            var image = await Image.LoadAsync(options, input, ct);
            if (image.Frames.Count == 1) return image;
            image.Dispose();
            throw Animated();
        }
        catch (UnknownImageFormatException) { throw Invalid(); }
        catch (InvalidImageContentException) { throw Invalid(); }
        catch (NotSupportedException) { throw Invalid(); }
    }

    public static async Task<StoredMaster> Prepare(IFormFile file, bool artwork, CancellationToken ct)
    {
        await Slots.WaitAsync(ct);
        try
        {
            await using var input = file.OpenReadStream();
            using var image = await ReadStatic(input, file.ContentType, ct);
            image.Mutate(x => x.AutoOrient());
            var profile = MediaVariants.Profiles["zoom-v2"];
            var size = profile.Fit(image.Width, image.Height);
            // Only a fully decoded, static, metadata-free single WebP payload can bypass the encoder.
            if (!artwork && size == image.Size && file.ContentType == "image/webp" && file.Length <= MaxUploadBytes)
            {
                input.Position = 0;
                var bytes = new byte[checked((int)file.Length)];
                await input.ReadExactlyAsync(bytes, ct);
                if (StaticPixels(bytes) is { } pixels) return new(pixels, size.Width, size.Height);
            }

            for (var attempt = 0; attempt < 12; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                using var resized = size == image.Size ? null : image.Clone(x => x.Resize(size.Width, size.Height, KnownResamplers.Lanczos3));
                var bytes = await Encode(resized ?? image, artwork, profile, ct);
                if (bytes.Length <= MaxUploadBytes) return new(bytes, size.Width, size.Height);
                if (artwork) break;
                var next = new Size((int)(size.Width * .85), (int)(size.Height * .85));
                if (Math.Max(next.Width, next.Height) < 2048 || next.Width < 1 || next.Height < 1) break;
                size = next;
            }
            throw new BusinessException("處理後圖片仍超過 9 MiB，請縮小來源或調整內容。", "MEDIA_FILE_TOO_LARGE");
        }
        finally { Slots.Release(); }
    }

    private static byte[]? StaticPixels(byte[] bytes)
    {
        // Canvas WebP may carry an ICC profile. Preserve the compressed image, never copy
        // metadata chunks from the upload into the public master.
        var data = bytes.AsSpan();
        if (data.Length < 20 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8))
            return null;
        var offset = 12;
        if (data.Length >= 38 && data[12..16].SequenceEqual("VP8X"u8) && data[20] == 0x20
            && data[30..34].SequenceEqual("ICCP"u8))
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data[34..]);
            if (length > data.Length - 46) return null;
            offset = 38 + (int)(length + length % 2);
        }
        if (offset > data.Length - 8) return null;
        var tag = data.Slice(offset, 4);
        if (!(tag.SequenceEqual("VP8 "u8) || tag.SequenceEqual("VP8L"u8))) return null;
        var payload = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
        if (payload + (long)(payload % 2) + offset + 8 != data.Length) return null;
        if (offset == 12) return bytes;
        var result = new byte[data.Length - offset + 12];
        data[..12].CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)result.Length - 8);
        data[offset..].CopyTo(result.AsSpan(12));
        return result;
    }

    public static async Task<byte[]> Encode(Image image, bool artwork, MediaVariant profile, CancellationToken ct)
    {
        await using var result = new MemoryStream();
        // Encode each candidate from the same pixels. Never feed one lossy result into the next.
        int[] qualities = !artwork && profile.TargetBytes != null
            ? [profile.Quality, Math.Min(profile.Quality - 2, 91), 87] : [profile.Quality];
        foreach (var quality in qualities)
        {
            result.SetLength(0);
            await image.SaveAsWebpAsync(result, new WebpEncoder
            {
                FileFormat = artwork ? WebpFileFormatType.Lossless : WebpFileFormatType.Lossy,
                SkipMetadata = true,
                Quality = quality
            }, ct);
            if (profile.TargetBytes == null || result.Length <= profile.TargetBytes) break;
        }
        return result.ToArray();
    }

    private static BusinessException Invalid() => new("請選擇有效且格式相符的圖片。", "MEDIA_IMAGE_INVALID");
    private static BusinessException Animated() => new("目前僅支援靜態圖片，請選擇單張圖片。", "MEDIA_ANIMATED");
}
