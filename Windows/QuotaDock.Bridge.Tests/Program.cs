using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using QuotaDock.Windows.Services;

if (args.Contains("--fake"))
{
    await FakeServer(args[Array.IndexOf(args, "--fake") + 1]);
    return 0;
}
if(args.Contains("--registered-runtime"))
{
    var roots=RegisteredCodexRuntime.InstallationPaths();
    var helpers=RegisteredCodexRuntime.HelperCandidates(roots).ToArray();
    Console.WriteLine(JsonSerializer.Serialize(new {RegisteredPackages=roots.Count,RegisteredHelpers=helpers}));
    return helpers.Length>0?0:1;
}
if (args.Contains("--live"))
{
    var result = await QuotaDiagnostic.RunAsync();
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    return result.Success ? 0 : 1;
}
if (args.Contains("--live-monitor"))
{
    using var monitor = new QuotaMonitor { CadenceSeconds = 2 };
    var samples = 0;
    monitor.ReportReceived += (_, _) => Interlocked.Increment(ref samples);
    await monitor.StartAsync();
    await Task.Delay(7000);
    var firstPid = monitor.HelperProcessId;
    if (firstPid.HasValue)
    {
        using var child = Process.GetProcessById(firstPid.Value);
        child.Kill(); await child.WaitForExitAsync();
        await monitor.RefreshAsync();
    }
    var recovered = monitor.Stage == QuotaStage.Live && monitor.HelperProcessId != firstPid;
    var result = new { Success = recovered && samples >= 3 && samples < 15, Samples = samples,
        Stage = monitor.Stage.ToString(), monitor.PlanTag, Remaining = monitor.FeaturedRemaining,
        ReconnectedAfterHelperExit = recovered, monitor.FailureText };
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    return result.Success ? 0 : 1;
}

