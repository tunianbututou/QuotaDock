using System.Diagnostics;
using Microsoft.Win32;

namespace QuotaDock.Windows.UI;

public sealed class SettingsForm : Form
{
    private readonly AppSettings settings;
    private readonly Action resetPosition, login, refresh, openDataFolder;
    private readonly List<Action> refreshControls = [];
    private bool updating;
    private bool subscriptionsDisposed;
    private string language = "";
    private string theme = "";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public SettingsForm(AppSettings settings, Action resetPosition, Action login, Action refresh, Action openDataFolder)
    {
        this.settings = settings;
        this.resetPosition = resetPosition;
        this.login = login;
        this.refresh = refresh;
        this.openDataFolder = openDataFolder;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(820, 690);
        MinimumSize = new Size(720, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Build();
        settings.Changed += SettingsChanged;
        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !subscriptionsDisposed)
        {
            subscriptionsDisposed = true;
            settings.Changed -= SettingsChanged;
            SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
            refreshControls.Clear();
        }
        base.Dispose(disposing);
    }

    private void SettingsChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || subscriptionsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => SettingsChanged(sender, e)); return; }
        if (language != settings.Language) { Build(); return; }
        updating = true;
        foreach (var update in refreshControls) update();
        updating = false;
        TopMost = settings.CompanionOnTop && !settings.ScreenshotPickable;
        if (theme != settings.ThemeMode || theme == "system") { theme = settings.ThemeMode; UiTheme.For(settings).Apply(this); }
    }

    private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (settings.ThemeMode == "system" && IsHandleCreated) SettingsChanged(sender, EventArgs.Empty);
    }

    private void Build()
    {
        SuspendLayout();
        updating = true;
        foreach (Control old in Controls.Cast<Control>().ToArray()) { Controls.Remove(old); old.Dispose(); }
        refreshControls.Clear();
        language = settings.Language;
        theme = settings.ThemeMode;
        Localization.Apply(language);
        Text = Localization.Text("settingsTitle");
        RightToLeft = Localization.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        RightToLeftLayout = Localization.IsRightToLeft;
        TopMost = settings.CompanionOnTop && !settings.ScreenshotPickable;

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(22, 18, 22, 16) };
        var columns = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1, Padding = new Padding(0) };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var left = Column(); var right = Column();
        columns.Controls.Add(left, 0, 0); columns.Controls.Add(right, 1, 0);
        scroll.Controls.Add(columns); Controls.Add(scroll);

        Header(left, Localization.Text("sectionGeneral"));
        AddCheck(left, Localization.Text("launchAtLogin"), null, ReadAutostart, SetAutostart);
        AddCombo(left, Localization.Text("languageRow"), Localization.Text("languageDetail"), Localization.Languages.ToArray(), () => settings.Language, value => settings.Language = value);
        AddCombo(left, Localization.Text("cadence"), Localization.Text("cadenceDetail"), new[] { 30, 60, 120, 300 }.Select(s => (s.ToString(), Localization.Interval(s))).ToArray(), () => settings.CadenceSeconds.ToString(), value => settings.CadenceSeconds = int.Parse(value));

        Header(left, Localization.Text("sectionDisplay"));
        AddCheck(left, Localization.Text("widgetToggle"), Localization.Text("widgetToggleDetail"), () => settings.ShowWidget, value => settings.ShowWidget = value);
        AddCheck(left, Localization.Text("hotKey"), "Ctrl+Alt+B", () => settings.HotKeyEnabled, value => settings.HotKeyEnabled = value);
        AddCheck(left, Localization.Extra("taskbarWindow"), null, () => settings.ShowInTaskbar, value => settings.ShowInTaskbar = value);
        AddCheck(left, Localization.Text("companionOnTop"), null, () => settings.CompanionOnTop, value => settings.CompanionOnTop = value);
        AddCheck(left, Localization.Extra("windowsCapture"), null, () => settings.ScreenshotPickable, value => settings.ScreenshotPickable = value);
        AddCheck(left, Localization.Extra("followDesktop"), Localization.Extra("followHint"), () => settings.WidgetOnEveryDesktop, value => settings.WidgetOnEveryDesktop=value);

        Header(right, Localization.Text("appearance"));
        AddCombo(right, Localization.Text("appearance"), null,
            [("system", Localization.Text("themeSystem")), ("light", Localization.Text("themeLight")), ("dark", Localization.Text("themeDark"))], () => settings.ThemeMode, value => settings.ThemeMode = value);
        AddCombo(right, Localization.Text("statusStyle"), null,
            [("glyphAndNumber", Localization.Text("badgeGlyphAndNumber")), ("numberOnly", Localization.Text("badgeNumberOnly")), ("glyphOnly", Localization.Text("badgeGlyphOnly"))], () => settings.BadgeStyle, value => settings.BadgeStyle = value);

        Header(right, Localization.Extra("alerts"));
        AddCheck(right, Localization.Extra("enableAlerts"), null, () => settings.AlertsEnabled, value => settings.AlertsEnabled = value);
        var thresholdCard = Card(right);
        thresholdCard.Controls.Add(Label(Localization.Extra("threshold")));
        var threshold = new NumericUpDown { Minimum = 1, Maximum = 99, Width = 100, Value = Math.Clamp(settings.WarnBelowPercent, 1, 99), Margin = new Padding(0, 6, 0, 2) };
        threshold.ValueChanged += (_, _) => { if (!updating) { settings.WarnBelowPercent = (int)threshold.Value; settings.Save(); } };
        thresholdCard.Controls.Add(threshold);
        refreshControls.Add(() => threshold.Value = Math.Clamp(settings.WarnBelowPercent, 1, 99));
        AddCheck(right, Localization.Extra("resetAlerts"), null, () => settings.AnnounceResets, value => settings.AnnounceResets = value);

        Header(right, Localization.Text("sectionActions"));
        var actions = Card(right);
        AddAction(actions, Localization.Text("actionRefresh"), refresh);
        AddAction(actions, Localization.Text("actionRelogin"), login);
        AddAction(actions, Localization.Text("actionUsagePage"), () => Open("https://chatgpt.com/codex/settings/usage"));
        AddAction(actions, Localization.Text("actionResetPosition"), resetPosition);
        AddAction(actions, Localization.Text("trendDataFolder"), openDataFolder);
        AddDetail(right, "QuotaDock · Windows", Localization.Extra("dataNote"));

        UiTheme.For(settings).Apply(this);
        updating = false;
        ResumeLayout(true);
    }

    private static FlowLayoutPanel Column() => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top, Margin = new Padding(0, 0, 20, 0) };
    private static FlowLayoutPanel Card(FlowLayoutPanel column)
    {
        var card = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Width = 340, Margin = new Padding(0, 0, 0, 13) };
        column.Controls.Add(card); return card;
    }
    private static Label Label(string text, bool detail = false) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(338, 0), Margin = new Padding(0, detail ? 5 : 0, 0, 0),
        Tag = detail ? "detail" : null, Font = new Font("Segoe UI", detail ? 8.5f : 9.5f)
    };
    private static void Header(FlowLayoutPanel column, string title) => column.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI", 12, FontStyle.Bold), Margin = new Padding(0, 7, 0, 14) });
    private static void AddDetail(FlowLayoutPanel column, string title, string detail)
    {
        var card = Card(column); card.Controls.Add(Label(title)); card.Controls.Add(Label(detail, true));
    }
    private void AddCheck(FlowLayoutPanel column, string title, string? detail, Func<bool> get, Action<bool> set)
    {
        var card = Card(column);
        var check = new CheckBox { Text = title, AutoSize = true, MaximumSize = new Size(340, 0), Checked = get(), Margin = Padding.Empty };
        check.CheckedChanged += (_, _) =>
        {
            if (updating) return;
            try { set(check.Checked); settings.Save(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "QuotaDock", MessageBoxButtons.OK, MessageBoxIcon.Error); updating = true; check.Checked = get(); updating = false; }
        };
        card.Controls.Add(check);
        if (!string.IsNullOrEmpty(detail)) card.Controls.Add(Label(detail, true));
        refreshControls.Add(() => check.Checked = get());
    }
    private sealed record Choice(string Id, string Name) { public override string ToString() => Name; }
    private void AddCombo(FlowLayoutPanel column, string title, string? detail, (string Id, string Name)[] choices, Func<string> get, Action<string> set)
    {
        var card = Card(column); card.Controls.Add(Label(title));
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290, Margin = new Padding(0, 6, 0, 2) };
        combo.Items.AddRange(choices.Select(x => (object)new Choice(x.Id, x.Name)).ToArray());
        void Sync() => combo.SelectedIndex = Math.Max(0, Array.FindIndex(choices, x => x.Id == get()));
        Sync(); refreshControls.Add(Sync);
        combo.SelectedIndexChanged += (_, _) => { if (!updating && combo.SelectedItem is Choice choice) { set(choice.Id); settings.Save(); } };
        card.Controls.Add(combo);
        if (!string.IsNullOrEmpty(detail)) card.Controls.Add(Label(detail, true));
    }
    private static void AddAction(FlowLayoutPanel host, string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(240, 32), Margin = new Padding(0, 0, 0, 6) };
        button.Click += (_, _) => action(); host.Controls.Add(button);
    }
    private static bool ReadAutostart()
    {
        try {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("QuotaDock") is string value && value.Contains("QuotaDock", StringComparison.OrdinalIgnoreCase);
        } catch(Exception e) when(e is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
    }
    private static void SetAutostart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue("QuotaDock", $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue("QuotaDock", false);
    }
    private static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
