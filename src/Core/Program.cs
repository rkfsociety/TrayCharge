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

        try
        {
            // Broken-update protection: roll back to the previous executable when
            // the freshly installed version failed to confirm more than once.
            if (UpdateRecovery.HandleStartup(AppSettings.ResolveExecutableDirectory()))
                return;
        }
        catch (Exception recoveryException)
        {
            Debug.WriteLine($"Проверка состояния обновления не удалась: {recoveryException}");
        }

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
    private readonly ToolStripMenuItem autoUpdateItem;
    private readonly System.Windows.Forms.Timer refreshTimer;
    private readonly System.Windows.Forms.Timer updateCheckTimer;
    private readonly BatteryWindow window;
    private readonly CancellationTokenSource applicationLifetime = new();
    private readonly string updateStateDirectory;
    private readonly AppSettings settings;
    private readonly DateTimeOffset applicationStartedAt = DateTimeOffset.UtcNow;
    private UpdatePendingState? pendingUpdateState;
    private AppUpdate? latestUpdate;
    private readonly BatteryMonitor monitor = new();
    private IReadOnlyList<BatteryDevice> latestDevices = Array.Empty<BatteryDevice>();
    private bool refreshSucceeded;
    private bool isRefreshing;
    private bool isCheckingForUpdates;
    private bool isInstallingUpdate;
    private bool isShuttingDown;
    private bool startupEnabled;
    private bool suspended;
    private int stablePolls;
    private bool resumePending;
    private readonly System.Windows.Forms.Timer resumeTimer;

    public TrayApplicationContext()
    {
        window = new BatteryWindow();
        window.RefreshRequested += async (_, _) => await RefreshAsync();
        window.VisibleChanged += (_, _) => { if (window.Visible) { stablePolls = 0; if (refreshTimer is not null) refreshTimer.Interval = settings.PollSeconds * 1000; } };
        updateStateDirectory = AppSettings.ResolveExecutableDirectory();
        settings = AppSettings.Load(updateStateDirectory);
        window.SetCompactMode(settings.CompactMode);
        monitor.LoadHistory(updateStateDirectory);
        pendingUpdateState = UpdateRecovery.TryReadState(updateStateDirectory);
        statusItem = new ToolStripMenuItem("Получение данных...") { Enabled = false };
        refreshItem = new ToolStripMenuItem("Обновить сейчас", null, async (_, _) => await RefreshAsync());
        updateItem = CreateUpdateMenuItem();
        startupEnabled = StartupRegistration.IsEnabled;
        startupItem = CreateStartupMenuItem();
        autoUpdateItem = CreateAutoUpdateMenuItem();

        emptyStateMenu = CreateMenu(statusItem, refreshItem, updateItem, startupItem, autoUpdateItem);
        emptyStateIcon = new NotifyIcon
        {
            Icon = Program.ApplicationIcon,
            Text = "TrayCharge",
            ContextMenuStrip = emptyStateMenu,
            Visible = true
        };
        emptyStateIcon.DoubleClick += (_, _) => ShowWindow();

        refreshTimer = new System.Windows.Forms.Timer { Interval = Math.Clamp(settings.PollSeconds, 15, 300) * 1000 };
        refreshTimer.Tick += async (_, _) => await RefreshAsync();
        // RefreshAsync schedules the next poll after the current read completes.

        updateCheckTimer = new System.Windows.Forms.Timer { Interval = (int)TimeSpan.FromMinutes(5).TotalMilliseconds };
        updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesAsync(showNoUpdateMessage: false);
        updateCheckTimer.Start();

        resumeTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        resumeTimer.Tick += async (_, _) =>
        {
            resumeTimer.Stop();
            if (isShuttingDown || suspended) return;
            if (isRefreshing) { resumePending = true; return; }
            await RefreshAsync();
        };
        // SystemEvents may arrive on a non-UI thread.
        _ = window.Handle;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _ = RefreshAsync();
        _ = CheckForUpdatesAsync(showNoUpdateMessage: false);
    }

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Suspend && e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        try
        {
            window.BeginInvoke(() =>
            {
                if (isShuttingDown) return;
                suspended = e.Mode == Microsoft.Win32.PowerModes.Suspend;
                resumePending = false;
                stablePolls = 0;
                refreshTimer.Stop();
                resumeTimer.Stop();
                if (suspended)
                    monitor.SaveHistory(updateStateDirectory, force: true);
                else
                    resumeTimer.Start();
            });
        }
        catch (InvalidOperationException) { /* Window is closing. */ }
    }

    private async Task RefreshAsync()
    {
        if (isShuttingDown || suspended || isRefreshing)
            return;

        isRefreshing = true;
        refreshTimer.Stop();
        SetRefreshEnabled(false);
        statusItem.Text = "Обновление...";

        try
        {
            var devices = await BatteryDeviceReader.ReadAsync();
            if (isShuttingDown)
                return;

            stablePolls = latestDevices.OrderBy(d => d.Id, StringComparer.Ordinal).SequenceEqual(devices.OrderBy(d => d.Id, StringComparer.Ordinal)) ? Math.Min(3, stablePolls + 1) : 0;
            latestDevices = devices;
            devices = devices.Select(ApplyPreference).OrderByDescending(d => Preference(d.Id).Favorite).ThenBy(d => d.Name).ToArray();
            window.SetDevices(devices);
            UpdateTrayStatus(devices);
            var alerts = monitor.Record(devices, Math.Clamp(settings.LowBatteryThreshold, 5, 50), DateTimeOffset.UtcNow, d => Preference(d.Id).Threshold);
            monitor.SaveHistory(updateStateDirectory);
            if (settings.LowBatteryNotifications && alerts.Count > 0)
            {
                var message = string.Join(", ", alerts.Select(d => $"{d.Name}: {d.BatteryLevel}%"));
                var notifier = deviceTrayIcons.Values.FirstOrDefault();
                if (notifier is not null)
                    notifier.ShowBalloonTip(5000, "Низкий заряд", message);
            }
            refreshSucceeded = true;
            TryConfirmPendingUpdate();
        }
        catch (Exception exception)
        {
            if (isShuttingDown)
                return;

            stablePolls = 0;
            monitor.RecordError(exception.GetType().Name);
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
            {
                SetRefreshEnabled(true);
                if (!suspended)
                {
                    if (resumePending) { resumePending = false; resumeTimer.Start(); }
                    else if (!resumeTimer.Enabled)
                    {
                        refreshTimer.Interval = PollInterval.Seconds(settings.PollSeconds, settings.AdaptivePolling, window.Visible, stablePolls,
                            latestDevices.Count > 0 && latestDevices.All(d => d.BatteryLevel is int level && level > Preference(d.Id).Threshold + 10)) * 1000;
                        refreshTimer.Start();
                    }
                }
            }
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
        ToolStripMenuItem deviceStartup,
        ToolStripMenuItem deviceAutoUpdate)
    {
        var menu = new ContextMenuStrip();
        TrayMenuStyle.Apply(menu);
        deviceStatus.Name = "BatteryStatus";
        menu.Items.Add(deviceStatus);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Открыть список", null, (_, _) => ShowWindow()));
        var compact = new ToolStripMenuItem("Компактный режим") { Checked = settings.CompactMode };
        menu.Opening += (_, _) => compact.Checked = settings.CompactMode;
        compact.Click += (_, _) =>
        {
            var previous = settings.CompactMode;
            settings.CompactMode = !previous;
            try { settings.Save(updateStateDirectory); }
            catch (Exception ex)
            {
                settings.CompactMode = previous;
                TrayMessage.Show(ex.Message, "TrayCharge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            compact.Checked = settings.CompactMode;
            window.SetCompactMode(settings.CompactMode);
            ShowWindow();
        };
        menu.Items.Add(compact);
        menu.Items.Add(deviceRefresh);
        menu.Items.Add(deviceUpdate);
        menu.Items.Add(deviceStartup);
        menu.Items.Add(deviceAutoUpdate);
        menu.Items.Add(new ToolStripMenuItem("Настройки мониторинга", null, (_, _) => ShowMonitorSettings()));
        menu.Items.Add(new ToolStripMenuItem("Настройки устройств", null, (_, _) => ShowDevicePreferences()));
        menu.Items.Add(new ToolStripMenuItem("Диагностика и история", null, (_, _) => ShowDiagnostics()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Выход", null, (_, _) => ExitApplication()));
        return menu;
    }

    private void ShowMonitorSettings()
    {
        using var dialog = new MonitorSettingsDialog(settings);
        if (dialog.ShowDialog() != DialogResult.OK)
            return;
        var oldThreshold = settings.LowBatteryThreshold;
        var oldNotifications = settings.LowBatteryNotifications;
        var oldPoll = settings.PollSeconds;
        var oldAdaptive = settings.AdaptivePolling;
        settings.AdaptivePolling = dialog.AdaptivePolling;
        settings.LowBatteryThreshold = dialog.Threshold;
        settings.LowBatteryNotifications = dialog.Notifications;
        settings.PollSeconds = dialog.PollSeconds;
        try
        {
            settings.Save(updateStateDirectory);
            stablePolls = 0;
            refreshTimer.Interval = settings.PollSeconds * 1000;
            monitor.ResetAlerts();
        }
        catch (Exception ex)
        {
            settings.LowBatteryThreshold = oldThreshold;
            settings.LowBatteryNotifications = oldNotifications;
            settings.PollSeconds = oldPoll;
            settings.AdaptivePolling = oldAdaptive;
            TrayMessage.Show(ex.Message, "TrayCharge", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private DevicePreference Preference(string id) =>
        settings.Devices is not null && settings.Devices.TryGetValue(id, out var value) && value is not null
            ? value with { Threshold = Math.Clamp(value.Threshold, 5, 50) }
            : new DevicePreference("", false, Math.Clamp(settings.LowBatteryThreshold, 5, 50));

    private BatteryDevice ApplyPreference(BatteryDevice device)
    {
        var preference = Preference(device.Id);
        return string.IsNullOrWhiteSpace(preference.Alias) ? device : device with { Name = preference.Alias };
    }

    private async void ShowDevicePreferences()
    {
        using var dialog = new DevicePreferencesDialog(latestDevices, Preference);
        if (dialog.ShowDialog() != DialogResult.OK) return;
        var old = settings.Devices ?? new Dictionary<string, DevicePreference>();
        settings.Devices = new Dictionary<string, DevicePreference>(old);
        foreach (var pair in dialog.Preferences) settings.Devices[pair.Key] = pair.Value;
        try { settings.Save(updateStateDirectory); }
        catch (Exception ex)
        {
            settings.Devices = old;
            TrayMessage.Show(ex.Message, "TrayCharge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        monitor.ResetAlerts();
        await RefreshAsync();
    }

    private void ShowDiagnostics()
    {
        using var dialog = new DiagnosticsDialog(monitor, latestDevices);
        dialog.ShowDialog();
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
        var deviceAutoUpdate = CreateAutoUpdateMenuItem();
        var menu = CreateMenu(deviceStatus, deviceRefresh, deviceUpdate, deviceStartup, deviceAutoUpdate);
        return new DeviceTrayIcon(
            device,
            menu,
            deviceStatus,
            deviceRefresh,
            deviceUpdate,
            deviceStartup,
            deviceAutoUpdate,
            ShowWindow);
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
            TrayMessage.Show(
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

    private ToolStripMenuItem CreateAutoUpdateMenuItem()
    {
        var item = new ToolStripMenuItem("Автообновление")
        {
            CheckOnClick = true,
            Checked = settings.AutoUpdateEnabled,
            ToolTipText = "Скачивать и устанавливать обновления автоматически каждые 5 минут"
        };
        item.Click += (_, _) => SetAutoUpdateEnabled(item.Checked);
        return item;
    }

    private void SetAutoUpdateEnabled(bool enabled)
    {
        try
        {
            settings.AutoUpdateEnabled = enabled;
            settings.Save(updateStateDirectory);
        }
        catch (Exception exception)
        {
            settings.AutoUpdateEnabled = !enabled;
            TrayMessage.Show(
                $"Не удалось сохранить настройку автообновления.\n\n{exception.Message}",
                "TrayCharge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            SetAutoUpdateMenuItems();
        }
    }

    private void SetAutoUpdateMenuItems()
    {
        autoUpdateItem.Checked = settings.AutoUpdateEnabled;
        foreach (var trayIcon in deviceTrayIcons.Values)
            trayIcon.AutoUpdateItem.Checked = settings.AutoUpdateEnabled;
    }

    private void TryConfirmPendingUpdate()
    {
        if (pendingUpdateState is null || isShuttingDown || !refreshSucceeded)
            return;

        if (DateTimeOffset.UtcNow - applicationStartedAt < TimeSpan.FromMinutes(5))
            return;

        try
        {
            UpdateRecovery.ConfirmRunningVersion(updateStateDirectory);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Не удалось подтвердить обновление: {exception.Message}");
            return;
        }

        pendingUpdateState = null;
    }

    private void SetRefreshEnabled(bool enabled)
    {
        refreshItem.Enabled = enabled;
        window.SetRefreshing(!enabled);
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
            // Rollback writes blocked versions from another process instance;
            // reread them so a rolled back release is never offered again.
            var blockedVersions = AppSettings.Load(updateStateDirectory).BlockedVersions;
            var update = await ApplicationUpdater.CheckForUpdateAsync(applicationLifetime.Token, blockedVersions);
            if (isShuttingDown)
                return;

            if (update is null)
            {
                latestUpdate = null;
                if (showNoUpdateMessage)
                {
                    TrayMessage.Show(
                        $"Установлена последняя версия TrayCharge ({ApplicationUpdater.CurrentVersion}).",
                        "Обновление TrayCharge",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }

            latestUpdate = update;
            if (showNoUpdateMessage)
            {
                await AskToInstallUpdateAsync(update);
            }
            else if (settings.AutoUpdateEnabled)
            {
                await InstallUpdateAsync(update, interactive: false);
            }
            else
            {
                NotifyUpdateAvailable(update);
            }
        }
        catch (Exception exception)
        {
            if (!isShuttingDown && showNoUpdateMessage)
            {
                TrayMessage.Show(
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
        var choice = TrayMessage.Show(
            $"Доступна версия {update.TagName}. Скачать и проверить обновление, заменить файл программы и перезапустить TrayCharge?",
            "Обновление TrayCharge",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);
        if (choice == DialogResult.Yes)
            await InstallUpdateAsync(update);
    }

    private async Task InstallUpdateAsync(AppUpdate update, bool interactive = true)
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

            // The state file must exist before the replacement helper starts:
            // it is what lets the new version confirm itself or roll back.
            UpdateRecovery.WriteInstallState(updateStateDirectory, update.Version);
            ApplicationUpdater.StartReplacement(downloadedFile);
            downloadedFile = null;
            ExitApplication();
        }
        catch (Exception exception)
        {
            if (isShuttingDown)
                return;

            try
            {
                if (File.Exists(UpdateRecovery.GetStatePath(updateStateDirectory)))
                    File.Delete(UpdateRecovery.GetStatePath(updateStateDirectory));
            }
            catch (Exception stateCleanupException)
            {
                Debug.WriteLine($"Не удалось удалить состояние установки обновления: {stateCleanupException.Message}");
            }

            var cleanupError = downloadedFile is null
                ? null
                : ApplicationUpdater.DeleteDownloadedFile(downloadedFile);
            var cleanupMessage = cleanupError is null
                ? string.Empty
                : $"\n\nНе удалось удалить временный файл: {cleanupError.Message}";
            var message = $"Не удалось установить обновление. Приложение продолжит работать."
                + $"\n\n{exception.Message}{cleanupMessage}"
                + "\n\nСкачать вручную: https://github.com/rkfsociety/TrayCharge/releases/latest";
            if (interactive)
            {
                TrayMessage.Show(
                    message,
                    "Обновление TrayCharge",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            else
            {
                var notifier = deviceTrayIcons.Values.FirstOrDefault();
                if (notifier is not null)
                    notifier.ShowBalloonTip(10_000, "Сбой установки обновления", TrimNotifyText(message));
                else
                    emptyStateIcon.ShowBalloonTip(10_000, "Сбой установки обновления", TrimNotifyText(message), ToolTipIcon.Warning);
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
        monitor.SaveHistory(updateStateDirectory, force: true);
        refreshTimer.Stop();
        resumeTimer.Stop();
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
            if (!isShuttingDown) monitor.SaveHistory(updateStateDirectory, force: true);
            isShuttingDown = true;
            refreshTimer.Stop();
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            resumeTimer.Stop();
            resumeTimer.Dispose();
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
            ToolStripMenuItem autoUpdateItem,
            Action openWindow)
        {
            this.menu = menu;
            StatusItem = statusItem;
            RefreshItem = refreshItem;
            UpdateItem = updateItem;
            StartupItem = startupItem;
            AutoUpdateItem = autoUpdateItem;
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
        public ToolStripMenuItem AutoUpdateItem { get; }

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
            using var tileBrush = new SolidBrush(Color.FromArgb(25, 32, 46));
            using var tileOutline = new Pen(GetDeviceAccentColor(deviceType), 1.4f);
            graphics.FillPath(tileBrush, tilePath);
            graphics.DrawPath(tileOutline, tilePath);

            using var trackBrush = new SolidBrush(Color.FromArgb(67, 77, 94));
            graphics.FillRectangle(trackBrush, 5, 25, 22, 3);
            using var levelBrush = new SolidBrush(GetBatteryColor(batteryLevel));
            if (batteryLevel is int level)
                graphics.FillRectangle(levelBrush, 5, 25, 22f * Math.Clamp(level, 0, 100) / 100f, 3);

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
        <= 20 => Color.FromArgb(255, 117, 129),
        <= 50 => Color.FromArgb(255, 193, 81),
        null => Color.FromArgb(84, 99, 117),
        _ => Color.FromArgb(97, 227, 151)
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
        var scale = Math.Min(1f, Math.Min(28f / measuredSize.Width, 23f / measuredSize.Height));
        var scaleX = scale;
        var scaleY = scale;
        var textWidth = measuredSize.Width * scaleX;
        var textHeight = measuredSize.Height * scaleY;

        using var textTransform = new Matrix(
            scaleX,
            0,
            0,
            scaleY,
            (32f - textWidth) / 2,
            1f + (23f - textHeight) / 2);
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
        IBatteryProvider[] providers =
        [
            new DelegateBatteryProvider("Bluetooth", async () =>
            {
                var items = new Dictionary<string, BatteryDevice>(StringComparer.OrdinalIgnoreCase);
                await ReadSelectorAsync(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), "Bluetooth", items, pnpDevices);
                return items.Values.ToArray();
            }),
            new DelegateBatteryProvider("Bluetooth LE", async () =>
            {
                var items = new Dictionary<string, BatteryDevice>(StringComparer.OrdinalIgnoreCase);
                await ReadSelectorAsync(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), "Bluetooth LE", items, pnpDevices);
                return items.Values.ToArray();
            }),
            new DelegateBatteryProvider("USB/HID", async () => (await Task.Run(RadioBatteryReader.ReadDevices)).ToArray())
        ];
        return await BatteryProviderCoordinator.ReadAsync(providers, message => Debug.WriteLine(message));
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
