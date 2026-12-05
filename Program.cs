using System.Drawing;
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
    private readonly NotifyIcon notifyIcon;
    private readonly ContextMenuStrip menu;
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

        menu = new ContextMenuStrip();
        menu.Items.Add(statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Открыть список", null, (_, _) => ShowWindow()));
        menu.Items.Add(refreshItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Выход", null, (_, _) => ExitApplication()));

        notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Bluetooth Battery",
            ContextMenuStrip = menu,
            Visible = true
        };
        notifyIcon.DoubleClick += (_, _) => ShowWindow();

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
        refreshItem.Enabled = false;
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
            notifyIcon.Text = "Bluetooth Battery: ошибка обновления";
        }
        finally
        {
            isRefreshing = false;
            if (!isShuttingDown)
                refreshItem.Enabled = true;
        }
    }

    private void UpdateTrayStatus(IReadOnlyList<BluetoothBattery> devices)
    {
        if (devices.Count == 0)
        {
            statusItem.Text = "Подключённых устройств не найдено";
            notifyIcon.Text = "Bluetooth Battery: нет устройств";
            return;
        }

        var knownLevels = devices.Where(device => device.BatteryLevel is not null)
            .Select(device => device.BatteryLevel!.Value)
            .ToArray();
        var summary = knownLevels.Length == 0
            ? $"Подключено устройств: {devices.Count}"
            : $"Минимальный заряд: {knownLevels.Min()}% (устройств: {devices.Count})";

        statusItem.Text = summary;
        notifyIcon.Text = TrimNotifyText($"Bluetooth Battery: {summary}");
    }

    private static string TrimNotifyText(string text) => text.Length <= 63 ? text : text[..60] + "...";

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
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        menu.Dispose();
        window.Dispose();
        Application.Exit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            isShuttingDown = true;
            refreshTimer.Stop();
            refreshTimer.Dispose();
            notifyIcon.Dispose();
            menu.Dispose();
            window.Dispose();
        }

        base.Dispose(disposing);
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
        "System.Devices.BatteryLevel",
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
        if (!device.Properties.TryGetValue("System.Devices.BatteryLevel", out var value))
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
