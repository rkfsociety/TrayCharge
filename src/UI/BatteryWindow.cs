using System.Drawing.Drawing2D;

namespace BluetoothBatteryTray;

// The dashboard is independent of the Bluetooth and radio readers.
// Native controls retain keyboard navigation and accessible text.
internal sealed partial class BatteryWindow : Form
{
    private static Color Canvas => TrayTheme.Canvas;
    private static Color Surface => TrayTheme.Surface;
    private static Color Border => TrayTheme.Border;
    private static Color Ink => TrayTheme.Text;
    private static Color Muted => TrayTheme.Muted;
    private static Color Mint => TrayTheme.Accent;
    private static Color Amber => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(255, 195, 106);
    private static Color Rose => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(255, 130, 146);
    private readonly List<Font> ownedFonts = new();
    private readonly Font smallFont;
    private readonly Font nameFont;
    private readonly Font valueFont;
    private readonly Font titleFont;
    private readonly DeviceListViewport cards;
    private readonly Label totalValue;
    private readonly Label lowValue;
    private readonly Label unknownValue;
    private readonly TableLayoutPanel footer;
    private readonly TableLayoutPanel root;
    private readonly Label statusLabel;
    private readonly Label detailLabel;
    private readonly Button refreshButton;
    private readonly ToolTip tips = new();
    private BatteryDevice[]? lastDevices;
    private DateTime? lastUpdated;
    private string? lastError;
    private bool refreshing;
    private bool compactMode;
    private Size expandedSize;

    public event EventHandler? RefreshRequested;

