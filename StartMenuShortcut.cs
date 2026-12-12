using System.Runtime.InteropServices;

namespace BluetoothBatteryTray;

internal static class StartMenuShortcut
{
    internal static void CreateIfMissing(string executablePath, string workingDirectory)
    {
        var programsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(programsDirectory))
            throw new InvalidOperationException("Windows не предоставила путь к меню «Пуск».");

        Directory.CreateDirectory(programsDirectory);
        var shortcutPath = Path.Combine(programsDirectory, "TrayCharge.lnk");
        if (File.Exists(shortcutPath))
            return;

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Не удалось открыть средство создания ярлыков Windows.");
        var shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Не удалось открыть средство создания ярлыков Windows.");
        object? shortcut = null;

        try
        {
            dynamic shellAutomation = shell;
            shortcut = shellAutomation.CreateShortcut(shortcutPath);
            dynamic link = shortcut;
            link.TargetPath = Path.GetFullPath(executablePath);
            link.WorkingDirectory = Path.GetFullPath(workingDirectory);
            link.Description = "Показывает заряд Bluetooth-устройств в области уведомлений.";
            link.IconLocation = $"{Path.GetFullPath(executablePath)},0";
            link.Save();
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
                Marshal.FinalReleaseComObject(shortcut);
            if (Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }
}
