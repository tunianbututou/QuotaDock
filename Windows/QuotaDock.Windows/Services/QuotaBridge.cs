using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using QuotaDock.Core;

namespace QuotaDock.Windows.Services;

public sealed record LinkedAccount(bool IsSignedIn, string? Email, string? PlanType, string Kind = "chatgpt", string? WorkspaceName = null, string? UserId = null)
{
    public static readonly LinkedAccount SignedOut = new(false, null, null);
    private readonly string unidentifiedSession = Guid.NewGuid().ToString("N");
    public bool SupportsQuota => IsSignedIn && Kind == "chatgpt";
    // New helpers expose an optional userId at response root. Fall back to email on older helpers.
    // Consumers hash this identity: never use user ids or email addresses as directory names.
    public string HistoryIdentity => !string.IsNullOrWhiteSpace(UserId)
        ? Kind + "\nuser:" + UserId + "\n" + (WorkspaceName ?? "")
        : !string.IsNullOrWhiteSpace(Email)
            ? Kind + "\nemail:" + Email.Trim().ToUpperInvariant() + "\n" + (WorkspaceName ?? "")
            : "unidentified-session:" + unidentifiedSession;
}

public enum BridgeFailure { RuntimeNotFound, BridgeCold, BridgeDied, Unresponsive, GarbledReply, AssistantSaid }

public sealed class BridgeException(BridgeFailure failure, string message) : Exception(message)
{
    public BridgeFailure Failure { get; } = failure;
    public bool PoisonsChannel => Failure is BridgeFailure.BridgeCold or BridgeFailure.BridgeDied or BridgeFailure.Unresponsive;
}

public sealed record QuotaBridgeOptions
{
    public string? RuntimePath { get; init; }
    public string? AgentHome { get; init; }
    public bool ImportExistingAuth { get; init; } = true;
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);
    // Primarily useful for deterministic transport tests. Production invokes the executable directly.
    public IReadOnlyList<string> RuntimePrefixArguments { get; init; } = [];
}

public sealed record QuotaNotice(string Method, JsonElement Parameters);

/// <summary>One app-server process, newline framed JSON-RPC over redirected standard streams.</summary>
public sealed class QuotaBridge : IDisposable
{
    private readonly QuotaBridgeOptions options;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly object processLock = new();
    private Process? process;
    private JobLifetime? job;
    private long nextTicket;
    private bool disposed;
    public event EventHandler<QuotaNotice>? Notice;
    public event EventHandler? Exited;
    public string? RuntimePath { get; private set; }
    public string? WorkspacePath { get; private set; }
    public bool ImportedExistingAuth { get; private set; }
    public int? ProcessId { get { lock (processLock) return process is null ? null : process.Id; } }
    public bool IsProcessAlive
    {
        get { lock (processLock) { try { return process is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }
    }

    public QuotaBridge(QuotaBridgeOptions? options = null) => this.options = options ?? new();

    public async Task LaunchAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsProcessAlive) return;
        RuntimePath = options.RuntimePath ?? AgentRuntime.Resolve();
        if (!File.Exists(RuntimePath)) throw new BridgeException(BridgeFailure.RuntimeNotFound, "没有找到 Codex 额度服务程序。");
        WorkspacePath = options.AgentHome ?? AgentWorkspace.DefaultLocation;
        ImportedExistingAuth = AgentWorkspace.Prepare(WorkspacePath, options.ImportExistingAuth);
        var start = new ProcessStartInfo(RuntimePath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = WorkspacePath
        };
        foreach (var arg in options.RuntimePrefixArguments) start.ArgumentList.Add(arg);
        start.ArgumentList.Add("app-server");
        start.Environment["CODEX_HOME"] = WorkspacePath;
        var child = new Process { StartInfo = start, EnableRaisingEvents = true };
        child.Exited += (_, _) => ProcessDied();
        try
        {
            lock (processLock)
            {
                // Starting/adopting the child and its crash-cleanup job is atomic with disposal.
                // Otherwise closing the UI during startup can launch a helper after Dispose returned.
                if (disposed) { child.Dispose(); throw new ObjectDisposedException(nameof(QuotaBridge)); }
                process = child;
                if (!child.Start()) throw new BridgeException(BridgeFailure.BridgeDied, "额度服务未能启动。");
                job = JobLifetime.TryAttach(child);
            }
            _ = ReadFramesAsync(child);
            _ = DrainDiagnosticsAsync(child);
            var hello = await RequestAsync("initialize", new
            {
                clientInfo = new { name = "quotadock", title = "QuotaDock", version = "2.0.0-windows.1" },
                capabilities = new { }
            }, cancellationToken).ConfigureAwait(false);
            if (hello.ValueKind != JsonValueKind.Object) throw Garbled();
            await SendAsync("initialized", new { }, null, cancellationToken).ConfigureAwait(false);
        }
        catch { Dispose(); throw; }
    }

    public async Task<LinkedAccount> ReadAccountAsync(CancellationToken cancellationToken = default, bool refreshToken = false)
    {
        var root = await RequestAsync("account/read", new { refreshToken }, cancellationToken).ConfigureAwait(false);
        if (root.ValueKind != JsonValueKind.Object) throw Garbled();
        if (!root.TryGetProperty("account", out var account) || account.ValueKind != JsonValueKind.Object) return LinkedAccount.SignedOut;
        return new(true, StringField(account, "email"), StringField(account, "planType"),
            StringField(account, "type") ?? "chatgpt", StringField(account, "workspaceName"), StringField(root, "userId"));
    }

    public async Task<QuotaReport> ReadQuotaAsync(CancellationToken cancellationToken = default)
        => QuotaDecoder.Decode(await RequestAsync("account/rateLimits/read", new { }, cancellationToken).ConfigureAwait(false));

