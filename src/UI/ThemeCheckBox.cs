using System.Drawing;
using System.Drawing.Drawing2D;

namespace BluetoothBatteryTray;

internal sealed class ThemeCheckBox : CheckBox
{
    protected override void OnPaint(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast)
        {
            base.OnPaint(e);
            return;
        }

        e.Graphics.Clear(BackColor);
        var size = Math.Min(Height - 2, 16 * DeviceDpi / 96);
        if (size <= 0) return;
        DrawMark(e.Graphics, new Rectangle(1, (Height - size) / 2, size, size), Checked, Enabled);
        var offset = size + 8 * DeviceDpi / 96;
        var textBounds = new Rectangle(offset, 0, Math.Max(0, Width - offset), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, Enabled ? ForeColor : TrayTheme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, ForeColor, BackColor);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var native = base.GetPreferredSize(proposedSize);
        if (SystemInformation.HighContrast) return native;
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(Math.Max(native.Width, text.Width + 26 * DeviceDpi / 96),
            Math.Max(native.Height, 20 * DeviceDpi / 96));
    }

    internal static void DrawMark(Graphics graphics, Rectangle bounds, bool isChecked, bool enabled)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(isChecked && enabled ? TrayTheme.Accent : TrayTheme.Elevated);
        using var border = new Pen(isChecked && enabled ? TrayTheme.Accent : TrayTheme.Muted);
        graphics.FillRectangle(fill, bounds);
        graphics.DrawRectangle(border, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
        if (isChecked)
        {
            using var pen = new Pen(enabled ? TrayTheme.Canvas : TrayTheme.Muted, Math.Max(1.5f, bounds.Width / 8f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round };
            graphics.DrawLines(pen, new PointF[] {
                new(bounds.X + bounds.Width * .22f, bounds.Y + bounds.Height * .51f),
                new(bounds.X + bounds.Width * .43f, bounds.Y + bounds.Height * .72f),
                new(bounds.X + bounds.Width * .79f, bounds.Y + bounds.Height * .28f) });
        }
        graphics.Restore(state);
    }
}
