using System.Drawing;

namespace BluetoothBatteryTray;

internal sealed class MonitorSettingsDialog : Form
{
    private readonly NumberStepper threshold = new(5, 50, 1) { AccessibleName = "Порог низкого заряда" };
    private readonly NumberStepper poll = new(15, 300, 15) { AccessibleName = "Интервал опроса" };
    private readonly CheckBox notifications = new() { Text = "Уведомлять о низком заряде", AutoSize = true };
    internal int Threshold => (int)threshold.Value;
    internal int PollSeconds => (int)poll.Value;
    internal bool Notifications => notifications.Checked;

    internal MonitorSettingsDialog(AppSettings settings)
    {
        Text = "Настройки мониторинга";
        TrayTheme.Apply(this, 480, 320, 440, 310);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        threshold.Value = Math.Clamp(settings.LowBatteryThreshold, 5, 50);
        poll.Value = Math.Clamp(settings.PollSeconds, 15, 300);
        notifications.Checked = settings.LowBatteryNotifications;
        notifications.ForeColor = TrayTheme.Text;
        notifications.BackColor = TrayTheme.Surface;
        TrayTheme.Input(threshold);
        TrayTheme.Input(poll);
        notifications.Anchor = AnchorStyles.Left;
        notifications.FlatStyle = FlatStyle.Flat;
        notifications.FlatAppearance.CheckedBackColor = TrayTheme.Elevated;
        notifications.FlatAppearance.BorderColor = TrayTheme.Border;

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
        threshold.Anchor = poll.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        settingsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        settingsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
        settingsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
        settingsLayout.Controls.Add(notifications, 0, 0);
        settingsLayout.SetColumnSpan(notifications, 2);
        var thresholdLabel = TrayTheme.Label("Порог низкого заряда, %");
        thresholdLabel.Anchor = AnchorStyles.Left;
        settingsLayout.Controls.Add(thresholdLabel, 0, 1);
        settingsLayout.Controls.Add(threshold, 1, 1);
        var pollLabel = TrayTheme.Label("Интервал опроса, сек.");
        pollLabel.Anchor = AnchorStyles.Left;
        settingsLayout.Controls.Add(pollLabel, 0, 2);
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
        var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tabs.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        tabs.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var navigation = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        var historyButton = TrayTheme.Button("История заряда", true);
        var reportButton = TrayTheme.Button("Диагностика");
        historyButton.Width = reportButton.Width = 160;
        navigation.Controls.Add(historyButton);
        navigation.Controls.Add(reportButton);
        var content = new Panel { Dock = DockStyle.Fill, BackColor = TrayTheme.Surface, Margin = Padding.Empty };
        var historyTab = new Panel { Dock = DockStyle.Fill };
        var reportTab = new Panel { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(12) };
        void SelectPage(bool history)
        {
            historyTab.Visible = history;
            reportTab.Visible = !history;
            TrayTheme.SetButtonAccent(historyButton, history);
            TrayTheme.SetButtonAccent(reportButton, !history);
        }
        historyButton.Click += (_, _) => SelectPage(true);
        reportButton.Click += (_, _) => SelectPage(false);
        tabs.Controls.Add(navigation, 0, 0);
        tabs.Controls.Add(content, 0, 1);
        content.Controls.Add(historyTab);
        content.Controls.Add(reportTab);
        var historyLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12), BackColor = TrayTheme.Canvas };
        historyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        historyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        historyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        historyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        var selector = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 10) };
        TrayTheme.Input(selector);
        selector.FlatStyle = FlatStyle.Flat;
        if (!SystemInformation.HighContrast)
        {
            selector.DrawMode = DrawMode.OwnerDrawFixed;
            selector.ItemHeight = Math.Max(selector.Font.Height + 6, 24 * DeviceDpi / 96);
            selector.DrawItem += (_, e) =>
            {
                var selected = (e.State & DrawItemState.Selected) != 0;
                using var background = new SolidBrush(selected ? TrayTheme.Elevated : TrayTheme.Surface);
                e.Graphics.FillRectangle(background, e.Bounds);
                if (e.Index >= 0 && e.Index < selector.Items.Count)
                    TextRenderer.DrawText(e.Graphics, selector.GetItemText(selector.Items[e.Index]), e.Font ?? selector.Font,
                        Rectangle.Inflate(e.Bounds, -6, 0), selected ? TrayTheme.Accent : TrayTheme.Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.DrawFocusRectangle();
            };
        }
        selector.Enabled = devices.Count > 0;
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
        view.BorderStyle = BorderStyle.None;
        reportTab.Controls.Add(view);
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
            catch (Exception ex) { TrayMessage.Show(this, ex.Message, "TrayCharge", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        footer.Controls.Add(export);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
    }
}
