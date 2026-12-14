using System.Drawing;

namespace BluetoothBatteryTray;

internal sealed class DevicePreferencesDialog : Form
{
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    internal Dictionary<string, DevicePreference> Preferences { get; } = new();

    internal DevicePreferencesDialog(IReadOnlyList<BatteryDevice> devices, Func<string, DevicePreference> get)
    {
        Text = "Настройки устройств";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 420);
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Устройство", ReadOnly = true });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Имя" });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Избранное" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Порог (%)" });
        foreach (var device in devices)
        {
            var preference = get(device.Id);
            var row = grid.Rows[grid.Rows.Add(device.Name, preference.Alias, preference.Favorite, preference.Threshold)];
            row.Tag = device.Id;
        }
        var save = new Button { Text = "Сохранить", Dock = DockStyle.Bottom, Height = 40 };
        save.Click += (_, _) =>
        {
            grid.EndEdit();
            Preferences.Clear();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (!int.TryParse(Convert.ToString(row.Cells[3].Value), out var threshold) || threshold < 5 || threshold > 50)
                {
                    MessageBox.Show(this, "Порог должен быть от 5 до 50%."); return;
                }
                var alias = (Convert.ToString(row.Cells[1].Value) ?? "").Trim();
                if (alias.Length > 80) { MessageBox.Show(this, "Имя не должно превышать 80 символов."); return; }
                Preferences[(string)row.Tag!] = new(alias, row.Cells[2].Value is true, threshold);
            }
            DialogResult = DialogResult.OK;
        };
        Controls.Add(grid);
        Controls.Add(save);
    }
}
