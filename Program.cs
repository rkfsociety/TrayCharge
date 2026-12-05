using System.Diagnostics;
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
        if (!StartInstalledCopy())
            return;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }

    private static bool StartInstalledCopy()
    {
        var assemblyName = typeof(Program).Assembly.GetName().Name;
        var bundledAssemblyPath = Path.Combine(AppContext.BaseDirectory, "TrayCharge.dll");
        if (!string.Equals(assemblyName, "TrayCharge", StringComparison.Ordinal)
            || File.Exists(bundledAssemblyPath))
        {
            return true;
        }

        var sourcePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            MessageBox.Show(
                "Не удалось определить файл TrayCharge для установки в AppData.",
                "TrayCharge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            MessageBox.Show(
                "Windows не предоставила путь к локальной папке AppData.",
                "TrayCharge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }

        var installDirectory = Path.Combine(localAppData, "TrayCharge");
        var installedPath = Path.Combine(installDirectory, "TrayCharge.exe");
        if (PathsEqual(sourcePath, installedPath))
            return true;

        try
        {
            Directory.CreateDirectory(installDirectory);
            var stagedPath = Path.Combine(installDirectory, $"TrayCharge.{Guid.NewGuid():N}.install");
            try
            {
                File.Copy(sourcePath, stagedPath);
                if (File.Exists(installedPath))
                    File.Replace(stagedPath, installedPath, destinationBackupFileName: null);
                else
                    File.Move(stagedPath, installedPath);
            }
            finally
            {
                if (File.Exists(stagedPath))
                    File.Delete(stagedPath);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = installedPath,
                WorkingDirectory = installDirectory,
                UseShellExecute = true
            };
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Не удалось запустить установленную копию TrayCharge.");
            return false;
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось установить TrayCharge в AppData и запустить его оттуда. Закройте уже запущенную копию и попробуйте снова.\n\n{exception.Message}",
                "TrayCharge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }
    }

    private static bool PathsEqual(string firstPath, string secondPath) =>
        string.Equals(Path.GetFullPath(firstPath), Path.GetFullPath(secondPath), StringComparison.OrdinalIgnoreCase);

    private static Icon LoadApplicationIcon()
    {
        var executablePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(executablePath))
            return Icon.ExtractAssociatedIcon(executablePath) ?? SystemIcons.Application;

        return SystemIcons.Application;
    }
}

