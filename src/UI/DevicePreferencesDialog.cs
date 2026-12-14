using System.Drawing;

namespace BluetoothBatteryTray;

internal sealed class DevicePreferencesDialog : Form
{
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false,
        BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ColumnHeadersHeight = 42, RowTemplate = { Height = 42 },
        BackgroundColor = TrayTheme.Surface, GridColor = TrayTheme.Border,
        EnableHeadersVisualStyles = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, Margin = Padding.Empty
    };
    internal Dictionary<string, DevicePreference> Preferences { get; } = new();

    internal DevicePreferencesDialog(IReadOnlyList<BatteryDevice> devices, Func<string, DevicePreference> get)
    {
        Text = "Настройки устройств";
        TrayTheme.Apply(this, 840, Math.Clamp(210 + Math.Min(devices.Count, 8) * 42, 290, 550), 640, 300);
        TrayTheme.ApplyScrollTheme(grid);
        foreach (Control child in grid.Controls)
            if (child is ScrollBar) TrayTheme.ApplyScrollTheme(child);
        grid.ControlAdded += (_, e) => { if (e.Control is ScrollBar bar) TrayTheme.ApplyScrollTheme(bar); };
        grid.DefaultCellStyle.BackColor = TrayTheme.Surface;
        grid.DefaultCellStyle.ForeColor = TrayTheme.Text;
        grid.DefaultCellStyle.SelectionBackColor = TrayTheme.Elevated;
        grid.DefaultCellStyle.SelectionForeColor = TrayTheme.Text;
        grid.DefaultCellStyle.Padding = new Padding(8, 3, 8, 3);
        grid.AlternatingRowsDefaultCellStyle.BackColor = TrayTheme.Canvas;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = TrayTheme.Elevated;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = TrayTheme.Text;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
        grid.EditingControlShowing += (_, e) => TrayTheme.Input(e.Control);
        grid.ColumnHeadersDefaultCellStyle.BackColor = TrayTheme.Elevated;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = TrayTheme.Text;
        var headerFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Font = headerFont;
        Disposed += (_, _) => headerFont.Dispose();
        grid.RowHeadersDefaultCellStyle.BackColor = TrayTheme.Elevated;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Устройство", ReadOnly = true, FillWeight = 130 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Название", FillWeight = 135 });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Избранное", FillWeight = 70, FlatStyle = FlatStyle.Flat });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Порог, %", FillWeight = 70 });
        grid.CellPainting += (_, e) =>
        {
            if (SystemInformation.HighContrast || e.RowIndex < 0 || e.ColumnIndex != 2 || e.Graphics is null) return;
            e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            var size = Math.Min(18 * grid.DeviceDpi / 96, Math.Min(e.CellBounds.Width, e.CellBounds.Height) - 6);
            if (size > 0)
                ThemeCheckBox.DrawMark(e.Graphics, new Rectangle(e.CellBounds.Left + (e.CellBounds.Width - size) / 2,
                    e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size), e.Value is true, true);
            e.Handled = true;
        };
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        foreach (var device in devices)
        {
            var preference = get(device.Id);
            var row = grid.Rows[grid.Rows.Add(device.Name, preference.Alias, preference.Favorite, preference.Threshold)];
            row.Tag = device.Id;
        }
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(20, 16, 20, 16),
            ColumnCount = 1, RowCount = 3, BackColor = TrayTheme.Canvas
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        header.Controls.Add(TrayTheme.Label("Ваши устройства", true));
        header.Controls.Add(TrayTheme.Label("Настройте имена, избранное и уведомления"));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(grid, 0, 1);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var save = TrayTheme.Button("Сохранить", true);
        var cancel = TrayTheme.Button("Отмена");
        cancel.DialogResult = DialogResult.Cancel;
        save.Click += (_, _) =>
        {
            grid.EndEdit();
            Preferences.Clear();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (!int.TryParse(Convert.ToString(row.Cells[3].Value), out var threshold) || threshold < 5 || threshold > 50)
                {
                    TrayMessage.Show(this, "Порог должен быть от 5 до 50%."); return;
                }
                var alias = (Convert.ToString(row.Cells[1].Value) ?? "").Trim();
                if (alias.Length > 80) { TrayMessage.Show(this, "Имя не должно превышать 80 символов."); return; }
                Preferences[(string)row.Tag!] = new(alias, row.Cells[2].Value is true, threshold);
            }
            DialogResult = DialogResult.OK;
        };
        footer.Controls.Add(save);
        footer.Controls.Add(cancel);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        AcceptButton = save;
        CancelButton = cancel;
    }
}
