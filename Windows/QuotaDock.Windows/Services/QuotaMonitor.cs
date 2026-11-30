using System.Text.Json;
using QuotaDock.Core;

namespace QuotaDock.Windows.Services;

public enum QuotaStage { Waking, AwaitingSignIn, Authorizing, Priming, Live, Stalled }
public sealed record QuotaSnapshot(LinkedAccount Account, QuotaReport Report);

/// <summary>Shared quota stream: serialized refreshes, push notices, polling and bounded reconnect backoff.</summary>
public sealed class QuotaMonitor : IDisposable
{
    public static readonly IReadOnlyList<int> RetryLadderSeconds = Array.AsReadOnly(new[] { 15, 30, 60, 120, 300 });
    private readonly QuotaBridgeOptions options;
    private readonly SemaphoreSlim operation = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly object timerLock = new();
    private QuotaBridge? bridge;
    private CancellationTokenSource? ticker;
    private CancellationTokenSource? retry;
    private int started, disposed, attemptIndex, reloadAccount;
    private int cadenceSeconds = 60;
    public event EventHandler? Changed;
    public event EventHandler<QuotaReport>? ReportReceived;
    public event EventHandler<QuotaSnapshot>? SnapshotReceived;
    public QuotaStage Stage { get; private set; } = QuotaStage.Waking;
    public LinkedAccount Account { get; private set; } = LinkedAccount.SignedOut;
    public QuotaReport? Report { get; private set; }
    public string? FailureText { get; private set; }
    public string? LastFailureText { get; private set; }
    public DateTimeOffset? LastFailureAt { get; private set; }
    public DateTimeOffset? NextRetryAt { get; private set; }
    public DateTimeOffset? RefreshedAt { get; private set; }
    public string? HelperPath => bridge?.RuntimePath;
    public string? WorkspacePath => bridge?.WorkspacePath;
    public int? HelperProcessId => bridge?.ProcessId;
    public bool ImportedExistingAuth => bridge?.ImportedExistingAuth ?? false;
    public double? FeaturedRemaining => Report?.FeaturedWindow?.AvailablePercent;
    public string PlanTag => (Report?.TierTag ?? Account.PlanType ?? "ChatGPT").ToUpperInvariant();

    public int CadenceSeconds
    {
        get => Volatile.Read(ref cadenceSeconds);
        set
        {
            if (value is < 1 or > 3600) throw new ArgumentOutOfRangeException(nameof(value));
            if (Interlocked.Exchange(ref cadenceSeconds, value) != value && Account.SupportsQuota && Stage != QuotaStage.Authorizing) RestartTicking();
        }
    }

