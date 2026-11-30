namespace QuotaDock.Core;

public sealed record LedgerSample(DateTimeOffset At, double LeftPercent);
public sealed record LedgerTrack(int SpanMinutes, IReadOnlyList<LedgerSample> Samples)
{
    public string Title => QuotaWindow.LabelForMinutes(SpanMinutes);
    public LedgerSample? Newest => Samples.LastOrDefault();
}

public sealed record ExhaustionForecast(double DropPerMinute, double SecondsLeft, DateTimeOffset MeasuredFrom, DateTimeOffset MeasuredAt)
{
    public DateTimeOffset ZeroDate => MeasuredAt.AddSeconds(SecondsLeft);
    public static string Spell(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.MaxValue.TotalSeconds / 2));
        return span.TotalHours > 26 ? $"{(int)span.TotalDays} 天 {span.Hours} 小时" : $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}";
    }
}

public enum QuotaEstimateState { Collecting, Steady, Exhausted, Falling }
public sealed record QuotaUsageEstimate(QuotaEstimateState State, ExhaustionForecast? Forecast = null)
{
    public static QuotaUsageEstimate Collecting { get; } = new(QuotaEstimateState.Collecting);
    public static QuotaUsageEstimate Steady { get; } = new(QuotaEstimateState.Steady);
    public static QuotaUsageEstimate Exhausted { get; } = new(QuotaEstimateState.Exhausted);
    public static QuotaUsageEstimate Falling(ExhaustionForecast forecast) => new(QuotaEstimateState.Falling, forecast);
    public string Caption(DateTimeOffset? resetAt = null, DateTimeOffset? now = null) => State switch
    {
        QuotaEstimateState.Collecting => "正在收集样本",
        QuotaEstimateState.Steady => "近期消耗平稳",
        QuotaEstimateState.Exhausted => "额度已耗尽",
        QuotaEstimateState.Falling when Forecast is not null && resetAt is not null && Forecast.ZeroDate >= resetAt => "重置前不会耗尽",
        QuotaEstimateState.Falling when Forecast is not null => $"预计 {ExhaustionForecast.Spell((Forecast.ZeroDate - (now ?? DateTimeOffset.UtcNow)).TotalSeconds)} 后耗尽",
        _ => "正在收集样本"
    };
}

/// <summary>Source-equivalent least-squares and reset/gap rules; see Sources/QuotaForecast.swift.</summary>
public static class QuotaForecast
{
    public const double Horizon = 3600;
    public const double BurstHorizon = 1200;
    public const int FewestPoints = 4;
    public const double ShortestSpan = 240;
    public const double WidestGap = 1200;
    public const double SlowestRate = 0.02;

    public static ExhaustionForecast Shifted(ExhaustionForecast forecast, double remaining, DateTimeOffset blockedUntil, DateTimeOffset now)
    {
        var burnPerSecond = forecast.DropPerMinute / 60;
        var secondsAfterReset = burnPerSecond > 0 ? remaining / burnPerSecond : 0;
        // Preserve the upstream timestamp behavior exactly, including MeasuredAt.
        return forecast with { SecondsLeft = Math.Max(0, (blockedUntil - now).TotalSeconds) + secondsAfterReset };
    }

    public static double? RecentRate(IReadOnlyList<LedgerSample> samples)
    {
        if (samples.Count == 0) return null;
        var last = samples[^1];
        var cut = -1;
        for (var i = samples.Count - 1; i >= 0; i--)
            if (samples[i].LeftPercent > last.LeftPercent + 1) { cut = i; break; }
        if (cut < 0) return null;
        var slice = samples.Skip(Math.Max(0, cut - 120)).Take(Math.Min(cut + 1, 121)).ToArray();
        if (slice.Length < FewestPoints) return null;
        return Estimate(slice, slice[^1].At).Forecast?.DropPerMinute;
    }

    public static QuotaUsageEstimate Estimate(IReadOnlyList<LedgerSample> samples, DateTimeOffset? now = null)
    {
        if (samples.Count > 0 && samples[^1].LeftPercent <= 0.2) return QuotaUsageEstimate.Exhausted;
        var moment = now ?? DateTimeOffset.UtcNow;
        var burst = Fit(samples, moment, BurstHorizon);
        if (burst.State == QuotaEstimateState.Falling) return burst;
        var broad = Fit(samples, moment, Horizon);
        if (broad.State == QuotaEstimateState.Falling) return broad;
        return burst.State == QuotaEstimateState.Collecting && broad.State == QuotaEstimateState.Collecting
            ? QuotaUsageEstimate.Collecting : QuotaUsageEstimate.Steady;
    }

    private static QuotaUsageEstimate Fit(IReadOnlyList<LedgerSample> samples, DateTimeOffset now, double horizon)
    {
        var slice = RecentSlice(samples, now, horizon);
        if (slice.Count < FewestPoints) return QuotaUsageEstimate.Collecting;
        var head = slice[0];
        var tail = slice[^1];
        if ((tail.At - head.At).TotalSeconds < ShortestSpan) return QuotaUsageEstimate.Collecting;
        for (var i = 1; i < slice.Count; i++)
            if ((slice[i].At - slice[i - 1].At).TotalSeconds > WidestGap) return QuotaUsageEstimate.Collecting;
        var meanX = slice.Average(p => (p.At - head.At).TotalSeconds);
        var meanY = slice.Average(p => p.LeftPercent);
        double covariance = 0, variance = 0;
        foreach (var point in slice)
        {
            var dx = (point.At - head.At).TotalSeconds - meanX;
            covariance += dx * (point.LeftPercent - meanY);
            variance += dx * dx;
        }
        if (variance <= 0) return QuotaUsageEstimate.Collecting;
        var slope = covariance / variance;
        if (slope >= 0) return QuotaUsageEstimate.Steady;
        var dropPerMinute = -slope * 60;
        if (dropPerMinute < SlowestRate || tail.LeftPercent <= 0) return QuotaUsageEstimate.Steady;
        return QuotaUsageEstimate.Falling(new(dropPerMinute, tail.LeftPercent / -slope, head.At, tail.At));
    }

    private static IReadOnlyList<LedgerSample> RecentSlice(IReadOnlyList<LedgerSample> samples, DateTimeOffset now, double horizon)
    {
        if (samples.Count == 0) return [];
        var floor = now.AddSeconds(-horizon);
        var start = samples.Count - 1;
        while (start > 0 && samples[start - 1].At >= floor) start--;
        for (var i = samples.Count - 1; i > start; i--)
            if (samples[i].LeftPercent > samples[i - 1].LeftPercent + 5) { start = i; break; }
        return samples.Skip(start).ToArray();
    }
}
