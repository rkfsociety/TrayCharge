using System.Collections.Concurrent;
using System.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace BluetoothBatteryTray;

internal static class BluetoothGattBatteryReader
{
    private static readonly Guid BatteryServiceUuid = new("0000180F-0000-1000-8000-00805F9B34FB");
    private static readonly Guid BatteryLevelCharacteristicUuid = new("00002A19-0000-1000-8000-00805F9B34FB");
    private static readonly ConcurrentDictionary<string, (int? Level, DateTime ReadAt)> CachedLevels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan SuccessfulReadCacheDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FailedReadCacheDuration = TimeSpan.FromMinutes(5);

    public static async Task<int?> ReadBatteryLevelAsync(string deviceId)
    {
        var now = DateTime.UtcNow;
        if (CachedLevels.TryGetValue(deviceId, out var cached)
            && now - cached.ReadAt < (cached.Level is null ? FailedReadCacheDuration : SuccessfulReadCacheDuration))
        {
            return cached.Level;
        }

        var batteryLevel = await ReadUncachedBatteryLevelAsync(deviceId);
        if (batteryLevel is int level)
        {
            CachedLevels[deviceId] = (level, DateTime.UtcNow);
            return level;
        }

        if (CachedLevels.TryGetValue(deviceId, out cached))
            return cached.Level;

        CachedLevels[deviceId] = (null, DateTime.UtcNow);
        return null;
    }

    private static async Task<int?> ReadUncachedBatteryLevelAsync(string deviceId)
    {
        int? lowestBatteryLevel = null;
        try
        {
            using var device = await BluetoothLEDevice.FromIdAsync(deviceId);
            if (device is null)
                return null;

            var servicesResult = await device.GetGattServicesForUuidAsync(
                BatteryServiceUuid,
                BluetoothCacheMode.Uncached);
            if (servicesResult.Status != GattCommunicationStatus.Success)
                return null;

            foreach (var service in servicesResult.Services)
            {
                using (service)
                {
                    try
                    {
                        var characteristicsResult = await service.GetCharacteristicsForUuidAsync(
                            BatteryLevelCharacteristicUuid,
                            BluetoothCacheMode.Uncached);
                        if (characteristicsResult.Status != GattCommunicationStatus.Success)
                            continue;

                        foreach (var characteristic in characteristicsResult.Characteristics)
                        {
                            var readResult = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached);
                            if (readResult.Status != GattCommunicationStatus.Success)
                                continue;

                            using var reader = DataReader.FromBuffer(readResult.Value);
                            if (reader.UnconsumedBufferLength != 1)
                                continue;

                            var level = ParseBatteryLevel([reader.ReadByte()]);
                            if (level is int validLevel
                                && (lowestBatteryLevel is null || validLevel < lowestBatteryLevel))
                            {
                                lowestBatteryLevel = validLevel;
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        Debug.WriteLine($"Не удалось прочитать GATT-заряд устройства {device.Name}: {exception.Message}");
                    }
                }
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Не удалось подключиться к GATT-службе батареи устройства: {exception.Message}");
        }

        return lowestBatteryLevel;
    }

    internal static int? ParseBatteryLevel(byte[]? value) =>
        value is { Length: 1 } && value[0] <= 100 ? value[0] : null;
}
