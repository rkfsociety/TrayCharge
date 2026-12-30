using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class BluetoothGattBatteryReaderTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(55, 55)]
    [InlineData(100, 100)]
    public void ParsesStandardBatteryLevel(byte value, int expected)
    {
        Assert.Equal(expected, BluetoothGattBatteryReader.ParseBatteryLevel([value]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 101 })]
    [InlineData(new byte[] { 255 })]
    public void RejectsInvalidBatteryLevel(byte[]? value)
    {
        Assert.Null(BluetoothGattBatteryReader.ParseBatteryLevel(value));
    }

    [Fact]
    public async Task ReturnsLastSuccessfulValueAsFallbackBeforeFiveMinutes()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(42), () => now));

        now = now.AddMinutes(4).AddSeconds(59);
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(null), () => now));
    }

    [Fact]
    public async Task RepeatedFailuresDoNotExtendFallbackWindow()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(42), () => now));

        now = now.AddMinutes(4);
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(null), () => now));
        now = now.AddSeconds(30);
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(null), () => now));
        now = now.AddSeconds(30);
        Assert.Null(await cache.ReadAsync("device", () => Task.FromResult<int?>(null), () => now));
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, 1)]
    public async Task ReturnsNullAtOrAfterFiveMinuteBoundary(int minutes, int seconds)
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(42), () => now));

        now = now.AddMinutes(minutes).AddSeconds(seconds);
        Assert.Null(await cache.ReadAsync("device", () => Task.FromResult<int?>(null), () => now));
    }

    [Fact]
    public async Task EvaluatesFallbackAgeAfterReadCompletes()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(42), () => now));

        now = now.AddMinutes(4).AddSeconds(59);
        Assert.Null(await cache.ReadAsync("device", () =>
        {
            now = now.AddSeconds(2);
            return Task.FromResult<int?>(null);
        }, () => now));
    }

    [Fact]
    public async Task SuccessfulReadIsReturnedFromFreshCacheWithoutReadingAgain()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        var readCount = 0;

        Assert.Equal(42, await cache.ReadAsync("device", () =>
        {
            readCount++;
            return Task.FromResult<int?>(42);
        }, () => now));

        now = now.AddSeconds(59);
        Assert.Equal(42, await cache.ReadAsync("device", () =>
        {
            readCount++;
            return Task.FromResult<int?>(73);
        }, () => now));
        Assert.Equal(1, readCount);
    }

    [Fact]
    public async Task SuccessfulReadIsRefreshedAtOneMinuteBoundary()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        var readCount = 0;

        Assert.Equal(42, await cache.ReadAsync("device", () =>
        {
            readCount++;
            return Task.FromResult<int?>(42);
        }, () => now));

        now = now.AddMinutes(1);
        Assert.Equal(73, await cache.ReadAsync("device", () =>
        {
            readCount++;
            return Task.FromResult<int?>(73);
        }, () => now));
        Assert.Equal(2, readCount);
    }

    [Fact]
    public async Task SuccessfulAsyncReadStartsFreshCacheWindowWhenReadCompletes()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        var readCount = 0;
        var pendingRead = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var firstRead = cache.ReadAsync("device", () =>
        {
            readCount++;
            return pendingRead.Task;
        }, () => now);

        now = now.AddSeconds(30);
        var completionTime = now;
        pendingRead.SetResult(73);
        Assert.Equal(73, await firstRead);

        now = completionTime.AddSeconds(59);
        Assert.Equal(73, await cache.ReadAsync("device", () =>
        {
            readCount++;
            return Task.FromResult<int?>(42);
        }, () => now));
        Assert.Equal(1, readCount);
    }

    [Fact]
    public async Task SuccessfulReadReplacesStaleValueAndStartsNewFallbackWindow()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        Assert.Equal(42, await cache.ReadAsync("device", () => Task.FromResult<int?>(42), () => now));

        now = now.AddMinutes(2);
        Assert.Equal(73, await cache.ReadAsync("device", () => Task.FromResult<int?>(73), () => now));
        now = now.AddMinutes(4).AddSeconds(59);
        Assert.Equal(73, await cache.ReadAsync("device", () => Task.FromResult<int?>(null), () => now));
    }

    [Fact]
    public async Task CachedValuesAreIsolatedBetweenDifferentDeviceIds()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;

        Assert.Equal(42, await cache.ReadAsync("device-one", () => Task.FromResult<int?>(42), () => now));
        Assert.Equal(73, await cache.ReadAsync("device-two", () => Task.FromResult<int?>(73), () => now));

        now = now.AddMinutes(2);
        Assert.Equal(42, await cache.ReadAsync("device-one", () => Task.FromResult<int?>(null), () => now));
        Assert.Equal(73, await cache.ReadAsync("device-two", () => Task.FromResult<int?>(null), () => now));
    }

    [Fact]
    public async Task DeviceIdsAreComparedWithoutCaseSensitivityForFreshCache()
    {
        var cache = new BluetoothGattBatteryReader.GattBatteryCache();
        var now = DateTime.UtcNow;
        var readCount = 0;

        Assert.Equal(42, await cache.ReadAsync("Device-A", () =>
        {
            readCount++;
            return Task.FromResult<int?>(42);
        }, () => now));

        Assert.Equal(42, await cache.ReadAsync("device-a", () =>
        {
            readCount++;
            return Task.FromResult<int?>(73);
        }, () => now));
        Assert.Equal(1, readCount);
    }
}
