using System.Drawing;

namespace BluetoothBatteryTray;

internal sealed class MonitorSettingsDialog : Form
{
    private readonly NumericUpDown threshold = new() { Minimum = 5, Maximum = 50 };
    private readonly NumericUpDown poll = new() { Minimum = 15, Maximum = 300, Increment = 15 };
    private readonly CheckBox notifications = new() { Text = "Уведомлять о низком заряде", AutoSize = true };
    internal int Threshold => (int)threshold.Value;
    internal int PollSeconds => (int)poll.Value;
    internal bool Notifications => notifications.Checked;

    internal MonitorSettingsDialog(AppSettings settings)
    {
        Text = "Настройки мониторинга";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 230);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        threshold.Value = Math.Clamp(settings.LowBatteryThreshold, 5, 50);
        poll.Value = Math.Clamp(settings.PollSeconds, 15, 300);
        notifications.Checked = settings.LowBatteryNotifications;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
        layout.Controls.Add(notifications);
        layout.Controls.Add(new Label { Text = "Порог заряда (%)", AutoSize = true });
        layout.Controls.Add(threshold);
        layout.Controls.Add(new Label { Text = "Интервал опроса (сек.)", AutoSize = true });
        layout.Controls.Add(poll);
        var save = new Button { Text = "Сохранить", DialogResult = DialogResult.OK, AutoSize = true };
        layout.Controls.Add(save);
        AcceptButton = save;
        Controls.Add(layout);
    }
}

internal sealed class DiagnosticsDialog : Form
{
    internal DiagnosticsDialog(BatteryMonitor monitor, IReadOnlyList<BatteryDevice> devices)
    {
        Text = "Диагностика и история заряда";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(720, 480);
        var report = monitor.Export(devices);
        var view = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Text = report };
        var export = new Button { Text = "Экспорт JSON", Dock = DockStyle.Bottom, Height = 40 };
        export.Click += (_, _) =>
        {
            using var save = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "TrayCharge-diagnostics.json" };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllText(save.FileName, report); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "TrayCharge", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        Controls.Add(view);
        Controls.Add(export);
    }
}
