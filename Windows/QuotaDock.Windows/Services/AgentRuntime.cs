using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace QuotaDock.Windows.Services;

public static class AgentRuntime
{
    public static string Resolve()
    {
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable("QUOTADOCK_CODEX_PATH"),
            Environment.GetEnvironmentVariable("CODEX_BINARY_PATH"),
            Path.Combine(AppContext.BaseDirectory, "Helpers", "codex.exe")
        };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(directory)) candidates.Add(Path.Combine(directory.Trim('"'), "codex.exe"));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        candidates.Add(Path.Combine(local, "Programs", "Codex", "resources", "codex.exe"));
        // npm wrappers are scripts; launch the platform executable directly instead of introducing a shell.
        foreach (var root in new[] { Path.Combine(roaming, "npm", "node_modules", "@openai", "codex"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node_modules", "@openai", "codex") })
            foreach (var arch in new[] { "x86_64-pc-windows-msvc", "aarch64-pc-windows-msvc" })
                foreach (var vendor in new[] { "vendor", Path.Combine("node_modules", "@openai", arch.StartsWith("x86") ? "codex-win32-x64" : "codex-win32-arm64", "vendor") })
                    candidates.Add(Path.Combine(root, vendor, arch, "codex", "codex.exe"));
        candidates.AddRange(RegisteredCodexRuntime.HelperCandidates(RegisteredCodexRuntime.InstallationPaths()));
        var known=candidates.FirstOrDefault(p=>!string.IsNullOrWhiteSpace(p)&&File.Exists(p));
        if(known is not null)return known;
        // Microsoft Store installation paths change with app updates. A protected directory can be
        // unreadable; discovery must still work with PATH or an explicitly configured executable.
        try
        {
            var windowsApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            candidates.AddRange(Directory.EnumerateDirectories(windowsApps, "OpenAI.Codex_*")
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(p => Path.Combine(p, "app", "resources", "codex.exe")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            ?? throw new BridgeException(BridgeFailure.RuntimeNotFound, "没有找到 Codex 额度服务程序。请安装 Codex 或设置 QUOTADOCK_CODEX_PATH。");
    }
}

public static class AgentWorkspace
{
    public static string DefaultLocation => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaDock", "Codex");

    /// <summary>Only authentication is imported, once. User configuration and conversations stay outside this workspace.</summary>
    public static bool Prepare(string directory, bool importExistingAuth)
    {
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows())
        {
            // The isolated auth file inherits an ACL limited to this user and the OS.
            var user = WindowsIdentity.GetCurrent().User;
            if (user is not null)
            {
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                const InheritanceFlags flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(directory).SetAccessControl(acl);
            }
        }
        var target = Path.Combine(directory, "auth.json");
        if (!importExistingAuth || File.Exists(target)) return false;
        var sourceHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(sourceHome)) sourceHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var source = Path.Combine(sourceHome, "auth.json");
        if (!File.Exists(source) || string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return false;
        // Copying the existing authorization is enough for read-only account/rate-limit requests.
        // The original auth file is never opened for writing or emitted to diagnostics.
        var temporary = Path.Combine(directory, ".auth-import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { input.CopyTo(output); output.Flush(flushToDisk: true); }
            // A concurrent source-token rewrite must not leave a truncated auth.json permanently installed.
            using (var document = JsonDocument.Parse(File.ReadAllBytes(temporary)))
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid authentication document.");
            try { File.Move(temporary, target, overwrite: false); return true; }
            catch (IOException) when (File.Exists(target)) { return false; }
        }
        catch (JsonException) { return false; } // Let the helper present its normal signed-out state.
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
