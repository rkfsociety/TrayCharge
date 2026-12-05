using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using Windows.Devices.Bluetooth;

namespace BluetoothBatteryTray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly Dictionary<string, DeviceTrayIcon> deviceTrayIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly NotifyIcon emptyStateIcon;
    private readonly ContextMenuStrip emptyStateMenu;
    private readonly ToolStripMenuItem statusItem;
    private readonly ToolStripMenuItem refreshItem;
    private readonly System.Windows.Forms.Timer refreshTimer;
    private readonly BatteryWindow window;
    private bool isRefreshing;
    private bool isShuttingDown;

    public TrayApplicationContext()
    {
        window = new BatteryWindow();
        statusItem = new ToolStripMenuItem("Получение данных...") { Enabled = false };
        refreshItem = new ToolStripMenuItem("Обновить сейчас", null, async (_, _) => await RefreshAsync());

        emptyStateMenu = CreateMenu(statusItem, refreshItem);
        emptyStateIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Bluetooth Battery",
            ContextMenuStrip = emptyStateMenu,
            Visible = true
        };
        emptyStateIcon.DoubleClick += (_, _) => ShowWindow();

        refreshTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        refreshTimer.Tick += async (_, _) => await RefreshAsync();
        refreshTimer.Start();

        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (isShuttingDown || isRefreshing)
            return;

        isRefreshing = true;
        SetRefreshEnabled(false);
        statusItem.Text = "Обновление...";

        try
        {
            var devices = await BluetoothBatteryReader.ReadAsync();
            if (isShuttingDown)
                return;

            window.SetDevices(devices);
            UpdateTrayStatus(devices);
        }
        catch (Exception exception)
        {
            if (isShuttingDown)
                return;

            window.SetError(exception.Message);
            statusItem.Text = "Не удалось получить данные";
            emptyStateIcon.Text = "Bluetooth Battery: ошибка обновления";
            emptyStateIcon.Visible = deviceTrayIcons.Count == 0;
        }
        finally
        {
            isRefreshing = false;
            if (!isShuttingDown)
                SetRefreshEnabled(true);
        }
    }

    private void UpdateTrayStatus(IReadOnlyList<BluetoothBattery> devices)
    {
        var currentDeviceIds = devices.Select(device => device.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, trayIcon) in deviceTrayIcons.ToArray())
        {
            if (currentDeviceIds.Contains(id))
                continue;

            trayIcon.Dispose();
            deviceTrayIcons.Remove(id);
        }

        foreach (var device in devices)
        {
            if (deviceTrayIcons.TryGetValue(device.Id, out var trayIcon))
            {
                trayIcon.Update(device);
            }
            else
            {
                trayIcon = CreateDeviceTrayIcon(device);
                deviceTrayIcons.Add(device.Id, trayIcon);
            }
        }

        if (devices.Count == 0)
        {
            statusItem.Text = "Подключённых устройств не найдено";
            emptyStateIcon.Text = "Bluetooth Battery: нет устройств";
            emptyStateIcon.Visible = true;
            return;
        }

        statusItem.Text = $"Подключено устройств: {devices.Count}";
        emptyStateIcon.Visible = false;
    }

    private static string TrimNotifyText(string text) => text.Length <= 63 ? text : text[..60] + "...";

    private ContextMenuStrip CreateMenu(ToolStripMenuItem deviceStatus, ToolStripMenuItem deviceRefresh)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(deviceStatus);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Открыть список", null, (_, _) => ShowWindow()));
        menu.Items.Add(deviceRefresh);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Выход", null, (_, _) => ExitApplication()));
        return menu;
    }

    private DeviceTrayIcon CreateDeviceTrayIcon(BluetoothBattery device)
    {
        var deviceStatus = new ToolStripMenuItem { Enabled = false };
        var deviceRefresh = new ToolStripMenuItem("Обновить сейчас", null, async (_, _) => await RefreshAsync())
        {
            Enabled = !isRefreshing
        };
        var menu = CreateMenu(deviceStatus, deviceRefresh);
        return new DeviceTrayIcon(device, menu, deviceStatus, deviceRefresh, ShowWindow);
    }

    private void SetRefreshEnabled(bool enabled)
    {
        refreshItem.Enabled = enabled;
        foreach (var trayIcon in deviceTrayIcons.Values)
            trayIcon.RefreshItem.Enabled = enabled;
    }

    private void ShowWindow()
    {
        window.Show();
        window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    private void ExitApplication()
    {
        if (isShuttingDown)
            return;

        isShuttingDown = true;
        refreshTimer.Stop();
        DisposeDeviceTrayIcons();
        emptyStateIcon.Visible = false;
        emptyStateIcon.Dispose();
        emptyStateMenu.Dispose();
        window.Dispose();
        Application.Exit();
    }

    private void DisposeDeviceTrayIcons()
    {
        foreach (var trayIcon in deviceTrayIcons.Values)
            trayIcon.Dispose();

        deviceTrayIcons.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            isShuttingDown = true;
            refreshTimer.Stop();
            refreshTimer.Dispose();
            DisposeDeviceTrayIcons();
            emptyStateIcon.Dispose();
            emptyStateMenu.Dispose();
            window.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class DeviceTrayIcon : IDisposable
    {
        private readonly NotifyIcon notifyIcon;
        private readonly ContextMenuStrip menu;
        private Icon batteryIcon;
        private int? displayedBatteryLevel;

        public DeviceTrayIcon(
            BluetoothBattery device,
            ContextMenuStrip menu,
            ToolStripMenuItem statusItem,
            ToolStripMenuItem refreshItem,
            Action openWindow)
        {
            this.menu = menu;
            StatusItem = statusItem;
            RefreshItem = refreshItem;
            batteryIcon = CreateBatteryIcon(device.BatteryLevel);
            displayedBatteryLevel = device.BatteryLevel;
            notifyIcon = new NotifyIcon
            {
                Icon = batteryIcon,
                Text = BuildDeviceTooltip(device),
                ContextMenuStrip = menu,
                Visible = true
            };
            notifyIcon.DoubleClick += (_, _) => openWindow();
            UpdateStatus(device);
        }

        public ToolStripMenuItem StatusItem { get; }
        public ToolStripMenuItem RefreshItem { get; }

        public void Update(BluetoothBattery device)
        {
            if (displayedBatteryLevel != device.BatteryLevel)
            {
                var updatedIcon = CreateBatteryIcon(device.BatteryLevel);
                notifyIcon.Icon = updatedIcon;
                batteryIcon.Dispose();
                batteryIcon = updatedIcon;
                displayedBatteryLevel = device.BatteryLevel;
            }

            notifyIcon.Text = BuildDeviceTooltip(device);
            UpdateStatus(device);
        }

        public void Dispose()
        {
            notifyIcon.Visible = false;
            notifyIcon.Dispose();
            menu.Dispose();
            batteryIcon.Dispose();
        }

        private void UpdateStatus(BluetoothBattery device)
        {
            var level = device.BatteryLevel is int battery ? $"{battery}%" : "Нет данных";
            StatusItem.Text = $"{device.Name}: {level}";
        }
    }

    private static string BuildDeviceTooltip(BluetoothBattery device)
    {
        var level = device.BatteryLevel is int battery ? $"{battery}%" : "нет данных";
        return TrimNotifyText($"{device.Name}: {level}");
    }

    private static Icon CreateBatteryIcon(int? batteryLevel)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            var batteryBody = new Rectangle(5, 9, 21, 14);
            using var darkOutline = new Pen(Color.Black, 3);
            using var lightOutline = new Pen(Color.White, 1.5f);
            graphics.DrawRectangle(darkOutline, batteryBody);
            graphics.DrawRectangle(lightOutline, batteryBody);
            graphics.FillRectangle(Brushes.White, 26, 13, 3, 6);

            var fillWidth = batteryLevel is int level
                ? (int)Math.Round(15 * Math.Clamp(level, 0, 100) / 100d)
                : 4;
            var fillColor = batteryLevel switch
            {
                <= 20 => Color.FromArgb(245, 70, 70),
                <= 50 => Color.FromArgb(255, 190, 60),
                null => Color.Silver,
                _ => Color.FromArgb(100, 220, 120)
            };
            using var chargeBrush = new SolidBrush(fillColor);
            if (fillWidth > 0)
                graphics.FillRectangle(chargeBrush, 8, 12, fillWidth, 8);
        }

        var iconHandle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(iconHandle);
            return (Icon)icon.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(iconHandle);
        }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", EntryPoint = "DestroyIcon", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(IntPtr iconHandle);
    }
}