var scratch = Path.Combine(Path.GetTempPath(), "QuotaDock.Bridge.Tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
var checks = 0;
void Check(bool value, string description)
{
    if (!value) throw new InvalidOperationException("FAILED: " + description);
    checks++;
    Console.WriteLine("PASS " + description);
}
QuotaBridgeOptions Options(string scenario = "normal", int timeoutMs = 5000)
{
    var runtimeRoot = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName;
    return new()
    {
        RuntimePath = Path.Combine(runtimeRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"),
        RuntimePrefixArguments = [Assembly.GetExecutingAssembly().Location, "--fake", scenario],
        AgentHome = Path.Combine(scratch, Guid.NewGuid().ToString("N")), ImportExistingAuth = false,
        RequestTimeout = TimeSpan.FromMilliseconds(timeoutMs)
    };
}

try
{
    var storeRoot=Path.Combine(scratch,"registered-store-package");
    var storeHelper=Path.Combine(storeRoot,"app","resources","codex.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(storeHelper)!);File.WriteAllText(storeHelper,"fixture-only");
    Check(RegisteredCodexRuntime.HelperCandidates([Path.Combine(scratch,"missing"),storeRoot]).SequenceEqual([storeHelper]),"registered Store helper resolves by exact package path without PATH or parent enumeration");
    Check(RegisteredCodexRuntime.InstallationPaths().All(Path.IsPathFullyQualified),"registered package lookup returns absolute paths or an empty list without throwing");
    using (var bridge = new QuotaBridge(Options()))
    {
        var notice = new TaskCompletionSource<QuotaNotice>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.Notice += (_, message) => notice.TrySetResult(message);
        await bridge.LaunchAsync();
        Check(bridge.IsProcessAlive, "process starts without shell and handshakes");
        var account = await bridge.ReadAccountAsync();
        Check(account.IsSignedIn && account.PlanType == "plus", "account response decoded");
        var report = await bridge.ReadQuotaAsync();
        Check(report.FeaturedWindow?.AvailablePercent == 77, "split Unicode/CRLF response framed correctly");
        var updated = await notice.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(updated.Method == "account/rateLimits/updated", "unsolicited notifications delivered");
        var reads = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => bridge.ReadAccountAsync()));
        Check(reads.All(x => x.IsSignedIn), "25 concurrent requests correlate by numeric id");
        Check((await bridge.BeginLoginAsync()).Host == "auth.openai.com", "login URL response decoded");
        var pid = bridge.ProcessId!.Value;
        bridge.Dispose();
        var alive = false;
        try { using var child = Process.GetProcessById(pid); alive = !child.WaitForExit(2000); } catch (ArgumentException) { }
        Check(!alive, "Dispose terminates helper process");
    }
    using (var bridge = new QuotaBridge(Options("signedout")))
    {
        await bridge.LaunchAsync();
        Check(!(await bridge.ReadAccountAsync()).IsSignedIn, "null account maps to signed-out state");
    }
    using (var bridge = new QuotaBridge(Options("timeout", 250)))
    {
        await bridge.LaunchAsync();
        try { await bridge.ReadAccountAsync(); throw new Exception("timeout missing"); }
        catch (BridgeException e) { Check(e.Failure == BridgeFailure.Unresponsive && e.PoisonsChannel, "request timeout invalidates channel"); }
    }
    using (var bridge = new QuotaBridge(Options("error")))
    {
        await bridge.LaunchAsync();
        try { await bridge.ReadAccountAsync(); throw new Exception("error missing"); }
        catch (BridgeException e) { Check(e.Failure == BridgeFailure.AssistantSaid && !e.Message.Contains("SECRET"), "RPC errors never expose bearer credentials"); }
    }
    using (var bridge = new QuotaBridge(Options("exit")))
    {
        await bridge.LaunchAsync();
        var reads = Enumerable.Range(0, 5).Select(_ => bridge.ReadAccountAsync()).ToArray();
        try { await Task.WhenAll(reads); } catch { }
        Check(reads.All(x => x.IsCompleted), "child exit resolves all pending requests");
    }
    using (var bridge = new QuotaBridge(Options("timeout")))
    {
        await bridge.LaunchAsync();
        using var cancel = new CancellationTokenSource(100);
        try { await bridge.ReadAccountAsync(cancel.Token); throw new Exception("cancel missing"); }
        catch (OperationCanceledException) { Check(true, "caller cancellation is preserved"); }
    }
    using (var monitor = new QuotaMonitor(Options("quiet")) { CadenceSeconds = 1 })
    {
        var samples = 0;
        monitor.ReportReceived += (_, _) => Interlocked.Increment(ref samples);
        await monitor.StartAsync();
        Check(monitor.Stage == QuotaStage.Live && monitor.Report is not null, "monitor transitions to Live");
        await Task.Delay(1400);
        Check(samples >= 2, "polling uses configured cadence");
        var pid = monitor.HelperProcessId!.Value;
        using (var child = Process.GetProcessById(pid)) { child.Kill(); await child.WaitForExitAsync(); }
        await monitor.RefreshAsync();
        Check(monitor.Stage == QuotaStage.Live && monitor.HelperProcessId != pid, "dead helper is replaced and quota recovers");
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => monitor.RefreshAsync()));
        Check(monitor.Stage == QuotaStage.Live, "simultaneous refreshes coalesce safely");
    }
    using (var monitor = new QuotaMonitor(Options("flaky")) {CadenceSeconds=300})
    {
        await monitor.StartAsync();var known=monitor.Report;
        await monitor.RefreshAsync();
        Check(monitor.Stage==QuotaStage.Stalled && monitor.Report==known,"transient failure preserves last known quota as stale");
        var retryDone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed+=(_,_)=>{if(monitor.Stage==QuotaStage.Live)retryDone.TrySetResult();};
        await retryDone.Task.WaitAsync(TimeSpan.FromSeconds(22));
        Check(monitor.Stage==QuotaStage.Live && monitor.FailureText==null,"established monitor retries after fifteen seconds instead of five-minute cadence");
    }
    using (var monitor = new QuotaMonitor(Options("quiet")) {CadenceSeconds=300})
    {
        await monitor.StartAsync();
        using var child=Process.GetProcessById(monitor.HelperProcessId!.Value);child.Kill();await child.WaitForExitAsync();
        var deadline=DateTimeOffset.Now.AddSeconds(3);
        while(monitor.Stage!=QuotaStage.Stalled && DateTimeOffset.Now<deadline)await Task.Delay(20);
        Check(monitor.Stage==QuotaStage.Stalled && monitor.NextRetryAt is not null,"idle helper exit schedules reconnect without waiting for polling cadence");
        await monitor.RefreshAsync();Check(monitor.Stage==QuotaStage.Live,"manual refresh repairs an idle helper exit immediately");
    }
    using (var monitor = new QuotaMonitor(Options("signedout")))
    {
        await monitor.StartAsync();
        Check(monitor.Stage == QuotaStage.AwaitingSignIn && monitor.Report is null, "monitor awaits sign-in without fabricated quota");
    }
    using (var monitor = new QuotaMonitor(Options("apiKey")))
    {
        await monitor.StartAsync();
        await monitor.RefreshAsync();
        Check(monitor.Account.IsSignedIn && !monitor.Account.SupportsQuota && monitor.Stage == QuotaStage.Stalled && monitor.Report is null,
            "API-key account reports unsupported subscription quota without polling");
    }
    using (var monitor = new QuotaMonitor(Options("switch")))
    {
        var snapshots = new List<QuotaSnapshot>();
        var switched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.SnapshotReceived += (_, snapshot) => { snapshots.Add(snapshot); if (snapshots.Count >= 2) switched.TrySetResult(); };
        await monitor.StartAsync();
        await monitor.BeginLoginAsync(); // Only our local fake process; never opens a browser or real login.
        await switched.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(snapshots[0].Account.HistoryIdentity != snapshots[1].Account.HistoryIdentity && snapshots[0].Account.Email == "test0@example.invalid",
            "account-bound snapshots retain original identity across account switching");
    }
    Check(new LinkedAccount(true, null, "plus").HistoryIdentity != new LinkedAccount(true, null, "plus").HistoryIdentity,
        "unidentified accounts cannot share persisted history");
    Check(new LinkedAccount(true, "same@example.invalid", "team", WorkspaceName:"A").HistoryIdentity != new LinkedAccount(true, "same@example.invalid", "team", WorkspaceName:"B").HistoryIdentity,
        "workspaces partition history for the same email");
    Check(new LinkedAccount(true, "old@example.invalid", "plus", UserId:"test-user").HistoryIdentity == new LinkedAccount(true, "new@example.invalid", "plus", UserId:"test-user").HistoryIdentity,
        "stable user id retains history after an email change");
    for (var i = 0; i < 12; i++)
    {
        var opts = Options("quiet");
        var racing = new QuotaBridge(opts);
        var launch = Task.Run(async () => { try { await racing.LaunchAsync(); } catch (Exception e) when(e is ObjectDisposedException or BridgeException or OperationCanceledException) { } });
        if (i % 2 == 0) await Task.Delay(1);
        racing.Dispose(); await launch;
        var pidFile = Path.Combine(opts.AgentHome!, "fake-helper.pid");
        if (File.Exists(pidFile))
        {
            var childAlive = false;
            try { using var child = Process.GetProcessById(int.Parse(File.ReadAllText(pidFile))); childAlive = !child.WaitForExit(2000); } catch (ArgumentException) { }
            if (childAlive) throw new Exception("startup/disposal left an orphan helper");
        }
    }
    Check(true, "12 startup/disposal races leave no helper orphan");
    var oldCodexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
    try
    {
        var source = Path.Combine(scratch, "auth-source"); var target = Path.Combine(scratch, "auth-target");
        Directory.CreateDirectory(source); File.WriteAllText(Path.Combine(source, "auth.json"), "{\"testOnly\":true}");
        Environment.SetEnvironmentVariable("CODEX_HOME", source);
        Check(AgentWorkspace.Prepare(target, true) && !AgentWorkspace.Prepare(target, true), "existing authorization imports once without overwrite");
        File.WriteAllText(Path.Combine(source, "auth.json"), "{truncated");
        var badTarget = Path.Combine(scratch, "auth-invalid");
        Check(!AgentWorkspace.Prepare(badTarget, true) && !File.Exists(Path.Combine(badTarget, "auth.json")), "truncated authorization is not installed");
    }
    finally { Environment.SetEnvironmentVariable("CODEX_HOME", oldCodexHome); }
    Check(QuotaMonitor.RetryLadderSeconds.SequenceEqual(new[] { 15, 30, 60, 120, 300 }), "reconnect ladder matches original");
    Console.WriteLine($"{checks} bridge checks passed.");
    return 0;
}
finally
{
    // This unique directory was created exclusively by the test process.
    if (Path.GetFullPath(scratch).StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "QuotaDock.Bridge.Tests")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        Directory.Delete(scratch, recursive: true);
}

