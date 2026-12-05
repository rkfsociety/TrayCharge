namespace BluetoothBatteryTray;

internal static class RadioBatteryReader
{
    private const ushort RazerVendorId = 0x1532;
    private const ushort RazerBarracudaX2021ProductId = 0x0536;
    private const ushort AjazzVendorId = 0x3151;
    private const ushort Ajazz8KReceiverProductId = 0x5007;

    private static readonly HidFeatureDeviceFilter[] DeviceFilters =
    [
        new(RazerVendorId, RazerBarracudaX2021ProductId, 0xFF00, 0x0001, 64, 3),
        new(AjazzVendorId, Ajazz8KReceiverProductId, 0xFFFF, 0x0002, 65, 2)
    ];

    private static readonly byte[] RazerRequest =
    [
        0xFF, 0x0A, 0x00, 0xFD, 0x04, 0x12, 0xF1, 0x02, 0x05
    ];

    private static readonly byte[] RazerConnectedReplyPrefix =
    [
        0xFF, 0x0F, 0x05, 0xFE, 0x12, 0x04, 0x1F, 0x08, 0x05
    ];

    public static IReadOnlyList<BatteryDevice> ReadDevices()
    {
        var hidDevices = HidFeatureDeviceEnumerator.Enumerate(DeviceFilters);
        var batteryDevices = new List<BatteryDevice>();
        try
        {
            foreach (var hidDevice in hidDevices)
            {
                var batteryLevel = hidDevice.Filter.VendorId == RazerVendorId
                    ? ReadRazerBarracudaXBattery(hidDevice)
                    : ReadAjazz8KReceiverBattery(hidDevice);
                if (batteryLevel is not int level)
                    continue;

                var (id, fallbackName, type) = hidDevice.Filter.VendorId == RazerVendorId
                    ? ($"radio:{RazerVendorId:X4}:{RazerBarracudaX2021ProductId:X4}:{hidDevice.Path}", "Razer Barracuda X", BluetoothDeviceType.Headphones)
                    : ($"radio:{AjazzVendorId:X4}:{Ajazz8KReceiverProductId:X4}:{hidDevice.Path}", "AJAZZ 2.4G 8K", BluetoothDeviceType.Mouse);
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
            if (report is null || report.Length < 15)
                continue;

            if (!HasPrefix(report, RazerConnectedReplyPrefix))
                continue;

            var millivolts = (report[12] << 8) | report[13];
            var batteryLevel = report[14];
            return millivolts > 0 && batteryLevel <= 100 ? batteryLevel : null;
        }

        return null;
    }

    private static int? ReadAjazz8KReceiverBattery(HidFeatureDevice device)
    {
        var poll = new byte[device.Filter.FeatureReportByteLength];
        poll[0] = 0x00;
        poll[1] = 0xF7;
        if (!device.SetFeature(poll))
            return null;

        Thread.Sleep(50);
        var report = device.GetFeature(0x05);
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

    private static bool HasPrefix(byte[] report, byte[] prefix) =>
        report.AsSpan().StartsWith(prefix);
}
