using System.Text.Json;
using QuotaDock.Windows.Services;
using QuotaDock.Windows.UI;

namespace QuotaDock.Windows;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Contains("--diagnose")) {
            var output=Option(args,"--output") ?? Path.Combine(AppSettings.DataDirectory,"diagnostic.json");
            var result=QuotaDiagnostic.RunAsync(2,TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
            return result.Success?0:1;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        if(args.Contains("--desktop-check")) {
            var path=Option(args,"--output")??Path.Combine(AppSettings.DataDirectory,"desktop-check.json");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var stage="initialize";
            try {
                using var backend=new WindowsDesktopBackend();
                stage="shell-current-desktop";
                var shell=WindowsDesktopBackend.ReadShellDesktop();
                var id=backend.CurrentDesktop();
                File.WriteAllText(path,JsonSerializer.Serialize(new {Success=id!=Guid.Empty,Desktop=id,ShellDesktopAvailable=shell!=Guid.Empty,CheckedAt=DateTimeOffset.Now}));
                return id!=Guid.Empty?0:1;
            } catch(Exception e) {File.WriteAllText(path,JsonSerializer.Serialize(new {Success=false,Stage=stage,Error=e.GetType().Name,Message=e.Message,HResult=e.HResult}));return 1;}
        }
        if(args.Contains("--self-test"))return UiSelfTests.Run(Option(args,"--output"));
        using var mutex=new Mutex(true,@"Local\QuotaDock.Windows.2",out bool first);
        using var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\QuotaDock.Windows.Wake.2");
        if(!first) {wake.Set();return 0;}
        try { using var app=new QuotaApplication(wake,Option(args,"--smoke-directory"),args.Contains("--taskbar"),args.Contains("--follow-desktops"),Option(args,"--language"));Application.Run(app);return 0; }
        finally {mutex.ReleaseMutex();}
    }
    static string? Option(string[] args,string name) {var at=Array.IndexOf(args,name);return at>=0 && at+1<args.Length?args[at+1]:null;}
}
