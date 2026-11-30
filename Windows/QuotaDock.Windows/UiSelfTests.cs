using System.Text.Json;
using QuotaDock.Core;
using QuotaDock.Windows.Services;
using QuotaDock.Windows.UI;

namespace QuotaDock.Windows;

static class UiSelfTests
{
    public static int Run(string? output)
    {
        var results=new List<object>(); int failures=0;
        void Check(string name,Action test) {try {test();results.Add(new{name,passed=true});}catch(Exception ex){failures++;results.Add(new{name,passed=false,error=ex.Message});}}
        void Assert(bool condition,string message) {if(!condition)throw new Exception(message);}
        var area=new Rectangle(-1920,0,1920,1040);
        Check("desktop empty target, round trip and retry",()=>{
            using var fake=new FakeDesktop();using var follower=new VirtualDesktopFollower(fake);
            var old=fake.Window;fake.Current=Guid.NewGuid();
            follower.Follow((IntPtr)1);Assert(follower.MoveCount==1 && follower.OnCurrentDesktop==true,"empty desktop target is sufficient without other windows");
            fake.Current=old;follower.Follow((IntPtr)1);Assert(follower.MoveCount==2,"return to original desktop");
            fake.Fail=true;follower.Follow((IntPtr)1);Assert(follower.LastError!=null && follower.OnCurrentDesktop==null,"failed API is not reported as success");
            fake.Fail=false;follower.Follow((IntPtr)1);Assert(follower.LastError==null,"recover without restarting app");
            fake.Current=Guid.Empty;follower.Follow((IntPtr)1);Assert(follower.MoveCount==2 && follower.LastError!=null,"never move to an empty identifier");
            using var delayed=new FakeDesktop{Delay=true};using var pending=new VirtualDesktopFollower(delayed);
            delayed.Current=Guid.NewGuid();pending.Follow((IntPtr)1);Assert(pending.MoveCount==0,"do not count an unverified asynchronous move");
            delayed.Window=delayed.Pending!.Value;pending.Follow((IntPtr)1);Assert(pending.MoveCount==1 && pending.LastError==null,"verify delayed move on the following poll");
        });
        Check("shell desktop IDs reject stale and malformed values",()=>{
            var id=Guid.NewGuid();var other=Guid.NewGuid();var list=id.ToByteArray().Concat(other.ToByteArray()).ToArray();
            Assert(WindowsDesktopBackend.ValidateShellDesktop(id.ToByteArray(),list)==id,"valid listed ID");
            Assert(WindowsDesktopBackend.ValidateShellDesktop(Guid.NewGuid().ToByteArray(),list)==Guid.Empty,"unlisted stale ID");
            Assert(WindowsDesktopBackend.ValidateShellDesktop(new byte[15],list)==Guid.Empty,"truncated ID");
            Assert(WindowsDesktopBackend.ValidateShellDesktop(id.ToByteArray(),new byte[17])==Guid.Empty,"truncated desktop list");
        });
        Check("animation exact duration, interruption and reduced motion",()=>{
            var a=new Rectangle(100,200,280,168);var b=new Rectangle(332,200,48,124);
            Assert(FrameMotion.DurationSeconds==.18,"source duration");
            Assert(FrameMotion.Interpolate(a,b,0)==a && FrameMotion.Interpolate(a,b,1)==b,"exact endpoints");
            Rectangle current=a;int completions=0;using var motion=new FrameMotion(r=>current=r);
            motion.Start(a,b,false,()=>completions++);Assert(current==b && completions==1 && !motion.Active,"reduced motion immediate completion");
            motion.Start(a,b,true,()=>completions++);
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(motion.Active && clock.ElapsedMilliseconds<1500){Application.DoEvents();Thread.Sleep(5);}
            Assert(current==b && !motion.Active && completions==2,"timer finishes at exact target");
            motion.Start(b,a,true,()=>completions++);motion.Finish();Assert(current==a && completions==3,"interrupt commits once and cleans timer");
        });
        Check("source dimensions",()=>{Assert(DockGeometry.LogicalSize("expanded")==new Size(280,168),"HUD size");Assert(DockGeometry.LogicalSize("pill")==new Size(152,26),"pill size");Assert(DockGeometry.LogicalSize("rail")==new Size(48,124),"rail size");});
        Check("multi-monitor negative coordinates",()=>Assert(DockGeometry.Clamp(new(-2100,1100,280,168),area)==new Rectangle(-1920,872,280,168),"clamp"));
        Check("10 pixel expanded snap threshold",()=>{Assert(DockGeometry.Snap(new(-1912,20,280,168),area,10).X==-1920,"left snap");Assert(DockGeometry.Snap(new(-1909,20,280,168),area,10).X==-1909,"non snap");});
        Check("right rail anchor",()=>Assert(DockGeometry.Compact(new(-280,400,280,168),area,DockEdge.Right,new(48,124),10)==new Rectangle(-48,400,48,124),"right rail"));
        Check("top pill right aligned",()=>Assert(DockGeometry.Compact(new(-280,0,280,168),area,DockEdge.Top,new(152,26),10)==new Rectangle(-152,0,152,26),"right anchor"));
        Check("unfold follows moved compact",()=>Assert(DockGeometry.Expand(new(-1350,0,152,26),area,new(280,168))==new Rectangle(-1350,0,280,168),"unfold origin"));
        Check("bottom rail expansion",()=>Assert(DockGeometry.Expand(new(-48,916,48,124),area,new(280,168))==new Rectangle(-280,872,280,168),"bottom anchor"));
        var settings=new AppSettings{Persistent=false,ThemeMode="dark"};
        Check("compact switches direction on each screen edge",()=>{
            var a=new Rectangle(0,0,1920,1040);
            foreach(var x in new[]{0,1872}) {
                var r=DockGeometry.SettleCompact("pill",new(x,400,152,26),a,new(152,26),new(48,124),10);
                Assert(r.Shape=="rail" && (r.Frame.Left==0 || r.Frame.Right==1920),"rail at side");
            }
            foreach(var y in new[]{0,1014}) {
                var r=DockGeometry.SettleCompact("rail",new(700,y,48,124),a,new(152,26),new(48,124),10);
                Assert(r.Shape=="pill" && (r.Frame.Top==0 || r.Frame.Bottom==1040),"pill at top/bottom");
            }
        });
        Check("compact nearest axis and inclusive threshold",()=>{
            var a=new Rectangle(0,0,1920,1040);
            var r=DockGeometry.SettleCompact("pill",new(6,6,152,26),a,new(152,26),new(48,124),10);
            Assert(r.Frame.X==6 && r.Frame.Y==0,"only nearest axis snaps");
            r=DockGeometry.SettleCompact("rail",new(10,400,48,124),a,new(152,26),new(48,124),10);
            Assert(r.Frame.Left==0,"inclusive ten");
            r=DockGeometry.SettleCompact("rail",new(11,400,48,124),a,new(152,26),new(48,124),10);
            Assert(r.Frame.Left==11,"outside threshold stays put");
        });
        Check("compact geometry across DPI and negative monitors",()=>{
            foreach(var scale in new[]{1d,1.25,1.5,2}) {
                Size S(string name){var s=DockGeometry.LogicalSize(name);return new((int)(s.Width*scale),(int)(s.Height*scale));}
                var a=new Rectangle(-2560,0,2560,1440);
                var full=new Rectangle(-S("expanded").Width,1440-S("expanded").Height,S("expanded").Width,S("expanded").Height);
                var rail=DockGeometry.Compact(full,a,DockEdge.Right,S("rail"),(int)(10*scale));
                Assert(rail.Right==0 && rail.Bottom==1440,"bottom-right anchored compact");
                Assert(DockGeometry.Expand(rail,a,S("expanded"),(float)(2*scale))==full,"round trip");
            }
        });
        using var monitor=new QuotaMonitor();
        using var dock=new DockForm(settings,monitor,()=>new Dictionary<int,QuotaUsageEstimate>(),()=>{},()=>{},()=>{});
        Check("widget shape transitions",()=> {
            _=dock.Handle;dock.SetShape("rail");Assert(dock.Shape=="rail","rail");dock.SetShape("pill");Assert(dock.Shape=="pill","pill");dock.SetShape("expanded");Assert(dock.Shape=="expanded","expanded");
        });
        Check("first left click matches painted buttons at every client scale",()=>{
            int preferences=0,timelines=0;
            var inputSettings=new AppSettings{Persistent=false};
            using var input=new DockForm(inputSettings,monitor,()=>new Dictionary<int,QuotaUsageEstimate>(),()=>preferences++,()=>timelines++,()=>{});
            _=input.Handle;
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var hit=typeof(DockForm).GetMethod("Hit",flags)!;var down=typeof(DockForm).GetMethod("OnMouseDown",flags)!;
            foreach(var language in new[]{"simplified","arabic"})foreach(var size in new[]{new Size(280,168),new Size(420,252),new Size(560,336),new Size(350,210)}){
                Localization.Apply(language);input.SetShape("expanded");input.ClientSize=size;
                Point P(int button){var x=145+18*button;if(language=="arabic")x=280-x;return new((int)(x*size.Width/280f),(int)(18*size.Height/168f));}
                for(int i=0;i<5;i++)Assert((int)hit.Invoke(input,[P(i)])! ==i,"painted target at "+size+" "+language);
                var before=preferences;var p=P(1);down.Invoke(input,[new MouseEventArgs(MouseButtons.Left,1,p.X,p.Y,0)]);Application.DoEvents();
                Assert(preferences==before+1,"settings opens on the first left-down event");
                before=timelines;p=P(0);down.Invoke(input,[new MouseEventArgs(MouseButtons.Left,1,p.X,p.Y,0)]);Application.DoEvents();Assert(timelines==before+1,"trend opens once");
                p=P(2);down.Invoke(input,[new MouseEventArgs(MouseButtons.Left,1,p.X,p.Y,0)]);Application.DoEvents();Assert(input.Shape!="expanded","fold responds to first left click");
            }
            Localization.Apply("simplified");
        });
        Check("native left-down and double-click messages dispatch exactly once",()=>{
            int opened=0;var state=new AppSettings{Persistent=false};
            using var window=new DockForm(state,monitor,()=>new Dictionary<int,QuotaUsageEstimate>(),()=>opened++,()=>{},()=>{});
            _=window.Handle;window.SetShape("expanded");window.ClientSize=new(420,252);
            var procedure=typeof(DockForm).GetMethod("WndProc",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            foreach(var code in new[]{0x0201,0x0203}){
                var before=opened;var x=(int)(163*420f/280);var y=27;
                var message=Message.Create(window.Handle,code,(IntPtr)1,(IntPtr)((y<<16)|x));
                object[] args=[message];procedure.Invoke(window,args);Application.DoEvents();Assert(opened==before+1,"native button message is not swallowed or dispatched twice");
            }
        });
        Check("topmost and screenshot behavior",()=>{settings.ScreenshotPickable=true;dock.RefreshAppearance();Assert(!dock.TopMost,"pickable");settings.ScreenshotPickable=false;dock.RefreshAppearance();Assert(dock.TopMost,"topmost");dock.CaptureYield=true;dock.RefreshAppearance();Assert(!dock.TopMost,"yield");dock.CaptureYield=false;});
        Check("nine languages render controls",()=>{
            void Prepare(Control control) {
                _=control.Handle;
                foreach(Control child in control.Controls)Prepare(child);
                control.PerformLayout();
            }
            void Composite(Control control,Graphics graphics,Point origin) {
                if(control.Width<1 || control.Height<1)return;
                using var layer=new Bitmap(control.Width,control.Height);
                control.DrawToBitmap(layer,new(Point.Empty,layer.Size));
                graphics.DrawImageUnscaled(layer,origin);
                var state=graphics.Save();
                graphics.SetClip(new Rectangle(origin,control.ClientSize),System.Drawing.Drawing2D.CombineMode.Intersect);
                foreach(Control child in control.Controls)
                    Composite(child,graphics,new Point(origin.X+child.Left,origin.Y+child.Top));
                graphics.Restore(state);
            }
            foreach(var language in Localization.Languages) {
                Localization.Apply(language.Id);settings.Language=language.Id;
                Assert(!Localization.Text("menuPreferences").Contains("menuPreferences"),"translation");
                using var prefs=new SettingsForm(settings,()=>{},()=>{},()=>{},()=>{});
                Prepare(prefs);Prepare(prefs);
                Assert(prefs.Controls.Count>0 && !prefs.Visible,"settings controls construct without showing a window");
                if(language.Id=="simplified") {
                    var captureDirectory=Path.GetDirectoryName(Path.GetFullPath(output??Path.Combine(AppSettings.DataDirectory,"ui-self-test.json")))!;
                    Directory.CreateDirectory(captureDirectory);
                    foreach(var theme in new[]{"dark","light"}) {
                        settings.ThemeMode=theme;settings.Save();
                        prefs.Text="QuotaDock 设置 · 离屏渲染测试";
                        using var sample=new Bitmap(prefs.ClientSize.Width,prefs.ClientSize.Height);
                        using(var graphics=Graphics.FromImage(sample)) {
                            graphics.Clear(prefs.BackColor);
                            foreach(Control child in prefs.Controls)Composite(child,graphics,child.Location);
                        }
                        var colors=new HashSet<int>();
                        for(var y=10;y<sample.Height-10;y+=7)
                            for(var x=10;x<sample.Width-10;x+=7) colors.Add(sample.GetPixel(x,y).ToArgb());
                        Assert(colors.Count>8,"settings child controls must render content, not an empty bitmap");
                        var file=Path.Combine(captureDirectory,$"synthetic-settings-{theme}.png");
                        sample.Save(file,System.Drawing.Imaging.ImageFormat.Png);
                        using var saved=Image.FromFile(file);
                        Assert(saved.Size==sample.Size,"settings PNG dimensions");
                    }
                    settings.ThemeMode="dark";settings.Save();
                }
            }
            Localization.Apply("simplified");settings.Language="simplified";
        });
        Check("all widget modes paint",()=>{
            foreach(var shape in new[]{"expanded","pill","rail"}) {
                dock.SetShape(shape);using var bmp=new Bitmap(dock.Width,dock.Height);dock.DrawToBitmap(bmp,new(Point.Empty,bmp.Size));
            }
        });
        Check("Arabic HUD mirror geometry, hit targets and all modes",()=>{
            var dir=Path.GetDirectoryName(Path.GetFullPath(output??Path.Combine(AppSettings.DataDirectory,"ui-self-test.json")))!;Directory.CreateDirectory(dir);
            Localization.Apply("arabic");settings.Language="arabic";
            var now=DateTimeOffset.Now;
            var report=new QuotaReport([new QuotaGroup("codex",null,"PROLITE",new(35,300,now.AddHours(2)),new(62,10080,now.AddDays(3)),null)],now);
            typeof(QuotaMonitor).GetProperty("Report")!.SetValue(monitor,report);
            foreach(var shape in new[]{"expanded","pill","rail"}){
                dock.SetShape(shape);
                using var bitmap=new Bitmap(dock.Width,dock.Height);
                using(var graphics=Graphics.FromImage(bitmap)){
                    graphics.Clear(UiTheme.For(settings).Surface);
                    typeof(DockForm).GetMethod("OnPaint",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(dock,[new PaintEventArgs(graphics,dock.ClientRectangle)]);
                }
                var colors=new HashSet<int>();for(int x=0;x<bitmap.Width;x+=2)for(int y=0;y<bitmap.Height;y+=2)colors.Add(bitmap.GetPixel(x,y).ToArgb());
                Assert(colors.Count>10,"actual widget painter contains text and bars");
                bitmap.Save(Path.Combine(dir,$"synthetic-arabic-{shape}.png"));
                if(shape=="expanded"){
                    var hit=typeof(DockForm).GetMethod("Hit",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                    var scale=dock.DeviceDpi/96f;
                    for(int i=0;i<5;i++)Assert((int)hit.Invoke(dock,[new Point((int)((280-(145+18*i))*scale),(int)(18*scale))])! ==i,"mirrored button hit "+i);
                }
            }
            typeof(QuotaMonitor).GetProperty("Report")!.SetValue(monitor,null);
            Localization.Apply("simplified");settings.Language="simplified";
        });
        Check("synthetic timeline dark and light offscreen render",()=>{
            // These fixtures are invented for rendering regression tests. Never read or write
            // AppSettings.DataDirectory/Ledger or an account's real quota history here.
            var fixtureDirectory=Path.Combine(Path.GetTempPath(),"QuotaDock-synthetic-ui-"+Guid.NewGuid().ToString("N"));
            var captureDirectory=Path.GetDirectoryName(Path.GetFullPath(output??Path.Combine(AppSettings.DataDirectory,"ui-self-test.json")))!;
            Directory.CreateDirectory(captureDirectory);
            try {
                using var fixtureLedger=new UsageLedger(fixtureDirectory);
                var moment=DateTimeOffset.Now;
                int[] minutesAgo=[110,100,90,80,70,65,60,55,50,25,20,15,10,5,0];
                double[] shortRemaining=[70,60,50,40,10,100,98,96,94,90,80,70,60,50,40];
                double[] weeklyRemaining=[80,78,76,74,72,71,70,69,68,60,59,58,57,56,55];
                QuotaReport? fixtureReport=null;
                for(var i=0;i<minutesAgo.Length;i++) {
                    var at=moment.AddMinutes(-minutesAgo[i]);
                    fixtureReport=new QuotaReport([new QuotaGroup("codex","SYNTHETIC TEST DATA","synthetic",
                        new QuotaWindow(100-shortRemaining[i],300,moment.AddMinutes(45)),
                        new QuotaWindow(100-weeklyRemaining[i],10080,moment.AddMinutes(90)),null)],at);
                    fixtureLedger.Capture(fixtureReport,at);
                }
                fixtureLedger.FlushAsync().GetAwaiter().GetResult();
                var tracks=fixtureLedger.Tracks();
                var fixtureEstimates=tracks.ToDictionary(t=>t.SpanMinutes,t=>QuotaForecast.Estimate(t.Samples,moment));
                Assert(tracks.Count==2 && ResetMoments.Merged(tracks).Count>0,"fixture includes both windows and an observed reset");
                Assert(fixtureEstimates.Values.All(e=>e.Forecast is not null),"fixture includes declining forecast lines");
                foreach(var language in new[]{"simplified","arabic"}) foreach(var theme in new[]{"dark","light"}) {
                    Localization.Apply(language);
                    var fixtureSettings=new AppSettings{Persistent=false,ThemeMode=theme,Language=language};
                    using var timeline=new TimelineForm(fixtureSettings,fixtureLedger,()=>fixtureReport,()=>fixtureEstimates);
                    timeline.Text="合成测试数据 · 非真实额度 | QuotaDock";
                    void Prepare(Control control) {
                        _=control.Handle;
                        foreach(Control child in control.Controls)Prepare(child);
                        control.PerformLayout();
                    }
                    Prepare(timeline);Prepare(timeline);
                    var chart=timeline.Controls.Cast<Control>().Single(c=>c.GetType().Name=="TimelineChart");
                    // A hidden form does not complete the monitor-DPI show lifecycle. Use a
                    // stable logical 920x530 canvas (including the 34px synthetic-data header).
                    chart.Dock=DockStyle.None;
                    chart.Size=new Size(920,496);
                    chart.PerformLayout();
                    Assert(chart.ClientSize.Width>500 && chart.ClientSize.Height>200,"timeline chart has a usable layout");
                    using var image=new Bitmap(chart.ClientSize.Width,chart.ClientSize.Height+34);
                    image.SetResolution(96,96);
                    using(var graphics=Graphics.FromImage(image)) {
                        var swatch=UiTheme.For(fixtureSettings);
                        graphics.Clear(swatch.Background);
                        graphics.TranslateTransform(0,34);
                        // Hidden native forms omit invisible children from WM_PRINT. Invoke the
                        // actual custom chart painter against a memory Graphics instead of showing it.
                        var painter=chart.GetType().GetMethod("OnPaint",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                        painter.Invoke(chart,[new PaintEventArgs(graphics,chart.ClientRectangle)]);
                        graphics.ResetTransform();
                        using var headingFont=new Font("Segoe UI",10,FontStyle.Bold);
                        using var headingBrush=new SolidBrush(swatch.Caution);
                        graphics.DrawString(timeline.Text,headingFont,headingBrush,12,7);
                    }
                    Assert(!timeline.Visible,"offscreen rendering must not show a desktop window");
                    var colors=new HashSet<int>();
                    for(var y=70;y<image.Height-70;y+=11)
                        for(var x=70;x<image.Width-50;x+=13) colors.Add(image.GetPixel(x,y).ToArgb());
                    Assert(colors.Count>8,"timeline plot must contain rendered grid and series, not an empty image");
                    var file=Path.Combine(captureDirectory,$"synthetic-timeline-{language}-{theme}.png");
                    image.Save(file,System.Drawing.Imaging.ImageFormat.Png);
                    using var saved=Image.FromFile(file);
                    Assert(saved.Size==image.Size && new FileInfo(file).Length>1024,"timeline PNG dimensions and nonempty payload");
                }
                Localization.Apply("simplified");
            }
            finally {
                var resolved=Path.GetFullPath(fixtureDirectory);
                var temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                var directoryName=Path.GetFileName(resolved);
                const string prefix="QuotaDock-synthetic-ui-";
                Assert(string.Equals(Path.GetDirectoryName(resolved),temp,StringComparison.OrdinalIgnoreCase)
                    && directoryName.StartsWith(prefix,StringComparison.Ordinal)
                    && Guid.TryParseExact(directoryName[prefix.Length..],"N",out _),"only this isolated temporary fixture may be removed");
                if(Directory.Exists(resolved))Directory.Delete(resolved,true);
            }
        });
        Check("tray icons styles and bounds",()=> {foreach(var style in new[]{"glyphOnly","numberOnly","glyphAndNumber"})foreach(var value in new double?[]{null,0,12,30,100})using(var icon=NativeHost.CreateIcon(value,style))Assert(icon.Width==32,"icon");});
        var json=JsonSerializer.Serialize(new{passed=results.Count-failures,failed=failures,results},new JsonSerializerOptions{WriteIndented=true});
        var path=output??Path.Combine(AppSettings.DataDirectory,"ui-self-test.json");Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);File.WriteAllText(path,json);
        return failures==0?0:1;
    }
    sealed class FakeDesktop : IDesktopBackend {
        public Guid Window=Guid.NewGuid();public Guid Current;public bool Fail,Delay;public Guid? Pending;
        public FakeDesktop(){Current=Window;}
        public Guid CurrentDesktop(){if(Fail)throw new System.Runtime.InteropServices.COMException();return Current;}
        public Guid WindowDesktop(IntPtr window)=>Window;
        public bool IsCurrent(IntPtr window)=>Window==Current;
        public void Move(IntPtr window,Guid desktop){if(Delay)Pending=desktop;else Window=desktop;}
        public void Dispose(){}
    }
}
