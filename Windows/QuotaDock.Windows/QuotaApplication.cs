using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using QuotaDock.Core;
using QuotaDock.Windows.Services;
using QuotaDock.Windows.UI;

namespace QuotaDock.Windows;

sealed class QuotaApplication : ApplicationContext
{
    readonly AppSettings settings;
    readonly QuotaMonitor monitor=new();
    UsageLedger ledger;
    RateMemory memory;
    ForecastCoordinator forecasts;
    readonly AlertRulebook alerts=new();
    readonly DockForm widget;
    readonly NotifyIcon tray=new();
    readonly NativeHost native=new();
    readonly VirtualDesktopFollower desktops=new();
    readonly System.Windows.Forms.Timer desktopTimer=new() {Interval=250};
    readonly System.Windows.Forms.Timer captureTimer=new() {Interval=500};
    readonly System.Windows.Forms.Timer statusTimer=new() {Interval=1000};
    readonly EventWaitHandle wake;
    readonly RegisteredWaitHandle wait;
    readonly string? smokeDirectory;
    DateTimeOffset yieldUntil;
    SettingsForm? preferences;
    TimelineForm? timeline;
    Icon? trayIcon;
    string? accountKey;
    bool disposed;
    int successfulSamples;
    public QuotaApplication(EventWaitHandle wake,string? smokeDirectory=null,bool taskbarMode=false,bool followDesktops=false,string? language=null)
    {
        this.wake=wake; this.smokeDirectory=smokeDirectory;
        settings=AppSettings.Load(); if(taskbarMode)settings.ShowInTaskbar=true; if(followDesktops)settings.WidgetOnEveryDesktop=true; Localization.Apply(settings.Language);
        if(language!=null && Localization.Languages.Any(l=>l.Id==language)){settings.Language=language;Localization.Apply(language);}
        ledger=new(Path.Combine(AppSettings.DataDirectory,"Accounts","unlinked","Ledger"));
        memory=new(Path.Combine(AppSettings.DataDirectory,"Accounts","unlinked","rates.json")); forecasts=new(ledger,memory);
        widget=new(settings,monitor,()=>forecasts.Estimates,OpenSettings,OpenTimeline,()=>_=LoginAsync());
        _=widget.Handle;
        widget.MenuFactory=CreateMenu;
        native.ToggleRequested+=(_,_)=>widget.Toggle();
        monitor.Changed+=(_,_)=>OnUi(UpdateState);
        monitor.SnapshotReceived+=(_,snapshot)=>OnUi(()=>Consume(snapshot));
        ledger.Changed+=LedgerChanged;
        settings.Changed+=(_,_)=>ApplySettings();
        wait=ThreadPool.RegisterWaitForSingleObject(wake,(_,_)=>OnUi(widget.ShowWidget),null,-1,false);
        tray.MouseClick+=(_,e)=> { if(e.Button==MouseButtons.Left)widget.Toggle(); };
        tray.ContextMenuStrip=CreateMenu(); tray.ContextMenuStrip.Opening+=(_,_)=>RebuildMenu(tray.ContextMenuStrip);
        ApplySettings(); UpdateState(); tray.Visible=true;
        captureTimer.Tick+=(_,_)=> {
            var yielding=DateTimeOffset.Now<yieldUntil || NativeHost.IsCaptureForeground();
            if(widget.CaptureYield==yielding)return;
            widget.CaptureYield=yielding; widget.RefreshAppearance();
            if(preferences is {IsDisposed:false}) preferences.TopMost=settings.CompanionOnTop && !settings.ScreenshotPickable && !yielding;
            if(timeline is {IsDisposed:false}) timeline.TopMost=settings.CompanionOnTop && !settings.ScreenshotPickable && !yielding;
        };
        captureTimer.Start();
        desktopTimer.Tick+=(_,_)=> { if(settings.WidgetOnEveryDesktop && settings.ShowWidget && !widget.CaptureYield)desktops.Follow(widget.Handle); };
        desktopTimer.Start();
        SystemEvents.DisplaySettingsChanged+=DisplayChanged;
        SystemEvents.PowerModeChanged+=PowerChanged;
        if(settings.ShowWidget)widget.Show();
        if(smokeDirectory!=null) {
            Directory.CreateDirectory(smokeDirectory);
            statusTimer.Tick+=(_,_)=>WriteStatus(); statusTimer.Start();
        }
        _=monitor.StartAsync();
    }
    void OnUi(Action action)
    {
        if(disposed || widget.IsDisposed)return;
        try { if(widget.InvokeRequired)widget.BeginInvoke(action); else action(); }
        catch(InvalidOperationException) { }
    }
    void LedgerChanged(object? sender,EventArgs e)=>OnUi(()=>{forecasts.Refresh(monitor.Report);widget.Invalidate();});
    void Consume(QuotaSnapshot snapshot)
    {
        if(snapshot.Account.HistoryIdentity!=monitor.Account.HistoryIdentity)return;
        var report=snapshot.Report;
        successfulSamples++;
        if(accountKey!=snapshot.Account.HistoryIdentity) {
            accountKey=snapshot.Account.HistoryIdentity;
            var identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountKey))).ToLowerInvariant();
            var accountDirectory=Path.Combine(AppSettings.DataDirectory,"Accounts",identity);
            timeline?.Dispose();timeline=null;
            ledger.Changed-=LedgerChanged;ledger.Dispose();
            ledger=new(Path.Combine(accountDirectory,"Ledger"));
            memory=new(Path.Combine(accountDirectory,"rates.json"));forecasts=new(ledger,memory);
            ledger.Changed+=LedgerChanged;alerts.Rearm();
        }
        ledger.Capture(report); forecasts.Refresh(report);
        if(!settings.AlertsEnabled)alerts.Rearm();
        else foreach(var item in alerts.Evaluate(report,settings.WarnBelowPercent,settings.AnnounceResets)) {
            var title=Localization.Format(item.Kind==AlertEventKind.RunningLow ? "notifyLowTitle":"notifyResetTitle",item.Caption);
            var body=item.Kind==AlertEventKind.RunningLow ? Localization.Format("notifyLowBody",item.LeftPercent,item.ResetsOn?.ToLocalTime().ToString("t")??"") : Localization.Format("notifyResetBody",item.LeftPercent);
            tray.ShowBalloonTip(6000,title,body,item.Kind==AlertEventKind.RunningLow ? ToolTipIcon.Warning:ToolTipIcon.Info);
        }
        UpdateState();
    }
    void ApplySettings()
    {
        Localization.Apply(settings.Language);
        monitor.CadenceSeconds=settings.CadenceSeconds;
        native.ConfigureHotKey(settings.HotKeyEnabled);
        widget.RefreshAppearance(); widget.Invalidate();
        if(settings.ShowWidget && !widget.Visible)widget.Show();
        if(!settings.ShowWidget && widget.Visible)widget.Hide();
        UpdateState();
    }
    string Summary()
    {
        var parts=monitor.Report?.MainGroup?.Windows.Select(w=>$"{Localization.RowLabel(w.SpanMinutes)} {w.AvailablePercent:0}%").ToArray();
        return parts is {Length:>0} ? string.Join(" · ",parts) : Localization.Text(monitor.Stage==QuotaStage.AwaitingSignIn ? "statusNoAccount" : monitor.Stage==QuotaStage.Stalled ? "statusReadFailed" : "statusReading");
    }
    void UpdateState()
    {
        if(disposed)return;
        var icon=NativeHost.CreateIcon(monitor.Stage==QuotaStage.Live?monitor.FeaturedRemaining:null,settings.BadgeStyle);
        tray.Icon=icon; var old=trayIcon;trayIcon=icon;old?.Dispose();
        var title="QuotaDock · "+Summary(); tray.Text=title.Length>127 ? title[..127]:title;
        widget.Invalidate(); if(timeline is {IsDisposed:false}) timeline.Invalidate(true);
    }
    ContextMenuStrip CreateMenu() { var menu=new ContextMenuStrip();RebuildMenu(menu);return menu; }
    void RebuildMenu(ContextMenuStrip menu)
    {
        foreach(ToolStripItem old in menu.Items.Cast<ToolStripItem>().ToArray())old.Dispose(); menu.Items.Clear();
        var theme=UiTheme.For(settings);menu.BackColor=theme.Surface;menu.ForeColor=theme.Text;
        menu.RightToLeft=Localization.IsRightToLeft?RightToLeft.Yes:RightToLeft.No;
        menu.Items.Add(Summary()).Enabled=false;
        if(monitor.Stage==QuotaStage.Stalled) {
            var detail=menu.Items.Add(monitor.FailureText??Localization.Text("statusReadFailed")); detail.Enabled=false;
        }
        menu.Items.Add(new ToolStripSeparator());
        Add(menu,settings.ShowWidget?"menuCollapse":"menuExpand",widget.Toggle,settings.ShowWidget);
        var modes=new ToolStripMenuItem(Localization.Text("widgetToggle"));
        foreach(var choice in new[]{("expanded","modeExpanded"),("pill","modePill"),("rail","modeRail")}) {
            var item=new ToolStripMenuItem(Localization.Extra(choice.Item2)) {Checked=widget.Shape==choice.Item1};
            item.Click+=(_,_)=>{widget.SetShape(choice.Item1);widget.ShowWidget();}; modes.DropDownItems.Add(item);
        }
        menu.Items.Add(modes);
        Add(menu,"menuRefresh",()=>_=monitor.RefreshAsync());
        Add(menu,"menuTrend",OpenTimeline);
        Add(menu,"menuUsagePage",()=>Open("https://chatgpt.com/codex/settings/usage"));
        menu.Items.Add(new ToolStripSeparator());
        Add(menu,monitor.Account.IsSignedIn?"menuReSignIn":"menuSignIn",()=>_=LoginAsync());
        Add(menu,"menuYieldForCapture",()=>yieldUntil=DateTimeOffset.Now.AddSeconds(12));
        Add(menu,"menuPreferences",OpenSettings);
        var desktopItem=new ToolStripMenuItem(Localization.Extra("followDesktop")) {Checked=settings.WidgetOnEveryDesktop};
        desktopItem.Click+=(_,_)=>{settings.WidgetOnEveryDesktop=!settings.WidgetOnEveryDesktop;settings.Save();};menu.Items.Add(desktopItem);
        if(settings.WidgetOnEveryDesktop && desktops.LastError!=null)menu.Items.Add(desktops.LastError).Enabled=false;
        menu.Items.Add(new ToolStripSeparator());
        Add(menu,"menuQuit",ExitThread);
    }
    static void Add(ContextMenuStrip menu,string key,Action click,bool check=false)
    { var item=new ToolStripMenuItem(Localization.Text(key)){Checked=check};item.Click+=(_,_)=>click();menu.Items.Add(item); }
    async Task LoginAsync()
    {
        alerts.Rearm(); forecasts.Rearm();
        var uri=await monitor.BeginLoginAsync(); if(uri!=null)Open(uri.ToString());
    }
    void OpenSettings()
    {
        if(preferences==null || preferences.IsDisposed)
            preferences=new(settings,widget.ResetPosition,()=>_=LoginAsync(),()=>_=monitor.RefreshAsync(),()=>Open(AppSettings.DataDirectory));
        preferences.Show();preferences.BringToFront();preferences.Activate();
    }
    void OpenTimeline()
    {
        if(timeline==null || timeline.IsDisposed)timeline=new(settings,ledger,()=>monitor.Report,()=>forecasts.Estimates);
        timeline.Show();timeline.BringToFront();timeline.Activate();
    }
    static void Open(string target)
    { try { Process.Start(new ProcessStartInfo(target){UseShellExecute=true}); } catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException) { MessageBox.Show(e.Message,"QuotaDock"); } }
    void DisplayChanged(object? sender,EventArgs e)=>OnUi(widget.KeepOnScreen);
    void PowerChanged(object sender,PowerModeChangedEventArgs e) { if(e.Mode==PowerModes.Resume)_=monitor.RefreshAsync(); }
    void WriteStatus()
    {
        if(smokeDirectory==null)return;
        var status=new { timestamp=DateTimeOffset.Now,stage=monitor.Stage.ToString(),successfulSamples,
            plan=monitor.PlanTag,report=monitor.Report?.Groups.Select(g=>new {g.Id,windows=g.Windows.Select(w=>new {w.SpanMinutes,w.AvailablePercent,w.ResetsOn})}),
            monitor.RefreshedAt,monitor.FailureText,monitor.LastFailureText,monitor.LastFailureAt,monitor.NextRetryAt,monitor.HelperProcessId,window=new {widget.Shape,widget.Visible,widget.Bounds,widget.TopMost,widget.ClientSize,widget.DeviceDpi,widget.LeftPresses,widget.LastPointerAction},
            native.HotKeyRegistered,preferences=new {visible=preferences?.Visible??false,disposed=preferences?.IsDisposed??false},desktop=new {enabled=settings.WidgetOnEveryDesktop,desktops.OnCurrentDesktop,desktops.MoveCount,desktops.MoveAttempts,desktops.TargetDesktop,desktops.LastError},historySamples=ledger.Tracks().Sum(t=>t.Samples.Count),ledger.LastError };
        try {File.WriteAllText(Path.Combine(smokeDirectory,"running-status.json"),JsonSerializer.Serialize(status,new JsonSerializerOptions {WriteIndented=true}));}catch(IOException){}
    }
    protected override void ExitThreadCore()
    {
        if(disposed)return;disposed=true;
        WriteStatus();wait.Unregister(null);captureTimer.Dispose();statusTimer.Dispose();
        SystemEvents.DisplaySettingsChanged-=DisplayChanged;SystemEvents.PowerModeChanged-=PowerChanged;
        desktopTimer.Dispose();desktops.Dispose();monitor.Dispose();ledger.Dispose();native.Dispose();
        tray.Visible=false;tray.Dispose();trayIcon?.Dispose();
        preferences?.Dispose();timeline?.Dispose();widget.Dispose();
        base.ExitThreadCore();
    }
}
