using System.Runtime.InteropServices;
using System.Diagnostics;

namespace QuotaDock.Windows;

sealed class NativeHost : NativeWindow, IDisposable
{
    const int HotKeyId=0x5144;
    public event EventHandler? ToggleRequested;
    public bool HotKeyRegistered { get; private set; }
    public NativeHost() => CreateHandle(new CreateParams { Caption="QuotaDock message host", Parent=new IntPtr(-3) });
    public void ConfigureHotKey(bool enabled)
    {
        if(HotKeyRegistered) UnregisterHotKey(Handle,HotKeyId);
        HotKeyRegistered=enabled && RegisterHotKey(Handle,HotKeyId,0x4000|0x0001|0x0002,(uint)Keys.B);
    }
    protected override void WndProc(ref Message m)
    { if(m.Msg==0x0312 && m.WParam.ToInt32()==HotKeyId) ToggleRequested?.Invoke(this,EventArgs.Empty); base.WndProc(ref m); }
    public static bool IsCaptureForeground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
        try { using var p=Process.GetProcessById((int)pid); return p.ProcessName is "SnippingTool" or "ScreenClippingHost" or "ScreenSketch"; }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
    public static Icon CreateIcon(double? remaining,string style)
    {
        using var bitmap=new Bitmap(32,32);
        using(var g=Graphics.FromImage(bitmap)) {
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var c=remaining<=12 ? Color.FromArgb(238,97,105) : remaining<=30 ? Color.FromArgb(255,187,79) : Color.FromArgb(45,209,145);
            if(style=="glyphOnly") {
                using var bg=new Pen(Color.FromArgb(90,c),4); using var active=new Pen(c,4);
                g.DrawArc(bg,5,5,22,22,135,270); g.DrawArc(active,5,5,22,22,135,(float)Math.Max(1,(remaining??0)*2.7));
            } else {
                using var fill=new SolidBrush(Color.FromArgb(255,25,30,37)); g.FillEllipse(fill,0,0,32,32);
                using var textBrush=new SolidBrush(Color.White);
                var value=remaining.HasValue ? Math.Round(remaining.Value,MidpointRounding.AwayFromZero).ToString() : "–";
                using var font=new Font("Segoe UI",value.Length>=3 ? 14:18,FontStyle.Bold,GraphicsUnit.Pixel);
                using var fmt=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center };
                g.DrawString(value,font,textBrush,new RectangleF(0,0,32,29),fmt);
                if(style!="numberOnly") { using var p=new Pen(c,3);g.DrawLine(p,9,29,23,29); }
            }
        }
        var handle=bitmap.GetHicon(); try { using var borrowed=Icon.FromHandle(handle); return (Icon)borrowed.Clone(); } finally { DestroyIcon(handle); }
    }
    public void Dispose() { if(HotKeyRegistered)UnregisterHotKey(Handle,HotKeyId);DestroyHandle(); }
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
}
