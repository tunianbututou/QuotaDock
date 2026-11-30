using System.Diagnostics;
using QuotaDock.Core;

namespace QuotaDock.Windows.Services;

public sealed record QuotaDiagnosticWindow(string Group, int SpanMinutes, double RemainingPercent, DateTimeOffset ResetsOn);
public sealed record QuotaDiagnosticSample(DateTimeOffset SampledAt, IReadOnlyList<QuotaDiagnosticWindow> Windows);
public sealed record QuotaDiagnosticResult(bool Success, bool SignedIn, string? Plan, string? HelperPath, string WorkspacePath,
    bool ImportedExistingAuth, IReadOnlyList<QuotaDiagnosticSample> Samples, bool HelperStopped, string? Error);

public static class QuotaDiagnostic
{
    /// <summary>Read-only account/quota test. Returns no email, credentials, conversation text or raw RPC data.</summary>
    public static async Task<QuotaDiagnosticResult> RunAsync(int sampleCount = 2, TimeSpan? interval = null,
        QuotaBridgeOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (sampleCount < 1 || sampleCount > 20) throw new ArgumentOutOfRangeException(nameof(sampleCount));
        var samples = new List<QuotaDiagnosticSample>();
        using var bridge = new QuotaBridge(options);
        var account = LinkedAccount.SignedOut;
        string? error = null;
        int? childId = null;
        try
        {
            await bridge.LaunchAsync(cancellationToken).ConfigureAwait(false);
            childId = bridge.ProcessId;
            account = await bridge.ReadAccountAsync(cancellationToken).ConfigureAwait(false);
            if (account.SupportsQuota)
                for (var i = 0; i < sampleCount; i++)
                {
                    if (i > 0) await Task.Delay(interval ?? TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                    var report = await bridge.ReadQuotaAsync(cancellationToken).ConfigureAwait(false);
                    samples.Add(new(report.SampledAt, report.Groups.SelectMany(g => g.Windows.Select(w =>
                        new QuotaDiagnosticWindow(g.Id, w.SpanMinutes, w.AvailablePercent, w.ResetsOn))).ToArray()));
                }
            else error = account.IsSignedIn ? "当前授权方式不提供 ChatGPT 额度窗口。请在 QuotaDock 中登录 ChatGPT 账号。" : "Codex helper 未登录。请在 QuotaDock 中登录。";
        }
        catch (Exception e) when (e is not OperationCanceledException) { error = e.Message; }
        finally { bridge.Dispose(); }
        var stopped = true;
        if (childId.HasValue)
        {
            try { using var child = Process.GetProcessById(childId.Value); stopped = child.WaitForExit(2000); }
            catch (ArgumentException) { }
        }
        return new(error is null && account.IsSignedIn && samples.Count == sampleCount && samples.All(s => s.Windows.Count > 0) && stopped,
            account.IsSignedIn, account.PlanType, bridge.RuntimePath, bridge.WorkspacePath ?? AgentWorkspace.DefaultLocation,
            bridge.ImportedExistingAuth, samples, stopped, error);
    }
}
