using System.Drawing;
using System.Windows.Forms;

namespace BluetoothBatteryTray;

/// <summary>Shared, DPI-aware dark palette for TrayCharge auxiliary windows.</summary>
internal static class TrayTheme
{
    internal static Color Canvas => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(17, 22, 32);
    internal static Color Surface => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(29, 37, 51);
    internal static Color Elevated => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(37, 47, 62);
    internal static Color Border => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(54, 65, 83);
    internal static Color Text => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(241, 245, 252);
    internal static Color Muted => SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(166, 181, 202);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(110, 231, 183);

    internal static void Apply(Form form, int width, int height, int minWidth, int minHeight)
    {
        var font = new Font("Segoe UI", 10f);
        form.Font = font;
        form.Disposed += (_, _) => font.Dispose();
        form.AutoScaleDimensions = new SizeF(96, 96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.Icon = Program.ApplicationIcon;
        form.Text += $" · v{ApplicationUpdater.CurrentVersion}";
        form.ClientSize = new Size(width, height);
        form.MinimumSize = new Size(minWidth, minHeight);
        form.BackColor = Canvas;
        form.ForeColor = Text;
        // A system title bar preserves accessibility, dragging and resize behavior.
        // Match Windows dark caption on supported systems without custom hit testing.
        form.HandleCreated += (_, _) => ApplyDarkCaption(form);
    }

    private static void ApplyDarkCaption(Form form)
    {
        if (SystemInformation.HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return;
        try
        {
            var enabled = 1;
            if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
                _ = DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var round = 2;
                _ = DwmSetWindowAttribute(form.Handle, 33, ref round, sizeof(int));
            }
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    internal static Label Label(string value, bool heading = false) => new()
    {
        Text = value, AutoSize = true, ForeColor = heading ? Text : Muted,
        Font = new Font("Segoe UI", heading ? 15f : 10f, heading ? FontStyle.Bold : FontStyle.Regular)
    };

    internal static Button Button(string value, bool primary = false)
    {
        var button = new Button
        {
            Text = value,
            FlatStyle = FlatStyle.Flat,
            BackColor = primary && !SystemInformation.HighContrast ? Color.FromArgb(37, 93, 86) : Elevated,
            ForeColor = Text,
            Cursor = Cursors.Hand,
            Height = 40,
            MinimumSize = new Size(110, 40),
            UseVisualStyleBackColor = false
        };
        SetButtonAccent(button, primary);
        button.FlatAppearance.MouseOverBackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(48, 71, 79);
        button.FlatAppearance.MouseDownBackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(35, 79, 74);
        return button;
    }

    internal static void SetButtonAccent(Button button, bool primary)
    {
        button.BackColor = primary && !SystemInformation.HighContrast ? Color.FromArgb(37, 93, 86) : Elevated;
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.BorderSize = 1;
    }

    internal static void Input(Control control)
    {
        control.BackColor = Surface;
        control.ForeColor = Text;
        if (control is TextBoxBase text) text.BorderStyle = BorderStyle.FixedSingle;
        if (control is ComboBox combo) combo.FlatStyle = FlatStyle.Flat;
    }

    // Keep native scrolling, selection and accessibility. Windows may ignore
    // this theme class on some builds; in that case native rendering remains.
    internal static void ApplyScrollTheme(Control control)
    {
        void Apply()
        {
            if (SystemInformation.HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
                return;
            _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        }

        control.HandleCreated += (_, _) => Apply();
        if (control.IsHandleCreated) Apply();
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    internal static Panel Section() => new()
    {
        BackColor = Surface,
        Padding = new Padding(16),
        Margin = new Padding(0, 0, 0, 12),
        Dock = DockStyle.Top
    };
}
