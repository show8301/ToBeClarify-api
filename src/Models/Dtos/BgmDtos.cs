using System.Text.Json.Serialization;

namespace ToBeClarify.Api.Models.Dtos;

public sealed record BgmSettingsDto(bool IsEnabled, string PlaybackMode, string StartupMode, int DefaultVolume);
public sealed record BgmSettingsUpdate(
    [property: JsonRequired] bool IsEnabled,
    string PlaybackMode,
    string StartupMode,
    [property: JsonRequired] int DefaultVolume,
    Guid[] TrackIds);
public sealed record BgmAdminSettings(BgmSettingsDto Settings, IReadOnlyList<string> TrackIds);
public sealed record PublicBgmSettings(BgmSettingsDto Settings, IReadOnlyList<PublicBgmTrack> Tracks);
public sealed record PublicBgmTrack(string Id);
public sealed record BgmTrackDto(string Id, string DisplayName, double? DurationSeconds);
public sealed record BgmTrackRename(string DisplayName);
