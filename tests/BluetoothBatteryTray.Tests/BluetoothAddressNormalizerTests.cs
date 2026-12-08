using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class BluetoothAddressNormalizerTests
{
    [Theory]
    [InlineData("001122334455", "001122334455")]
    [InlineData("aa:bb:cc:dd:ee:ff", "AABBCCDDEEFF")]
    [InlineData("aa-bb-cc-dd-ee-ff", "AABBCCDDEEFF")]
    [InlineData("  aa:bb:cc:dd:ee:ff  ", "AABBCCDDEEFF")]
    public void NormalizesSupportedAddressForms(string input, string expected)
    {
        Assert.True(BluetoothAddressNormalizer.TryNormalizeAddress(input, out var address));
        Assert.Equal(expected, address);
    }

    [Theory]
    [InlineData(":a:bb:cc:dd:ee:ff")]
    [InlineData("aa-bb:cc-dd-ee-ff")]
    [InlineData("aa:bb:cc:dd:ee")]
    [InlineData("00112233445g")]
    [InlineData("00:11-22:33-44:55")]
    [InlineData("aa:bb:cc:dd-ee:ff")]
    [InlineData("aa:bb:cc-dd:ee:ff")]
    public void RejectsUnsupportedOrMalformedAddressForms(string input)
    {
        Assert.False(BluetoothAddressNormalizer.TryNormalizeAddress(input, out var address));
        Assert.Equal(string.Empty, address);
    }
}
