using System.Text.Json;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Models.Dtos;

namespace ToBeClarify.Api.Services;

internal static class GalleryEvents
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string? Serialize(GalleryEvent? value)
        => value is null ? null : JsonSerializer.Serialize(value, Options);

    public static GalleryEvent? Read(string? json)
        => string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<GalleryEvent>(json, Options);

    private static DateTimeOffset? Taiwan(DateTime? time)
        => time is null ? null : new DateTimeOffset(DateTime.SpecifyKind(time.Value, DateTimeKind.Unspecified), TimeSpan.FromHours(8));

    private static bool IsLink(string? link)
        => Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0 && !string.IsNullOrEmpty(uri.Host) && !link!.Contains('\\');

    public static void Validate(GalleryEvent? value, DateTime? end)
    {
        if (value is null) return;
        if (value.Version != 1 || value.Theme is not ("dream" or "christmas" or "rose" or "night" or "gold")
            || value.Headline?.Length > 100 || value.Location?.Length > 160 || value.Capacity?.Length > 100
            || value.ActionLabel?.Length > 30 || value.ActionUrl?.Length > 2048 || value.Blocks is null || value.Blocks.Count > 24)
            throw new BusinessException("活動版型或欄位格式不正確。", "EVENT_INVALID");

        var ids = new HashSet<string>();
        bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 80 && ids.Add(id);
        foreach (var block in value.Blocks)
        {
            if (block is null || !ValidId(block.Id) || block.Title is null || block.Title.Length > 100
                || block.Kind is not ("rules" or "prizes" or "bonus" or "text")
                || block.Lines is null || block.Lines.Count > 40
                || block.Lines.Any(line => line is null || !ValidId(line.Id) || line.Label?.Length > 100
                    || line.Text is null || line.Text.Length > 2000))
                throw new BusinessException("請檢查活動區塊與各項內容。", "EVENT_BLOCK_INVALID");
        }
        if (!value.Enabled) return;
        if (value.StartsAt >= end)
            throw new BusinessException("活動結束必須晚於開始。", "EVENT_TIME_INVALID");
        if (!string.IsNullOrWhiteSpace(value.ActionUrl) && !IsLink(value.ActionUrl))
            throw new BusinessException("請填寫有效的 HTTPS 連結。", "EVENT_LINK_INVALID");
    }

    public static GalleryStatus? Status(GalleryEvent? value, DateTime? end, DateTime now)
    {
        if (value is not { Enabled: true }) return null;
        var phase = now >= end ? "ended" : value.StartsAt is null ? "scheduled"
            : now < value.StartsAt ? "upcoming" : "live";
        DateTime?[] boundaries = [value.StartsAt, end];
        return new(phase, Taiwan(boundaries.Where(time => time > now).Min()), Taiwan(now)!.Value);
    }

    public static string? Period(string? text, GalleryEvent? value, DateTime? end)
    {
        if (!string.IsNullOrWhiteSpace(text) || value is not { Enabled: true, StartsAt: DateTime start })
            return text;
        var first = start.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (end is not DateTime last) return first;
        var format = last.Date == start.Date ? "HH:mm" : "yyyy/MM/dd HH:mm";
        return first + " – " + last.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
    }

    // Production Web reads only details until the verified dev build is promoted.
    // Project public fields, never the editor's archived copy.
    public static IReadOnlyList<string> Paragraphs(PublicGalleryEvent content, string albumTitle)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(content.Headline) && content.Headline != albumTitle)
            lines.Add(content.Headline);
        if (!string.IsNullOrWhiteSpace(content.Location)) lines.Add("活動地點　" + content.Location);
        if (!string.IsNullOrWhiteSpace(content.Capacity)) lines.Add(content.Capacity);
        if (content.ActionUrl is not null)
            lines.Add((string.IsNullOrWhiteSpace(content.ActionLabel) ? "查看連結" : content.ActionLabel) + "　" + content.ActionUrl);
        foreach (var block in content.Blocks)
        {
            if (!string.IsNullOrWhiteSpace(block.Title)) lines.Add(block.Title);
            var rank = 0;
            foreach (var line in block.Lines)
            {
                var label = string.IsNullOrWhiteSpace(line.Label) ? $"第 {rank + 1} 名" : line.Label;
                lines.Add(block.Kind == "prizes" ? label + "　" + line.Text : line.Text);
                rank++;
            }
        }
        return lines;
    }

    public static PublicGalleryEvent? Public(GalleryEvent? value)
    {
        if (value is not { Enabled: true }) return null;
        var blocks = value.Blocks.Select(block => block with
        {
            Lines = block.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text))
                .Select(line => line with { Label = line.Label ?? "" }).ToArray()
        }).Where(block => block.Lines.Count > 0).ToArray();
        return new(value.Theme, value.Headline, value.Location, value.Capacity, Taiwan(value.StartsAt),
            value.ActionLabel, IsLink(value.ActionUrl) ? value.ActionUrl : null, blocks);
    }
}
