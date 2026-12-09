namespace BluetoothBatteryTray;

internal static class RadioBatteryReader
{
    private const ushort RazerVendorId = 0x1532;
    private const ushort RazerBarracudaX2021ProductId = 0x0536;
    private const ushort AjazzVendorId = 0x3151;
    private const ushort Ajazz8KReceiverProductId = 0x5007;
    private const ushort MoreBetterVendorId = 0x1EA7;
    private const ushort MoreBetterMouseReceiverProductId = 0x0066;

    private static readonly HidFeatureDeviceFilter[] DeviceFilters =
    [
        new(RazerVendorId, RazerBarracudaX2021ProductId, 0xFF00, 0x0001, 64, 3),
        new(AjazzVendorId, Ajazz8KReceiverProductId, 0xFFFF, 0x0002, 65, 2),
        new(MoreBetterVendorId, MoreBetterMouseReceiverProductId, 0xFFB5, 0x0001, 0, 1, 8, 8)
    ];

    private static readonly byte[] RazerRequest =
    [
        0xFF, 0x0A, 0x00, 0xFD, 0x04, 0x12, 0xF1, 0x02, 0x05
    ];

    private static readonly byte[] RazerConnectedReplyPrefix =
    [
        0xFF, 0x0F, 0x05, 0xFE, 0x12, 0x04, 0x1F, 0x08, 0x05
    ];

    private static readonly byte[] MoreBetterBatteryRequest =
    [
        0xB5, 0x01, 0, 0, 0, 0, 0, 0
    ];

    public static IReadOnlyList<BatteryDevice> ReadDevices()
    {
        var hidDevices = HidFeatureDeviceEnumerator.Enumerate(DeviceFilters);
        var batteryDevices = new List<BatteryDevice>();
        try
        {
            foreach (var hidDevice in hidDevices)
            {
                var batteryLevel = hidDevice.Filter.VendorId switch
                {
                    RazerVendorId => ReadRazerBarracudaXBattery(hidDevice),
                    MoreBetterVendorId => ReadMoreBetterMouseBattery(hidDevice),
                    _ => ReadAjazz8KReceiverBattery(hidDevice)
                };
                if (batteryLevel is not int level)
                    continue;

                var (id, fallbackName, type) = hidDevice.Filter.VendorId switch
                {
                    RazerVendorId => ($"radio:{RazerVendorId:X4}:{RazerBarracudaX2021ProductId:X4}:{hidDevice.Path}", "Razer Barracuda X", BluetoothDeviceType.Headphones),
                    MoreBetterVendorId => ($"radio:{MoreBetterVendorId:X4}:{MoreBetterMouseReceiverProductId:X4}:{hidDevice.Path}", "2.4G Mouse", BluetoothDeviceType.Mouse),
                    _ => ($"radio:{AjazzVendorId:X4}:{Ajazz8KReceiverProductId:X4}:{hidDevice.Path}", "AJAZZ 2.4G 8K", BluetoothDeviceType.Mouse)
                };
                var name = string.IsNullOrWhiteSpace(hidDevice.ProductName)
                    || hidDevice.ProductName.Equals("Hid Interface", StringComparison.OrdinalIgnoreCase)
                        ? fallbackName
                        : hidDevice.ProductName;

                batteryDevices.Add(new BatteryDevice(
                    id,
                    name,
                    "Радиоканал 2,4 ГГц",
                    level,
                    type));
            }
        }
        finally
        {
            foreach (var hidDevice in hidDevices)
                hidDevice.Dispose();
        }

        return batteryDevices;
    }

    private static int? ReadRazerBarracudaXBattery(HidFeatureDevice device)
    {
        var request = new byte[device.Filter.FeatureReportByteLength];
        RazerRequest.CopyTo(request, 0);
        if (!device.SetFeature(request))
            return null;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Thread.Sleep(100);
            var report = device.GetFeature(0xFF);
            var batteryLevel = ParseRazerBatteryReport(report);
            if (batteryLevel is not null)
                return batteryLevel;
        }

        return null;
    }

    internal static int? ParseRazerBatteryReport(byte[]? report)
    {
        if (report is null || report.Length < 15 || !HasPrefix(report, RazerConnectedReplyPrefix))
            return null;

        var millivolts = (report[12] << 8) | report[13];
        var batteryLevel = report[14];
        return millivolts > 0 && batteryLevel <= 100 ? batteryLevel : null;
    }

    internal static int? ParseAjazzBatteryReport(byte[]? report)
    {
        if (report is null
            || report.Length < 4
            || report[0] != 0x05
            || report[1] != 0
            || report[2] != 0)
        {
            return null;
        }

        var batteryLevel = report[3];
        return batteryLevel is >= 1 and <= 100 ? batteryLevel : null;
    }

    private static int? ReadAjazz8KReceiverBattery(HidFeatureDevice device)
    {
        var poll = new byte[device.Filter.FeatureReportByteLength];
        poll[0] = 0x00;
        poll[1] = 0xF7;
        if (!device.SetFeature(poll))
            return null;

        Thread.Sleep(50);
        return ParseAjazzBatteryReport(device.GetFeature(0x05));
    }

    private static int? ReadMoreBetterMouseBattery(HidFeatureDevice device)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var report = device.SendOutputReportAndRead(MoreBetterBatteryRequest, 900);
            if (report is { Length: >= 4 }
                && report[0] == 0xB5
                && report[1] == 0x01
                && report[3] <= 100)
            {
                return report[3];
            }

            Thread.Sleep(120);
        }

        return null;
    }

    private static bool HasPrefix(byte[] report, byte[] prefix) =>
        report.AsSpan().StartsWith(prefix);
}
