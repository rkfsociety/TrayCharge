using System.Drawing;
using System.Drawing.Drawing2D;

namespace BluetoothBatteryTray;

internal sealed class BatteryHistoryChart : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<BatterySample> Samples { get; set; } = Array.Empty<BatterySample>();
    public BatteryHistoryChart() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.FromArgb(25, 30, 39); ForeColor = Color.WhiteSmoke; }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var text = new SolidBrush(ForeColor);
        if (Samples.Count < 2 || Width < 120 || Height < 100)
        { g.DrawString("Недостаточно данных", Font, text, 16, 16); return; }
        var plot = new RectangleF(48, 16, Width - 64, Height - 48);
        using var grid = new Pen(Color.FromArgb(65, 75, 88));
        for (var level = 0; level <= 100; level += 25)
        {
            var y = plot.Bottom - plot.Height * level / 100;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            g.DrawString($"{level}%", Font, text, 2, y - 8);
        }
        var first = Samples[0].Time;
        var span = Math.Max(1, (Samples[^1].Time - first).TotalSeconds);
        PointF Point(BatterySample s) => new(plot.Left + (float)((s.Time - first).TotalSeconds / span) * plot.Width, plot.Bottom - plot.Height * s.Level / 100);
        using var line = new Pen(Color.MediumAquamarine, 2);
        for (var i = 1; i < Samples.Count; i++)
            if (Samples[i].Time - Samples[i - 1].Time <= TimeSpan.FromMinutes(10))
                g.DrawLine(line, Point(Samples[i - 1]), Point(Samples[i]));
        g.DrawString(first.ToLocalTime().ToString("HH:mm"), Font, text, plot.Left, plot.Bottom + 8);
        var end = Samples[^1].Time.ToLocalTime().ToString("HH:mm");
        g.DrawString(end, Font, text, plot.Right - g.MeasureString(end, Font).Width, plot.Bottom + 8);
    }
}
