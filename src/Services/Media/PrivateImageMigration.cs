using Dapper;
using ToBeClarify.Api.Infrastructure;

namespace ToBeClarify.Api.Services.Media;

// Keep the deployed CLI and summary format stable for verify-private-images.ps1.
public sealed class PrivateImageMigration(AppDbContext db, MediaDiskStorage disk, ILogger<PrivateImageMigration> logger)
{
    public async Task Run(string mode, CancellationToken ct)
    {
        if (mode is not ("verify" or "report-orphans"))
            throw new ArgumentException("private-image-migration must be verify or report-orphans.");
        _ = disk.PrivateRoot; // Validate configuration before touching any records.
        if (mode == "report-orphans") { await ReportOrphans(ct); return; }
        var processed = 0;
        foreach (var category in new[] { "guestbook", "delivery" })
        {
            var categoryCount = 0;
            long categoryBytes = 0;
            var table = category == "guestbook" ? "GUESTBOOK_IMAGES" : "ART_DELIVERY_ASSETS";
            var predicate = category == "guestbook" ? "TRUE" : "KIND='image'";
            string cursor = "";
            while (true)
            {
                await using var c = await db.CreateOpenConnectionAsync(ct);
                var rows = (await c.QueryAsync<PrivateImageRow>(new CommandDefinition(
                    $"""
                    SELECT ID AS Id, STORAGE_PATH AS StoragePath, BYTE_SIZE AS ByteSize, SHA256 AS Sha256
                    FROM {table} WHERE {predicate} AND ID > @Cursor ORDER BY ID LIMIT 100;
                    """, new { Cursor = cursor }, cancellationToken: ct))).AsList();
                if (rows.Count == 0) break;
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var bytes = await row.Read(disk, ct);
                    processed++;
                    categoryCount++;
                    categoryBytes += bytes.LongLength;
                }
                cursor = rows[^1].Id;
                logger.LogInformation("Private image migration {Mode}: {Category}, processed {Count} images.", mode, category, processed);
            }
            logger.LogInformation("Private image migration {Mode}: {Category} complete, {Count} images, {Bytes} bytes verified.", mode, category, categoryCount, categoryBytes);
        }
        logger.LogInformation("Private image migration {Mode} completed: {Count} images. Includes hidden/detached guestbook images and soft-removed delivery attachments.", mode, processed);
    }

    private async Task ReportOrphans(CancellationToken ct)
    {
        await using var c = await db.CreateOpenConnectionAsync(ct);
        var paths = (await c.QueryAsync<string>(new CommandDefinition("""
            SELECT STORAGE_PATH FROM GUESTBOOK_IMAGES WHERE STORAGE_PATH IS NOT NULL
            UNION SELECT STORAGE_PATH FROM ART_DELIVERY_ASSETS WHERE STORAGE_PATH IS NOT NULL;
            """, cancellationToken: ct))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        // Report only: crashes/ambiguous commits can leave files. Never infer deletion
        // authority from age alone, especially while uploads or migration are active.
        if (Directory.Exists(disk.PrivateRoot))
            foreach (var file in Directory.EnumerateFiles(disk.PrivateRoot, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            }))
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.GetRelativePath(disk.PrivateRoot, file).Replace(Path.DirectorySeparatorChar, '/');
                if (!paths.Contains(path))
                {
                    logger.LogInformation("Unreferenced private file (report only): {RelativePath}", path);
                    count++;
                }
            }
        logger.LogInformation("Private image orphan report completed: {Count} files; no files deleted.", count);
    }
}