static async Task FakeServer(string scenario)
{
    var helperHome = Environment.GetEnvironmentVariable("CODEX_HOME");
    if (!string.IsNullOrWhiteSpace(helperHome)) File.WriteAllText(Path.Combine(helperHome, "fake-helper.pid"), Environment.ProcessId.ToString());
    var accountVersion = 0;
    var quotaReads=0;
    var requireRefresh=false;
    while (await Console.In.ReadLineAsync() is { } line)
    {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (!root.TryGetProperty("id", out var id)) continue;
        var method = root.GetProperty("method").GetString();
        var ticket = id.GetInt64();
        if (method == "initialize")
        {
            // More than a pipe buffer of stderr must never stop the client handshake.
            await Console.Error.WriteAsync(new string('x', 120_000));
            await Console.Out.WriteLineAsync("diagnostic non JSON line");
            await Reply(new { id = ticket, result = new { userAgent = "QuotaDock test" } });
        }
        else if (method == "account/read")
        {
            if(scenario=="flaky" && requireRefresh){
                if(!root.GetProperty("params").GetProperty("refreshToken").GetBoolean()) {await Reply(new {id=ticket,error=new {message="Session needs refresh"}});continue;}
                requireRefresh=false;
            }
            if (scenario == "timeout") continue;
            if (scenario == "exit") return;
            if (scenario == "error") { await Reply(new { id = ticket, error = new { message = "Bearer SECRET" } }); continue; }
            await Reply(new { id = ticket, result = new { account = scenario == "signedout" ? null : new { email = scenario == "apiKey" ? null : $"test{accountVersion}@example.invalid", planType = "plus", type = scenario == "apiKey" ? "apiKey" : "chatgpt" } } });
        }
        else if (method == "account/rateLimits/read")
        {
            quotaReads++;
            if(scenario=="flaky" && quotaReads==2){requireRefresh=true;await Reply(new {id=ticket,error=new {message="Temporary service unavailable"}});continue;}
            var json = JsonSerializer.Serialize(new { id = ticket, result = new { rateLimits = new { limitId = "codex", limitName = "测试", planType = "plus", primary = new { usedPercent = 23, windowDurationMins = 300, resetsAt = 2_000_000_000 } } } });
            foreach (var part in json.Chunk(7)) { await Console.Out.WriteAsync(part); await Console.Out.FlushAsync(); }
            await Console.Out.WriteAsync("\r\n"); await Console.Out.FlushAsync();
            if (scenario == "normal") await Reply(new { method = "account/rateLimits/updated", @params = new { } });
        }
        else if (method == "account/login/start")
        {
            await Reply(new { id = ticket, result = new { authUrl = "https://auth.openai.com/test-only" } });
            if (scenario == "switch") { accountVersion++; await Reply(new { method = "account/login/completed", @params = new { success = true } }); }
        }
        else await Reply(new { id = ticket, result = new { } });
    }
    static async Task Reply(object message) { await Console.Out.WriteLineAsync(JsonSerializer.Serialize(message)); await Console.Out.FlushAsync(); }
}
