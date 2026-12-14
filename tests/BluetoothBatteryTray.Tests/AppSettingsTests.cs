using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string directory;

    public AppSettingsTests()
    {
        directory = Path.Combine(Path.GetTempPath(), $"traycharge-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [Fact]
    public void LoadWithoutFileReturnsDefaultsWithAutoUpdateEnabled()
    {
        var settings = AppSettings.Load(directory);

        Assert.True(settings.AutoUpdateEnabled);
        Assert.Empty(settings.BlockedVersions);
    }

    [Fact]
    public void SaveAndLoadRoundTripsValues()
    {
        var settings = new AppSettings
        {
            AutoUpdateEnabled = false,
            BlockedVersions = ["1.12.0", "1.12.1"]
        };

        settings.Save(directory);
        var loaded = AppSettings.Load(directory);

        Assert.False(loaded.AutoUpdateEnabled);
        Assert.Equal(["1.12.0", "1.12.1"], loaded.BlockedVersions);
    }

    [Fact]
    public void LoadCorruptFileReturnsDefaults()
    {
        File.WriteAllText(AppSettings.GetSettingsPath(directory), "{ not json");

        var settings = AppSettings.Load(directory);

        Assert.True(settings.AutoUpdateEnabled);
        Assert.Empty(settings.BlockedVersions);
    }

    [Fact]
    public void BlockVersionAddsTheVersionOnceAndMatchesIt()
    {
        var settings = new AppSettings();
        var version = new Version(1, 12, 0);

        settings.BlockVersion(version);
        settings.BlockVersion(version);

        Assert.Single(settings.BlockedVersions);
        Assert.True(settings.IsVersionBlocked(version));
        Assert.False(settings.IsVersionBlocked(new Version(1, 12, 1)));
        Assert.False(settings.IsVersionBlocked(new Version(1, 13, 0)));
    }

    [Fact]
    public void SaveWritesAtomicFileWithoutTemporaryLeftovers()
    {
        var settings = new AppSettings();

        settings.Save(directory);

        Assert.True(File.Exists(AppSettings.GetSettingsPath(directory)));
        Assert.False(File.Exists(AppSettings.GetSettingsPath(directory) + ".tmp"));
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
