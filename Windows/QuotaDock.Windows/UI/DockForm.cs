using System.Drawing.Drawing2D;
using QuotaDock.Core;
using QuotaDock.Windows.Services;

namespace QuotaDock.Windows.UI;

public sealed class DockForm : Form
{
    readonly AppSettings settings;
    readonly QuotaMonitor monitor;
    readonly Func<IReadOnlyDictionary<int,QuotaUsageEstimate>> estimates;
    readonly Action openSettings, openTimeline, login;
    readonly ToolTip tips = new() { InitialDelay=400, ReshowDelay=100, AutoPopDelay=15000 };
    readonly System.Windows.Forms.Timer timer = new() { Interval=1000 };
    readonly FrameMotion motion;
    bool Rtl=>Localization.IsRightToLeft;
    float LogicalWidth=>DockGeometry.LogicalSize(shape).Width;
    public bool IsAnimating=>motion.Active;
    public int LeftPresses {get;private set;}
    public string? LastPointerAction {get;private set;}
    Point dragOrigin, dragLocation;
    bool pressing, dragging, captureYield;
    string shape;
    int hover=-1;
    public string Shape => shape;
    public string? LastFailure => monitor.FailureText;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool CaptureYield
    {
        get => captureYield;
        set { if(value){if(pressing)CancelDrag();motion.Finish();} captureYield=value; }
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<ContextMenuStrip>? MenuFactory { get; set; }
    float ScaleFactor => DeviceDpi/96f;
    Size ScaledSize(string value) { var s=DockGeometry.LogicalSize(value); return new((int)Math.Round(s.Width*ScaleFactor),(int)Math.Round(s.Height*ScaleFactor)); }
    public DockForm(AppSettings settings, QuotaMonitor monitor, Func<IReadOnlyDictionary<int,QuotaUsageEstimate>> estimates, Action openSettings, Action openTimeline, Action login)
    {
        this.settings=settings; this.monitor=monitor; this.estimates=estimates;
        motion=new FrameMotion(frame=>Bounds=frame);
        this.openSettings=openSettings; this.openTimeline=openTimeline; this.login=login;
        shape=settings.WidgetShape is "pill" or "rail" ? settings.WidgetShape : "expanded";
        Text="QuotaDock 悬浮窗"; AccessibleName="QuotaDock quota monitor";
        FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=settings.ShowInTaskbar; StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None; DoubleBuffered=true;
        SetStyle(ControlStyles.ResizeRedraw,true);
        SetStyle(ControlStyles.UserMouse,true);
        SetStyle(ControlStyles.Selectable,false);
        ClientSize=ScaledSize(shape);
        var area=Screen.PrimaryScreen!.WorkingArea;
        Location=new(shape=="expanded" ? settings.ExpandedX ?? area.Right-Width-24 : settings.CompactX ?? area.Right-Width,
            shape=="expanded" ? settings.ExpandedY ?? area.Top+24 : settings.CompactY ?? area.Top+100);
        Bounds=DockGeometry.Clamp(Bounds,Screen.FromRectangle(Bounds).WorkingArea);
        KeyPreview=true;
        KeyDown+=(_,e)=> { if(e.KeyCode==Keys.Escape) HideWidget(); if(e.KeyCode==Keys.F5) _=monitor.RefreshAsync(); };
        timer.Tick+=(_,_)=> { if(pressing && (Control.MouseButtons & MouseButtons.Left)==0) CancelDrag(); RefreshAppearance(); Invalidate(); };
        timer.Start(); RefreshAppearance();
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp=base.CreateParams; cp.ExStyle|=0x08000000; if(ShowInTaskbar){cp.ExStyle&=~0x80;cp.ExStyle|=0x40000;}else cp.ExStyle|=0x80; return cp; } }
    protected override void WndProc(ref Message message)
    {
        // MA_NOACTIVATE retains the first click while keeping the user's editor in the foreground.
        if(message.Msg==0x0021) { message.Result=(IntPtr)3; return; }
        // Handle the native left-button messages ourselves. Nonactivating forms and
        // WinForms' activation/click bookkeeping must not swallow the first click.
        if(message.Msg is 0x0201 or 0x0203 or 0x0202){
            var value=message.LParam.ToInt64();var x=(short)(value&0xffff);var y=(short)((value>>16)&0xffff);
            var e=new MouseEventArgs(MouseButtons.Left,1,x,y,0);
            if(message.Msg==0x0202)OnMouseUp(e);else OnMouseDown(e);
            return;
        }
        base.WndProc(ref message);
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RoundRegion(); }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { motion.Finish();base.OnDpiChanged(e); ClientSize=ScaledSize(shape); KeepOnScreen(); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); RoundRegion(); }
    void RoundRegion()
    {
        if(Width<=0 || Height<=0) return;
        using var path=Round(new RectangleF(0,0,Width,Height),Math.Min(13*ScaleFactor,Height/2f));
        var old=Region; Region=new Region(path); old?.Dispose();
    }
    public void RefreshAppearance()
    {
        if(ShowInTaskbar!=settings.ShowInTaskbar)ShowInTaskbar=settings.ShowInTaskbar;
        TopMost=!settings.ScreenshotPickable && !CaptureYield;
        BackColor=UiTheme.For(settings).Surface;
    }
    public void KeepOnScreen() => Bounds=DockGeometry.Clamp(Bounds,Screen.FromRectangle(Bounds).WorkingArea);
    public void ShowWidget() { KeepOnScreen(); Show(); settings.ShowWidget=true; settings.Save(); }
    public void HideWidget() { motion.Finish();Hide(); settings.ShowWidget=false; settings.Save(); }
    public void Toggle() { if(Visible) HideWidget(); else ShowWidget(); }
    public void ResetPosition()
    {
        motion.Finish();
        var previous=Bounds;shape="expanded";var size=ScaledSize(shape);var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        var destination=new Rectangle(area.Right-size.Width-24,area.Top+24,size.Width,size.Height);
        ShowWidget();motion.Start(previous,destination,Visible && FrameMotion.SystemAllowsAnimations(),()=>{Persist();Invalidate();});
    }
    public void SetShape(string desired)
    {
        motion.Finish();
        if(desired is not ("expanded" or "pill" or "rail"))throw new ArgumentOutOfRangeException(nameof(desired));
        if(desired==shape)return;
        var area=Screen.FromRectangle(Bounds).WorkingArea;
        var target=ScaledSize(desired);
        var previous=Bounds;Rectangle destination;
        if(desired=="expanded") destination=DockGeometry.Expand(Bounds,area,target,2*ScaleFactor);
        else {
            var edge=DockGeometry.Closest(Bounds,area);
            if(desired=="pill" && edge is DockEdge.Left or DockEdge.Right)
                edge=Math.Abs(Top-area.Top)<=Math.Abs(Bottom-area.Bottom) ? DockEdge.Top : DockEdge.Bottom;
            if(desired=="rail" && edge is DockEdge.Top or DockEdge.Bottom)
                edge=Math.Abs(Left-area.Left)<=Math.Abs(Right-area.Right) ? DockEdge.Left : DockEdge.Right;
            destination=DockGeometry.Compact(Bounds,area,edge,target,(int)(10*ScaleFactor));
        }
        shape=desired;
        motion.Start(previous,destination,Visible && !CaptureYield && FrameMotion.SystemAllowsAnimations(),()=>{KeepOnScreen();Persist();Invalidate();});
        Invalidate();
    }
    public void Fold()
    {
        if(shape!="expanded") return;
        Persist();
        SetShape(DockGeometry.Closest(Bounds,Screen.FromRectangle(Bounds).WorkingArea) is DockEdge.Top or DockEdge.Bottom ? "pill" : "rail");
    }
    void Persist()
    {
        settings.WidgetShape=shape;
        if(shape=="expanded") { settings.ExpandedX=Left; settings.ExpandedY=Top; }
        else { settings.CompactX=Left; settings.CompactY=Top; }
        settings.Save();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        tips.Hide(this);
        motion.Finish();
        if(CaptureYield) { Capture=false; return; }
        if(e.Button==MouseButtons.Right) { var menu=MenuFactory?.Invoke(); if(menu!=null) { menu.Closed+=(_,_)=> { if(!IsDisposed && IsHandleCreated) BeginInvoke((Action)(()=>menu.Dispose())); }; menu.Show(this,e.Location); } return; }
        if(e.Button!=MouseButtons.Left) return;
        LeftPresses++;LastPointerAction=$"{e.X},{e.Y} -> {Hit(e.Location)} ({ClientSize.Width}x{ClientSize.Height}, dpi {DeviceDpi})";
        if(shape=="expanded" && Hit(e.Location) is var action && action>=0) {
            void Execute(){switch(action) {
                case 0:openTimeline();break; case 1:openSettings();break; case 2:Fold();break;
                case 3:_=monitor.RefreshAsync();break; case 4:HideWidget();break;
            }LastPointerAction+="; completed action "+action;}
            // Open/activate companion windows after the nonactivating mouse-message
            // dispatch has unwound; native activation is not stable inside WM_LBUTTONDOWN.
            if(IsHandleCreated)BeginInvoke((Action)Execute);else Execute();
            return;
        }
        pressing=true; dragging=false; dragOrigin=Cursor.Position; dragLocation=Location; Capture=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(pressing) {
            var delta=new Point(Cursor.Position.X-dragOrigin.X,Cursor.Position.Y-dragOrigin.Y);
            if(Math.Abs(delta.X)>4*ScaleFactor || Math.Abs(delta.Y)>4*ScaleFactor) dragging=true;
            if(dragging) Location=new(dragLocation.X+delta.X,dragLocation.Y+delta.Y);
            return;
        }
        var slot=Hit(e.Location);
        // A tooltip can overlap these small targets. Remove it before the click arrives.
        tips.Active=slot<0;
        if(slot!=hover) {
            hover=slot; Cursor=slot>=0 || shape!="expanded" ? Cursors.Hand : Cursors.Default;
            var hint=slot switch { 0=>Localization.Text("menuTrend"),1=>Localization.Text("menuPreferences"),
                2=>Localization.Text("menuCollapse"),3=>Localization.Text("menuRefresh"),4=>Localization.Text("menuCollapse"),
                _=>shape!="expanded" ? Localization.Text("menuExpand") : monitor.FailureText ?? "QuotaDock" };
            tips.SetToolTip(this,hint); Invalidate();
        }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e); if(!pressing || e.Button!=MouseButtons.Left) return; pressing=false; Capture=false;
        if(dragging) {
            var area=Screen.FromRectangle(Bounds).WorkingArea;
            if(shape=="expanded") Bounds=DockGeometry.Snap(Bounds,area,(int)(10*ScaleFactor));
            else {
                var settled=DockGeometry.SettleCompact(shape,Bounds,area,ScaledSize("pill"),ScaledSize("rail"),(int)(10*ScaleFactor));
                shape=settled.Shape;Bounds=settled.Frame;Invalidate();
            }
            dragging=false; Persist(); return;
        }
        if(shape!="expanded") { SetShape("expanded"); return; }
        // The expanded body is a drag surface; a click without movement does not open a companion window.
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if(pressing && !Capture) CancelDrag();
    }
    void CancelDrag()
    {
        if(!pressing) return;
        pressing=false; dragging=false; Location=dragLocation; Capture=false;
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=-1; Invalidate(); }
    int Hit(Point p)
    {
        if(shape!="expanded" || ClientSize.Width<=0 || ClientSize.Height<=0)return -1;
        var x=p.X*280f/ClientSize.Width;var y=p.Y*168f/ClientSize.Height;
        if(Rtl)x=280-x;
        if(y>32 || y<5)return -1;
        for(int i=0;i<5;i++) if(x>=137+18*i && x<154+18*i) return i;
        return -1;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g=e.Graphics;
        var logical=DockGeometry.LogicalSize(shape);
        g.ScaleTransform(Width/(float)logical.Width,Height/(float)logical.Height); g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var theme=UiTheme.For(settings); var size=DockGeometry.LogicalSize(shape);
        using(var border=new Pen(theme.Border)) using(var outline=Round(new(.5f,.5f,size.Width-1,size.Height-1),shape=="pill" ? 13 : 12)) g.DrawPath(border,outline);
        var remaining=monitor.Report?.FeaturedWindow?.AvailablePercent;
        var status=monitor.Stage==QuotaStage.Stalled ? theme.Error : monitor.Stage!=QuotaStage.Live ? theme.Caution : remaining is null ? theme.Muted : remaining<=12 ? theme.Error : remaining<=30 ? theme.Caution : theme.Positive;
        var windows=monitor.Report?.MainGroup?.Windows.Take(2).ToArray() ?? [];
        if(shape=="expanded") PaintExpanded(g,theme,status,windows);
        else if(shape=="pill") PaintPill(g,theme,status,windows);
        else PaintRail(g,theme,status,windows);
    }
    void PaintExpanded(Graphics g,UiTheme t,Color status,QuotaWindow[] windows)
    {
        Dot(g,status,14,18,3);
        Write(g,"QuotaDock",25,8,109,22,12,FontStyle.Bold,t.Text);
        var glyphs=new[]{"⌁","⚙",Rtl?"↘":"↙","↻","×"};
        for(int i=0;i<5;i++) {
            if(hover==i) { using var b=new SolidBrush(Color.FromArgb(25,t.Text)); g.FillRectangle(b,Rtl?280-(137+18*i)-17:137+18*i,6,17,24); }
            Write(g,glyphs[i],137+18*i,6,18,24,13,FontStyle.Regular,t.Muted,StringAlignment.Center);
        }
        var tier=(monitor.Report?.TierTag ?? monitor.Account.PlanType ?? "CODEX").ToUpperInvariant();
        using(var b=new SolidBrush(Color.FromArgb(20,t.Text))) using(var p=Round(new(Rtl?9:231,9,40,18),9)) g.FillPath(b,p);
        Write(g,tier,232,9,38,18,tier.Length>6 ? 6 : 8,FontStyle.Bold,t.Muted,StringAlignment.Center);
        if(windows.Length==0) {
            var title=monitor.Stage switch { QuotaStage.Waking=>"wakingTitle",QuotaStage.AwaitingSignIn or QuotaStage.Authorizing=>"signInTitle",QuotaStage.Stalled=>"failedTitle",_=>"primingTitle" };
            var detail=monitor.Stage switch { QuotaStage.Waking=>"wakingDetail",QuotaStage.AwaitingSignIn or QuotaStage.Authorizing=>"signInDetail",QuotaStage.Stalled=>"failedDetail",_=>"primingDetail" };
            Write(g,Localization.Text(title),14,57,252,24,12,FontStyle.Bold,t.Text,StringAlignment.Center);
            var explanation=monitor.Stage==QuotaStage.Stalled && !string.IsNullOrWhiteSpace(monitor.FailureText)?monitor.FailureText:Localization.Text(detail);
            Write(g,explanation,14,82,252,33,9,FontStyle.Regular,t.Muted,StringAlignment.Center);
        } else for(int i=0;i<windows.Length;i++) {
            var w=windows[i]; float y=39+i*48; var c=Accent(w,t);
            Write(g,Localization.RowLabel(w.SpanMinutes),13,y,145,20,10,FontStyle.Bold,t.Text);
            Write(g,Percent(w),184,y-3,82,25,18,FontStyle.Bold,t.Text,StringAlignment.Far);
            Bar(g,13,y+25,137,3,w.AvailablePercent,c,t.Border);
            var reset=w.ResetsOn-DateTimeOffset.Now;
            Write(g,reset<=TimeSpan.Zero ? Localization.Text("resetImminent") : Localization.Format("resetCountdown",Localization.Countdown(reset)),153,y+23,113,18,8,FontStyle.Regular,t.Muted,StringAlignment.Far);
            Write(g,EstimateText(w),13,y+32,252,15,7.5f,FontStyle.Regular,t.Muted);
        }
        using(var pen=new Pen(t.Border)) g.DrawLine(pen,13,140,267,140);
        var footer=monitor.Stage==QuotaStage.Live ? Localization.Format("footerAutoRefresh",settings.CadenceSeconds) : Localization.Text("footerOffline");
        Write(g,footer,13,144,176,18,8,FontStyle.Regular,t.Muted);
        Write(g,monitor.RefreshedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "—",193,144,74,18,8,FontStyle.Regular,t.Muted,StringAlignment.Far);
        if(monitor.Stage==QuotaStage.Stalled && windows.Length>0) Write(g,"!",171,144,20,18,9,FontStyle.Bold,t.Error);
    }
    void PaintPill(Graphics g,UiTheme t,Color status,QuotaWindow[] windows)
    {
        Dot(g,status,11,13,3);
        if(windows.Length==0) { Write(g,"--",22,5,119,16,12,FontStyle.Bold,t.Muted,StringAlignment.Center); return; }
        using var labelFont=new Font("Segoe UI",8.5f,FontStyle.Regular,GraphicsUnit.Pixel);
        using var valueFont=new Font("Segoe UI",12.5f,FontStyle.Bold,GraphicsUnit.Pixel);
        var blocks=windows.Select(w=>new {
            Window=w, Label=Localization.ShortLabel(w.SpanMinutes), Value=Percent(w),
            LabelWidth=(float)Math.Ceiling(g.MeasureString(Localization.ShortLabel(w.SpanMinutes)+" ",labelFont,int.MaxValue,StringFormat.GenericTypographic).Width),
            ValueWidth=(float)Math.Ceiling(g.MeasureString(Percent(w),valueFont,int.MaxValue,StringFormat.GenericTypographic).Width)
        }).ToArray();
        var contentWidth=blocks.Sum(b=>b.LabelWidth+b.ValueWidth)+13*(blocks.Length-1);
        var fit=Math.Min(1,119/contentWidth);
        var x=22+Math.Max(0,119-contentWidth*fit)/2;
        using var labelInk=new SolidBrush(t.Muted);
        using var valueInk=new SolidBrush(t.Text);
        foreach(var block in blocks) {
            Write(g,block.Label,x,4,block.LabelWidth*fit,17,8.5f*fit,FontStyle.Regular,t.Muted);
            Write(g,block.Value,x+block.LabelWidth*fit,0,block.ValueWidth*fit+1,21,12.5f*fit,FontStyle.Bold,t.Text);
            Bar(g,x,20,(block.LabelWidth+block.ValueWidth)*fit,2,block.Window.AvailablePercent,Accent(block.Window,t),t.Border);
            x+=(block.LabelWidth+block.ValueWidth+13)*fit;
        }
    }
    void PaintRail(Graphics g,UiTheme t,Color status,QuotaWindow[] windows)
    {
        Dot(g,status,24,11,3);
        if(windows.Length==0) { Write(g,"--",0,26,48,18,13,FontStyle.Bold,t.Muted,StringAlignment.Center); return; }
        var offset=(124-24-46*windows.Length)/2f;
        for(int i=0;i<windows.Length;i++) {
            var w=windows[i]; var y=24+offset+i*46;
            Write(g,Localization.ShortLabel(w.SpanMinutes),0,y,48,10,8.5f,FontStyle.Regular,t.Muted,StringAlignment.Center);
            Write(g,Percent(w),0,y+10,48,17,12.5f,FontStyle.Bold,t.Text,StringAlignment.Center);
            Bar(g,12,y+30,24,2.5f,w.AvailablePercent,Accent(w,t),t.Border);
        }
    }
    static string Percent(QuotaWindow window) => $"{Math.Round(window.AvailablePercent,MidpointRounding.AwayFromZero):0}%";
    string EstimateText(QuotaWindow window)
    {
        if(window.AvailablePercent<=0.4) return Localization.Text("estimateExhausted");
        var forecasts=estimates();
        if(!forecasts.TryGetValue(window.SpanMinutes,out var estimate)) return Localization.Text("estimateCollecting");
        var own=estimate.Forecast?.ZeroDate;
        QuotaWindow? bindingWindow=null; DateTimeOffset? bindingDate=null;
        foreach(var other in monitor.Report?.MainGroup?.Windows ?? []) {
            if(other.SpanMinutes<=window.SpanMinutes || !forecasts.TryGetValue(other.SpanMinutes,out var otherEstimate) || otherEstimate.Forecast is not { } forecast) continue;
            var date=forecast.ZeroDate;
            if(date>=other.ResetsOn || date>=window.ResetsOn || (own is { } ownDate && date>=ownDate) || (bindingDate is { } current && current<=date)) continue;
            bindingWindow=other; bindingDate=date;
        }
        return bindingWindow is not null && bindingDate is { } when
            ? Localization.Format("estimateSharedExhaust",Localization.Countdown(when-DateTimeOffset.Now),Localization.RowLabel(bindingWindow.SpanMinutes))
            : Localization.EstimateCaption(estimate,window.ResetsOn);
    }
    public static Color Accent(QuotaWindow w,UiTheme t) => w.AvailablePercent<=12 ? t.Error : w.AvailablePercent<=30 ? t.Caution : w.IsWeekly ? t.Positive : t.Brand;
    void Dot(Graphics g,Color c,float x,float y,float r)
    { if(Rtl)x=LogicalWidth-x;using var halo=new SolidBrush(Color.FromArgb(35,c)); using var dot=new SolidBrush(c); g.FillEllipse(halo,x-r*2,y-r*2,r*4,r*4); g.FillEllipse(dot,x-r,y-r,r*2,r*2); }
    void Bar(Graphics g,float x,float y,float w,float h,double percent,Color c,Color bg)
    { if(Rtl)x=LogicalWidth-x-w;using var groove=new Pen(bg,h) { StartCap=LineCap.Round,EndCap=LineCap.Round }; using var fill=new Pen(c,h) { StartCap=LineCap.Round,EndCap=LineCap.Round }; g.DrawLine(groove,x,y,x+w,y); if(percent>0) {if(Rtl)g.DrawLine(fill,x+w,y,x+w-w*(float)(percent/100),y);else g.DrawLine(fill,x,y,x+w*(float)(percent/100),y);} }
    void Write(Graphics g,string text,float x,float y,float width,float height,float size,FontStyle style,Color color,StringAlignment align=StringAlignment.Near)
    {
        if(Rtl){x=LogicalWidth-x-width;align=align==StringAlignment.Near?StringAlignment.Far:align==StringAlignment.Far?StringAlignment.Near:align;}
        using var font=new Font("Segoe UI",size,style,GraphicsUnit.Pixel); using var ink=new SolidBrush(color);
        using var format=(StringFormat)StringFormat.GenericTypographic.Clone();
        if(Rtl && text.Any(ch=>ch>='\u0600' && ch<='\u06ff')){
            format.FormatFlags|=StringFormatFlags.DirectionRightToLeft;
            align=align==StringAlignment.Near?StringAlignment.Far:align==StringAlignment.Far?StringAlignment.Near:align;
        }
        format.Alignment=align;format.LineAlignment=StringAlignment.Center;format.Trimming=StringTrimming.EllipsisCharacter;format.FormatFlags|=StringFormatFlags.NoWrap;
        g.DrawString(text,font,ink,new RectangleF(x,y,width,height),format);
    }
    static GraphicsPath Round(RectangleF r,float radius)
    { var p=new GraphicsPath(); var d=radius*2; p.AddArc(r.X,r.Y,d,d,180,90); p.AddArc(r.Right-d,r.Y,d,d,270,90); p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); p.AddArc(r.X,r.Bottom-d,d,d,90,90); p.CloseFigure(); return p; }
    protected override void OnFormClosing(FormClosingEventArgs e)
    { if(e.CloseReason==CloseReason.UserClosing) {e.Cancel=true;HideWidget();} base.OnFormClosing(e); }
    protected override void Dispose(bool disposing) { if(disposing) {motion.Dispose();timer.Dispose();tips.Dispose();} base.Dispose(disposing); }
}
