using System.Drawing;

namespace BluetoothBatteryTray;

// A standard accessible button and keyboard-navigable menu replace the native
// ComboBox chrome, while keeping selection state independent of display names.
internal sealed class DeviceSelector : UserControl
{
    private readonly string[] names;
    private readonly Button button;
    private readonly ContextMenuStrip menu;
    private int selectedIndex = -1;

    internal event EventHandler? SelectedIndexChanged;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (value < -1 || value >= names.Length) throw new ArgumentOutOfRangeException(nameof(value));
            if (selectedIndex == value) return;
            selectedIndex = value;
            button.Text = value < 0 ? "Нет устройств" : names[value];
            button.AccessibleDescription = button.Text;
            for (var i = 0; i < menu.Items.Count; i++)
                if (menu.Items[i] is ToolStripMenuItem item) item.Checked = i == value;
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal DeviceSelector(string[] names)
    {
        this.names = names;
        button = TrayTheme.Button("Нет устройств");
        button.Dock = DockStyle.Fill;
        button.MinimumSize = Size.Empty;
        button.TextAlign = ContentAlignment.MiddleLeft;
        button.Padding = new Padding(10, 0, 30, 0);
        button.AutoEllipsis = true;
        button.UseMnemonic = false;
        button.AccessibleName = "Выбрать устройство";
        button.Enabled = names.Length > 0;
        menu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = false };
        TrayMenuStyle.Apply(menu);
        for (var i = 0; i < names.Length; i++)
        {
            var index = i;
            var item = new ToolStripMenuItem(names[i].Replace("&", "&&"));
            item.Click += (_, _) => SelectedIndex = index;
            menu.Items.Add(item);
        }
        button.Paint += (_, e) =>
        {
            var scale = button.DeviceDpi / 96f;
            var x = button.ClientSize.Width - 16 * scale;
            var y = button.ClientSize.Height / 2f;
            using var pen = new Pen(button.Enabled ? TrayTheme.Text : TrayTheme.Muted, Math.Max(1f, 1.5f * scale));
            e.Graphics.DrawLines(pen, new PointF[] { new(x - 4 * scale, y - 2 * scale), new(x, y + 2 * scale), new(x + 4 * scale, y - 2 * scale) });
        };
        button.Click += (_, _) => OpenMenu();
        button.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
            {
                OpenMenu();
                e.SuppressKeyPress = true;
            }
        };
        Controls.Add(button);
    }

    private void OpenMenu()
    {
        if (names.Length == 0 || menu.Visible) return;
        menu.MinimumSize = new Size(button.Width, 0);
        menu.Show(button, new Point(0, button.Height));
        if (selectedIndex >= 0) menu.Items[selectedIndex].Select();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) menu.Dispose();
        base.Dispose(disposing);
    }
}
