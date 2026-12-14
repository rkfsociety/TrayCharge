using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class UpdateRecoveryTests : IDisposable
{
    private readonly string directory;
    private readonly Version currentVersion = ApplicationUpdater.CurrentVersion;

    public UpdateRecoveryTests()
    {
        directory = Path.Combine(Path.GetTempPath(), $"traycharge-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [Fact]
    public void PlanStartupProceedsWithoutPendingState()
    {
        Assert.Equal(UpdateRecovery.StartupPlan.Proceed, UpdateRecovery.PlanStartup(null, currentVersion));
    }

    [Fact]
    public void PlanStartupProceedsWhenPendingVersionDiffersFromCurrent()
    {
        var state = new UpdatePendingState("0.0.1", 5, DateTimeOffset.UtcNow);

        Assert.Equal(UpdateRecovery.StartupPlan.Proceed, UpdateRecovery.PlanStartup(state, currentVersion));
    }

    [Fact]
    public void PlanStartupProceedsWhileBootCountIsWithinLimit()
    {
        var state = new UpdatePendingState(currentVersion.ToString(), UpdateRecovery.MaximumUnconfirmedBoots, DateTimeOffset.UtcNow);

        Assert.Equal(UpdateRecovery.StartupPlan.Proceed, UpdateRecovery.PlanStartup(state, currentVersion));
    }

    [Fact]
    public void PlanStartupRollsBackAfterTooManyUnconfirmedBoots()
    {
        var state = new UpdatePendingState(currentVersion.ToString(), UpdateRecovery.MaximumUnconfirmedBoots + 1, DateTimeOffset.UtcNow);

        Assert.Equal(UpdateRecovery.StartupPlan.Rollback, UpdateRecovery.PlanStartup(state, currentVersion));
    }

    [Fact]
    public void WriteInstallStateRecordsFirstBootOfTheNewVersion()
    {
        UpdateRecovery.WriteInstallState(directory, currentVersion);

        var state = UpdateRecovery.TryReadState(directory);
        Assert.NotNull(state);
        Assert.Equal(currentVersion.ToString(), state.PendingVersion);
        Assert.Equal(1, state.BootCount);
    }

    [Fact]
    public void TryReadStateReturnsNullWhenStateFileIsMissing()
    {
        Assert.Null(UpdateRecovery.TryReadState(directory));
    }

    [Fact]
    public void TryReadStateReturnsNullWhenStateFileIsCorrupt()
    {
        File.WriteAllText(UpdateRecovery.GetStatePath(directory), "not json at all");

        Assert.Null(UpdateRecovery.TryReadState(directory));
    }

    [Fact]
    public void HandleStartupIncrementsBootCountOfThePendingVersion()
    {
        UpdateRecovery.WriteInstallState(directory, currentVersion);

        Assert.False(UpdateRecovery.HandleStartup(directory));

        var state = UpdateRecovery.TryReadState(directory);
        Assert.NotNull(state);
        Assert.Equal(2, state.BootCount);
    }

    [Fact]
    public void HandleStartupDropsStateOfAnotherVersion()
    {
        File.WriteAllText(
            UpdateRecovery.GetStatePath(directory),
            System.Text.Json.JsonSerializer.Serialize(new UpdatePendingState("0.0.9", 3, DateTimeOffset.UtcNow)));

        Assert.False(UpdateRecovery.HandleStartup(directory));

        Assert.Null(UpdateRecovery.TryReadState(directory));
    }

    [Fact]
    public void HandleStartupCleansUpBrokenCopies()
    {
        var brokenPath = Path.Combine(directory, $"TrayCharge.broken-{currentVersion}-{Guid.NewGuid():N}.exe");
        File.WriteAllText(brokenPath, "stale");

        UpdateRecovery.HandleStartup(directory);

        Assert.False(File.Exists(brokenPath));
    }

    [Fact]
    public void HandleStartupWithoutBackupAbortsRollbackAndDropsState()
    {
        var state = new UpdatePendingState(currentVersion.ToString(), UpdateRecovery.MaximumUnconfirmedBoots + 1, DateTimeOffset.UtcNow);
        File.WriteAllText(UpdateRecovery.GetStatePath(directory), System.Text.Json.JsonSerializer.Serialize(state));

        // No backup file in the directory: rollback cannot restore anything, so the
        // state must be dropped instead of retrying a doomed rollback on every boot.
        Assert.False(UpdateRecovery.HandleStartup(directory));

        Assert.Null(UpdateRecovery.TryReadState(directory));
    }

    [Fact]
    public void ConfirmRunningVersionRemovesStateAndBackup()
    {
        UpdateRecovery.WriteInstallState(directory, currentVersion);
        var backupPath = Path.Combine(directory, UpdateRecovery.BackupFileName);
        File.WriteAllText(backupPath, "previous executable");

        UpdateRecovery.ConfirmRunningVersion(directory);

        Assert.Null(UpdateRecovery.TryReadState(directory));
        Assert.False(File.Exists(backupPath));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
