using System.Drawing;

namespace BluetoothBatteryTray;

internal sealed class MonitorSettingsDialog : Form
{
    private readonly NumericUpDown threshold = new() { Minimum = 5, Maximum = 50, Width = 108, Height = 34 };
    private readonly NumericUpDown poll = new() { Minimum = 15, Maximum = 300, Increment = 15, Width = 108, Height = 34 };
    private readonly CheckBox notifications = new() { Text = "Уведомлять о низком заряде", AutoSize = true };
    internal int Threshold => (int)threshold.Value;
    internal int PollSeconds => (int)poll.Value;
    internal bool Notifications => notifications.Checked;

    internal MonitorSettingsDialog(AppSettings settings)
    {
        Text = "Настройки мониторинга";
        TrayTheme.Apply(this, 480, 345, 440, 335);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        threshold.Value = Math.Clamp(settings.LowBatteryThreshold, 5, 50);
        poll.Value = Math.Clamp(settings.PollSeconds, 15, 300);
        notifications.Checked = settings.LowBatteryNotifications;
        notifications.ForeColor = TrayTheme.Text;
        notifications.BackColor = TrayTheme.Surface;
        TrayTheme.Input(threshold);
        TrayTheme.Input(poll);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 18),
            RowCount = 3, ColumnCount = 1, BackColor = TrayTheme.Canvas
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var heading = TrayTheme.Label("Мониторинг заряда", true);
        var subtitle = TrayTheme.Label("Уведомления и частота обновления устройств");
        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        header.Controls.Add(heading);
        header.Controls.Add(subtitle);
        root.Controls.Add(header, 0, 0);

        var body = TrayTheme.Section();
        body.Dock = DockStyle.Fill;
        body.Padding = new Padding(20, 15, 20, 15);
        var settingsLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = TrayTheme.Surface };
        settingsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        settingsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        settingsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        settingsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
        settingsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
        settingsLayout.Controls.Add(notifications, 0, 0);
        settingsLayout.SetColumnSpan(notifications, 2);
        settingsLayout.Controls.Add(TrayTheme.Label("Порог низкого заряда, %"), 0, 1);
        settingsLayout.Controls.Add(threshold, 1, 1);
        settingsLayout.Controls.Add(TrayTheme.Label("Интервал опроса, сек."), 0, 2);
        settingsLayout.Controls.Add(poll, 1, 2);
        root.Controls.Add(body, 0, 1);
        body.Controls.Add(settingsLayout);

        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, BackColor = TrayTheme.Canvas };
        var save = TrayTheme.Button("Сохранить", true);
        save.DialogResult = DialogResult.OK;
        footer.Controls.Add(save);
        var cancel = TrayTheme.Button("Отмена");
        cancel.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(cancel);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        AcceptButton = save;
        CancelButton = cancel;
    }
}

internal sealed class DiagnosticsDialog : Form
{
    internal DiagnosticsDialog(BatteryMonitor monitor, IReadOnlyList<BatteryDevice> devices)
    {
        Text = "Диагностика и история заряда";
        TrayTheme.Apply(this, 800, 570, 600, 450);
        var report = monitor.Export(devices);
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 14),
            BackColor = TrayTheme.Canvas, RowCount = 3, ColumnCount = 1
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));

        root.Controls.Add(TrayTheme.Label("История и диагностика", true), 0, 0);
        var tabs = new TabControl { Dock = DockStyle.Fill, Margin = Padding.Empty, DrawMode = SystemInformation.HighContrast ? TabDrawMode.Normal : TabDrawMode.OwnerDrawFixed, SizeMode = TabSizeMode.Fixed, ItemSize = new Size(160, 34) };
        tabs.DrawItem += (_, e) =>
        {
            var selected = e.Index == tabs.SelectedIndex;
            using var background = new SolidBrush(selected ? TrayTheme.Surface : TrayTheme.Canvas);
            e.Graphics.FillRectangle(background, e.Bounds);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
                selected ? TrayTheme.Accent : TrayTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (selected)
            {
                using var accent = new Pen(TrayTheme.Accent, 2);
                e.Graphics.DrawLine(accent, e.Bounds.Left + 4, e.Bounds.Bottom - 2, e.Bounds.Right - 4, e.Bounds.Bottom - 2);
            }
        };
        var historyTab = new TabPage("История заряда") { BackColor = TrayTheme.Canvas, ForeColor = TrayTheme.Text };
        var reportTab = new TabPage("Диагностика") { BackColor = TrayTheme.Canvas, ForeColor = TrayTheme.Text };
        var historyLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12), BackColor = TrayTheme.Canvas };
        historyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        historyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        historyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        historyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        var selector = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 10) };
        TrayTheme.Input(selector);
        var estimate = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = TrayTheme.Muted, BackColor = TrayTheme.Surface
        };
        var chart = new BatteryHistoryChart { Dock = DockStyle.Fill };
        foreach (var device in devices) selector.Items.Add(device.Name);
        selector.SelectedIndexChanged += (_, _) =>
        {
            if (selector.SelectedIndex < 0 || selector.SelectedIndex >= devices.Count) return;
            var samples = monitor.Samples(devices[selector.SelectedIndex].Id).ToArray();
            chart.Samples = samples;
            var remaining = BatteryMonitor.EstimateRemaining(samples);
            estimate.Text = remaining is TimeSpan time ? $"Оценка автономности: {time.TotalHours:F1} ч (при текущем расходе)" : "Недостаточно данных для прогноза";
            chart.Invalidate();
        };
        historyLayout.Controls.Add(selector, 0, 0);
        historyLayout.Controls.Add(chart, 0, 1);
        historyLayout.Controls.Add(estimate, 0, 2);
        if (devices.Count > 0) selector.SelectedIndex = 0;
        else estimate.Text = "Нет подключённых устройств";
        historyTab.Controls.Add(historyLayout);

        var view = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Text = report, Margin = new Padding(12),
            Font = new Font("Consolas", 10f)
        };
        TrayTheme.Input(view);
        reportTab.Controls.Add(view);
        tabs.TabPages.Add(historyTab);
        tabs.TabPages.Add(reportTab);
        root.Controls.Add(tabs, 0, 1);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            BackColor = TrayTheme.Canvas, Padding = new Padding(0, 8, 0, 0)
        };
        var export = TrayTheme.Button("Экспорт JSON", true);
        export.AutoSize = true;
        export.Click += (_, _) =>
        {
            using var save = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "TrayCharge-diagnostics.json" };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllText(save.FileName, report); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "TrayCharge", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        footer.Controls.Add(export);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
    }
}
