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
}
