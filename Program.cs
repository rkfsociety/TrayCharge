using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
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

        using var singleInstance = SingleInstanceGate.TryAcquire(@"Local\TrayCharge.SingleInstance");
        if (singleInstance is null)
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
        {
            EnsureStartMenuShortcut(installedPath, installDirectory);
            return true;
        }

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

            EnsureStartMenuShortcut(installedPath, installDirectory);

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

    private static void EnsureStartMenuShortcut(string executablePath, string workingDirectory)
    {
        try
        {
            StartMenuShortcut.CreateIfMissing(executablePath, workingDirectory);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось создать ярлык TrayCharge в меню «Пуск». Программа продолжит работу, но её не будет в списке приложений.\n\n{exception.Message}",
                "TrayCharge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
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
    private readonly ToolStripMenuItem startupItem;
    private readonly System.Windows.Forms.Timer refreshTimer;
    private readonly System.Windows.Forms.Timer updateCheckTimer;
    private readonly BatteryWindow window;
    private readonly CancellationTokenSource applicationLifetime = new();
    private AppUpdate? latestUpdate;
    private bool isRefreshing;
    private bool isCheckingForUpdates;
    private bool isInstallingUpdate;
    private bool isShuttingDown;
    private bool startupEnabled;

    public TrayApplicationContext()
    {
        window = new BatteryWindow();
        statusItem = new ToolStripMenuItem("Получение данных...") { Enabled = false };
        refreshItem = new ToolStripMenuItem("Обновить сейчас", null, async (_, _) => await RefreshAsync());
        updateItem = CreateUpdateMenuItem();
        startupEnabled = StartupRegistration.IsEnabled;
        startupItem = CreateStartupMenuItem();

        emptyStateMenu = CreateMenu(statusItem, refreshItem, updateItem, startupItem);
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

            DisposeDeviceTrayIcons();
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
        ToolStripMenuItem deviceUpdate,
        ToolStripMenuItem deviceStartup)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(deviceStatus);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Открыть список", null, (_, _) => ShowWindow()));
        menu.Items.Add(deviceRefresh);
        menu.Items.Add(deviceUpdate);
        menu.Items.Add(deviceStartup);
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
        var deviceStartup = CreateStartupMenuItem();
        var menu = CreateMenu(deviceStatus, deviceRefresh, deviceUpdate, deviceStartup);
        return new DeviceTrayIcon(device, menu, deviceStatus, deviceRefresh, deviceUpdate, deviceStartup, ShowWindow);
    }

    private ToolStripMenuItem CreateStartupMenuItem()
    {
        var item = new ToolStripMenuItem("Запускать вместе с Windows")
        {
            CheckOnClick = true,
            Checked = startupEnabled
        };
        item.Click += (_, _) => SetStartupEnabled(item.Checked);
        return item;
    }

    private void SetStartupEnabled(bool enabled)
    {
        try
        {
            StartupRegistration.SetEnabled(enabled);
            startupEnabled = enabled;
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"Не удалось изменить настройку автозапуска.\n\n{exception.Message}",
                "TrayCharge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            SetStartupMenuItems();
        }
    }

    private void SetStartupMenuItems()
    {
        startupItem.Checked = startupEnabled;
        foreach (var trayIcon in deviceTrayIcons.Values)
            trayIcon.StartupItem.Checked = startupEnabled;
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
            ToolStripMenuItem startupItem,
            Action openWindow)
        {
            this.menu = menu;
            StatusItem = statusItem;
            RefreshItem = refreshItem;
            UpdateItem = updateItem;
            StartupItem = startupItem;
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
        public ToolStripMenuItem StartupItem { get; }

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
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.Clear(Color.Transparent);

            using var tilePath = CreateRoundedRectanglePath(new Rectangle(1, 1, 30, 30), 6);
            using var tileBrush = new SolidBrush(GetBatteryColor(batteryLevel));
            using var tileOutline = new Pen(GetDeviceAccentColor(deviceType), 2f);
            graphics.FillPath(tileBrush, tilePath);
            graphics.DrawPath(tileOutline, tilePath);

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

    private static Color GetDeviceAccentColor(BluetoothDeviceType deviceType) => deviceType switch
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

    private static Color GetBatteryColor(int? batteryLevel) => batteryLevel switch
    {
        <= 20 => Color.FromArgb(191, 55, 59),
        <= 50 => Color.FromArgb(189, 120, 35),
        null => Color.FromArgb(84, 99, 117),
        _ => Color.FromArgb(40, 151, 91)
    };

    private static void DrawBatteryPercentage(Graphics graphics, int? batteryLevel)
    {
        var label = batteryLevel is int percentage
            ? percentage.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "--";
        using var font = new Font(FontFamily.GenericSansSerif, 26f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.White);
        var measuredSize = graphics.MeasureString(
            label,
            font,
            PointF.Empty,
            StringFormat.GenericTypographic);
        const float maximumTextSize = 27f;
        var scaleX = Math.Min(1f, maximumTextSize / measuredSize.Width);
        var scaleY = Math.Min(1f, maximumTextSize / measuredSize.Height);
        var textWidth = measuredSize.Width * scaleX;
        var textHeight = measuredSize.Height * scaleY;

        using var textTransform = new Matrix(
            scaleX,
            0,
            0,
            scaleY,
            (32f - textWidth) / 2,
            (32f - textHeight) / 2);
        graphics.Transform = textTransform;
        graphics.DrawString(label, font, textBrush, PointF.Empty, StringFormat.GenericTypographic);
        graphics.ResetTransform();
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

internal static class BatteryDeviceReader
{
    private static readonly string[] BatteryProperties =
    {
        "System.Devices.BatteryLife",
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.IsPresent",
        "System.Devices.Aep.DeviceAddress"
    };

    public static async Task<IReadOnlyList<BatteryDevice>> ReadAsync()
    {
        var results = new Dictionary<string, BatteryDevice>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyDictionary<string, BluetoothPnPDeviceInfo> pnpDevices;
        try
        {
            pnpDevices = BluetoothPnPBatteryReader.ReadDevicesByAddress(message => Debug.WriteLine(message));
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Bluetooth PnP enrichment failed; continuing without PnP data: {exception}");
            pnpDevices = new Dictionary<string, BluetoothPnPDeviceInfo>(StringComparer.OrdinalIgnoreCase);
        }
        await ReadSelectorAsync(
            BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
            "Bluetooth",
            results,
            pnpDevices);
        await ReadSelectorAsync(
            BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
            "Bluetooth LE",
            results,
            pnpDevices);
        var radioDevices = await Task.Run(RadioBatteryReader.ReadDevices);
        foreach (var device in radioDevices)
            results[device.Id] = device;

        return BatteryDeviceConnectionFilter.KeepConnected(results.Values)
            .OrderBy(device => device.Name)
            .ToArray();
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
            if (battery is null && kind == "Bluetooth LE")
                battery = await BluetoothGattBatteryReader.ReadBatteryLevelAsync(device.Id);

            var deviceType = DetermineDeviceType(pnpInfo?.CategoryIds ?? [], device.Name);
            if (address is not null
                && pnpInfo?.CategoryIds.Contains("Audio.Headphone", StringComparer.Ordinal) == true)
            {
                deviceType = BluetoothDeviceType.Headphones;
            }

            var key = device.Id;
            results[key] = new BatteryDevice(
                key,
                device.Name,
                kind,
                battery,
                deviceType,
                BatteryConnectionStatus.Connected);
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
        var isConnected = device.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var connectedValue)
            && connectedValue is bool connected
            && connected;
        var isPresent = device.Properties.TryGetValue("System.Devices.Aep.IsPresent", out var presentValue)
            && presentValue is bool present
            && present;

        return BluetoothEndpointConnection.IsCurrentlyConnected(isConnected, isPresent);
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
