using System.Text.Json;

namespace QuotaDock.Windows;

public sealed class AppSettings
{
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaDock");
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public bool ShowWidget { get; set; } = true;
    public bool ShowInTaskbar { get; set; }
    public bool WidgetOnEveryDesktop { get; set; }
    public string BadgeStyle { get; set; } = "glyphAndNumber";
    public bool HotKeyEnabled { get; set; } = true;
    public bool AlertsEnabled { get; set; }
    public int WarnBelowPercent { get; set; } = 20;
    public bool AnnounceResets { get; set; } = true;
    public int CadenceSeconds { get; set; } = 60;
    public string ThemeMode { get; set; } = "system";
    public string Language { get; set; } = "simplified";
    public bool ScreenshotPickable { get; set; }
    public bool CompanionOnTop { get; set; }
    public string WidgetShape { get; set; } = "expanded";
    public int? ExpandedX { get; set; }
    public int? ExpandedY { get; set; }
    public int? CompactX { get; set; }
    public int? CompactY { get; set; }
    public event EventHandler? Changed;
    [System.Text.Json.Serialization.JsonIgnore] public bool Persistent { get; set; } = true;

    public static AppSettings Load()
    {
        try {
            var value = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new();
            if (!new[] { 30, 60, 120, 300 }.Contains(value.CadenceSeconds)) value.CadenceSeconds = 60;
            value.WarnBelowPercent = Math.Clamp(value.WarnBelowPercent, 1, 99);
            return value;
        } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        if (Persistent) {
            Directory.CreateDirectory(DataDirectory);
            var staging = SettingsPath + ".tmp";
            File.WriteAllText(staging, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(staging, SettingsPath, true);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
