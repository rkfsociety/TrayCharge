using System.Diagnostics;

namespace BluetoothBatteryTray;

// CompX split HID battery protocol, independently integrated into TrayCharge.
// Reference: https://github.com/KhromotozzDevOut/ardor-mouse-battery-tray
internal static class ArdorCompXBatteryReader
{
    private const ushort VendorId = 0x25A7;
    private const ushort WiredProductId = 0xFA7B;
    private const ushort WirelessProductId = 0xFA7C;
    private const ushort InputPage = 0xFF01;
    private const ushort FeaturePage = 0xFF02;
    private const int ReportLength = 17;

    private static readonly HidFeatureDeviceFilter[] Filters =
    [
        new(VendorId, WirelessProductId, InputPage, 0, 0, -1, ReportLength),
        new(VendorId, WirelessProductId, FeaturePage, 0, ReportLength, -1),
        new(VendorId, WiredProductId, InputPage, 0, 0, -1, ReportLength),
        new(VendorId, WiredProductId, FeaturePage, 0, ReportLength, -1)
    ];

    internal static byte[] CreateBatteryRequest()
    {
        // Read battery only; no changes to DPI, lighting or onboard memory.
        var request = new byte[ReportLength];
        request[0] = 0x08;
        request[1] = 0x04;
        request[16] = 0x49;
        return request;
    }

    internal static int? ParseBatteryReport(byte[]? report)
    {
        if (report is not { Length: ReportLength }
            || report[0] != 0x09 || report[1] != 0x04
            || report[6] > 100)
            return null;

        var sum = 0;
        foreach (var value in report)
            sum += value;

        return (sum & 0xFF) == 0x55 ? report[6] : null;
    }

    public static IReadOnlyList<BatteryDevice> ReadDevices()
    {
        IReadOnlyList<HidFeatureDevice> endpoints = Array.Empty<HidFeatureDevice>();
        try
        {
            endpoints = HidFeatureDeviceEnumerator.Enumerate(Filters);
            // IDs are shared across several CompX models. A live wired response
            // wins over the receiver to avoid duplicate readings when charging.
            var device = Query(endpoints, WiredProductId) ?? Query(endpoints, WirelessProductId);
            return device is null ? [] : [device];
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"ARDOR CompX battery query failed: {exception.Message}");
            return [];
        }
        finally
        {
            foreach (var endpoint in endpoints)
                endpoint.Dispose();
        }
    }

    private static BatteryDevice? Query(IReadOnlyList<HidFeatureDevice> endpoints, ushort product)
    {
        var input = endpoints.Where(device => device.Filter.ProductId == product && device.Filter.UsagePage == InputPage).ToArray();
        var feature = endpoints.Where(device => device.Filter.ProductId == product && device.Filter.UsagePage == FeaturePage).ToArray();
        // Never pair arbitrary interfaces across multiple identical receivers.
        if (input.Length != 1 || feature.Length != 1)
            return null;

        var request = CreateBatteryRequest();
        var timer = Stopwatch.StartNew();
        var report = input[0].ReadInputReport(800, () => feature[0].SetFeature(request));
        while (report is not null)
        {
            if (ParseBatteryReport(report) is int level)
            {
                var name = feature[0].ProductName;
                if (!name.Contains("ARDOR", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("Immortality", StringComparison.OrdinalIgnoreCase))
                    name = "ARDOR CompX";

                // A checksummed battery reply in the current request window is
                // the available link evidence; receiver caching must be tested
                // on the target hardware before making stronger guarantees.
                return new BatteryDevice(
                    $"radio:{VendorId:X4}:CompX",
                    name,
                    product == WiredProductId ? "USB" : "Радиоканал 2,4 ГГц",
                    level,
                    BluetoothDeviceType.Mouse,
                    BatteryConnectionStatus.Connected);
            }

            var remaining = 800 - (int)timer.ElapsedMilliseconds;
            if (remaining <= 0)
                break;
            report = input[0].ReadInputReport(remaining);
        }

        return null;
    }
}
