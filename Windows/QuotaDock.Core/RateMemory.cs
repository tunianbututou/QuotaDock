using System.Text.Json;

namespace QuotaDock.Core;

public sealed class RateMemory
{
    private readonly string filePath;
    private readonly object gate = new();
    private Dictionary<int, double> rates = [];
    public string? LastError { get; private set; }
    public RateMemory(string filePath)
    {
        this.filePath = Path.GetFullPath(filePath);
        try
        {
            if (File.Exists(filePath)) rates = JsonSerializer.Deserialize<Dictionary<int, double>>(File.ReadAllText(filePath)) ?? [];
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { LastError = error.Message; }
    }
    public void Remember(double dropPerMinute, int spanMinutes)
    {
        if (!double.IsFinite(dropPerMinute) || dropPerMinute <= 0) return;
        lock (gate)
        {
            if (rates.TryGetValue(spanMinutes, out var oldRate) && oldRate == dropPerMinute) return;
            rates[spanMinutes] = dropPerMinute;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                var temporary = filePath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(rates));
                File.Move(temporary, filePath, true);
                LastError = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { LastError = error.Message; }
        }
    }
    public double? Recall(int spanMinutes)
    {
        lock (gate) return rates.TryGetValue(spanMinutes, out var rate) && double.IsFinite(rate) && rate > 0 ? rate : null;
    }
}

/// <summary>The refreshEstimates logic from QuotaStream.swift, including blocked-window rate memory.</summary>
public sealed class ForecastCoordinator(UsageLedger ledger, RateMemory memory)
{
    public IReadOnlyDictionary<int, QuotaUsageEstimate> Estimates { get; private set; } = new Dictionary<int, QuotaUsageEstimate>();

    public IReadOnlyDictionary<int, QuotaUsageEstimate> Refresh(QuotaReport? report, DateTimeOffset? now = null)
    {
        var moment = now ?? DateTimeOffset.UtcNow;
        var tracks = ledger.Tracks();
        var windows = report?.MainGroup?.Windows ?? [];
        var blockedUntil = windows.Where(w => w.AvailablePercent <= 0.4).OrderBy(w => w.SpanMinutes).FirstOrDefault()?.ResetsOn;
        Dictionary<int, QuotaUsageEstimate> fresh = [];
        foreach (var track in tracks)
        {
            var span = track.SpanMinutes;
            var remaining = windows.FirstOrDefault(w => w.SpanMinutes == span)?.AvailablePercent ?? track.Newest?.LeftPercent ?? 100;
            if (remaining <= 0.4) { fresh[span] = QuotaUsageEstimate.Exhausted; continue; }
            if (blockedUntil is { } until && until > moment)
            {
                if (Estimates.TryGetValue(span, out var kept) && kept.Forecast is { } forecast)
                {
                    fresh[span] = QuotaUsageEstimate.Falling(QuotaForecast.Shifted(forecast, remaining, until, moment));
                    continue;
                }
                if ((memory.Recall(span) ?? QuotaForecast.RecentRate(track.Samples)) is { } rate)
                {
                    var baseline = new ExhaustionForecast(rate, 0, moment, moment);
                    fresh[span] = QuotaUsageEstimate.Falling(QuotaForecast.Shifted(baseline, remaining, until, moment));
                    continue;
                }
            }
            var estimate = QuotaForecast.Estimate(track.Samples, moment);
            if (estimate.Forecast is { } falling) memory.Remember(falling.DropPerMinute, span);
            fresh[span] = estimate;
        }
        Estimates = fresh;
        return fresh;
    }
    public void Rearm() => Estimates = new Dictionary<int, QuotaUsageEstimate>();
}
