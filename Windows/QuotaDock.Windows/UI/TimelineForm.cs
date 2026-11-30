using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using Microsoft.Win32;
using QuotaDock.Core;

namespace QuotaDock.Windows.UI;

public sealed class TimelineForm : Form
{
    private readonly AppSettings settings;
    private readonly UsageLedger ledger;
    private readonly TimelineChart chart;
    private readonly Label range = new() { AutoSize = true, Margin = new Padding(4, 7, 12, 0) };
    private readonly Label hint = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(15, 0, 15, 10) };
    private readonly Button fit = new() { AutoSize = true }, now = new() { AutoSize = true }, folder = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer ticker = new() { Interval = 5000 };
    private FlowLayoutPanel? footer;
    private bool subscriptionsDisposed;

    public TimelineForm(AppSettings settings, UsageLedger ledger, Func<QuotaReport?> report, Func<IReadOnlyDictionary<int, QuotaUsageEstimate>> estimates)
    {
        this.settings = settings; this.ledger = ledger;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9);
        ClientSize = new Size(920, 530); MinimumSize = new Size(650, 390);
        StartPosition = FormStartPosition.CenterScreen;
        chart = new TimelineChart(settings, ledger, report, estimates) { Dock = DockStyle.Fill, Margin = new Padding(12) };
        footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 3, 12, 8), WrapContents = true };
        footer.Controls.AddRange([now, fit, folder, range]);
        Controls.Add(chart); Controls.Add(footer); Controls.Add(hint);
        now.Click += (_, _) => chart.ShowNow();
        fit.Click += (_, _) => chart.FitAll();
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo(ledger.VaultPath) { UseShellExecute = true });
        chart.ViewportChanged += (_, _) => range.Text = $"{chart.Start.LocalDateTime:MM-dd HH:mm} → {chart.End.LocalDateTime:MM-dd HH:mm}";
        ticker.Tick += (_, _) => chart.Tick();
        settings.Changed += SettingsChanged;
        ledger.Changed += LedgerChanged;
        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        Shown += async (_, _) =>
        {
            try
            {
                await ledger.SyncFromDiskAsync();
                if (IsDisposed || Disposing || subscriptionsDisposed) return;
                chart.Reload(); chart.ShowNow(); ticker.Start();
            }
            catch (ObjectDisposedException) when (IsDisposed || Disposing || subscriptionsDisposed) { }
        };
        ApplySettings();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !subscriptionsDisposed)
        {
            subscriptionsDisposed = true;
            ticker.Stop();
            ticker.Dispose();
            settings.Changed -= SettingsChanged;
            ledger.Changed -= LedgerChanged;
            SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
        }
        base.Dispose(disposing);
    }
    private void SettingsChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || subscriptionsDisposed) return;
        if (InvokeRequired) { BeginInvoke(ApplySettings); return; }
        ApplySettings();
    }
    private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (settings.ThemeMode == "system" && IsHandleCreated) SettingsChanged(sender, EventArgs.Empty);
    }
    private void LedgerChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || subscriptionsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { BeginInvoke(chart.Reload); return; }
        chart.Reload();
    }
    private void ApplySettings()
    {
        if (IsDisposed || Disposing || subscriptionsDisposed) return;
        Localization.Apply(settings.Language);
        RightToLeft=Localization.IsRightToLeft?RightToLeft.Yes:RightToLeft.No;
        // Keep chronological time increasing left-to-right, as in the source plot.
        RightToLeftLayout=false;
        if(footer!=null){footer.RightToLeft=RightToLeft.No;footer.FlowDirection=Localization.IsRightToLeft?FlowDirection.RightToLeft:FlowDirection.LeftToRight;}
        range.RightToLeft=RightToLeft.No;
        Text = Localization.Text("trendTitle");
        now.Text = Localization.Text("trendBackToNow"); fit.Text = Localization.Text("trendFitAll"); folder.Text = Localization.Text("trendDataFolder");
        hint.Text = Localization.Extra("plotHelp");
        TopMost = settings.CompanionOnTop && !settings.ScreenshotPickable;
        UiTheme.For(settings).Apply(this);
        range.ForeColor = hint.ForeColor = UiTheme.For(settings).Muted;
        chart.Invalidate();
    }

    private sealed class TimelineChart : Control
    {
        private readonly AppSettings settings;
        private readonly UsageLedger ledger;
        private readonly Func<QuotaReport?> report;
        private readonly Func<IReadOnlyDictionary<int, QuotaUsageEstimate>> estimates;
        private IReadOnlyList<LedgerTrack> tracks = [];
        private double span = 4 * 3600;
        public DateTimeOffset End { get; private set; } = DateTimeOffset.Now.AddHours(2);
        public DateTimeOffset Start => End.AddSeconds(-span);
        private bool follows = true, dragging;
        private float dragX;
        private DateTimeOffset dragEnd;
        private PointF? hover;
        // The chart uses 96-DPI logical pixels for layout, drawing, and hit testing.
        // Pixel fonts avoid GDI+ scaling point fonts a second time at 125%/150% DPI.
        private readonly Font small = new("Segoe UI", 8.5f * 96 / 72, FontStyle.Regular, GraphicsUnit.Pixel),
            labelFont = new("Segoe UI", 9.5f * 96 / 72, FontStyle.Regular, GraphicsUnit.Pixel),
            titleFont = new("Segoe UI", 11f * 96 / 72, FontStyle.Bold, GraphicsUnit.Pixel);
        public event EventHandler? ViewportChanged;
        private float DpiScale => DeviceDpi / 96f;
        private RectangleF Plot => new(57, 55, Math.Max(1, Width / DpiScale - 83), Math.Max(1, Height / DpiScale - 105));
        private PointF LogicalPoint(Point point) => new(point.X / DpiScale, point.Y / DpiScale);
        private UiTheme Theme => UiTheme.For(settings);
        private Color ColorFor(int index) => (index % 4) switch { 0 => Theme.Brand, 1 => Theme.Positive, 2 => Color.FromArgb(158, 122, 242), _ => Theme.Caution };
        private float X(DateTimeOffset at) => Plot.Left + (float)((at - Start).TotalSeconds / span * Plot.Width);
        private float Y(double percent) => Plot.Bottom - (float)(Math.Clamp(percent, 0, 100) / 100 * (Plot.Height - 9));
        private DateTimeOffset DateAt(float x) => Start.AddSeconds((x - Plot.Left) / Plot.Width * span);

        public TimelineChart(AppSettings settings, UsageLedger ledger, Func<QuotaReport?> report, Func<IReadOnlyDictionary<int, QuotaUsageEstimate>> estimates)
        {
            this.settings = settings; this.ledger = ledger; this.report = report; this.estimates = estimates;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            tracks = ledger.Tracks();
            MouseWheel += (_, e) =>
            {
                var fraction = Math.Clamp((e.X / DpiScale - Plot.Left) / Plot.Width, 0, 1);
                var anchor = Start.AddSeconds(span * fraction);
                span = Math.Clamp(span * Math.Pow(0.8, e.Delta / 120.0), 300, UsageLedger.KeepDays * 86400);
                End = anchor.AddSeconds(span * (1 - fraction)); follows = false; Changed();
            };
            MouseDown += (_, e) => { Focus(); if (e.Button == MouseButtons.Left && Plot.Contains(LogicalPoint(e.Location))) { dragging = true; dragX = e.X / DpiScale; dragEnd = End; Capture = true; Cursor = Cursors.SizeWE; } };
            MouseMove += (_, e) =>
            {
                var pointer = LogicalPoint(e.Location);
                if (dragging) { End = dragEnd.AddSeconds(-(pointer.X - dragX) / Plot.Width * span); follows = false; Changed(); }
                hover = Plot.Contains(pointer) ? pointer : null; Invalidate();
            };
            MouseUp += (_, _) => { dragging = false; Capture = false; Cursor = Cursors.Default; };
            MouseLeave += (_, _) => { hover = null; Invalidate(); };
            MouseDoubleClick += (_, _) => ShowNow();
            DpiChangedAfterParent += (_, _) => Invalidate();
        }
        protected override void Dispose(bool disposing) { if (disposing) { small.Dispose(); labelFont.Dispose(); titleFont.Dispose(); } base.Dispose(disposing); }
        public void Reload() { tracks = ledger.Tracks(); Invalidate(); }
        public void Tick() { if (follows) End = DateTimeOffset.Now.AddSeconds(span / 2); Changed(); }
        public void ShowNow() { span = 4 * 3600; End = DateTimeOffset.Now.AddHours(2); follows = true; Changed(); }
        public void FitAll()
        {
            var earliest = tracks.Where(t => t.Samples.Count > 0).Select(t => t.Samples[0].At).DefaultIfEmpty(DateTimeOffset.Now.AddHours(-2)).Min();
            var now = DateTimeOffset.Now;
            var latest = tracks.Select(t => GetForecast(t)?.ZeroDate).Where(t => t.HasValue && t.Value < now.AddDays(7)).Select(t => t!.Value).DefaultIfEmpty(now.AddMinutes(5)).Max();
            span = Math.Clamp((latest - earliest).TotalSeconds * 1.08, 600, UsageLedger.KeepDays * 86400);
            End = latest.AddSeconds(span * .04); follows = false; Changed();
        }
        private void Changed() { ViewportChanged?.Invoke(this, EventArgs.Empty); Invalidate(); }
        private ExhaustionForecast? GetForecast(LedgerTrack track)
        {
            if (track.Newest is not { } last || last.LeftPercent <= 0.2) return null;
            return estimates().TryGetValue(track.SpanMinutes, out var estimate) && estimate.Forecast is not null
                ? estimate.Forecast
                : QuotaForecast.Estimate(track.Samples).Forecast ?? new ExhaustionForecast(0, 10 * 365 * 86400, last.At, last.At);
        }
        private DateTimeOffset? ResetAt(int spanMinutes) => report()?.MainGroup?.Windows.FirstOrDefault(w => w.SpanMinutes == spanMinutes)?.ResetsOn;
        private DateTimeOffset? BlockedUntil => report()?.MainGroup?.Windows.Where(w => w.AvailablePercent <= 0.4 && w.ResetsOn > DateTimeOffset.Now).OrderBy(w => w.SpanMinutes).FirstOrDefault()?.ResetsOn;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var theme = Theme;
            var original = g.Save();
            try
            {
            g.ScaleTransform(DpiScale, DpiScale);
            g.Clear(theme.Background); g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawLegend(g);
            DrawGrid(g);
            if (tracks.All(t => t.Samples.Count == 0))
            {
                PaintText(g, Localization.Text("plotEmptyTitle"), titleFont, theme.Text, new RectangleF(Plot.Left, Plot.Top + Plot.Height / 2 - 35, Plot.Width, 28), true);
                PaintText(g, Localization.Text("plotEmptyDetail"), labelFont, theme.Muted, new RectangleF(Plot.Left + 30, Plot.Top + Plot.Height / 2, Plot.Width - 60, 60), true);
                return;
            }
            var state = g.Save(); g.SetClip(Plot);
            var index = 0;
            foreach (var track in tracks) { DrawTrack(g, track, ColorFor(index++)); }
            DrawResets(g);
            g.Restore(state);
            DrawNow(g);
            DrawHover(g);
            if (tracks.Sum(t => t.Samples.Count) < 4)
                PaintText(g, Localization.Format("plotSparseHint", tracks.Sum(t => t.Samples.Count)), small, theme.Muted, new RectangleF(Plot.Left + 8, Plot.Bottom - 26, Plot.Width - 16, 24));
            }
            finally { g.Restore(original); }
        }
        private void DrawLegend(Graphics g)
        {
            float x = Localization.IsRightToLeft?Plot.Right:Plot.Left;
            for (int i = 0; i < tracks.Count; i++)
            {
                var track = tracks[i]; var color = ColorFor(i);
                var title = Localization.QuotaLabel(track.SpanMinutes) + (track.Newest is { } last ? $"  \u200e{last.LeftPercent:0.#}%\u200e" : "");
                var size = g.MeasureString(title, labelFont);
                var left=Localization.IsRightToLeft?x-size.Width-19:x;
                using var brush = new SolidBrush(color);g.FillEllipse(brush,Localization.IsRightToLeft?x-7:left,21,7,7);
                PaintText(g,title,labelFont,Theme.Text,new RectangleF(Localization.IsRightToLeft?left:left+13,15,size.Width+6,24));
                x += (size.Width + 35)*(Localization.IsRightToLeft?-1:1);
            }
        }
        private void DrawGrid(Graphics g)
        {
            var p = Plot; var theme = Theme;
            using var major = new Pen(Color.FromArgb(theme.IsDark ? 75 : 150, theme.Border), 1);
            using var minor = new Pen(Color.FromArgb(theme.IsDark ? 35 : 70, theme.Border), 1);
            for (var value = 0; value <= 100; value += 5)
            {
                g.DrawLine(value % 10 == 0 ? major : minor, p.Left, Y(value), p.Right, Y(value));
                if (value % 20 == 0) PaintText(g, value + "%", small, theme.Muted, new RectangleF(7, Y(value) - 8, p.Left - 15, 19), false, true);
            }
            double[] steps = [60, 120, 300, 600, 900, 1800, 3600, 7200, 14400, 21600, 43200, 86400, 172800, 604800];
            var step = steps.FirstOrDefault(s => span / s <= Math.Max(2, p.Width / 115), steps[^1]);
            var offset = Start.Offset.TotalSeconds;
            var first = Math.Ceiling((Start.ToUnixTimeSeconds() + offset) / step) * step - offset;
            for (var t = first; t <= End.ToUnixTimeSeconds(); t += step)
            {
                var date = DateTimeOffset.FromUnixTimeSeconds((long)t); var x = X(date);
                g.DrawLine(major, x, p.Top, x, p.Bottom);
                var text = span < 86400 ? date.LocalDateTime.ToString("HH:mm") : date.LocalDateTime.ToString("MM-dd\nHH:mm");
                PaintText(g, text, small, theme.Muted, new RectangleF(x - 47, p.Bottom + 9, 94, 34), true);
            }
            using var warning = new Pen(Color.FromArgb(90, theme.Caution), 1) { DashStyle = DashStyle.Dash };
            g.DrawLine(warning, p.Left, Y(settings.WarnBelowPercent), p.Right, Y(settings.WarnBelowPercent));
        }
        private void DrawTrack(Graphics g, LedgerTrack track, Color color)
        {
            if (track.Samples.Count == 0) return;
            var samples = track.Samples;
            var start = 0;
            while (start + 1 < samples.Count && samples[start + 1].At < Start) start++;
            var visible = samples.Skip(start).TakeWhile(s => s.At <= End).ToList();
            if (start + visible.Count < samples.Count) visible.Add(samples[start + visible.Count]);
            using var pen = new Pen(color, 1.8f) { LineJoin = LineJoin.Round };
            using var gapPen = new Pen(Color.FromArgb(170, Theme.Error), 1.3f);
            using var brush = new SolidBrush(color);
            var gap = Math.Max(300, span / 120);
            for (var i = 1; i < visible.Count; i++)
            {
                var a = visible[i - 1]; var b = visible[i];
                g.DrawLine((b.At - a.At).TotalSeconds > gap ? gapPen : pen, X(a.At), Y(a.LeftPercent), X(b.At), Y(b.LeftPercent));
            }
            if (visible.Count > 1)
            {
                var polygon = new List<PointF> { new(X(visible[0].At), Plot.Bottom) };
                polygon.AddRange(visible.Select(s => new PointF(X(s.At), Y(s.LeftPercent))));
                polygon.Add(new(X(visible[^1].At), Plot.Bottom));
                using var area = new SolidBrush(Color.FromArgb(18, color)); g.FillPolygon(area, polygon.ToArray());
            }
            if (visible.Count <= 5)
                foreach (var sample in visible) g.FillEllipse(brush, X(sample.At) - 2.5f, Y(sample.LeftPercent) - 2.5f, 5, 5);
            DrawProjection(g, track, color);
        }
        private sealed record Projection(LedgerSample Last, DateTimeOffset Hold, DateTimeOffset End, double Rate, bool Cliff, bool Floored, bool Zero)
        {
            public double Remaining(DateTimeOffset at) => Floored || (Cliff && at >= End) ? 0 : Math.Max(0, Last.LeftPercent - Math.Max(0, (at - Hold).TotalMinutes) * Rate);
        }
        private Projection? Project(LedgerTrack track)
        {
            if (track.Newest is not { } last || GetForecast(track) is not { } forecast || forecast.ZeroDate <= last.At) return null;
            if (tracks.Any(other => other.SpanMinutes > track.SpanMinutes && other.Newest is { LeftPercent: <= 0.2 }))
                return new(last, last.At, End, 0, false, true, false);
            var hold = BlockedUntil is { } blocked && blocked > last.At ? blocked : last.At;
            var cutoff = tracks.Where(other => other.SpanMinutes > track.SpanMinutes)
                .Select(other => (Forecast: GetForecast(other), Reset: ResetAt(other.SpanMinutes)))
                .Where(x => x.Forecast is not null && (x.Reset is null || x.Forecast.ZeroDate < x.Reset))
                .Select(x => (DateTimeOffset?)x.Forecast!.ZeroDate).Min();
            if (cutoff is { } cut && cut > last.At && cut < forecast.ZeroDate)
                return new(last, hold, cut, forecast.DropPerMinute, true, false, true);
            if (ResetAt(track.SpanMinutes) is { } reset && forecast.ZeroDate >= reset)
                return new(last, hold, reset, forecast.DropPerMinute, false, false, false);
            return new(last, hold, forecast.ZeroDate, forecast.DropPerMinute, false, false, forecast.DropPerMinute > 0);
        }
        private void DrawProjection(Graphics g, LedgerTrack track, Color color)
        {
            if (Project(track) is not { } projection) return;
            using var pen = new Pen(Color.FromArgb(170, color), 1.5f) { DashPattern = [4, 3] };
            var points = new List<PointF> { new(X(projection.Last.At), Y(projection.Last.LeftPercent)) };
            if (projection.Floored) points.Add(new(X(projection.Last.At), Y(0)));
            else if (projection.Hold > projection.Last.At && projection.Hold < projection.End) points.Add(new(X(projection.Hold), Y(projection.Last.LeftPercent)));
            // Clip date before converting to float: flat forecasts can extend ten years.
            var lineEnd = projection.End > End ? End : projection.End;
            var value = Math.Max(0, projection.Last.LeftPercent - Math.Max(0, (lineEnd - projection.Hold).TotalMinutes) * projection.Rate);
            points.Add(new(X(lineEnd), Y(projection.Floored ? 0 : value)));
            g.DrawLines(pen, points.ToArray());
            if (projection.Cliff && projection.End <= End) g.DrawLine(pen, X(projection.End), Y(value), X(projection.End), Y(0));
            if (projection.Zero && projection.End >= Start && projection.End <= End)
            {
                g.DrawEllipse(pen, X(projection.End) - 3, Y(0) - 3, 6, 6);
                PaintText(g, Localization.Format("plotBottomOut", projection.End.LocalDateTime.ToString("HH:mm")), small, color,
                    new RectangleF(Math.Clamp(X(projection.End) + 6, Plot.Left, Math.Max(Plot.Left, Plot.Right - 180)), Plot.Bottom - 24, 180, 20));
            }
        }
        private void DrawResets(Graphics g)
        {
            var marks = ResetMoments.Merged(tracks.Select(t => (t.Samples, Localization.QuotaLabel(t.SpanMinutes)))).ToList();
            foreach (var track in tracks)
                if (ResetAt(track.SpanMinutes) is { } at && at > DateTimeOffset.Now && marks.All(m => Math.Abs((m.At - at).TotalSeconds) > 120))
                    marks.Add(new ResetMark(at, Localization.QuotaLabel(track.SpanMinutes)));
            var zones = new List<RectangleF>();
            foreach (var mark in marks.OrderBy(m => m.At).Where(m => m.At >= Start && m.At <= End))
            {
                var x = X(mark.At);
                using var pen = new Pen(Color.FromArgb(140, Theme.Caution), 1.3f) { DashPattern = [5, 3] };
                g.DrawLine(pen, x, Plot.Top, x, Plot.Bottom);
                var title = mark.Caption + " · " + Localization.Text("plotResetMoment");
                var text = title + "\n\u200e" + mark.At.LocalDateTime.ToString("MM-dd HH:mm")+"\u200e";
                var size = g.MeasureString(text, small); var width = Math.Min(size.Width + 14, Plot.Width);
                var left = Math.Clamp(x + 7, Plot.Left, Plot.Right - width);
                var box = new RectangleF(left, Plot.Top + 8, width, Math.Max(41, size.Height + 8));
                if (zones.Any(z => z.IntersectsWith(box))) box.Y += box.Height + 4;
                if (zones.Any(z => z.IntersectsWith(box))) continue;
                zones.Add(box);
                using var fill = new SolidBrush(Color.FromArgb(235, Theme.Surface)); g.FillRectangle(fill, box);
                PaintText(g, text, small, Theme.Caution, RectangleF.Inflate(box, -6, -3));
            }
        }
        private void DrawNow(Graphics g)
        {
            var current = DateTimeOffset.Now;
            if (current < Start || current > End) return;
            var x = X(current);
            using var pen = new Pen(Color.FromArgb(150, Theme.Muted), 1) { DashPattern = [2, 3] };
            g.DrawLine(pen, x, Plot.Top, x, Plot.Bottom);
            PaintText(g, Localization.Extra("now"), small, Theme.Muted, new RectangleF(x - 30, Plot.Top - 19, 60, 17), true);
        }
        private void DrawHover(Graphics g)
        {
            if (hover is not { } pointer || dragging) return;
            var at = DateAt(pointer.X); var theme = Theme;
            using var line = new Pen(Color.FromArgb(125, theme.Muted), 1);
            g.DrawLine(line, pointer.X, Plot.Top, pointer.X, Plot.Bottom);
            var rows = new List<(string Text, Color Color)> { (at.LocalDateTime.ToString("MM-dd HH:mm:ss"), theme.Text) };
            for (var i = 0; i < tracks.Count; i++)
            {
                var track = tracks[i]; if (track.Newest is not { } newest) continue;
                double? value = null; bool forecast = at > newest.At;
                if (forecast && Project(track) is { } projection && at <= projection.End) value = projection.Remaining(at);
                else if (!forecast)
                {
                    // Linear interpolation uses the same segments as the drawn series.
                    var before = track.Samples.LastOrDefault(s => s.At <= at);
                    var after = track.Samples.FirstOrDefault(s => s.At >= at);
                    if (before is not null && after is not null)
                    {
                        var seconds = (after.At - before.At).TotalSeconds;
                        value = seconds <= 0 ? before.LeftPercent : before.LeftPercent + (after.LeftPercent - before.LeftPercent) * (at - before.At).TotalSeconds / seconds;
                    }
                }
                if (!value.HasValue) continue;
                var color = ColorFor(i);
                rows.Add(($"{Localization.QuotaLabel(track.SpanMinutes)}  {value.Value:0.#}%" + (forecast ? "  · " + Localization.Text("plotForecast") : ""), color));
                using var dot = new SolidBrush(color); g.FillEllipse(dot, pointer.X - 3, Y(value.Value) - 3, 6, 6);
            }
            var width = Math.Min(Plot.Width - 10, rows.Max(r => g.MeasureString(r.Text, small).Width) + 24);
            var height = rows.Count * 22 + 12;
            var left = Math.Clamp(pointer.X + 14f, Plot.Left + 5, Plot.Right - width - 5);
            var top = Math.Clamp(pointer.Y + 15f, Plot.Top + 5, Math.Max(Plot.Top + 5, Plot.Bottom - height - 5));
            var box = new RectangleF(left, top, width, height);
            using var fill = new SolidBrush(theme.Surface); g.FillRectangle(fill, box);
            using var border = new Pen(theme.Border); g.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
            for (var i = 0; i < rows.Count; i++) PaintText(g, rows[i].Text, small, rows[i].Color, new RectangleF(left + 10, top + 7 + i * 22, width - 20, 22));
        }
        private static void PaintText(Graphics g, string text, Font font, Color color, RectangleF box, bool centered = false, bool right = false)
        {
            using var brush = new SolidBrush(color);
            using var format = new StringFormat { Alignment = centered ? StringAlignment.Center : right ? StringAlignment.Far : StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
            if (Localization.IsRightToLeft && text.Any(ch=>ch>='\u0600' && ch<='\u06ff')) format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
            g.DrawString(text, font, brush, box, format);
        }
    }
}
