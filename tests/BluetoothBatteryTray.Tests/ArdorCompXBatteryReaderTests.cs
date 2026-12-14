using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class ArdorCompXBatteryReaderTests
{
    [Fact]
    public void ReadOnlyRequestHasCorrectCommandAndChecksum()
    {
        Assert.Equal(new byte[] { 8, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x49 },
            ArdorCompXBatteryReader.CreateBatteryRequest());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(50)]
    [InlineData(100)]
    public void AcceptsValidBatteryReports(int percentage) =>
        Assert.Equal(percentage, ArdorCompXBatteryReader.ParseBatteryReport(Report(percentage)));

    [Fact]
    public void RejectsMissingOrTruncatedReport()
    {
        Assert.Null(ArdorCompXBatteryReader.ParseBatteryReport(null));
        Assert.Null(ArdorCompXBatteryReader.ParseBatteryReport(new byte[16]));
        Assert.Null(ArdorCompXBatteryReader.ParseBatteryReport(new byte[18]));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(255)]
    public void RejectsImpossibleBatteryLevel(int percentage) =>
        Assert.Null(ArdorCompXBatteryReader.ParseBatteryReport(Report(percentage)));

    [Fact]
    public void RejectsCorruptedChecksum()
    {
        var report = Report(80);
        report[16] ^= 1;
        Assert.Null(ArdorCompXBatteryReader.ParseBatteryReport(report));
    }

    [Fact]
    public void RejectsOtherCommandsEvenWithValidChecksum()
    {
        var report = Report(80);
        report[1] = 3;
        report[16]++;
        Assert.Null(ArdorCompXBatteryReader.ParseBatteryReport(report));
    }

    private static byte[] Report(int percentage)
    {
        var report = new byte[17];
        report[0] = 9;
        report[1] = 4;
        report[6] = (byte)percentage;
        report[16] = unchecked((byte)(0x55 - 9 - 4 - percentage));
        return report;
    }
}
