namespace ToBeClarify.Api.Services.Media;

// Internal persistence shape. Never serialize storage paths into API DTOs.
public sealed class PrivateImageRow
{
    public string Id { get; set; } = string.Empty;
    public string? StoragePath { get; set; }
    public long? ByteSize { get; set; }
    public string? Sha256 { get; set; }

    public Task<byte[]> Read(MediaDiskStorage disk, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(StoragePath) || ByteSize is null or <= 0 || string.IsNullOrWhiteSpace(Sha256))
            throw new InvalidDataException("Incomplete private image metadata.");
        return disk.ReadPrivate(new StoredImage(StoragePath, ByteSize.Value, Sha256), ct);
    }
}