    public async Task<Uri> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync("account/login/start", new { appBrand = "chatgpt", type = "chatgpt", useHostedLoginSuccessPage = true }, cancellationToken).ConfigureAwait(false);
        if (Uri.TryCreate(StringField(root, "authUrl"), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps) return uri;
        throw Garbled();
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
        => _ = await RequestAsync("account/logout", new { }, cancellationToken).ConfigureAwait(false);

    internal async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var ticket = Interlocked.Increment(ref nextTicket);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[ticket] = completion;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        timeout.CancelAfter(options.RequestTimeout);
        using var registration = timeout.Token.Register(() =>
        {
            if (!pending.TryRemove(ticket, out var waiting)) return;
            if (cancellationToken.IsCancellationRequested) waiting.TrySetCanceled(cancellationToken);
            else waiting.TrySetException(lifetime.IsCancellationRequested
                ? Died() : new BridgeException(BridgeFailure.Unresponsive, "额度服务长时间没有响应。"));
        });
        try { await SendAsync(method, parameters, ticket, timeout.Token).ConfigureAwait(false); }
        catch (Exception e)
        {
            if (pending.TryRemove(ticket, out var waiting)) waiting.TrySetException(e is IOException ? Died() : e);
        }
        return await completion.Task.ConfigureAwait(false);
    }

    private async Task SendAsync(string method, object parameters, long? ticket, CancellationToken cancellationToken)
    {
        var message = new Dictionary<string, object?> { ["method"] = method, ["params"] = parameters };
        if (ticket.HasValue) message["id"] = ticket.Value;
        await writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Process child;
            lock (processLock) child = process ?? throw new BridgeException(BridgeFailure.BridgeCold, "额度服务尚未启动。");
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), cancellationToken).ConfigureAwait(false);
            await child.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { writes.Release(); }
    }

    private async Task ReadFramesAsync(Process child)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var line = await child.StandardOutput.ReadLineAsync(lifetime.Token).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var ticket))
                    {
                        if (!pending.TryRemove(ticket, out var waiting)) continue;
                        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                            waiting.TrySetException(new BridgeException(BridgeFailure.AssistantSaid, SafeMessage(StringField(error, "message"))));
                        else if (root.TryGetProperty("result", out var result)) waiting.TrySetResult(result.Clone());
                        else waiting.TrySetException(Garbled());
                    }
                    else if (StringField(root, "method") is { } method)
                    {
                        var parameters = root.TryGetProperty("params", out var value) ? value.Clone() : JsonSerializer.SerializeToElement<object?>(null);
                        // Never execute application callbacks on the pipe reader: callbacks may call back into the bridge.
                        ThreadPool.QueueUserWorkItem(_ => { try { Notice?.Invoke(this, new(method, parameters)); } catch { } });
                    }
                }
                catch (JsonException) { /* Match the macOS framer: ignore diagnostic/non-JSON lines. */ }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        finally { ProcessDied(); }
    }

    private async Task DrainDiagnosticsAsync(Process child)
    {
        try
        {
            var buffer = new char[4096];
            while (await child.StandardError.ReadAsync(buffer.AsMemory(), lifetime.Token).ConfigureAwait(false) != 0) { }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void ProcessDied()
    {
        foreach (var pair in pending)
            if (pending.TryRemove(pair.Key, out var waiting)) waiting.TrySetException(Died());
        if (!disposed) { try { Exited?.Invoke(this, EventArgs.Empty); } catch { } }
    }

    private static string? StringField(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    private static string SafeMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "额度请求失败。";
        // Errors may contain bearer credentials in badly behaved runtimes. Keep those out of UI and reports.
        if (message.Contains("Bearer ", StringComparison.OrdinalIgnoreCase) || message.Contains("access_token", StringComparison.OrdinalIgnoreCase) || message.Contains("refresh_token", StringComparison.OrdinalIgnoreCase))
            return "额度请求失败；服务端返回了含敏感字段的错误。请重新登录。";
        return message.Length <= 1500 ? message : message[..1500];
    }
    private static BridgeException Garbled() => new(BridgeFailure.GarbledReply, "额度服务返回了无法识别的数据。");
    private static BridgeException Died() => new(BridgeFailure.BridgeDied, "额度服务意外停止了。");

    public void Dispose()
    {
        lock (processLock)
        {
            if (disposed) return;
            disposed = true;
        }
        lifetime.Cancel();
        Process? child;
        lock (processLock) { child = process; process = null; }
        if (child is not null)
        {
            try { child.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { }
            try { if (!child.WaitForExit(500)) child.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            child.Dispose();
        }
        job?.Dispose();
        job = null;
        ProcessDied();
    }

    /// <summary>Kill the helper even if the desktop host crashes or is terminated externally.</summary>
    private sealed class JobLifetime : IDisposable
    {
        private IntPtr handle;
        private JobLifetime(IntPtr handle) => this.handle = handle;
        public static JobLifetime? TryAttach(Process child)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) return null;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = 0x2000 } };
            var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, memory, false);
                if (SetInformationJobObject(handle, 9, memory, (uint)size) && AssignProcessToJobObject(handle, child.Handle)) return new(handle);
            }
            finally { Marshal.FreeHGlobal(memory); }
            CloseHandle(handle);
            return null;
        }
        public void Dispose() { var old = Interlocked.Exchange(ref handle, IntPtr.Zero); if (old != IntPtr.Zero) CloseHandle(old); }
        [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_BASIC_LIMIT_INFORMATION { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass; }
        [StructLayout(LayoutKind.Sequential)] private struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
        [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION { public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; public IO_COUNTERS IoInfo; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    }
}
