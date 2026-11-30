using System.Globalization;
using System.Text.Json;

namespace QuotaDock.Core;

public sealed record QuotaWindow(double ConsumedPercent, int SpanMinutes, DateTimeOffset ResetsOn)
{
    public string Id => $"{SpanMinutes}@{ResetsOn.ToUnixTimeSeconds()}";
    public double AvailablePercent => Math.Clamp(100 - ConsumedPercent, 0, 100);
    public bool IsWeekly => SpanMinutes >= 10_080;
    public string Caption => LabelForMinutes(SpanMinutes);
    public string RowLabel => IsWeekly ? "周额度" : SpanMinutes % 60 == 0 ? $"{SpanMinutes / 60} 小时" : $"{SpanMinutes} 分钟";
    public string ShortCaption => IsWeekly ? "周" : SpanMinutes % 60 == 0 ? $"{SpanMinutes / 60}h" : $"{SpanMinutes}m";
    public static string LabelForMinutes(int minutes) => minutes <= 0 ? "额度" : minutes >= 10_080
        ? minutes / 10_080 >= 2 ? $"{minutes / 10_080} 周额度" : "周额度"
        : minutes % 60 == 0 ? $"{minutes / 60} 小时额度" : $"{minutes} 分钟额度";
}

public sealed record QuotaGroup(string Id, string? Label, string? Tier, QuotaWindow? Primary, QuotaWindow? Secondary, string? HaltedBy)
{
    public IReadOnlyList<QuotaWindow> Windows => new[] { Primary, Secondary }.OfType<QuotaWindow>().ToArray();
}

public sealed record QuotaReport(IReadOnlyList<QuotaGroup> Groups, DateTimeOffset SampledAt)
{
    public QuotaGroup? MainGroup => Groups.FirstOrDefault(g => g.Id == "codex") ?? Groups.FirstOrDefault();
    public QuotaWindow? FeaturedWindow => MainGroup?.Primary ?? MainGroup?.Secondary;
    public string? TierTag => MainGroup?.Tier ?? Groups.Select(g => g.Tier).FirstOrDefault(t => t is not null);
}

public sealed class QuotaDecodeException(string message) : Exception(message);

/// <summary>A direct port of Sources/QuotaModel.swift. Grouped payloads take precedence, including empty grouped objects.</summary>
public static class QuotaDecoder
{
    public static QuotaReport Decode(JsonElement payload, DateTimeOffset? sampledAt = null)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new QuotaDecodeException("额度服务返回了无法识别的数据。");
        List<QuotaGroup> groups = [];
        if (payload.TryGetProperty("rateLimitsByLimitId", out var grouped) && grouped.ValueKind == JsonValueKind.Object)
        {
            foreach (var pair in grouped.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                if (DecodeGroup(pair.Value, pair.Name) is { } group) groups.Add(group);
        }
        else if (payload.TryGetProperty("rateLimits", out var single) && DecodeGroup(single, Text(single, "limitId") ?? "codex") is { } group)
            groups.Add(group);
        if (groups.Count == 0) throw new QuotaDecodeException("额度服务尚未提供可用的额度数据。");
        return new QuotaReport(groups, sampledAt ?? DateTimeOffset.UtcNow);
    }

    public static QuotaReport Decode(string json, DateTimeOffset? sampledAt = null)
    {
        using var document = JsonDocument.Parse(json);
        return Decode(document.RootElement, sampledAt);
    }

    private static QuotaGroup? DecodeGroup(JsonElement value, string fallback) => value.ValueKind != JsonValueKind.Object ? null : new(
        Text(value, "limitId") ?? fallback, Text(value, "limitName"), Text(value, "planType"),
        Window(value, "primary"), Window(value, "secondary"), Text(value, "rateLimitReachedType"));

    private static QuotaWindow? Window(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var window) || window.ValueKind != JsonValueKind.Object) return null;
        var consumed = Number(window, "usedPercent");
        var minutes = Number(window, "windowDurationMins");
        var reset = Number(window, "resetsAt");
        if (consumed is null || minutes is null || reset is null || minutes < int.MinValue || minutes > int.MaxValue) return null;
        try { return new(consumed.Value, (int)minutes.Value, DateTimeOffset.UnixEpoch.AddSeconds(reset.Value)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
    private static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static double? Number(JsonElement value, string key) => value.TryGetProperty(key, out var property)
        && property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
}
