using System.Runtime.InteropServices;
using Microsoft.Win32;
namespace QuotaDock.Windows;
internal interface IDesktopBackend : IDisposable {
    Guid WindowDesktop(IntPtr window);
    bool IsCurrent(IntPtr window);
    Guid CurrentDesktop();
    void Move(IntPtr window,Guid desktop);
}
sealed class VirtualDesktopFollower : IDisposable {
    IDesktopBackend? backend;
    Guid? pendingMove;
    public string? LastError {get;private set;}
    public int MoveCount {get;private set;}
    public int MoveAttempts {get;private set;}
    public Guid TargetDesktop {get;private set;}
    public bool? OnCurrentDesktop {get;private set;}
    public VirtualDesktopFollower(IDesktopBackend? backend=null) {
        try {this.backend=backend??new WindowsDesktopBackend();}
        catch(Exception e) when(e is COMException or InvalidCastException){LastError=e.Message;}
    }
    public void Follow(IntPtr window) {
        if(backend==null || window==IntPtr.Zero)return;
        try {
            var target=backend.CurrentDesktop();
            TargetDesktop=target;
            if(target==Guid.Empty){OnCurrentDesktop=null;LastError="无法识别当前虚拟桌面，将自动重试。";return;}
            if(backend.WindowDesktop(window)!=target) {
                MoveAttempts++;backend.Move(window,target);pendingMove=target;OnCurrentDesktop=backend.IsCurrent(window);
            } else OnCurrentDesktop=backend.IsCurrent(window);
            if(pendingMove==target && OnCurrentDesktop==true && backend.WindowDesktop(window)==target){MoveCount++;pendingMove=null;}
            LastError=OnCurrentDesktop==true?null:"桌面切换仍在进行，稍后重试。";
        }catch(Exception e) when(e is COMException or System.ComponentModel.Win32Exception){OnCurrentDesktop=null;LastError=$"虚拟桌面接口暂不可用 (0x{e.HResult:X8})";}
    }
    public void Dispose(){backend?.Dispose();backend=null;}
}
sealed class WindowsDesktopBackend : IDesktopBackend {
    readonly IVirtualDesktopManager manager=(IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"),true)!)!;
    public Guid WindowDesktop(IntPtr window){Marshal.ThrowExceptionForHR(manager.GetWindowDesktopId(window,out var id));return id;}
    public bool IsCurrent(IntPtr window){Marshal.ThrowExceptionForHR(manager.IsWindowOnCurrentVirtualDesktop(window,out var yes));return yes;}
    public Guid CurrentDesktop() {
        var shell=ReadShellDesktop();if(shell!=Guid.Empty)return shell;
        var foreground=GetForegroundWindow();
        if(foreground!=IntPtr.Zero)try {if(IsCurrent(foreground)){var id=WindowDesktop(foreground);if(id!=Guid.Empty)return id;}}catch(COMException){}
        return Guid.Empty;
    }
    public static Guid ValidateShellDesktop(byte[]? current,byte[]? desktops){
        if(current is not {Length:16} || desktops==null || desktops.Length%16!=0)return Guid.Empty;
        var id=new Guid(current);if(id==Guid.Empty)return Guid.Empty;
        for(int i=0;i<desktops.Length;i+=16)if(new Guid(desktops.AsSpan(i,16))==id)return id;
        return Guid.Empty;
    }
    public static Guid ReadShellDesktop(){
        const string root=@"Software\Microsoft\Windows\CurrentVersion\Explorer";
        try {
            using var list=Registry.CurrentUser.OpenSubKey(root+@"\VirtualDesktops");
            var ids=list?.GetValue("VirtualDesktopIDs") as byte[];
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            using var session=Registry.CurrentUser.OpenSubKey(root+@"\SessionInfo\"+process.SessionId+@"\VirtualDesktops");
            var current=session?.GetValue("CurrentVirtualDesktop") as byte[] ?? list?.GetValue("CurrentVirtualDesktop") as byte[];
            return ValidateShellDesktop(current,ids);
        }catch(Exception e) when(e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException){return Guid.Empty;}
    }
    public void Move(IntPtr window,Guid desktop)=>Marshal.ThrowExceptionForHR(manager.MoveWindowToDesktop(window,ref desktop));
    public void Dispose()=>Marshal.FinalReleaseComObject(manager);
    [ComImport,Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVirtualDesktopManager {
        [PreserveSig]int IsWindowOnCurrentVirtualDesktop(IntPtr window,[MarshalAs(UnmanagedType.Bool)]out bool current);
        [PreserveSig]int GetWindowDesktopId(IntPtr window,out Guid id);
        [PreserveSig]int MoveWindowToDesktop(IntPtr window,ref Guid id);
    }
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
}