internal sealed class BatteryWindow : Form
{
    private readonly ListView devicesList;
    private readonly Label updatedLabel;
    private readonly Label errorLabel;

    public BatteryWindow()
    {
        Text = "Bluetooth Battery";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new System.Drawing.Size(520, 300);
        Size = new System.Drawing.Size(700, 420);
        ShowInTaskbar = true;

        var title = new Label
        {
            Text = "Подключённые беспроводные устройства",
            Dock = DockStyle.Top,
            Height = 42,
            Font = new Font(Font, FontStyle.Bold),
            Padding = new Padding(12, 12, 0, 0)
        };

        devicesList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false
        };
        devicesList.Columns.Add("Устройство", 300);
        devicesList.Columns.Add("Тип", 120);
        devicesList.Columns.Add("Заряд", 120);

        errorLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 38,
            ForeColor = Color.DarkRed,
            Padding = new Padding(12, 8, 0, 0),
            AutoEllipsis = true
        };
        updatedLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            Padding = new Padding(12, 6, 0, 0),
            ForeColor = Color.DimGray
        };

        Controls.Add(devicesList);
        Controls.Add(updatedLabel);
        Controls.Add(errorLabel);
        Controls.Add(title);
    }

    public void SetDevices(IReadOnlyList<BluetoothBattery> devices)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetDevices(devices));
            return;
        }

        devicesList.BeginUpdate();
        devicesList.Items.Clear();
        foreach (var device in devices.OrderBy(device => device.Name))
        {
            var level = device.BatteryLevel is int battery ? $"{battery}%" : "Нет данных";
            var item = new ListViewItem(device.Name);
            item.SubItems.Add(device.Kind);
            item.SubItems.Add(level);
            devicesList.Items.Add(item);
        }
        devicesList.EndUpdate();
        errorLabel.Text = string.Empty;
        updatedLabel.Text = $"Обновлено: {DateTime.Now:dd.MM.yyyy HH:mm:ss}. Автообновление — каждую минуту.";
    }

    public void SetError(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetError(message));
            return;
        }

        errorLabel.Text = $"Ошибка: {message}";
        updatedLabel.Text = "Проверьте подключение Bluetooth и повторите обновление.";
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
}

