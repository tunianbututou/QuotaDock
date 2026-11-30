namespace QuotaDock.Core;

public sealed record ResetMark(DateTimeOffset At, string Caption);
public static class ResetMoments
{
    public const double RecoveredTo = 95;
    public const double MinimumJump = 10;
    public static IReadOnlyList<ResetMark> Detect(IReadOnlyList<LedgerSample> samples, string caption)
    {
        List<ResetMark> marks = [];
        for (var i = 1; i < samples.Count; i++)
            if (samples[i].LeftPercent >= RecoveredTo && samples[i].LeftPercent - samples[i - 1].LeftPercent >= MinimumJump)
                marks.Add(new(samples[i].At, caption));
        return marks;
    }
    public static IReadOnlyList<ResetMark> Merged(IEnumerable<(IReadOnlyList<LedgerSample> Samples, string Caption)> groups)
    {
        var all = groups.SelectMany(g => Detect(g.Samples, g.Caption)).OrderBy(m => m.At);
        List<ResetMark> unique = [];
        foreach (var mark in all)
            if (unique.Count == 0 || (mark.At - unique[^1].At).TotalSeconds > 120) unique.Add(mark);
        return unique;
    }
    public static IReadOnlyList<ResetMark> Merged(IEnumerable<LedgerTrack> tracks) => Merged(tracks.Select(t => (t.Samples, t.Title)));
}
