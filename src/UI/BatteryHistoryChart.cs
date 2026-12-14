using System.Drawing;
using System.Drawing.Drawing2D;

namespace BluetoothBatteryTray;

internal sealed class BatteryHistoryChart : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<BatterySample> Samples { get; set; } = Array.Empty<BatterySample>();
    public BatteryHistoryChart() { DoubleBuffered = true; ResizeRedraw = true; BackColor = TrayTheme.Surface; ForeColor = TrayTheme.Text; }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var text = new SolidBrush(ForeColor);
        if (Width < 120 || Height < 100) return;
        if (Samples.Count < 2)
        {
            TextRenderer.DrawText(g, Samples.Count == 1 ? $"Текущий заряд: {Samples[0].Level}% · ожидаем новые показания" : "История пока пуста", Font, ClientRectangle, TrayTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        var plot = new RectangleF(48, 16, Width - 64, Height - 48);
        using var grid = new Pen(TrayTheme.Border);
        for (var level = 0; level <= 100; level += 25)
        {
            var y = plot.Bottom - plot.Height * level / 100;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            g.DrawString($"{level}%", Font, text, 2, y - 8);
        }
        var first = Samples[0].Time;
        var span = Math.Max(1, (Samples[^1].Time - first).TotalSeconds);
        PointF Point(BatterySample s) => new(plot.Left + (float)((s.Time - first).TotalSeconds / span) * plot.Width, plot.Bottom - plot.Height * s.Level / 100);
        using var line = new Pen(TrayTheme.Accent, 2);
        for (var i = 1; i < Samples.Count; i++)
            if (Samples[i].Time - Samples[i - 1].Time <= TimeSpan.FromMinutes(10))
                g.DrawLine(line, Point(Samples[i - 1]), Point(Samples[i]));
        g.DrawString(first.ToLocalTime().ToString("HH:mm"), Font, text, plot.Left, plot.Bottom + 8);
        var end = Samples[^1].Time.ToLocalTime().ToString("HH:mm");
        g.DrawString(end, Font, text, plot.Right - g.MeasureString(end, Font).Width, plot.Bottom + 8);
    }
}
