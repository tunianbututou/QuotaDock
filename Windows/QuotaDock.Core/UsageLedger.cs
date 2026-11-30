using System.Globalization;
using System.Text;
using System.Text.Json;

namespace QuotaDock.Core;

/// <summary>Compatible with the macOS JSONL ledger: one local-date file, epoch timestamps, t/v/s/l/r fields.</summary>
public sealed class UsageLedger : IDisposable
{
    public const int KeepDays = 45;
    public const double WriteCooldown = 25;
    private readonly object gate = new();
    private Dictionary<int, List<LedgerSample>> buckets = [];
    private DateTimeOffset lastWritten = DateTimeOffset.MinValue;
    private Task diskQueue = Task.CompletedTask;
    private bool disposed;
    public string VaultPath { get; }
    public bool IsHydrated { get; private set; }
    public string? LastError { get; private set; }
    public event EventHandler? Changed;

    public UsageLedger(string vaultPath, DateTimeOffset? now = null)
    {
        VaultPath = Path.GetFullPath(vaultPath);
        Directory.CreateDirectory(VaultPath);
        Sweep(now ?? DateTimeOffset.Now);
        buckets = Load();
        IsHydrated = true;
    }

    public IReadOnlyList<LedgerTrack> Tracks()
    {
        lock (gate) return buckets.OrderBy(p => p.Key).Select(p => new LedgerTrack(p.Key, p.Value.ToArray())).ToArray();
    }

    public DateTimeOffset? EarliestSample
    {
        get { lock (gate) return buckets.Values.Where(p => p.Count > 0).Select(p => (DateTimeOffset?)p[0].At).Min(); }
    }

    /// <returns>True if the sample passed the same 25-second cooldown used by macOS.</returns>
    public bool Capture(QuotaReport report, DateTimeOffset? at = null)
    {
        var windows = report.MainGroup?.Windows ?? [];
        if (windows.Count == 0) return false;
        var moment = at ?? DateTimeOffset.Now;
        var row = new StoredRow(moment.ToUnixTimeSeconds(), windows.Select(w => new StoredCell(
            w.SpanMinutes, w.AvailablePercent, (w.ResetsOn - DateTimeOffset.UnixEpoch).TotalSeconds)).ToArray());
        var payload = JsonSerializer.Serialize(row) + "\n";
        var file = Path.Combine(VaultPath, Stamp(moment) + ".jsonl");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if ((moment - lastWritten).TotalSeconds < WriteCooldown) return false;
            lastWritten = moment;
            foreach (var window in windows)
            {
                if (!buckets.TryGetValue(window.SpanMinutes, out var samples)) buckets[window.SpanMinutes] = samples = [];
                samples.Add(new(moment, window.AvailablePercent));
            }
            diskQueue = diskQueue.ContinueWith(async _ =>
            {
                try { await File.AppendAllTextAsync(file, payload, new UTF8Encoding(false)).ConfigureAwait(false); LastError = null; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { LastError = error.Message; }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task FlushAsync() { lock (gate) return diskQueue; }

    public async Task SyncFromDiskAsync()
    {
        // Join the same queue as writes. Merge concurrent in-memory captures because they may
        // already be visible in the UI while their writes are queued after this read.
        Task reload;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            reload = diskQueue = diskQueue.ContinueWith(_ =>
            {
                var loaded = Load();
                lock (gate)
                {
                    foreach (var pair in buckets)
                    {
                        if (!loaded.TryGetValue(pair.Key, out var samples)) loaded[pair.Key] = samples = [];
                        var known = samples.Select(p => (p.At.ToUnixTimeSeconds(), p.LeftPercent)).ToHashSet();
                        samples.AddRange(pair.Value.Where(p => known.Add((p.At.ToUnixTimeSeconds(), p.LeftPercent))));
                        samples.Sort((a, b) => a.At.CompareTo(b.At));
                    }
                    buckets = loaded;
                    IsHydrated = true;
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        await reload.ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Dictionary<int, List<LedgerSample>> Load()
    {
        Dictionary<int, List<LedgerSample>> grouped = [];
        foreach (var file in Files())
        {
            try
            {
                foreach (var raw in File.ReadLines(file))
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    try
                    {
                        var row = JsonSerializer.Deserialize<StoredRow>(raw);
                        if (row?.v is null) continue;
                        var moment = DateTimeOffset.FromUnixTimeSeconds(row.t);
                        foreach (var cell in row.v.Where(c => c.s > 0 && double.IsFinite(c.l)))
                        {
                            if (!grouped.TryGetValue(cell.s, out var samples)) grouped[cell.s] = samples = [];
                            samples.Add(new(moment, cell.l));
                        }
                    }
                    catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException) { }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { LastError = error.Message; }
        }
        foreach (var samples in grouped.Values) samples.Sort((a, b) => a.At.CompareTo(b.At));
        return grouped;
    }

    private string[] Files() => Directory.GetFiles(VaultPath, "*.jsonl").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();
    private static string Stamp(DateTimeOffset moment) => moment.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private void Sweep(DateTimeOffset now)
    {
        var oldestKept = Stamp(now.AddDays(-KeepDays)) + ".jsonl";
        foreach (var file in Files())
        {
            // Only ledger dates may be removed; never delete unrelated JSONL files placed in this directory.
            if (!DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) continue;
            if (StringComparer.Ordinal.Compare(Path.GetFileName(file), oldestKept) >= 0) continue;
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { LastError = error.Message; }
        }
    }

    public void Dispose()
    {
        Task pending;
        lock (gate) { disposed = true; pending = diskQueue; }
        pending.GetAwaiter().GetResult();
    }
    private sealed record StoredRow(long t, StoredCell[] v);
    private sealed record StoredCell(int s, double l, double r);
}
