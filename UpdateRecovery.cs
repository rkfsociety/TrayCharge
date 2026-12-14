using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BluetoothBatteryTray;

// Broken-update protection. Every installed update starts in an "unconfirmed"
// state: the previous executable is kept as TrayCharge-previous.exe and
// update-state.json counts unconfirmed boots. A version confirms itself after
// five minutes of uptime with at least one successful device refresh. When a
// version fails to confirm twice in a row (crash loop, instant exit), the next
// start restores the backup, blocks the broken version so the updater will not
// reinstall it, and lets the next released fix come through normally.
internal sealed record UpdatePendingState(
    [property: JsonPropertyName("pendingVersion")] string? PendingVersion,
    [property: JsonPropertyName("bootCount")] int BootCount,
    [property: JsonPropertyName("installedAtUtc")] DateTimeOffset InstalledAtUtc);

internal static class UpdateRecovery
{
    // Install writes BootCount = 1; every unconfirmed start increments it.
    // A stored count above this value means the version failed to confirm
    // more than once and is rolled back before it runs again.
    internal const int MaximumUnconfirmedBoots = 2;

    internal const string BackupFileName = "TrayCharge-previous.exe";
    private const string StateFileName = "update-state.json";
    private const string BrokenFilePrefix = "TrayCharge.broken";

    internal enum StartupPlan
    {
        Proceed,
        Rollback
    }

    internal static string GetStatePath(string directory) => Path.Combine(directory, StateFileName);

    internal static UpdatePendingState? TryReadState(string directory)
    {
        try
        {
            var path = GetStatePath(directory);
            if (!File.Exists(path))
                return null;

            return JsonSerializer.Deserialize<UpdatePendingState>(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static void WriteInstallState(string directory, Version version)
    {
        WriteState(directory, new UpdatePendingState(version.ToString(), 1, DateTimeOffset.UtcNow));
    }

    internal static void ConfirmRunningVersion(string directory)
    {
        TryDeleteState(directory);
        TryDeleteFile(Path.Combine(directory, BackupFileName));
    }

    // Returns true when the current process must exit because a rollback was
    // performed and the restored previous version has been started instead.
    internal static bool HandleStartup(string directory)
    {
        CleanupBrokenFiles(directory);
        var state = TryReadState(directory);
        if (state is null)
            return false;

        if (!Version.TryParse(state.PendingVersion, out var pendingVersion))
        {
            TryDeleteState(directory);
            return false;
        }

        if (pendingVersion != ApplicationUpdater.CurrentVersion)
        {
            // A leftover state of another version: either the update completed
            // and confirmed (state just was not cleaned) or a new update was
            // installed over it. Either way it says nothing about this boot.
            TryDeleteState(directory);
            return false;
        }

        if (state.BootCount > MaximumUnconfirmedBoots)
            return PerformRollback(directory, pendingVersion);

        WriteState(directory, state with { BootCount = state.BootCount + 1 });
        return false;
    }

    internal static StartupPlan PlanStartup(UpdatePendingState? state, Version currentVersion)
    {
        if (state is null
            || !Version.TryParse(state.PendingVersion, out var pendingVersion)
            || pendingVersion != currentVersion)
        {
            return StartupPlan.Proceed;
        }

        return state.BootCount > MaximumUnconfirmedBoots ? StartupPlan.Rollback : StartupPlan.Proceed;
    }

    private static bool PerformRollback(string directory, Version brokenVersion)
    {
        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            {
                TryDeleteState(directory);
                return false;
            }

            var backupPath = Path.Combine(directory, BackupFileName);
            if (!File.Exists(backupPath))
            {
                // Without a backup there is nothing to restore; drop the state so
                // later starts do not retry a doomed rollback every time.
                TryDeleteState(directory);
                return false;
            }

            // Block before touching files: once the broken version is gone we
            // must never offer the same release again, only a newer fixed one.
            try
            {
                var settings = AppSettings.Load(directory);
                settings.BlockVersion(brokenVersion);
                settings.Save(directory);
            }
            catch (Exception blockException)
            {
                Debug.WriteLine($"Не удалось заблокировать версию {brokenVersion}: {blockException.Message}");
            }

            var brokenPath = Path.Combine(
                directory,
                $"{BrokenFilePrefix}-{brokenVersion}-{Guid.NewGuid():N}.exe");
            // A running executable can be renamed, just not deleted.
            File.Move(executablePath, brokenPath);
            File.Copy(backupPath, executablePath, overwrite: true);
            TryDeleteState(directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = directory,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Откат обновления не удался: {exception}");
            TryDeleteState(directory);
            return false;
        }
    }

    private static void CleanupBrokenFiles(string directory)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, $"{BrokenFilePrefix}-*.exe"))
                TryDeleteFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Stale broken copies are harmless; keep starting.
        }
    }

    private static void WriteState(string directory, UpdatePendingState state)
    {
        Directory.CreateDirectory(directory);
        var path = GetStatePath(directory);
        var temporaryPath = $"{path}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state));
        File.Move(temporaryPath, path, overwrite: true);
    }

    private static void TryDeleteState(string directory)
    {
        try
        {
            if (File.Exists(GetStatePath(directory)))
                File.Delete(GetStatePath(directory));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale state file only delays confirmation or rollback; safe to ignore.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
