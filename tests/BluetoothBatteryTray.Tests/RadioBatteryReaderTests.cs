using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class RadioBatteryReaderTests
{
    private static readonly byte[] ConnectedReplyPrefix =
    [
        0xFF, 0x0F, 0x05, 0xFE, 0x12, 0x04, 0x1F, 0x08, 0x05
    ];

    [Fact]
    public void ParsesBarracudaX2021LevelWhenPowerStateIsUnknown()
    {
        var report = CreateBarracudaX2021Report(0x0E38, 30, powerState: 0x05);

        Assert.Equal(30, RadioBatteryReader.ParseRazerBarracudaX2021BatteryReport(report));
    }

    [Fact]
    public void RejectsStaleReceiverResponse()
    {
        var report = CreateBarracudaX2021Report(
            3624,
            30,
            [0xFF, 0x01, 0x00, 0xFE, 0x12, 0x04, 0x1F, 0x08, 0x05]);

        Assert.Null(RadioBatteryReader.ParseRazerBarracudaX2021BatteryReport(report));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new byte[0])]
    public void RejectsMissingOrShortReports(byte[]? report)
    {
        Assert.Null(RadioBatteryReader.ParseRazerBarracudaX2021BatteryReport(report));
    }

    [Fact]
    public void RejectsReportShorterThanBatteryFields()
    {
        Assert.Null(RadioBatteryReader.ParseRazerBarracudaX2021BatteryReport(new byte[14]));
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(3624, 101)]
    public void RejectsInvalidVoltageOrBatteryLevel(int millivolts, byte level)
    {
        var report = CreateBarracudaX2021Report(millivolts, level);

        Assert.Null(RadioBatteryReader.ParseRazerBarracudaX2021BatteryReport(report));
    }

    private static byte[] CreateBarracudaX2021Report(
        int millivolts,
        byte batteryLevel,
        byte[]? prefix = null,
        byte powerState = 0x05)
    {
        var report = new byte[64];
        (prefix ?? ConnectedReplyPrefix).CopyTo(report, 0);
        report[11] = powerState;
        report[12] = (byte)(millivolts >> 8);
        report[13] = (byte)millivolts;
        report[14] = batteryLevel;
        return report;
    }
}