internal enum BluetoothDeviceType
{
    Other,
    Headphones,
    Mouse,
    Keyboard,
    GameController,
    Speaker,
    Phone,
    Watch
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
            Text = "TrayCharge",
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
            var devices = await BatteryDeviceReader.ReadAsync();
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
            emptyStateIcon.Text = "TrayCharge: ошибка обновления";
            emptyStateIcon.Visible = deviceTrayIcons.Count == 0;
        }
        finally
        {
            isRefreshing = false;
            if (!isShuttingDown)
                SetRefreshEnabled(true);
        }
    }

    private void UpdateTrayStatus(IReadOnlyList<BatteryDevice> devices)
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
            emptyStateIcon.Text = "TrayCharge: нет устройств";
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

    private DeviceTrayIcon CreateDeviceTrayIcon(BatteryDevice device)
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
        private BluetoothDeviceType displayedDeviceType;

        public DeviceTrayIcon(
            BatteryDevice device,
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
            batteryIcon = CreateDeviceIcon(device.DeviceType, device.BatteryLevel);
            displayedBatteryLevel = device.BatteryLevel;
            displayedDeviceType = device.DeviceType;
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

        public void Update(BatteryDevice device)
        {
            if (displayedBatteryLevel != device.BatteryLevel || displayedDeviceType != device.DeviceType)
            {
                var updatedIcon = CreateDeviceIcon(device.DeviceType, device.BatteryLevel);
                notifyIcon.Icon = updatedIcon;
                batteryIcon.Dispose();
                batteryIcon = updatedIcon;
                displayedBatteryLevel = device.BatteryLevel;
                displayedDeviceType = device.DeviceType;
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

        private void UpdateStatus(BatteryDevice device)
        {
            var level = device.BatteryLevel is int battery ? $"{battery}%" : "Нет данных";
            StatusItem.Text = $"{device.Name}: {level}";
        }
    }

    private static string BuildDeviceTooltip(BatteryDevice device)
    {
        var level = device.BatteryLevel is int battery ? $"{battery}%" : "нет данных";
        return TrimNotifyText($"{device.Name}: {level}");
    }

    private static Icon CreateDeviceIcon(BluetoothDeviceType deviceType, int? batteryLevel)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            using var tilePath = CreateRoundedRectanglePath(new Rectangle(1, 1, 30, 30), 6);
            using var tileBrush = new SolidBrush(Color.FromArgb(20, 33, 58));
            using var tileOutline = new Pen(Color.FromArgb(110, 178, 207), 1f);
            graphics.FillPath(tileBrush, tilePath);
            graphics.DrawPath(tileOutline, tilePath);

            DrawDeviceGlyph(graphics, deviceType);
            DrawBatteryPercentage(graphics, batteryLevel);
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

    private static void DrawDeviceGlyph(Graphics graphics, BluetoothDeviceType deviceType)
    {
        var accent = deviceType switch
        {
            BluetoothDeviceType.Headphones => Color.FromArgb(69, 220, 229),
            BluetoothDeviceType.Mouse => Color.FromArgb(97, 227, 151),
            BluetoothDeviceType.Keyboard => Color.FromArgb(255, 193, 81),
            BluetoothDeviceType.GameController => Color.FromArgb(203, 143, 255),
            BluetoothDeviceType.Speaker => Color.FromArgb(92, 176, 255),
            BluetoothDeviceType.Phone => Color.FromArgb(121, 218, 183),
            BluetoothDeviceType.Watch => Color.FromArgb(255, 158, 111),
            _ => Color.FromArgb(190, 203, 218)
        };

        using var accentPen = new Pen(accent, 2.2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var accentBrush = new SolidBrush(accent);
        using var tileBrush = new SolidBrush(Color.FromArgb(20, 33, 58));

        switch (deviceType)
        {
            case BluetoothDeviceType.Headphones:
                graphics.DrawArc(accentPen, 9, 2, 14, 17, 180, 180);
                using (var leftPad = CreateRoundedRectanglePath(new Rectangle(6, 9, 5, 9), 2))
                    graphics.FillPath(accentBrush, leftPad);
                using (var rightPad = CreateRoundedRectanglePath(new Rectangle(21, 9, 5, 9), 2))
                    graphics.FillPath(accentBrush, rightPad);
                break;

            case BluetoothDeviceType.Mouse:
                graphics.DrawEllipse(accentPen, 11, 2, 10, 17);
                graphics.DrawLine(accentPen, 16, 3, 16, 9);
                graphics.DrawLine(accentPen, 13, 8, 19, 8);
                break;

            case BluetoothDeviceType.Keyboard:
                using (var keyboard = CreateRoundedRectanglePath(new Rectangle(4, 4, 24, 13), 3))
                    graphics.FillPath(accentBrush, keyboard);
                for (var row = 0; row < 2; row++)
                {
                    for (var column = 0; column < 5; column++)
                        graphics.FillRectangle(tileBrush, 7 + column * 4, 7 + row * 4, 2, 2);
                }
                break;

            case BluetoothDeviceType.GameController:
                using (var controller = CreateRoundedRectanglePath(new Rectangle(5, 6, 22, 12), 5))
                    graphics.FillPath(accentBrush, controller);
                using (var controlPen = new Pen(Color.FromArgb(20, 33, 58), 1.5f))
                {
                    controlPen.StartCap = LineCap.Round;
                    controlPen.EndCap = LineCap.Round;
                    graphics.DrawLine(controlPen, 9, 12, 14, 12);
                    graphics.DrawLine(controlPen, 11.5f, 9.5f, 11.5f, 14.5f);
                }
                graphics.FillEllipse(tileBrush, 19, 9, 2, 2);
                graphics.FillEllipse(tileBrush, 22, 12, 2, 2);
                break;

            case BluetoothDeviceType.Speaker:
                graphics.FillPolygon(accentBrush,
                [
                    new Point(6, 9), new Point(11, 9), new Point(17, 5),
                    new Point(17, 17), new Point(11, 13), new Point(6, 13)
                ]);
                graphics.DrawArc(accentPen, 14, 5, 11, 12, -60, 120);
                break;

            case BluetoothDeviceType.Phone:
                using (var phone = CreateRoundedRectanglePath(new Rectangle(11, 2, 10, 17), 2))
                    graphics.FillPath(accentBrush, phone);
                graphics.FillRectangle(tileBrush, 13, 5, 6, 10);
                graphics.FillEllipse(tileBrush, 15, 16, 2, 1);
                break;

            case BluetoothDeviceType.Watch:
                graphics.FillRectangle(accentBrush, 12, 2, 8, 4);
                graphics.FillRectangle(accentBrush, 12, 15, 8, 4);
                using (var watch = CreateRoundedRectanglePath(new Rectangle(9, 5, 14, 12), 3))
                    graphics.FillPath(accentBrush, watch);
                graphics.FillRectangle(tileBrush, 12, 8, 8, 6);
                break;

            default:
                graphics.DrawEllipse(accentPen, 13, 3, 6, 6);
                graphics.DrawEllipse(accentPen, 5, 10, 6, 6);
                graphics.DrawEllipse(accentPen, 21, 10, 6, 6);
                graphics.DrawLine(accentPen, 13, 10, 10, 12);
                graphics.DrawLine(accentPen, 19, 10, 22, 12);
                break;
        }
    }

    private static readonly IReadOnlyDictionary<char, string[]> BatteryLabelGlyphs = new Dictionary<char, string[]>
    {
        ['0'] = ["111", "101", "101", "101", "111"],
        ['1'] = ["010", "110", "010", "010", "111"],
        ['2'] = ["111", "001", "111", "100", "111"],
        ['3'] = ["111", "001", "111", "001", "111"],
        ['4'] = ["101", "101", "111", "001", "001"],
        ['5'] = ["111", "100", "111", "001", "111"],
        ['6'] = ["111", "100", "111", "101", "111"],
        ['7'] = ["111", "001", "010", "010", "010"],
        ['8'] = ["111", "101", "111", "101", "111"],
        ['9'] = ["111", "101", "111", "001", "111"],
        ['%'] = ["101", "001", "010", "100", "101"],
        ['-'] = ["000", "000", "111", "000", "000"]
    };

    private static void DrawBatteryPercentage(Graphics graphics, int? batteryLevel)
    {
        var backgroundColor = batteryLevel switch
        {
            <= 20 => Color.FromArgb(191, 55, 59),
            <= 50 => Color.FromArgb(189, 120, 35),
            null => Color.FromArgb(84, 99, 117),
            _ => Color.FromArgb(40, 151, 91)
        };
        var label = batteryLevel is int percentage ? $"{percentage}%" : "--";
        using var labelPath = CreateRoundedRectanglePath(new Rectangle(1, 18, 30, 13), 3);
        using var labelBrush = new SolidBrush(backgroundColor);
        using var textBrush = new SolidBrush(Color.White);

        graphics.FillPath(labelBrush, labelPath);

        const int pixelSize = 2;
        const int characterWidth = 3 * pixelSize;
        const int characterSpacing = pixelSize;
        const int glyphHeight = 5 * pixelSize;
        var textWidth = label.Length * characterWidth + (label.Length - 1) * characterSpacing;
        var x = (32 - textWidth) / 2;
        var y = 20 + (10 - glyphHeight) / 2;

        foreach (var character in label)
        {
            var glyph = BatteryLabelGlyphs[character];
            for (var row = 0; row < glyph.Length; row++)
            {
                for (var column = 0; column < glyph[row].Length; column++)
                {
                    if (glyph[row][column] == '1')
                    {
                        graphics.FillRectangle(
                            textBrush,
                            x + column * pixelSize,
                            y + row * pixelSize,
                            pixelSize,
                            pixelSize);
                    }
                }
            }

            x += characterWidth + characterSpacing;
        }
    }

    private static GraphicsPath CreateRoundedRectanglePath(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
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
        Text = "TrayCharge";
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

    public void SetDevices(IReadOnlyList<BatteryDevice> devices)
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
        updatedLabel.Text = "Проверьте подключение беспроводных устройств и повторите обновление.";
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

internal sealed record BatteryDevice(
    string Id,
    string Name,
    string Kind,
    int? BatteryLevel,
    BluetoothDeviceType DeviceType);

internal static class BatteryDeviceReader
{
    private static readonly string[] BatteryProperties =
    {
        "System.Devices.BatteryLife",
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.DeviceAddress"
    };

    public static async Task<IReadOnlyList<BatteryDevice>> ReadAsync()
    {
        var results = new Dictionary<string, BatteryDevice>(StringComparer.OrdinalIgnoreCase);
        var pnpDevices = BluetoothPnPBatteryReader.ReadDevicesByAddress();
        await ReadSelectorAsync(BluetoothDevice.GetDeviceSelector(), "Bluetooth", results, pnpDevices);
        await ReadSelectorAsync(BluetoothLEDevice.GetDeviceSelector(), "Bluetooth LE", results, pnpDevices);
        var radioDevices = await Task.Run(RadioBatteryReader.ReadDevices);
        foreach (var device in radioDevices)
            results[device.Id] = device;

        return results.Values.OrderBy(device => device.Name).ToArray();
    }

    private static async Task ReadSelectorAsync(
        string selector,
        string kind,
        IDictionary<string, BatteryDevice> results,
        IReadOnlyDictionary<string, BluetoothPnPDeviceInfo> pnpDevices)
    {
        var devices = await DeviceInformation.FindAllAsync(selector, BatteryProperties);
        foreach (var device in devices)
        {
            if (!IsConnected(device) || string.IsNullOrWhiteSpace(device.Name))
                continue;

            var battery = ReadBattery(device);
            var address = ReadBluetoothAddress(device);
            var pnpInfo = address is not null && pnpDevices.TryGetValue(address, out var foundInfo)
                ? foundInfo
                : null;
            battery ??= pnpInfo?.BatteryLevel;
            var deviceType = DetermineDeviceType(pnpInfo?.CategoryIds ?? [], device.Name);

            var key = device.Id;
            results[key] = new BatteryDevice(key, device.Name, kind, battery, deviceType);
        }
    }

    private static BluetoothDeviceType DetermineDeviceType(IReadOnlyCollection<string> categoryIds, string name)
    {
        if (HasCategory(categoryIds, "Headphone", "Headset", "Earbud")
            || NameContains(name, "headphone", "headset", "earbud", "earphone", "buds", "freeclip", "freebuds", "airpod", "науш"))
        {
            return BluetoothDeviceType.Headphones;
        }

        if (HasCategory(categoryIds, "Input.Mouse")
            || NameContains(name, "mouse", "мыш", "trackpad", "трекпад"))
        {
            return BluetoothDeviceType.Mouse;
        }

        if (HasCategory(categoryIds, "Input.Keyboard")
            || NameContains(name, "keyboard", "клавиат"))
        {
            return BluetoothDeviceType.Keyboard;
        }

        if (HasCategory(categoryIds, "Gamepad", "Gaming", "Joystick", "Controller")
            || NameContains(name, "gamepad", "controller", "xbox", "dualsense", "dualshock", "джойстик", "геймпад", "контроллер"))
        {
            return BluetoothDeviceType.GameController;
        }

        if (HasCategory(categoryIds, "Audio.Speaker", "Speaker")
            || NameContains(name, "speaker", "soundbar", "loudspeaker", "колонк"))
        {
            return BluetoothDeviceType.Speaker;
        }

        if (HasCategory(categoryIds, "Watch") || NameContains(name, "watch", "smartwatch", "часы"))
            return BluetoothDeviceType.Watch;

        if (HasCategory(categoryIds, "Phone") || NameContains(name, "phone", "телефон", "смартфон"))
            return BluetoothDeviceType.Phone;

        return BluetoothDeviceType.Other;
    }

    private static bool HasCategory(IEnumerable<string> categoryIds, params string[] fragments) =>
        categoryIds.Any(category => fragments.Any(fragment =>
            category.Contains(fragment, StringComparison.OrdinalIgnoreCase)));

    private static bool NameContains(string name, params string[] fragments) =>
        fragments.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase));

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
