using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Options;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Models.Media;
using ToBeClarify.Api.Services.Media;

var root = Directory.CreateTempSubdirectory("tbc-storage-");
try
{
    var options = Options.Create(new MediaOptions { PrivateRootPath = root.FullName });
    var disk = new MediaDiskStorage(options, WebApplication.CreateBuilder().Environment);
    foreach (var category in new[] { "delivery", "guestbook" })
    {
        var bytes = "private-storage-test"u8.ToArray();
        var stored = await disk.WritePrivate(category, Guid.NewGuid().ToString(), bytes, default);
        var row = new PrivateImageRow { StoragePath = stored.StoragePath, Sha256 = stored.Sha256, ByteSize = stored.ByteSize };
        if (!(await row.Read(disk, default)).SequenceEqual(bytes)) throw new Exception("Read mismatch.");

        row.StoragePath = null;
        await Reject<InvalidDataException>(row, disk);
        row.StoragePath = stored.StoragePath;
        row.ByteSize = stored.ByteSize + 1;
        await Reject<InvalidDataException>(row, disk);
        row.ByteSize = stored.ByteSize;
        row.Sha256 = new string('0', 64);
        await Reject<InvalidDataException>(row, disk);
        row.Sha256 = stored.Sha256;
        File.Delete(Path.Combine(root.FullName, stored.StoragePath));
        await Reject<NotFoundException>(row, disk);
    }
    Console.WriteLine("Delivery and guestbook file reads, metadata, size, checksum and missing-file checks passed.");
}
finally
{
    root.Delete(recursive: true);
}

static async Task Reject<T>(PrivateImageRow row, MediaDiskStorage disk) where T : Exception
{
    try { await row.Read(disk, default); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}
