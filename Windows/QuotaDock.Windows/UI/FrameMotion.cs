using System.Diagnostics;
using System.Runtime.InteropServices;
namespace QuotaDock.Windows.UI;
internal sealed class FrameMotion : IDisposable {
    public const double DurationSeconds=.18;
    readonly System.Windows.Forms.Timer timer=new(){Interval=15};
    readonly Stopwatch clock=new();readonly Action<Rectangle> commit;
    Action? completed;Rectangle start,target;
    public bool Active=>timer.Enabled;
    public FrameMotion(Action<Rectangle> commit){this.commit=commit;timer.Tick+=(_,_)=>Tick();}
    public void Start(Rectangle from,Rectangle to,bool animate,Action finish){
        Finish();start=from;target=to;completed=finish;
        if(!animate || from==to){commit(to);var done=completed;completed=null;done?.Invoke();return;}
        clock.Restart();timer.Start();
    }
    void Tick(){var progress=Math.Clamp(clock.Elapsed.TotalSeconds/DurationSeconds,0,1);commit(Interpolate(start,target,progress));if(progress>=1)Finish();}
    public void Finish(){if(completed==null)return;timer.Stop();commit(target);var done=completed;completed=null;done();}
    public static Rectangle Interpolate(Rectangle a,Rectangle b,double progress){var t=Math.Clamp(progress,0,1);t=t*t*(3-2*t);int L(int x,int y)=>(int)Math.Round(x+(y-x)*t);return new(L(a.X,b.X),L(a.Y,b.Y),L(a.Width,b.Width),L(a.Height,b.Height));}
    public static bool SystemAllowsAnimations()=>SystemParametersInfo(0x1042,0,out var enabled,0)&&enabled;
    public void Dispose(){timer.Stop();timer.Dispose();completed=null;}
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")]static extern bool SystemParametersInfo(uint action,uint parameter,[MarshalAs(UnmanagedType.Bool)]out bool value,uint flags);
}
