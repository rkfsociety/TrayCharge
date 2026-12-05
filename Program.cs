using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using Windows.Devices.Bluetooth;

namespace BluetoothBatteryTray;

internal static class Program
{
    internal static Icon ApplicationIcon { get; } = LoadApplicationIcon();

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }

    private static Icon LoadApplicationIcon()
    {
        var executablePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(executablePath))
            return Icon.ExtractAssociatedIcon(executablePath) ?? SystemIcons.Application;

        return SystemIcons.Application;
    }
}

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly Dictionary<string, DeviceTrayIcon> deviceTrayIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly NotifyIcon emptyStateIcon;
    private readonly ContextMenuStrip emptyStateMenu;
    private readonly ToolStripMenuItem statusItem;
    private readonly ToolStripMenuItem refreshItem;
    private readonly ToolStripMenuItem updateItem;
    private readonly System.Windows.Forms.Timer refreshTimer;
    private readonly System.Windows.Forms.Timer updateCheckTimer;
    private readonly BatteryWindow window;
    private readonly CancellationTokenSource applicationLifetime = new();
    private AppUpdate? latestUpdate;
    private bool isRefreshing;
    private bool isCheckingForUpdates;
    private bool isInstallingUpdate;
    private bool isShuttingDown;

    public TrayApplicationContext()
    {
        window = new BatteryWindow();
        statusItem = new ToolStripMenuItem("Получение данных...") { Enabled = false };
        refreshItem = new ToolStripMenuItem("Обновить сейчас", null, async (_, _) => await RefreshAsync());
        updateItem = CreateUpdateMenuItem();

        emptyStateMenu = CreateMenu(statusItem, refreshItem, updateItem);
        emptyStateIcon = new NotifyIcon
        {
            Icon = Program.ApplicationIcon,
            Text = "Bluetooth Battery",
            ContextMenuStrip = emptyStateMenu,
            Visible = true
        };
        emptyStateIcon.DoubleClick += (_, _) => ShowWindow();

        refreshTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        refreshTimer.Tick += async (_, _) => await RefreshAsync();
        refreshTimer.Start();

        updateCheckTimer = new System.Windows.Forms.Timer { Interval = (int)TimeSpan.FromHours(24).TotalMilliseconds };
        updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesAsync(showNoUpdateMessage: false);
        updateCheckTimer.Start();

        _ = RefreshAsync();
        _ = CheckForUpdatesAsync(showNoUpdateMessage: false);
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

    private ContextMenuStrip CreateMenu(
        ToolStripMenuItem deviceStatus,
        ToolStripMenuItem deviceRefresh,
        ToolStripMenuItem deviceUpdate)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(deviceStatus);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Открыть список", null, (_, _) => ShowWindow()));
        menu.Items.Add(deviceRefresh);
        menu.Items.Add(deviceUpdate);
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
        var deviceUpdate = CreateUpdateMenuItem();
        var menu = CreateMenu(deviceStatus, deviceRefresh, deviceUpdate);
        return new DeviceTrayIcon(device, menu, deviceStatus, deviceRefresh, deviceUpdate, ShowWindow);
    }

    private void SetRefreshEnabled(bool enabled)
    {
        refreshItem.Enabled = enabled;
        foreach (var trayIcon in deviceTrayIcons.Values)
            trayIcon.RefreshItem.Enabled = enabled;
    }

    private ToolStripMenuItem CreateUpdateMenuItem()
    {
        var item = new ToolStripMenuItem();
        item.Click += async (_, _) => await CheckForUpdatesAsync(showNoUpdateMessage: true);
        UpdateUpdateMenuItem(item);
        return item;
    }

    private void SetUpdateMenuItems()
    {
        UpdateUpdateMenuItem(updateItem);
        foreach (var trayIcon in deviceTrayIcons.Values)
            UpdateUpdateMenuItem(trayIcon.UpdateItem);
    }

    private void UpdateUpdateMenuItem(ToolStripMenuItem item)
    {
        item.Text = isInstallingUpdate
            ? "Установка обновления..."
            : isCheckingForUpdates
                ? "Проверка обновлений..."
                : latestUpdate is not null
                    ? $"Установить {latestUpdate.TagName}"
                    : "Проверить обновления";
        item.Enabled = !isInstallingUpdate && !isCheckingForUpdates && !isShuttingDown;
    }

    private async Task CheckForUpdatesAsync(bool showNoUpdateMessage)
    {
        if (isShuttingDown || isCheckingForUpdates || isInstallingUpdate)
            return;

        isCheckingForUpdates = true;
        SetUpdateMenuItems();

        try
        {
            var update = await ApplicationUpdater.CheckForUpdateAsync(applicationLifetime.Token);
            if (isShuttingDown)
                return;

            if (update is null)
            {
                latestUpdate = null;
                if (showNoUpdateMessage)
                {
                    MessageBox.Show(
                        $"Установлена последняя версия TrayCharge ({ApplicationUpdater.CurrentVersion}).",
                        "Обновление TrayCharge",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }

            var isNewlyAvailable = latestUpdate?.Version != update.Version;
            latestUpdate = update;
            if (showNoUpdateMessage)
                await AskToInstallUpdateAsync(update);
            else if (isNewlyAvailable)
                NotifyUpdateAvailable(update);
        }
        catch (Exception exception)
        {
            if (!isShuttingDown && showNoUpdateMessage)
            {
                MessageBox.Show(
                    $"Не удалось проверить обновления. Проверьте подключение к интернету и попробуйте ещё раз.\n\n{exception.Message}\n\nСкачать вручную: https://github.com/rkfsociety/TrayCharge/releases/latest",
                    "Обновление TrayCharge",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            isCheckingForUpdates = false;
            if (!isShuttingDown)
                SetUpdateMenuItems();
        }
    }

    private void NotifyUpdateAvailable(AppUpdate update)
    {
        const string message = "Откройте меню значка и выберите установку обновления.";
        var notifier = deviceTrayIcons.Values.FirstOrDefault();
        if (notifier is null)
        {
            emptyStateIcon.ShowBalloonTip(5_000, $"Доступна версия {update.TagName}", message, ToolTipIcon.Info);
            return;
        }

        notifier.ShowBalloonTip(5_000, $"Доступна версия {update.TagName}", message);
    }

    private async Task AskToInstallUpdateAsync(AppUpdate update)
    {
        var choice = MessageBox.Show(
            $"Доступна версия {update.TagName}. Скачать и проверить обновление, заменить файл программы и перезапустить TrayCharge?",
            "Обновление TrayCharge",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);
        if (choice == DialogResult.Yes)
            await InstallUpdateAsync(update);
    }

    private async Task InstallUpdateAsync(AppUpdate update)
    {
        if (isShuttingDown || isInstallingUpdate)
            return;

        isInstallingUpdate = true;
        SetUpdateMenuItems();
        string? downloadedFile = null;

        try
        {
            downloadedFile = await ApplicationUpdater.DownloadAndVerifyAsync(update, applicationLifetime.Token);
            if (isShuttingDown)
                return;

            ApplicationUpdater.StartReplacement(downloadedFile);
            downloadedFile = null;
            ExitApplication();
        }
        catch (Exception exception)
        {
            if (!isShuttingDown)
            {
                var cleanupError = downloadedFile is null
                    ? null
                    : ApplicationUpdater.DeleteDownloadedFile(downloadedFile);
                var cleanupMessage = cleanupError is null
                    ? string.Empty
                    : $"\n\nНе удалось удалить временный файл: {cleanupError.Message}";
                MessageBox.Show(
                    $"Не удалось установить обновление. Приложение продолжит работать.\n\n{exception.Message}{cleanupMessage}\n\nСкачать вручную: https://github.com/rkfsociety/TrayCharge/releases/latest",
                    "Обновление TrayCharge",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        finally
        {
            if (!isShuttingDown)
            {
                isInstallingUpdate = false;
                SetUpdateMenuItems();
            }
        }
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
        updateCheckTimer.Stop();
        applicationLifetime.Cancel();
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
            updateCheckTimer.Stop();
            updateCheckTimer.Dispose();
            applicationLifetime.Cancel();
            applicationLifetime.Dispose();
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
            ToolStripMenuItem updateItem,
            Action openWindow)
        {
            this.menu = menu;
            StatusItem = statusItem;
            RefreshItem = refreshItem;
            UpdateItem = updateItem;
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
        public ToolStripMenuItem UpdateItem { get; }

        public void ShowBalloonTip(int timeout, string title, string message) =>
            notifyIcon.ShowBalloonTip(timeout, title, message, ToolTipIcon.Info);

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
        Icon = Program.ApplicationIcon;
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
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.DeviceAddress"
    };

    public static async Task<IReadOnlyList<BluetoothBattery>> ReadAsync()
    {
        var results = new Dictionary<string, BluetoothBattery>(StringComparer.OrdinalIgnoreCase);
        var batteryLevels = BluetoothPnPBatteryReader.ReadBatteryLevelsByAddress();
        await ReadSelectorAsync(BluetoothDevice.GetDeviceSelector(), "Bluetooth", results, batteryLevels);
        await ReadSelectorAsync(BluetoothLEDevice.GetDeviceSelector(), "Bluetooth LE", results, batteryLevels);
        return results.Values.OrderBy(device => device.Name).ToArray();
    }

    private static async Task ReadSelectorAsync(
        string selector,
        string kind,
        IDictionary<string, BluetoothBattery> results,
        IReadOnlyDictionary<string, int> batteryLevels)
    {
        var devices = await DeviceInformation.FindAllAsync(selector, BatteryProperties);
        foreach (var device in devices)
        {
            if (!IsConnected(device) || string.IsNullOrWhiteSpace(device.Name))
                continue;

            var battery = ReadBattery(device);
            var address = ReadBluetoothAddress(device);
            if (battery is null
                && address is not null
                && batteryLevels.TryGetValue(address, out var pnpBatteryLevel))
            {
                battery = pnpBatteryLevel;
            }

            var key = device.Id;
            results[key] = new BluetoothBattery(key, device.Name, kind, battery);
        }
    }

    private static string? ReadBluetoothAddress(DeviceInformation device)
    {
        if (device.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var value)
            && value is string reportedAddress
            && TryNormalizeBluetoothAddress(reportedAddress, out var normalizedAddress))
        {
            return normalizedAddress;
        }

        var id = device.Id;
        var separator = id.LastIndexOf('-');
        return separator >= 0 && TryNormalizeBluetoothAddress(id[(separator + 1)..], out normalizedAddress)
            ? normalizedAddress
            : null;
    }

    private static bool TryNormalizeBluetoothAddress(string rawAddress, out string address)
    {
        var hexDigits = rawAddress.Where(Uri.IsHexDigit).ToArray();
        if (hexDigits.Length == 12)
        {
            address = new string(hexDigits).ToUpperInvariant();
            return true;
        }

        address = string.Empty;
        return false;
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