    public QuotaMonitor(QuotaBridgeOptions? options = null) => this.options = options ?? new();

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (Interlocked.Exchange(ref started, 1) == 0) await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        if (!await operation.WaitAsync(0, cancel.Token).ConfigureAwait(false)) return;
        try
        {
            var fresh = bridge?.IsProcessAlive != true;
            var active = await UsableBridgeAsync(cancel.Token).ConfigureAwait(false);
            if (fresh || !Account.SupportsQuota || Interlocked.Exchange(ref reloadAccount, 0) != 0)
            {
                var account = await active.ReadAccountAsync(cancel.Token,refreshToken:FailureText is not null).ConfigureAwait(false);
                if (account.HistoryIdentity != Account.HistoryIdentity)
                {
                    Report = null;
                    RefreshedAt = null;
                }
                Account = account;
                if (!Account.IsSignedIn)
                {
                    Report = null;
                    RefreshedAt = null;
                    FailureText = null;
                    Stage = QuotaStage.AwaitingSignIn;
                    StopTicking();
                    ClearRetry();
                    RaiseChanged();
                    return;
                }
            }
            if (!Account.SupportsQuota)
            {
                Report = null;
                RefreshedAt = null;
                FailureText = "当前授权方式不提供 ChatGPT 额度窗口。请在 QuotaDock 中登录 ChatGPT 账号。";
                Stage = QuotaStage.Stalled;
                StopTicking();
                ClearRetry();
                RaiseChanged();
                return;
            }
            Stage = Report is null ? QuotaStage.Priming : QuotaStage.Live;
            FailureText = null;
            RaiseChanged();
            var report = await active.ReadQuotaAsync(cancel.Token).ConfigureAwait(false);
            if (Volatile.Read(ref disposed) != 0) return;
            Report = report;
            RefreshedAt = DateTimeOffset.Now;
            Stage = QuotaStage.Live;
            attemptIndex = 0;
            ClearRetry();
            var snapshot = new QuotaSnapshot(Account, report);
            if (SnapshotReceived is { } snapshotHandlers)
                foreach (EventHandler<QuotaSnapshot> handler in snapshotHandlers.GetInvocationList())
                    try { handler(this, snapshot); } catch { }
            // Account/transport failures do not swallow disk failures from subscribers. A subscriber
            // exception must not turn successful quota reads into a false authentication problem.
            if (ReportReceived is { } handlers)
                foreach (EventHandler<QuotaReport> handler in handlers.GetInvocationList())
                    try { handler(this, report); } catch { }
            RaiseChanged();
            StartTicking();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (error is BridgeException { PoisonsChannel: true } or ObjectDisposedException)
            {
                bridge?.Dispose();
                bridge = null;
            }
            Interlocked.Exchange(ref reloadAccount,1);
            NoteFailure(error);
        }
        finally { operation.Release(); }
    }

    public async Task<Uri?> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0) return null;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        try { await operation.WaitAsync(cancel.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        try
        {
            FailureText = null;
            StopTicking();
            ClearRetry();
            Report = null;
            RefreshedAt = null;
            var active = await UsableBridgeAsync(cancel.Token).ConfigureAwait(false);
            Stage = QuotaStage.Authorizing;
            RaiseChanged();
            return await active.BeginLoginAsync(cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        catch (Exception error) { NoteFailure(error); return null; }
        finally { operation.Release(); }
    }

    private async Task<QuotaBridge> UsableBridgeAsync(CancellationToken cancellationToken)
    {
        if (bridge is { IsProcessAlive: true }) return bridge;
        bridge?.Dispose();
        bridge = null;
        Stage = QuotaStage.Waking;
        RaiseChanged();
        var fresh = new QuotaBridge(options);
        fresh.Notice += HandleNotice;
        fresh.Exited += (sender,args)=>{_=HandleHelperExitAsync(fresh);};
        try
        {
            await fresh.LaunchAsync(cancellationToken).ConfigureAwait(false);
            lock (timerLock)
            {
                if (Volatile.Read(ref disposed) != 0) { fresh.Dispose(); throw new OperationCanceledException(lifetime.Token); }
                bridge = fresh;
            }
            return fresh;
        }
        catch { fresh.Dispose(); throw; }
    }

    private void HandleNotice(object? sender, QuotaNotice notice)
    {
        if (Volatile.Read(ref disposed) != 0 || sender is not QuotaBridge source || !ReferenceEquals(source, bridge)) return;
        switch (notice.Method)
        {
            case "account/login/completed":
                if (notice.Parameters.ValueKind != JsonValueKind.Object || !notice.Parameters.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                {
                    FailureText = "登录没有完成。请重试登录。";
                    Stage = QuotaStage.AwaitingSignIn;
                    RaiseChanged();
                    return;
                }
                Interlocked.Exchange(ref reloadAccount, 1);
                _ = RefreshAfterNoticeAsync();
                break;
            case "account/updated":
                Interlocked.Exchange(ref reloadAccount, 1);
                _ = RefreshAfterNoticeAsync();
                break;
            case "account/rateLimits/updated":
                _ = RefreshAfterNoticeAsync();
                break;
        }
    }

    private async Task HandleHelperExitAsync(QuotaBridge source)
    {
        try {
            await operation.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try {
                if(Volatile.Read(ref disposed)==0 && ReferenceEquals(source,bridge) && Stage!=QuotaStage.Stalled)
                    NoteFailure(new BridgeException(BridgeFailure.BridgeDied,"额度服务意外停止了，正在重新连接。"));
            } finally {operation.Release();}
        } catch(OperationCanceledException){}
    }

    private async Task RefreshAfterNoticeAsync()
    {
        try
        {
            // Wait for a login RPC/refresh already in progress so a login-completed event cannot be
            // lost merely because the helper pushed it before account/login/start returned.
            await operation.WaitAsync(lifetime.Token).ConfigureAwait(false);
            operation.Release();
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    private void StartTicking()
    {
        lock (timerLock)
        {
            if (ticker is not null || Volatile.Read(ref disposed) != 0) return;
            ticker = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _ = PollAsync(ticker.Token);
        }
    }
    private async Task PollAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(CadenceSeconds), cancellationToken).ConfigureAwait(false);
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }
    private void RestartTicking() { StopTicking(); StartTicking(); }
    private void StopTicking()
    {
        lock (timerLock) { ticker?.Cancel(); ticker?.Dispose(); ticker = null; }
    }

    private void NoteFailure(Exception error)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        FailureText = error.Message;
        LastFailureText=error.Message;LastFailureAt=DateTimeOffset.Now;
        Stage = QuotaStage.Stalled;
        RaiseChanged();
        // A failed established poll must use reconnect backoff too, rather than waiting
        // another full user cadence (possibly five minutes) before recovering.
        StopTicking();
        lock (timerLock)
        {
            if (ticker is not null || retry is not null) return;
            var seconds = RetryLadderSeconds[Math.Min(attemptIndex++, RetryLadderSeconds.Count - 1)];
            NextRetryAt=DateTimeOffset.Now.AddSeconds(seconds);
            retry = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _ = RetryAsync(seconds, retry);
        }
    }
    private async Task RetryAsync(int seconds, CancellationTokenSource scheduled)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), scheduled.Token).ConfigureAwait(false);
            lock (timerLock) if (ReferenceEquals(retry, scheduled)) retry = null;
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally { scheduled.Dispose(); }
    }
    private void ClearRetry()
    {
        lock (timerLock) { retry?.Cancel(); retry = null; NextRetryAt=null; }
    }
    private void RaiseChanged()
    {
        if (Volatile.Read(ref disposed) != 0 || Changed is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList()) try { handler(this, EventArgs.Empty); } catch { }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        StopTicking();
        ClearRetry();
        QuotaBridge? active;
        lock (timerLock) { active = bridge; bridge = null; }
        active?.Dispose();
    }
}
