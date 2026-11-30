using System.Runtime.InteropServices;
using System.Text;

namespace QuotaDock.Windows.Services;

/// <summary>Resolve the current user's registered Store package without listing WindowsApps.</summary>
public static class RegisteredCodexRuntime
{
    const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    const int InsufficientBuffer=122;
    public static IReadOnlyList<string> InstallationPaths()
    {
        if(!OperatingSystem.IsWindows())return [];
        try {
            uint count=0,characters=0;
            var result=GetPackagesByPackageFamily(Family,ref count,IntPtr.Zero,ref characters,IntPtr.Zero);
            if(result!=InsufficientBuffer || count==0 || count>4096 || characters>1_048_576)return [];
            var names=Marshal.AllocHGlobal(checked((int)count*IntPtr.Size));
            var buffer=Marshal.AllocHGlobal(checked((int)characters*2));
            try {
                if(GetPackagesByPackageFamily(Family,ref count,names,ref characters,buffer)!=0)return [];
                var packages=new List<string>();
                for(int i=0;i<count;i++)if(Marshal.PtrToStringUni(Marshal.ReadIntPtr(names,i*IntPtr.Size)) is { } name)packages.Add(name);
                var roots=new List<string>();
                foreach(var name in packages.OrderByDescending(PackageVersion)){
                    uint length=0;
                    if(GetPackagePathByFullName(name,ref length,null)!=InsufficientBuffer || length==0 || length>32768)continue;
                    var path=new StringBuilder((int)length);
                    if(GetPackagePathByFullName(name,ref length,path)==0)roots.Add(path.ToString());
                }
                return roots;
            } finally {Marshal.FreeHGlobal(names);Marshal.FreeHGlobal(buffer);}
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or System.Security.SecurityException){return [];}
    }
    static Version PackageVersion(string name)=>Version.TryParse(name.Split('_').ElementAtOrDefault(1),out var version)?version:new Version(0,0);
    public static IEnumerable<string> HelperCandidates(IEnumerable<string> roots)
    {
        foreach(var root in roots){
            var helper=Path.Combine(root,"app","resources","codex.exe");
            if(File.Exists(helper))yield return helper;
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackagesByPackageFamily(string family,ref uint count,IntPtr names,ref uint characters,IntPtr buffer);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackagePathByFullName(string fullName,ref uint length,StringBuilder? path);
}
