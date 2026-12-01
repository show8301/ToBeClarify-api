using Dapper;
using Microsoft.AspNetCore.StaticFiles;
using MySqlConnector;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Infrastructure;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Services.Media;

namespace ToBeClarify.Api.Services.Bgm;

public sealed class BgmService(AppDbContext db, MediaDiskStorage storage, IAppClock clock, ILogger<BgmService> logger)
{
    private const string PlaylistQuery = """
        SELECT s.IS_ENABLED AS IsEnabled, s.PLAYBACK_MODE AS PlaybackMode, s.STARTUP_MODE AS StartupMode,
               s.DEFAULT_VOLUME AS DefaultVolume, p.TRACK_ID AS TrackId
        FROM BGM_SETTINGS s
        LEFT JOIN BGM_PLAYLIST_ITEMS p ON p.SETTINGS_ID = s.ID
        WHERE s.ID = 1
        ORDER BY p.SORT_ORDER;
        """;

    private static readonly FileExtensionContentTypeProvider FileTypes = new();

    public async Task<BgmAdminSettings> GetSettingsAsync(CancellationToken ct)
    {
        await using var connection = await db.CreateOpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<PlaylistRow>(new CommandDefinition(PlaylistQuery, cancellationToken: ct))).AsList();
        var row = rows[0];
        var settings = new BgmSettingsDto(row.IsEnabled, row.PlaybackMode, row.StartupMode, row.DefaultVolume);
        return new(settings, rows.Select(item => item.TrackId).OfType<string>().ToArray());
    }

    public async Task<PublicBgmSettings> GetPublicAsync(CancellationToken ct)
    {
        var result = await GetSettingsAsync(ct);
        return new(result.Settings, result.Settings.IsEnabled ? result.TrackIds.Select(id => new PublicBgmTrack(id)).ToArray() : []);
    }

    public async Task<BgmAdminSettings> SaveSettingsAsync(BgmSettingsUpdate input, string actor, CancellationToken ct)
    {
        if (input.PlaybackMode is not ("sequential" or "shuffle" or "single")
            || input.StartupMode is not ("manual" or "auto") || input.DefaultVolume is < 0 or > 100
            || input.TrackIds is null || input.TrackIds.Any(id => id == Guid.Empty)
            || input.TrackIds.Distinct().Count() != input.TrackIds.Length)
            throw new BusinessException("播放設定或播放清單無效。", "BGM_SETTINGS_INVALID");
        if (input.IsEnabled && input.TrackIds.Length == 0)
            throw new BusinessException("請先加入至少一首曲目再啟用 BGM。", "BGM_PLAYLIST_EMPTY");

        var trackIds = input.TrackIds.Select(id => id.ToString("D")).ToArray();
        await using var connection = await db.CreateOpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await LockSettingsAsync(connection, transaction, ct);
        if (trackIds.Length != 0 && await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM BGM_TRACKS WHERE ID IN @TrackIds;", new { TrackIds = trackIds }, transaction, cancellationToken: ct)) != trackIds.Length)
            throw new ConflictException("部分曲目已被刪除，請重新載入音樂庫。", "BGM_TRACK_UNAVAILABLE");

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE BGM_SETTINGS SET IS_ENABLED=@IsEnabled, PLAYBACK_MODE=@PlaybackMode,
                STARTUP_MODE=@StartupMode, DEFAULT_VOLUME=@DefaultVolume, UPDATED_AT=@Now, UPDATED_BY=@Actor
            WHERE ID=1;
            DELETE FROM BGM_PLAYLIST_ITEMS WHERE SETTINGS_ID=1;
            """, new { input.IsEnabled, input.PlaybackMode, input.StartupMode, input.DefaultVolume, Now = clock.LocalDateTime, Actor = actor },
            transaction, cancellationToken: ct));
        if (trackIds.Length != 0)
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO BGM_PLAYLIST_ITEMS (SETTINGS_ID, TRACK_ID, SORT_ORDER) VALUES (1, @TrackId, @SortOrder);",
                trackIds.Select((id, index) => new { TrackId = id, SortOrder = index }), transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(new(input.IsEnabled, input.PlaybackMode, input.StartupMode, input.DefaultVolume), trackIds);
    }

    public async Task<IReadOnlyList<BgmTrackDto>> ListAsync(CancellationToken ct)
    {
        await using var connection = await db.CreateOpenConnectionAsync(ct);
        return (await connection.QueryAsync<BgmTrackDto>(new CommandDefinition("""
            SELECT ID AS Id, DISPLAY_NAME AS DisplayName, DURATION_SECONDS AS DurationSeconds
            FROM BGM_TRACKS ORDER BY CREATED_AT DESC, ID;
            """, cancellationToken: ct))).AsList();
    }

    public async Task<BgmTrackDto> UploadAsync(IFormFile file, string displayName, double? durationSeconds, string actor, CancellationToken ct)
    {
        var name = ValidateName(displayName);
        if (file.Length <= 0) throw new BusinessException("請選擇要上傳的音樂檔案。", "BGM_FILE_REQUIRED");
        var originalName = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (originalName.Length > 255) originalName = originalName[..255];
        var id = Guid.NewGuid().ToString("D");
        var path = $"bgm/{id}";
        var mime = FileTypes.TryGetContentType(originalName, out var mappedType) && mappedType.StartsWith("audio/", StringComparison.Ordinal)
            ? mappedType : "audio/mpeg";
        var duration = durationSeconds is > 0 && double.IsFinite(durationSeconds.Value) ? durationSeconds : null;
        var entry = new BgmTrackDto(id, name, duration);

        await using var connection = await db.CreateOpenConnectionAsync(ct);
        await using var source = file.OpenReadStream();
        await storage.WritePublic(path, source, ct);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO BGM_TRACKS (ID, DISPLAY_NAME, ORIGINAL_FILE_NAME, STORAGE_PATH, MIME_TYPE, FILE_SIZE_BYTES,
                    DURATION_SECONDS, CREATED_AT, CREATED_BY)
                VALUES (@Id, @Name, @OriginalName, @Path, @Mime, @Size, @Duration, @Now, @Actor);
                """, new { Id = id, Name = name, OriginalName = originalName, Path = path, Mime = mime, Size = file.Length,
                    Duration = duration, Now = clock.LocalDateTime, Actor = actor }, cancellationToken: ct));
        }
        catch
        {
            CleanupFile(path);
            throw;
        }
        return entry;
    }

    public async Task<BgmTrackDto> RenameAsync(Guid id, string displayName, CancellationToken ct)
    {
        var name = ValidateName(displayName);
        await using var connection = await db.CreateOpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var track = await connection.QuerySingleOrDefaultAsync<BgmTrackDto>(new CommandDefinition("""
            SELECT ID AS Id, DISPLAY_NAME AS DisplayName, DURATION_SECONDS AS DurationSeconds
            FROM BGM_TRACKS WHERE ID=@Id FOR UPDATE;
            """, new { Id = id.ToString("D") }, transaction, cancellationToken: ct)) ?? throw MissingTrack();
        await connection.ExecuteAsync(new CommandDefinition("UPDATE BGM_TRACKS SET DISPLAY_NAME=@Name WHERE ID=@Id;",
            new { Name = name, track.Id }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return track with { DisplayName = name };
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var key = new { Id = id.ToString("D") };
        await using var connection = await db.CreateOpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await LockSettingsAsync(connection, transaction, ct);
        var path = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT STORAGE_PATH FROM BGM_TRACKS WHERE ID=@Id FOR UPDATE;", key, transaction, cancellationToken: ct)) ?? throw MissingTrack();
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM BGM_PLAYLIST_ITEMS WHERE TRACK_ID=@Id);", key, transaction, cancellationToken: ct)))
            throw new ConflictException("請先將音樂移出播放清單並儲存設定。", "BGM_TRACK_IN_USE");
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM BGM_TRACKS WHERE ID=@Id;", key, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        CleanupFile(path);
    }

    public async Task<(FileStream Stream, string Mime)> OpenAsync(Guid id, bool publishedOnly, CancellationToken ct)
    {
        await using var connection = await db.CreateOpenConnectionAsync(ct);
        var media = await connection.QuerySingleOrDefaultAsync<TrackFile>(new CommandDefinition("""
            SELECT t.STORAGE_PATH AS StoragePath, t.MIME_TYPE AS Mime
            FROM BGM_TRACKS t WHERE t.ID=@Id
            AND (@PublishedOnly=FALSE OR EXISTS (
                SELECT 1 FROM BGM_PLAYLIST_ITEMS p JOIN BGM_SETTINGS s ON s.ID=p.SETTINGS_ID
                WHERE p.TRACK_ID=t.ID AND s.IS_ENABLED=TRUE
            ));
            """, new { Id = id.ToString("D"), PublishedOnly = publishedOnly }, cancellationToken: ct)) ?? throw MissingTrack();
        try { return (storage.OpenPublic(media.StoragePath), media.Mime); }
        catch (FileNotFoundException) { throw MissingTrack(); }
        catch (DirectoryNotFoundException) { throw MissingTrack(); }
    }

    private static Task<int> LockSettingsAsync(MySqlConnection connection, MySqlTransaction transaction, CancellationToken ct)
        => connection.QuerySingleAsync<int>(new CommandDefinition(
            "SELECT ID FROM BGM_SETTINGS WHERE ID=1 FOR UPDATE;", transaction: transaction, cancellationToken: ct));

    private static string ValidateName(string? input)
    {
        var name = input?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 160)
            throw new BusinessException("音樂名稱須為 1 至 160 個字元。", "BGM_NAME_INVALID");
        return name;
    }

    private static NotFoundException MissingTrack() => new("找不到音樂檔案。", "BGM_TRACK_NOT_FOUND");

    private void CleanupFile(string path)
    {
        try { storage.DeletePublic(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "BGM media cleanup failed for {Path}", path);
        }
    }

    private sealed class PlaylistRow
    {
        public bool IsEnabled { get; set; }
        public string PlaybackMode { get; set; } = "";
        public string StartupMode { get; set; } = "";
        public int DefaultVolume { get; set; }
        public string? TrackId { get; set; }
    }

    private sealed class TrackFile
    {
        public string StoragePath { get; set; } = "";
        public string Mime { get; set; } = "";
    }
}
