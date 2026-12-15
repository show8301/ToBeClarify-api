using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;
using ToBeClarify.Api.Exceptions;

namespace ToBeClarify.Api.Services.Client.Guestbook;

internal static class GuestbookImage
{
    private const int MaxBytes = 2 * 1024 * 1024;

    public static async Task<byte[]> Decode(string encoded, CancellationToken ct)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException) { throw Invalid(); }
        if (bytes.Length is 0 or > MaxBytes)
            throw new BusinessException("留言圖片上限為 2 MB。", "GUESTBOOK_IMAGE_TOO_LARGE");
        try
        {
            await using var input = new MemoryStream(bytes, writable: false);
            var format = await Image.DetectFormatAsync(input, ct);
            if (format.Name.ToUpperInvariant() is not ("JPEG" or "PNG" or "WEBP")) throw Invalid();
            input.Position = 0;
            var options = new DecoderOptions { MaxFrames = 2 };
            var info = await Image.IdentifyAsync(options, input, ct);
            if (info.FrameMetadataCollection.Count > 1) throw Invalid();
            if (info.Width > 6000 || info.Height > 6000 || (long)info.Width * info.Height > 12_000_000)
                throw new BusinessException("請將留言圖片縮小到 1,200 萬畫素以下。", "GUESTBOOK_IMAGE_DIMENSIONS");
            input.Position = 0;
            using var image = await Image.LoadAsync(options, input, ct);
            if (image.Frames.Count != 1) throw Invalid();
            image.Mutate(x => x.AutoOrient());
            if (Math.Max(image.Width, image.Height) > 1600)
                image.Mutate(x => x.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max, Size = new Size(1600, 1600), Sampler = KnownResamplers.Lanczos3
                }));
            await using var output = new MemoryStream();
            foreach (var quality in new[] { 91, 87, 83 })
            {
                output.SetLength(0);
                await image.SaveAsync(output, new WebpEncoder { Quality = quality, SkipMetadata = true }, ct);
                if (output.Length <= 1536 * 1024) break;
            }
            if (output.Length > MaxBytes)
                throw new BusinessException("處理後的圖片超過 2 MB，請縮小圖片。", "GUESTBOOK_IMAGE_TOO_LARGE");
            return output.ToArray();
        }
        catch (UnknownImageFormatException) { throw Invalid(); }
        catch (InvalidImageContentException) { throw Invalid(); }
    }

    private static BusinessException Invalid() => new("請選擇有效的靜態 JPEG、PNG 或 WebP 圖片。", "GUESTBOOK_IMAGE_INVALID");
}
