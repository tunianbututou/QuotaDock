namespace QuotaDock.Core;

public enum AlertEventKind { RunningLow, CycleRenewed }
public sealed record AlertEvent(AlertEventKind Kind, string Caption, int LeftPercent, DateTimeOffset? ResetsOn = null);
public sealed class AlertRulebook
{
    private readonly record struct Cycle(int SpanMinutes, long ResetEpoch, int? Threshold);
    private Dictionary<int, QuotaWindow> lastSeen = [];
    private readonly HashSet<Cycle> announced = [];
    private bool hasPrevious;

    public void Rearm() { lastSeen.Clear(); announced.Clear(); hasPrevious = false; }

    public IReadOnlyList<AlertEvent> Evaluate(QuotaReport report, int warnBelowPercent, bool announceResets)
    {
        var windows = report.MainGroup?.Windows ?? [];
        List<AlertEvent> events = [];
        if (hasPrevious)
        {
            foreach (var current in windows)
            {
                if (!lastSeen.TryGetValue(current.SpanMinutes, out var previous)) continue;
                var sameCycle = Math.Abs((current.ResetsOn - previous.ResetsOn).TotalSeconds) < 1;
                var leftNow = (int)Math.Round(current.AvailablePercent, MidpointRounding.AwayFromZero);
                var epoch = (long)Math.Round((current.ResetsOn - DateTimeOffset.UnixEpoch).TotalSeconds, MidpointRounding.AwayFromZero);
                if (sameCycle && previous.AvailablePercent > warnBelowPercent && current.AvailablePercent <= warnBelowPercent
                    && announced.Add(new(current.SpanMinutes, epoch, warnBelowPercent)))
                {
                    events.Add(new(AlertEventKind.RunningLow, current.Caption, leftNow, current.ResetsOn));
                    continue;
                }
                var renewed = current.ResetsOn > previous.ResetsOn && previous.ResetsOn <= report.SampledAt
                    && current.AvailablePercent > previous.AvailablePercent;
                if (announceResets && renewed && announced.Add(new(current.SpanMinutes, epoch, null)))
                    events.Add(new(AlertEventKind.CycleRenewed, current.Caption, leftNow));
            }
        }
        lastSeen = windows.GroupBy(w => w.SpanMinutes).ToDictionary(g => g.Key, g => g.Last());
        hasPrevious = true;
        return events;
    }
}
