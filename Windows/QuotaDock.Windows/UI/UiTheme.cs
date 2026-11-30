using Microsoft.Win32;

namespace QuotaDock.Windows.UI;

public sealed record UiTheme(bool IsDark)
{
    public Color Background => IsDark ? Color.FromArgb(14, 15, 19) : Color.FromArgb(246, 247, 249);
    public Color Surface => IsDark ? Color.FromArgb(22, 24, 30) : Color.White;
    public Color Text => IsDark ? Color.FromArgb(242, 243, 245) : Color.FromArgb(31, 34, 40);
    public Color Muted => IsDark ? Color.FromArgb(151, 159, 174) : Color.FromArgb(105, 113, 125);
    public Color Border => IsDark ? Color.FromArgb(49, 54, 65) : Color.FromArgb(219, 224, 231);
    public Color Brand => IsDark ? Color.FromArgb(69, 130, 230) : Color.FromArgb(37, 99, 235);
    public Color Positive => IsDark ? Color.FromArgb(43, 164, 113) : Color.FromArgb(14, 138, 95);
    public Color Caution => IsDark ? Color.FromArgb(221, 152, 71) : Color.FromArgb(168, 90, 11);
    public Color Error => IsDark ? Color.FromArgb(220, 93, 103) : Color.FromArgb(192, 51, 63);
    public static UiTheme For(AppSettings settings)
    {
        bool dark = settings.ThemeMode == "dark";
        if (settings.ThemeMode == "system")
        {
            try { dark = Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == 0; }
            catch { dark = false; }
        }
        return new(dark);
    }
    public void Apply(Control control)
    {
        control.BackColor = control is TextBoxBase or ComboBox or NumericUpDown ? Surface : Background;
        control.ForeColor = Equals(control.Tag, "detail") ? Muted : Text;
        if (control is Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = IsDark ? Color.FromArgb(38, 43, 55) : Color.FromArgb(232, 238, 248);
            button.FlatAppearance.MouseDownBackColor = IsDark ? Color.FromArgb(49, 56, 72) : Color.FromArgb(216, 227, 244);
            button.BackColor = Surface;
            button.Padding = new Padding(7, 2, 7, 2);
        }
        foreach (Control child in control.Controls) Apply(child);
    }
}
