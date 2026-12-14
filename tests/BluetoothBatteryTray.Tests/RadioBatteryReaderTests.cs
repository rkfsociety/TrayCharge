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

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void ParsesAjazzBatteryLevelWithoutInferringConnectionFromUnusedReportBytes(byte batteryLevel)
    {
        byte[] report = [0x05, 0x00, 0x00, batteryLevel];

        Assert.Equal(batteryLevel, RadioBatteryReader.ParseAjazzBatteryReport(report));
        Assert.Equal(BatteryConnectionStatus.Connected, RadioBatteryReader.ParseAjazzConnectionStatus(report));
    }

    [Fact]
    public void RejectsAjazzReportWhenDisconnected()
    {
        byte[] report = [0x05, 0x00, 0x00, 0x00];

        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport(report));
        Assert.Equal(BatteryConnectionStatus.Disconnected, RadioBatteryReader.ParseAjazzConnectionStatus(report));
    }

    [Fact]
    public void RejectsAjazzReportWithUnknownConnectionStatus()
    {
        byte[] report = [0x05, 0x00, 0x00, 101];

        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport(report));
        Assert.Equal(BatteryConnectionStatus.Unknown, RadioBatteryReader.ParseAjazzConnectionStatus(report));
    }

    [Fact]
    public void RejectsAjazzReportWhenThereIsNoActiveBatteryLevel()
    {
        byte[] report = [0x05, 0x00, 0x00, 0x00];

        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport(report));
    }

    [Fact]
    public void RejectsMissingAjazzReport()
    {
        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport(null));
    }

    [Fact]
    public void RejectsEmptyAjazzReport()
    {
        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport([]));
    }

    [Fact]
    public void RejectsShortAjazzReport()
    {
        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport([0x05, 0x00, 0x00]));
    }

    [Theory]
    [InlineData(0x04, 0x00, 0x00)]
    [InlineData(0x05, 0x01, 0x00)]
    [InlineData(0x05, 0x00, 0x01)]
    public void RejectsAjazzReportWithInvalidHeader(byte header0, byte header1, byte header2)
    {
        byte[] report = [header0, header1, header2, 80];

        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport(report));
    }

    [Fact]
    public void RejectsAjazzBatteryLevelAbove100()
    {
        byte[] report = [0x05, 0x00, 0x00, 101];

        Assert.Null(RadioBatteryReader.ParseAjazzBatteryReport(report));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    public void ParsesMoreBetterBatteryLevelAtValidBoundaries(byte batteryLevel)
    {
        byte[] report = [0xB5, 0x01, 0x00, batteryLevel];

        Assert.True(RadioBatteryReader.TryParseMoreBetterBatteryReport(report, out var parsedLevel));
        Assert.Equal(batteryLevel, parsedLevel);
    }

    [Fact]
    public void RejectsMissingMoreBetterReportAndResetsOutputLevel()
    {
        Assert.False(RadioBatteryReader.TryParseMoreBetterBatteryReport(null, out var parsedLevel));
        Assert.Equal(0, parsedLevel);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RejectsMoreBetterReportShorterThanRequiredFormat(int reportLength)
    {
        var report = new byte[reportLength];

        Assert.False(RadioBatteryReader.TryParseMoreBetterBatteryReport(report, out _));
    }

    [Theory]
    [InlineData(0xB4, 0x01)]
    [InlineData(0xB5, 0x02)]
    public void RejectsMoreBetterReportWithInvalidSignature(byte signature, byte command)
    {
        byte[] report = [signature, command, 0x00, 50];

        Assert.False(RadioBatteryReader.TryParseMoreBetterBatteryReport(report, out _));
    }

    [Fact]
    public void RejectsMoreBetterBatteryLevelAbove100()
    {
        byte[] report = [0xB5, 0x01, 0x00, 101];

        Assert.False(RadioBatteryReader.TryParseMoreBetterBatteryReport(report, out _));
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