    public BatteryWindow()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"TrayCharge v{ApplicationUpdater.CurrentVersion}";
        Icon = Program.ApplicationIcon;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(480, 420);
        ClientSize = new Size(600, 550);
        customChrome = !SystemInformation.HighContrast;
        if (customChrome)
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            Padding = new Padding(7);
        }
        ShowInTaskbar = true;
        BackColor = Canvas;
        ForeColor = Ink;

        smallFont = OwnFont(10);
        nameFont = OwnFont(12, FontStyle.Bold);
        valueFont = OwnFont(22, FontStyle.Bold);
        titleFont = OwnFont(22, FontStyle.Bold);
        Font = smallFont;

        root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Canvas, Padding = new Padding(14, 4, 14, 6),
            ColumnCount = 1, RowCount = 6, Margin = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, customChrome ? 36 : 0));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        if (customChrome)
            root.Controls.Add(CreateTitleBar(), 0, 0);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.Controls.Add(LabelFor("Заряд устройств", titleFont, Ink), 0, 0);
        header.Controls.Add(LabelFor("Bluetooth и USB-приёмники", smallFont, Muted), 0, 1);
        refreshButton = new StyledButton()
        {
            Text = "Обновить", AccessibleName = "Обновить список устройств",
            Dock = DockStyle.Fill, Margin = new Padding(8, 12, 0, 12),
            FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = Ink,
            Cursor = Cursors.Hand, UseVisualStyleBackColor = false
        };
        refreshButton.FlatAppearance.BorderColor = Border;
        refreshButton.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        header.Controls.Add(refreshButton, 1, 0);
        header.SetRowSpan(refreshButton, 2);
        root.Controls.Add(header, 0, 1);

        var summary = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty
        };
        for (var i = 0; i < 3; i++)
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        totalValue = AddMetric(summary, 0, "Подключено", Mint);
        lowValue = AddMetric(summary, 1, "Низкий заряд", Rose);
        unknownValue = AddMetric(summary, 2, "Нет данных", Muted);
        root.Controls.Add(summary, 0, 2);
        root.Controls.Add(LabelFor("Подключённые устройства", nameFont, Ink), 0, 3);

        cards = new DeviceListViewport
        {
            Dock = DockStyle.Fill, BackColor = Canvas, Margin = Padding.Empty,
            AccessibleName = "Список подключённых устройств", TabIndex = 0
        };
        root.Controls.Add(cards, 0, 4);

        footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        statusLabel = LabelFor("", smallFont, Ink);
        detailLabel = LabelFor("", smallFont, Muted);
        footer.Controls.Add(statusLabel, 0, 0);
        footer.Controls.Add(detailLabel, 0, 1);
        root.Controls.Add(footer, 0, 5);
        Controls.Add(root);

        RenderDevices(Array.Empty<BatteryDevice>(), "Получение данных...", "TrayCharge проверяет подключённые устройства.");
        UpdateFooter();
    }

    internal void SetCompactMode(bool compact)
    {
        if (compactMode == compact) return;
        compactMode = compact;
        SuspendLayout();
        try
        {
            if (compact)
            {
                expandedSize = ClientSize;
                MinimumSize = new Size(S(360), S(230));
                root.RowStyles[1].Height = S(64);
                root.RowStyles[2].Height = 0;
                root.RowStyles[3].Height = 0;
                root.GetControlFromPosition(0, 2)!.Visible = false;
                root.GetControlFromPosition(0, 3)!.Visible = false;
                ClientSize = new Size(S(420), S(300));
            }
            else
            {
                MinimumSize = new Size(S(480), S(420));
                root.RowStyles[2].Height = S(72);
                root.RowStyles[3].Height = S(32);
                root.GetControlFromPosition(0, 2)!.Visible = true;
                root.GetControlFromPosition(0, 3)!.Visible = true;
                ClientSize = expandedSize;
            }
        }
        finally { ResumeLayout(true); }
    }

    private Font OwnFont(float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font("Segoe UI", size, style, GraphicsUnit.Point);
        ownedFonts.Add(font);
        return font;
    }

    private static Label LabelFor(string text, Font font, Color color,
        ContentAlignment alignment = ContentAlignment.MiddleLeft) => new()
    {
        Text = text, Font = font, ForeColor = color, BackColor = Color.Transparent,
        Dock = DockStyle.Fill, TextAlign = alignment, AutoEllipsis = true, Margin = Padding.Empty
    };

    private Label AddMetric(TableLayoutPanel parent, int column, string caption, Color color)
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 2, column == 2 ? 0 : 8, 2), Padding = new Padding(12, 4, 12, 4) };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty,
            BackColor = Color.Transparent
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        var value = LabelFor("—", valueFont, color);
        value.AccessibleName = caption;
        layout.Controls.Add(value, 0, 0);
        layout.Controls.Add(LabelFor(caption, smallFont, Muted), 0, 1);
        card.Controls.Add(layout);
        parent.Controls.Add(card, column, 0);
        return value;
    }

    public void SetRefreshing(bool isRefreshing)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetRefreshing(isRefreshing));
            return;
        }

        refreshing = isRefreshing;
        refreshButton.Enabled = !isRefreshing;
        refreshButton.Text = isRefreshing ? "Обновление..." : "Обновить";
        UpdateFooter();
    }

    public void SetDevices(IReadOnlyList<BatteryDevice> devices)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetDevices(devices));
            return;
        }

        var sorted = devices.ToArray();
        if (lastDevices is null || !lastDevices.SequenceEqual(sorted))
            RenderDevices(sorted, "Нет подключённых устройств", "Подключите Bluetooth-устройство или USB-приёмник.");

        lastDevices = sorted;
        lastUpdated = DateTime.Now;
        lastError = null;
        totalValue.Text = sorted.Length.ToString();
        lowValue.Text = sorted.Count(device => device.BatteryLevel is <= 20).ToString();
        unknownValue.Text = sorted.Count(device => device.BatteryLevel is null).ToString();
        UpdateFooter();
    }

    public void SetError(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetError(message));
            return;
        }

        lastError = message;
        if (lastDevices is null)
            RenderDevices(Array.Empty<BatteryDevice>(), "Не удалось получить данные", "Повторите обновление списка устройств.");
        UpdateFooter();
    }

    private void UpdateFooter()
    {
        footer.Visible = lastError is not null;
        root.RowStyles[5].Height = lastError is not null ? S(46) : 0;
        statusLabel.ForeColor = lastError is not null ? Rose : Ink;
        statusLabel.Text = refreshing ? "Обновление данных..." :
            lastError is not null ? (lastUpdated.HasValue ? "Ошибка обновления · показаны прошлые данные" : "Ошибка обновления") :
            lastUpdated.HasValue ? $"Обновлено: {lastUpdated:dd.MM.yyyy HH:mm:ss}" : "Ожидание данных";
        detailLabel.Text = lastError ?? string.Empty;
        tips.SetToolTip(detailLabel, lastError);
        tips.SetToolTip(statusLabel, statusLabel.Text);
    }

    private int S(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    private void RenderDevices(BatteryDevice[] devices, string emptyTitle, string emptyDescription)
    {
        var sameDevices = lastDevices is not null && lastDevices.Select(device => device.Id)
            .SequenceEqual(devices.Select(device => device.Id), StringComparer.OrdinalIgnoreCase);
        tips.RemoveAll();
        var newCards = new List<Control>();
        if (devices.Length == 0)
        {
            var empty = new CardPanel { Height = S(108), Margin = new Padding(0, 0, 0, S(8)), Padding = new Padding(S(14)) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Color.Transparent };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            layout.Controls.Add(LabelFor(emptyTitle, nameFont, Ink, ContentAlignment.MiddleCenter), 0, 0);
            layout.Controls.Add(LabelFor(emptyDescription, smallFont, Muted, ContentAlignment.MiddleCenter), 0, 1);
            empty.Controls.Add(layout);
            newCards.Add(empty);
        }
        else
        {
            foreach (var device in devices)
                newCards.Add(CreateDeviceCard(device));
        }
        cards.ReplaceCards(newCards, sameDevices);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (cards is not null && cards.Visible && cards.RectangleToScreen(cards.ClientRectangle).Contains(Cursor.Position)
            && e is not HandledMouseEventArgs { Handled: true })
        {
            cards.ScrollWheel(e.Delta);
            if (e is HandledMouseEventArgs handled)
                handled.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }

    private Control CreateDeviceCard(BatteryDevice device)
    {
        var level = device.BatteryLevel;
        var accent = level switch { null => Muted, <= 20 => Rose, <= 50 => Amber, _ => Mint };
        var state = level switch { null => "Нет данных", <= 20 => "Низкий заряд", <= 50 => "Средний заряд", _ => "Хороший заряд" };
        var card = new CardPanel
        {
            Height = S(98), Margin = new Padding(0, 0, 0, S(8)), Padding = new Padding(S(12)),
            AccessibleName = $"{device.Name}, {device.Kind}, {level?.ToString() ?? "нет данных"}{(level.HasValue ? "%" : "")}"
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, BackColor = Color.Transparent,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(44)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(126)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 20));

        var glyph = new DeviceGlyph(device.DeviceType) { BackColor = Surface, Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(8), 0) };
        layout.Controls.Add(glyph, 0, 0);
        layout.SetRowSpan(glyph, 2);
        var name = LabelFor(device.Name, nameFont, Ink);
        layout.Controls.Add(name, 1, 0);
        tips.SetToolTip(name, device.Name);
        var type = LabelFor($"{TypeName(device.DeviceType)} · {device.Kind}", smallFont, Muted);
        layout.Controls.Add(type, 1, 1);
        tips.SetToolTip(type, type.Text);
        layout.Controls.Add(LabelFor(level.HasValue ? $"{level}%" : "—", valueFont, accent, ContentAlignment.MiddleRight), 2, 0);
        var stateLabel = LabelFor(state, smallFont, accent, ContentAlignment.MiddleRight);
        layout.Controls.Add(stateLabel, 2, 1);
        tips.SetToolTip(stateLabel, state);
        var meter = new BatteryMeter(level, accent) { BackColor = Surface, Dock = DockStyle.Fill, Margin = new Padding(0, S(4), 0, S(2)) };
        layout.Controls.Add(meter, 0, 2);
        layout.SetColumnSpan(meter, 3);
        card.Controls.Add(layout);
        return card;
    }

    private static string TypeName(BluetoothDeviceType type) => type switch
    {
        BluetoothDeviceType.Headphones => "Наушники",
        BluetoothDeviceType.Mouse => "Мышь",
        BluetoothDeviceType.Keyboard => "Клавиатура",
        BluetoothDeviceType.GameController => "Геймпад",
        BluetoothDeviceType.Speaker => "Колонка",
        BluetoothDeviceType.Phone => "Телефон",
        BluetoothDeviceType.Watch => "Часы",
        _ => "Устройство"
    };

    private static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        radius = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2);
        if (radius <= 0)
            return path;
        var d = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class CardPanel : Panel
    {
        public CardPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Surface;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using var canvasBrush = new SolidBrush(Canvas);
            e.Graphics.FillRectangle(canvasBrush, e.ClipRectangle);
            if (Width < 2 || Height < 2)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 12f * DeviceDpi / 96f);
            using var fill = new SolidBrush(Surface);
            using var edge = new Pen(Border);
            e.Graphics.FillPath(fill, shape);
            e.Graphics.DrawPath(edge, shape);
        }
    }

    private sealed class BatteryMeter(int? level, Color accent) : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width <= 0 || Height <= 0)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var track = Rounded(new RectangleF(0, 0, Width, Height), Height / 2f);
            using var trackBrush = new SolidBrush(SystemInformation.HighContrast ? Surface : Border);
            e.Graphics.FillPath(trackBrush, track);
            if (SystemInformation.HighContrast)
            {
                using var outline = new Pen(Ink);
                e.Graphics.DrawPath(outline, track);
            }
            if (level is not int value || value <= 0)
                return;
            var fillWidth = Math.Min(Width, Width * Math.Clamp(value, 0, 100) / 100f);
            using var fill = Rounded(new RectangleF(0, 0, fillWidth, Height), Height / 2f);
            using var fillBrush = new SolidBrush(accent);
            e.Graphics.FillPath(fillBrush, fill);
        }
    }

    private sealed class DeviceGlyph(BluetoothDeviceType type) : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width <= 0 || Height <= 0)
                return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var size = Math.Min(Width, Height);
            g.TranslateTransform((Width - size) / 2f, (Height - size) / 2f);
            g.ScaleTransform(size / 32f, size / 32f);
            using var tile = Rounded(new RectangleF(0, 0, 32, 32), 8);
            using var background = new SolidBrush(SystemInformation.HighContrast ? Surface : Color.FromArgb(46, 61, 76));
            g.FillPath(background, tile);
            if (SystemInformation.HighContrast)
            {
                using var outline = new Pen(Ink);
                g.DrawPath(outline, tile);
            }
            using var pen = new Pen(type == BluetoothDeviceType.Mouse ? Mint : Ink, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (type)
            {
                case BluetoothDeviceType.Headphones:
                    g.DrawArc(pen, 7, 6, 18, 19, 180, 180);
                    g.DrawLine(pen, 7, 15, 7, 22);
                    g.DrawLine(pen, 25, 15, 25, 22);
                    g.DrawRectangle(pen, 7, 16, 5, 9);
                    g.DrawRectangle(pen, 20, 16, 5, 9);
                    break;
                case BluetoothDeviceType.Mouse:
                    using (var mouse = Rounded(new RectangleF(9, 5, 14, 22), 7))
                        g.DrawPath(pen, mouse);
                    g.DrawLine(pen, 16, 6, 16, 13);
                    g.DrawLine(pen, 10, 14, 22, 14);
                    break;
                case BluetoothDeviceType.Keyboard:
                    g.DrawRectangle(pen, 5, 10, 22, 13);
                    for (var y = 14; y <= 18; y += 4)
                        for (var x = 9; x <= 23; x += 4)
                            g.DrawLine(pen, x, y, x + 1, y);
                    break;
                case BluetoothDeviceType.GameController:
                    using (var controller = Rounded(new RectangleF(5, 10, 22, 13), 6))
                        g.DrawPath(pen, controller);
                    g.DrawLine(pen, 10, 16, 16, 16);
                    g.DrawLine(pen, 13, 13, 13, 19);
                    g.DrawEllipse(pen, 20, 14, 2, 2);
                    g.DrawEllipse(pen, 23, 18, 2, 2);
                    break;
                case BluetoothDeviceType.Speaker:
                    g.DrawRectangle(pen, 9, 5, 14, 22);
                    g.DrawEllipse(pen, 13, 9, 6, 6);
                    g.DrawEllipse(pen, 12, 17, 8, 8);
                    break;
                case BluetoothDeviceType.Phone:
                    using (var phone = Rounded(new RectangleF(9, 4, 14, 24), 3))
                        g.DrawPath(pen, phone);
                    g.DrawLine(pen, 14, 24, 18, 24);
                    break;
                case BluetoothDeviceType.Watch:
                    g.DrawLine(pen, 13, 3, 13, 8);
                    g.DrawLine(pen, 19, 3, 19, 8);
                    g.DrawLine(pen, 13, 24, 13, 29);
                    g.DrawLine(pen, 19, 24, 19, 29);
                    g.DrawEllipse(pen, 8, 8, 16, 16);
                    g.DrawLine(pen, 16, 12, 16, 16);
                    g.DrawLine(pen, 16, 16, 19, 18);
                    break;
                default:
                    g.DrawRectangle(pen, 8, 9, 15, 14);
                    g.DrawLine(pen, 24, 14, 24, 18);
                    g.DrawLine(pen, 12, 16, 19, 16);
                    break;
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;
        tips.Dispose();
        foreach (var font in ownedFonts)
            font.Dispose();
        ownedFonts.Clear();
    }
}
