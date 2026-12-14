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

        Assert.False(settings.CompactMode);
        Assert.True(settings.AutoUpdateEnabled);
        Assert.Empty(settings.BlockedVersions);
    }

    [Fact]
    public void SaveAndLoadRoundTripsValues()
    {
        var settings = new AppSettings
        {
            CompactMode = true,
            AdaptivePolling = true,
            AutoUpdateEnabled = false,
            BlockedVersions = ["1.12.0", "1.12.1"]
        };

        settings.Save(directory);
        var loaded = AppSettings.Load(directory);

        Assert.True(loaded.CompactMode);
        Assert.True(loaded.AdaptivePolling);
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

    [Fact]
    public void LoadNormalizesNullCollectionsAndOutOfRangeValues()
    {
        File.WriteAllText(AppSettings.GetSettingsPath(directory),
            """{"Devices":null,"BlockedVersions":null,"PollSeconds":0,"LowBatteryThreshold":99}""");
        var settings = AppSettings.Load(directory);
        Assert.Empty(settings.Devices);
        Assert.Empty(settings.BlockedVersions);
        Assert.Equal(15, settings.PollSeconds);
        Assert.Equal(50, settings.LowBatteryThreshold);
        settings.BlockVersion(new Version(1, 2, 3));
        Assert.True(settings.IsVersionBlocked(new Version(1, 2, 3)));
    }

    [Fact]
    public void LoadRepairsIndividualPreferencesWithoutDiscardingOtherSettings()
    {
        File.WriteAllText(AppSettings.GetSettingsPath(directory),
            """{"Devices":{"bad":null,"mouse":{"Alias":null,"Favorite":true,"Threshold":0}},"BlockedVersions":["bad","1.2.3","1.2.3"],"AutoUpdateEnabled":false}""");
        var settings = AppSettings.Load(directory);
        Assert.False(settings.AutoUpdateEnabled);
        Assert.Single(settings.Devices);
        Assert.Equal(new DevicePreference("", true, 5), settings.Devices["mouse"]);
        Assert.Equal(new[] { "1.2.3" }, settings.BlockedVersions);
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
