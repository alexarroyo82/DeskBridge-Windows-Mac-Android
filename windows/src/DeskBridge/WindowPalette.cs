using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace DeskBridge;

internal enum ThemePreference { System, Light, Dark }

internal sealed record WindowPalette(Color Canvas, Color Surface, Color Field, Color Text, Color Muted,
    Color Border, Color Accent, Color OnAccent, Color Hover, Color Positive, Color Caution, bool Dark)
{
    private static Color Rgb(int value) => Color.FromArgb(255, Color.FromArgb(value));

    internal static WindowPalette Resolve(ThemePreference preference) => Resolve(preference, SystemDark(), SystemInformation.HighContrast);

    internal static WindowPalette Resolve(ThemePreference preference, bool systemDark, bool highContrast)
    {
        if (highContrast)
            return new(SystemColors.Window, SystemColors.Window, SystemColors.Window, SystemColors.WindowText,
                SystemColors.WindowText, SystemColors.WindowText, SystemColors.Highlight, SystemColors.HighlightText,
                SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, false);
        bool dark = preference == ThemePreference.Dark || preference == ThemePreference.System && systemDark;
        return dark
            ? new(Rgb(0x0d171d), Rgb(0x121e25), Rgb(0x182b34), Rgb(0xe0eaf0), Rgb(0xbdccd5),
                Rgb(0x6d858f), Rgb(0x7edfd0), Rgb(0x00382f), Rgb(0x23343e), Rgb(0x95e3ae), Rgb(0xffd285), true)
            : new(Rgb(0xf4f7f9), Color.White, Rgb(0xf1f6f6), Rgb(0x182e37), Rgb(0x465e68),
                Rgb(0x70878b), Rgb(0x12685f), Color.White, Rgb(0xe3efed), Rgb(0x166045), Rgb(0x854909), false);
    }

    private static bool SystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    internal void Apply(Control control)
    {
        control.BackColor = control.Tag switch
        {
            "canvas" => Canvas,
            "field" => Field,
            _ => Surface
        };
        control.ForeColor = control.Tag is "muted" ? Muted : Text;
        if (control is Button button)
        {
            bool primary = button.Tag is "primary";
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = primary && button.Enabled ? Accent : Surface;
            button.ForeColor = primary && button.Enabled ? OnAccent : Text;
            button.FlatAppearance.BorderColor = primary && button.Enabled ? Accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary && button.Enabled ? Accent : Hover;
            if (button is PaletteButton styled) styled.DisabledText = Muted;
        }
        else if (control is RadioButton option && option.Appearance == Appearance.Button)
        {
            option.FlatAppearance.BorderColor = Border;
            option.FlatAppearance.CheckedBackColor = Hover;
            option.FlatAppearance.MouseOverBackColor = Hover;
        }
        else if (control is TextBox or ComboBox or NumericUpDown or ListView or ArrangementPanel)
        {
            control.BackColor = Field;
            if (control is ArrangementPanel arrangement) arrangement.Palette = this;
        }

        // NumericUpDown owns native children and propagates its own foreground and background.
        if (control is not NumericUpDown)
            foreach (Control child in control.Controls) Apply(child);
        control.Invalidate();
    }

    internal void Caption(Form form)
    {
        if (!form.IsHandleCreated) return;
        int dark = Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

// Native Button retains focus, shortcuts and accessibility semantics. Paint
// disabled captions explicitly because the flat renderer hardcodes a dark gray.
internal sealed class PaletteButton : Button
{
    internal Color DisabledText = SystemColors.GrayText;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Enabled || FlatStyle != FlatStyle.Flat) return;
        var interior = Rectangle.Inflate(ClientRectangle,-1,-1);
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(fill,interior);
        TextRenderer.DrawText(e.Graphics,Text,Font,interior,DisabledText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}