internal sealed record BluetoothBattery(string Id, string Name, string Kind, int? BatteryLevel);

internal static class BluetoothBatteryReader
{
    private static readonly string[] BatteryProperties =
    {
        "System.Devices.BatteryLife",
        "System.Devices.Aep.IsConnected"
    };

    public static async Task<IReadOnlyList<BluetoothBattery>> ReadAsync()
    {
        var results = new Dictionary<string, BluetoothBattery>(StringComparer.OrdinalIgnoreCase);
        await ReadSelectorAsync(BluetoothDevice.GetDeviceSelector(), "Bluetooth", results);
        await ReadSelectorAsync(BluetoothLEDevice.GetDeviceSelector(), "Bluetooth LE", results);
        return results.Values.OrderBy(device => device.Name).ToArray();
    }

    private static async Task ReadSelectorAsync(
        string selector,
        string kind,
        IDictionary<string, BluetoothBattery> results)
    {
        var devices = await DeviceInformation.FindAllAsync(selector, BatteryProperties);
        foreach (var device in devices)
        {
            if (!IsConnected(device) || string.IsNullOrWhiteSpace(device.Name))
                continue;

            var battery = ReadBattery(device);
            var key = device.Id;
            results[key] = new BluetoothBattery(key, device.Name, kind, battery);
        }
    }

    private static bool IsConnected(DeviceInformation device)
    {
        return device.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var value)
            && value is bool connected
            && connected;
    }

    private static int? ReadBattery(DeviceInformation device)
    {
        if (!device.Properties.TryGetValue("System.Devices.BatteryLife", out var value))
            return null;

        return value switch
        {
            byte number => number <= 100 ? number : null,
            short number => number is >= 0 and <= 100 ? number : null,
            int number => number is >= 0 and <= 100 ? number : null,
            uint number => number <= 100 ? (int)number : null,
            _ => null
        };
    }
}
