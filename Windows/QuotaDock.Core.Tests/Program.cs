using System.Globalization;
using System.Text.Json;
using QuotaDock.Core;

var checks = 0;
var failures = new List<string>();
var epoch = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
void Check(string name, Action test)
{
    checks++;
    try { test(); Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { failures.Add(name + ": " + error.Message); Console.WriteLine($"FAIL {name}: {error.Message}"); }
}
void Assert(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
void Near(double actual, double expected, double tolerance = 1e-8) => Assert(Math.Abs(actual - expected) <= tolerance, $"Expected {expected}, got {actual}");
LedgerSample[] Line(double[] seconds, double[] remaining) => seconds.Select((s, i) => new LedgerSample(epoch.AddSeconds(s), remaining[i])).ToArray();
QuotaReport Report(double remaining, DateTimeOffset? reset = null, DateTimeOffset? at = null, double? secondary = null) => new(
    [new("codex", null, "plus", new(100 - remaining, 300, reset ?? epoch.AddHours(5)), secondary is { } r ? new(100 - r, 10080, epoch.AddDays(7)) : null, null)], at ?? epoch);
string Temporary() { var path = Path.Combine(Path.GetTempPath(), "QuotaDock-CoreTests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
void Clean(string path) { var full = Path.GetFullPath(path); Assert(full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)); Directory.Delete(full, true); }

Check("decoder legacy format and floating-point reset", () =>
{
    var report = QuotaDecoder.Decode("""{"rateLimits":{"planType":"plus","primary":{"usedPercent":23.5,"windowDurationMins":300,"resetsAt":1800000000.5}}}""", epoch);
    Assert(report.MainGroup?.Id == "codex" && report.TierTag == "plus" && report.SampledAt == epoch);
    Near(report.FeaturedWindow!.AvailablePercent, 76.5);
    Near((report.FeaturedWindow.ResetsOn - epoch).TotalSeconds, 0.5);
});
Check("decoder grouped order and main codex selection", () =>
{
    var report = QuotaDecoder.Decode("""{"rateLimitsByLimitId":{"z":{"planType":"pro"},"codex":{"limitName":"Main","rateLimitReachedType":"primary","secondary":{"usedPercent":12,"windowDurationMins":10080,"resetsAt":1800000000}},"a":{"limitId":"alpha","planType":"free"}}}""");
    Assert(report.Groups.Select(g => g.Id).SequenceEqual(new[] { "alpha", "codex", "z" }));
    Assert(report.MainGroup?.Label == "Main" && report.MainGroup?.HaltedBy == "primary");
    Assert(report.FeaturedWindow?.IsWeekly == true && report.TierTag == "free");
});
Check("decoder clamps remaining to zero and one hundred", () =>
{
    Near(new QuotaWindow(-30, 300, epoch).AvailablePercent, 100);
    Near(new QuotaWindow(150, 300, epoch).AvailablePercent, 0);
});
Check("decoder rejects invalid root and empty groups even when legacy present", () =>
{
    foreach (var json in new[] { "null", "[]", "{}", "{\"rateLimitsByLimitId\":{},\"rateLimits\":{}}" })
    { try { QuotaDecoder.Decode(json); throw new Exception("Invalid input was accepted"); } catch (QuotaDecodeException) { } }
});
Check("decoder drops incomplete window without inventing missing fields", () =>
{
    foreach (var primary in new[] { "{\"usedPercent\":20,\"windowDurationMins\":300}", "{\"usedPercent\":\"20\",\"windowDurationMins\":300,\"resetsAt\":1800000000}", "{\"usedPercent\":true,\"windowDurationMins\":300,\"resetsAt\":1800000000}" })
        Assert(QuotaDecoder.Decode("{\"rateLimits\":{\"primary\":" + primary + "}}").FeaturedWindow is null);
});
Check("forecast collecting requires four points and four minutes", () =>
{
    Assert(QuotaForecast.Estimate(Line([0, 120, 240], [90, 88, 86]), epoch.AddSeconds(240)).State == QuotaEstimateState.Collecting);
    Assert(QuotaForecast.Estimate(Line([0, 60, 120, 239], [90, 89, 88, 86]), epoch.AddSeconds(239)).State == QuotaEstimateState.Collecting);
});
Check("forecast exact least-squares rate and last-sample anchor", () =>
{
    var forecast = QuotaForecast.Estimate(Line([0, 80, 160, 240], [90, 88, 86, 84]), epoch.AddSeconds(240)).Forecast!;
    Near(forecast.DropPerMinute, 1.5); Near(forecast.SecondsLeft, 3360);
    Assert(forecast.MeasuredAt == epoch.AddSeconds(240) && forecast.ZeroDate == epoch.AddHours(1));
});
Check("forecast steady rising and subthreshold decline", () =>
{
    Assert(QuotaForecast.Estimate(Line([0, 80, 160, 240], [80, 80, 80, 80]), epoch.AddSeconds(240)).State == QuotaEstimateState.Steady);
    Assert(QuotaForecast.Estimate(Line([0, 80, 160, 240], [80, 81, 82, 83]), epoch.AddSeconds(240)).State == QuotaEstimateState.Steady);
    Assert(QuotaForecast.Estimate(Line([0, 80, 160, 240], [80, 79.99, 79.98, 79.97]), epoch.AddSeconds(240)).State == QuotaEstimateState.Steady);
});
Check("forecast exhaustion threshold is inclusive 0.2", () =>
{
    Assert(QuotaForecast.Estimate([new(epoch, 0.2)], epoch).State == QuotaEstimateState.Exhausted);
    Assert(QuotaForecast.Estimate([new(epoch, 0.21)], epoch).State == QuotaEstimateState.Collecting);
});
Check("forecast broad horizon fallback after short-window flatline", () =>
{
    var estimate = QuotaForecast.Estimate(Line([0, 600, 1200, 1800, 2400, 2700, 3000, 3300], [95, 90, 85, 80, 80, 80, 80, 80]), epoch.AddSeconds(3300));
    Assert(estimate.State == QuotaEstimateState.Falling);
    Assert(estimate.Forecast!.MeasuredFrom == epoch);
});
Check("forecast long observation gap invalidates fit", () =>
{
    Assert(QuotaForecast.Estimate(Line([0, 100, 1301, 1400], [90, 89, 80, 79]), epoch.AddSeconds(1400)).State == QuotaEstimateState.Collecting);
    Assert(QuotaForecast.Estimate(Line([0, 100, 1300, 1400], [90, 89, 80, 79]), epoch.AddSeconds(1400)).State == QuotaEstimateState.Falling);
});
Check("forecast reset jump cuts off previous cycle", () =>
{
    var samples = Line([0, 80, 160, 240, 320, 400], [10, 8, 6, 4, 100, 99]);
    Assert(QuotaForecast.Estimate(samples, epoch.AddSeconds(400)).State == QuotaEstimateState.Collecting);
});
Check("forecast burst rate wins over broad historic rate", () =>
{
    var samples = Line([0, 600, 1200, 1800, 2400, 2700, 3000, 3300, 3600], [100, 99, 98, 97, 96, 90, 84, 78, 72]);
    Near(QuotaForecast.Estimate(samples, epoch.AddSeconds(3600)).Forecast!.DropPerMinute, 1.2);
});
Check("forecast inherits upstream shifted MeasuredAt timestamp behavior", () =>
{
    var source = new ExhaustionForecast(1, 1200, epoch.AddMinutes(-10), epoch.AddMinutes(-1));
    var shifted = QuotaForecast.Shifted(source, 20, epoch.AddMinutes(5), epoch);
    Near(shifted.SecondsLeft, 1500);
    Assert(shifted.MeasuredAt == source.MeasuredAt && shifted.ZeroDate == epoch.AddMinutes(24));
});
Check("forecast recent rate recovers decline before blocking plateau", () =>
{
    var samples = Line([0, 80, 160, 240, 320, 400, 480], [90, 88, 86, 84, 82, 80, 80]);
    Near(QuotaForecast.RecentRate(samples)!.Value, 1.5);
    Assert(QuotaForecast.RecentRate(Line([0, 80, 160, 240], [80, 80, 80, 80])) is null);
});
Check("reset detection requires upward ten-point jump reaching ninety five", () =>
{
    var marks = ResetMoments.Detect(Line([0, 60, 120, 180, 240, 300, 360], [85, 95, 96, 98, 80, 94, 100]), "quota");
    Assert(marks.Count == 1 && marks[0].At == epoch.AddSeconds(60));
});
Check("reset marks merge within inclusive two-minute distance", () =>
{
    IReadOnlyList<LedgerSample> a = Line([0, 60], [0, 100]);
    IReadOnlyList<LedgerSample> b = Line([120, 180], [0, 100]);
    IReadOnlyList<LedgerSample> c = Line([121, 181], [0, 100]);
    var merged = ResetMoments.Merged(new[] { (a, "short"), (b, "weekly"), (c, "other") });
    Assert(merged.Count == 2 && merged[0].Caption == "short");
});
Check("alerts baseline silent, threshold crossing once, rearm silent", () =>
{
    var rules = new AlertRulebook();
    Assert(rules.Evaluate(Report(30), 20, true).Count == 0);
    var events = rules.Evaluate(Report(20), 20, true);
    Assert(events.Count == 1 && events[0].Kind == AlertEventKind.RunningLow && events[0].LeftPercent == 20);
    Assert(rules.Evaluate(Report(10), 20, true).Count == 0);
    rules.Evaluate(Report(40), 20, true);
    Assert(rules.Evaluate(Report(15), 20, true).Count == 0);
    rules.Rearm(); Assert(rules.Evaluate(Report(5), 20, true).Count == 0);
});
Check("alerts distinct thresholds and midpoint rounding", () =>
{
    var rules = new AlertRulebook(); rules.Evaluate(Report(40), 20, false);
    Assert(rules.Evaluate(Report(19.5), 20, false).Single().LeftPercent == 20);
    Assert(rules.Evaluate(Report(9.5), 10, false).Single().LeftPercent == 10);
});
Check("alerts reset requires expired old cycle and increasing remaining", () =>
{
    var rules = new AlertRulebook(); rules.Evaluate(Report(5, epoch), 20, true);
    Assert(rules.Evaluate(Report(99, epoch.AddHours(5), epoch.AddSeconds(1)), 20, true).Single().Kind == AlertEventKind.CycleRenewed);
    Assert(rules.Evaluate(Report(100, epoch.AddHours(6), epoch.AddSeconds(2)), 20, true).Count == 0);
    rules.Rearm(); rules.Evaluate(Report(5, epoch), 20, false);
    Assert(rules.Evaluate(Report(99, epoch.AddHours(5), epoch.AddSeconds(1)), 20, false).Count == 0);
});
Check("ledger cooldown, JSONL compatibility and disk rehydration", () =>
{
    var path = Temporary();
    try
    {
        using (var ledger = new UsageLedger(path, epoch))
        {
            var signals = 0; ledger.Changed += (_, _) => signals++;
            Assert(ledger.IsHydrated && ledger.EarliestSample is null);
            Assert(ledger.Capture(Report(80, secondary: 70), epoch));
            Assert(!ledger.Capture(Report(79), epoch.AddSeconds(24.9)));
            Assert(ledger.Capture(Report(78, secondary: 69), epoch.AddSeconds(25)));
            ledger.FlushAsync().GetAwaiter().GetResult();
            Assert(signals == 2 && ledger.Tracks().Count == 2 && ledger.Tracks()[0].Samples.Count == 2);
            using var row = JsonDocument.Parse(File.ReadLines(Directory.GetFiles(path).Single()).First());
            Assert(row.RootElement.GetProperty("v")[0].GetProperty("s").GetInt32() == 300);
            Near(row.RootElement.GetProperty("v")[0].GetProperty("r").GetDouble(), Report(80).FeaturedWindow!.ResetsOn.ToUnixTimeSeconds());
        }
        using var loaded = new UsageLedger(path, epoch);
        Assert(loaded.Tracks()[0].Newest!.LeftPercent == 78 && loaded.EarliestSample == epoch);
    }
    finally { Clean(path); }
});
Check("ledger expiration retains cutoff date, skips corrupt rows and unrelated files", () =>
{
    var path = Temporary();
    try
    {
        string Stamp(int days) => epoch.AddDays(days).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl";
        File.WriteAllText(Path.Combine(path, Stamp(-46)), "{}");
        File.WriteAllText(Path.Combine(path, Stamp(-45)), "broken\n{\"t\":1800000000,\"v\":[{\"s\":300,\"l\":50,\"r\":1800001000}]}\n");
        File.WriteAllText(Path.Combine(path, "000-not-a-ledger.jsonl"), "unrelated");
        using var ledger = new UsageLedger(path, epoch);
        Assert(!File.Exists(Path.Combine(path, Stamp(-46))) && File.Exists(Path.Combine(path, Stamp(-45))));
        Assert(File.Exists(Path.Combine(path, "000-not-a-ledger.jsonl")) && ledger.Tracks().Single().Newest!.LeftPercent == 50);
    }
    finally { Clean(path); }
});
Check("ledger concurrent reload retains captures and writes complete on dispose", () =>
{
    var path = Temporary();
    try
    {
        using (var ledger = new UsageLedger(path, epoch))
        {
            ledger.Capture(Report(90), epoch);
            var reload = ledger.SyncFromDiskAsync();
            ledger.Capture(Report(80), epoch.AddSeconds(25));
            reload.GetAwaiter().GetResult();
            Assert(ledger.Tracks().Single().Samples.Count == 2);
        }
        using var loaded = new UsageLedger(path, epoch);
        Assert(loaded.Tracks().Single().Samples.Count == 2);
    }
    finally { Clean(path); }
});
Check("rate memory persists valid rates only", () =>
{
    var path = Temporary();
    try
    {
        var file = Path.Combine(path, "rates.json"); var memory = new RateMemory(file);
        memory.Remember(0.5, 300); memory.Remember(-1, 300); memory.Remember(double.NaN, 300);
        Near(new RateMemory(file).Recall(300)!.Value, 0.5); Assert(memory.Recall(10080) is null);
    }
    finally { Clean(path); }
});
Check("coordinator uses point-four exhaustion and remembered blocked rate", () =>
{
    var path = Temporary();
    try
    {
        using var ledger = new UsageLedger(Path.Combine(path, "Ledger"), epoch);
        ledger.Capture(Report(0.3, epoch.AddMinutes(5), secondary: 60), epoch);
        var memory = new RateMemory(Path.Combine(path, "rates.json")); memory.Remember(0.5, 10080);
        var coordinator = new ForecastCoordinator(ledger, memory);
        var estimates = coordinator.Refresh(Report(0.3, epoch.AddMinutes(5), secondary: 60), epoch);
        Assert(estimates[300].State == QuotaEstimateState.Exhausted);
        Near(estimates[10080].Forecast!.DropPerMinute, 0.5);
        Assert(estimates[10080].Forecast!.ZeroDate == epoch.AddMinutes(125));
    }
    finally { Clean(path); }
});

Console.WriteLine($"\n{checks - failures.Count}/{checks} checks passed.");
if (failures.Count > 0) { foreach (var failure in failures) Console.Error.WriteLine(failure); return 1; }
return 0;
