using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BluetoothBatteryTray;

internal sealed record BluetoothPnPDeviceInfo(int? BatteryLevel, string[] CategoryIds);

internal static class BluetoothPnPBatteryReader
{
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfAllClasses = 0x00000004;
    private const uint DevpropTypeByte = 0x00000003;
    private const uint DevpropTypeString = 0x00000012;
    private const uint DevpropTypeStringList = 0x00002012;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorNotFound = 1168;

    private static readonly DevPropKey BatteryLevelKey = new(
        new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        2);
    private static readonly DevPropKey BluetoothAddressKey = new(
        new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"),
        1);
    private static readonly DevPropKey DeviceContainerCategoryKey = new(
        new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"),
        90);

    public static IReadOnlyDictionary<string, BluetoothPnPDeviceInfo> ReadDevicesByAddress(Action<string>? warning = null)
    {
        var results = new Dictionary<string, BluetoothPnPDeviceInfo>(StringComparer.OrdinalIgnoreCase);
        Exception? classicError = null;
        Exception? lowEnergyError = null;

        try
        {
            ReadEnumerator("BTHENUM", results);
        }
        catch (Exception exception)
        {
            classicError = exception;
            warning?.Invoke($"Не удалось перечислить Bluetooth PnP-устройства BTHENUM: {exception.Message}");
        }

        try
        {
            ReadEnumerator("BTHLE", results);
        }
        catch (Exception exception)
        {
            lowEnergyError = exception;
            warning?.Invoke($"Не удалось перечислить Bluetooth PnP-устройства BTHLE: {exception.Message}");
        }

        if (classicError is not null && lowEnergyError is not null)
            throw new AggregateException("Не удалось перечислить Bluetooth PnP-устройства ни для BTHENUM, ни для BTHLE.", classicError, lowEnergyError);

        return results;
    }

    private static void ReadEnumerator(string enumerator, IDictionary<string, BluetoothPnPDeviceInfo> results)
    {
        var rawDeviceInfoSet = SetupDiGetClassDevsW(
            IntPtr.Zero,
            enumerator,
            IntPtr.Zero,
            DigcfPresent | DigcfAllClasses);
        using var deviceInfoSet = new SafeDeviceInfoSetHandle(rawDeviceInfoSet);
        if (deviceInfoSet.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Не удалось перечислить Bluetooth-устройства {enumerator}.");

        for (uint index = 0; ; index++)
        {
            var deviceInfo = new SpDevInfoData
            {
                Size = (uint)Marshal.SizeOf<SpDevInfoData>()
            };
            if (!SetupDiEnumDeviceInfo(deviceInfoSet, index, ref deviceInfo))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorNoMoreItems)
                    return;

                throw new Win32Exception(error, $"Не удалось прочитать список Bluetooth-устройств {enumerator}.");
            }

            int? batteryLevel = TryReadByteProperty(deviceInfoSet, ref deviceInfo, BatteryLevelKey, out var rawBatteryLevel)
                && rawBatteryLevel <= 100
                    ? rawBatteryLevel
                    : null;
            if (!TryReadBluetoothAddress(deviceInfoSet, ref deviceInfo, out var address))
                continue;

            var categoryIds = TryReadCategoryIds(deviceInfoSet, ref deviceInfo, out var foundCategoryIds)
                ? foundCategoryIds
                : [];
            if (batteryLevel is null && categoryIds.Length == 0)
                continue;

            if (results.TryGetValue(address, out var existing))
            {
                results[address] = new BluetoothPnPDeviceInfo(
                    existing.BatteryLevel ?? batteryLevel,
                    existing.CategoryIds.Concat(categoryIds).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            }
            else
            {
                results[address] = new BluetoothPnPDeviceInfo(batteryLevel, categoryIds);
            }
        }
    }

    private static bool TryReadByteProperty(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDevInfoData deviceInfo,
        DevPropKey propertyKey,
        out int value)
    {
        var buffer = new byte[1];
        if (!TryReadProperty(deviceInfoSet, ref deviceInfo, propertyKey, buffer, out var propertyType, out var requiredSize))
        {
            value = 0;
            return false;
        }

        if (propertyType != DevpropTypeByte || requiredSize != 1)
        {
            value = 0;
            return false;
        }

        value = buffer[0];
        return true;
    }

    private static bool TryReadBluetoothAddress(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDevInfoData deviceInfo,
        out string address)
    {
        var buffer = new byte[128];
        if (!TryReadProperty(deviceInfoSet, ref deviceInfo, BluetoothAddressKey, buffer, out var propertyType, out var requiredSize)
            || propertyType != DevpropTypeString
            || requiredSize < 2
            || requiredSize > buffer.Length
            || requiredSize % 2 != 0)
        {
            address = string.Empty;
            return false;
        }

        var rawAddress = Encoding.Unicode.GetString(buffer, 0, (int)requiredSize).TrimEnd('\0');
        return TryNormalizeAddress(rawAddress, out address);
    }

    private static bool TryReadCategoryIds(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDevInfoData deviceInfo,
        out string[] categoryIds)
    {
        var buffer = new byte[2_048];
        if (!TryReadProperty(deviceInfoSet, ref deviceInfo, DeviceContainerCategoryKey, buffer, out var propertyType, out var requiredSize)
            || propertyType != DevpropTypeStringList
            || requiredSize < 2
            || requiredSize > buffer.Length
            || requiredSize % 2 != 0)
        {
            categoryIds = [];
            return false;
        }

        var rawCategories = Encoding.Unicode.GetString(buffer, 0, (int)requiredSize);
        categoryIds = rawCategories.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return categoryIds.Length > 0;
    }

    private static bool TryNormalizeAddress(string rawAddress, out string address)
    {
        var candidate = rawAddress.Trim();
        if (candidate.Length == 17
            && candidate[2] == candidate[5]
            && candidate[2] is ':' or '-')
        {
            candidate = candidate.Replace(":", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal);
        }

        if (candidate.Length == 12 && candidate.All(Uri.IsHexDigit))
        {
            address = candidate.ToUpperInvariant();
            return true;
        }

        address = string.Empty;
        return false;
    }

    private static bool TryReadProperty(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDevInfoData deviceInfo,
        DevPropKey propertyKey,
        byte[] buffer,
        out uint propertyType,
        out uint requiredSize)
    {
        if (SetupDiGetDevicePropertyW(
            deviceInfoSet,
            ref deviceInfo,
            ref propertyKey,
            out propertyType,
            buffer,
            (uint)buffer.Length,
            out requiredSize,
            0))
        {
            return true;
        }

        var error = Marshal.GetLastWin32Error();
        if (error == ErrorNotFound)
        {
            propertyType = 0;
            requiredSize = 0;
            return false;
        }

        throw new Win32Exception(error, "Не удалось прочитать свойство Bluetooth-устройства.");
    }

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        IntPtr classGuid,
        string enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDeviceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        SafeDeviceInfoSetHandle deviceInfoSet,
        uint memberIndex,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        ref DevPropKey propertyKey,
        out uint propertyType,
        [Out] byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize,
        uint flags);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public uint Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    private sealed class SafeDeviceInfoSetHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeDeviceInfoSetHandle(IntPtr handle) : base(ownsHandle: true)
        {
            SetHandle(handle);
        }

        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }
}
