using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BluetoothBatteryTray;

internal readonly record struct HidFeatureDeviceFilter(
    ushort VendorId,
    ushort ProductId,
    ushort UsagePage,
    ushort Usage,
    ushort FeatureReportByteLength,
    int InterfaceNumber,
    ushort InputReportByteLength = 0,
    ushort OutputReportByteLength = 0)
{
    public bool UsesOutputReport => InputReportByteLength > 0 && OutputReportByteLength > 0;
    public bool UsesInputReport => InputReportByteLength > 0;
}

internal sealed class HidFeatureDevice : IDisposable
{
    private readonly SafeFileHandle handle;

    internal HidFeatureDevice(
        SafeFileHandle handle,
        string path,
        string productName,
        HidFeatureDeviceFilter filter)
    {
        this.handle = handle;
        Path = path;
        ProductName = productName;
        Filter = filter;
    }

    public string Path { get; }
    public string ProductName { get; }
    public HidFeatureDeviceFilter Filter { get; }

    public bool SetFeature(byte[] report) =>
        report.Length == Filter.FeatureReportByteLength
        && HidFeatureDeviceEnumerator.HidDSetFeature(handle, report, report.Length);

    public byte[]? GetFeature(byte reportId)
    {
        var report = new byte[Filter.FeatureReportByteLength];
        report[0] = reportId;
        return HidFeatureDeviceEnumerator.HidDGetFeature(handle, report, report.Length)
            ? report
            : null;
    }

    public byte[]? SendOutputReportAndRead(byte[] report, int timeoutMilliseconds) =>
        HidFeatureDeviceEnumerator.SendOutputReportAndRead(handle, Filter, report, timeoutMilliseconds);

    public byte[]? ReadInputReport(int timeoutMilliseconds, Func<bool>? sendRequest = null) =>
        HidFeatureDeviceEnumerator.ReadInputReport(handle, Filter, timeoutMilliseconds, sendRequest);

    public void Dispose() => handle.Dispose();
}

internal static class HidFeatureDeviceEnumerator
{
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorInsufficientBuffer = 122;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint ShareRead = 0x00000001;
    private const uint ShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int ErrorIoPending = 997;
    private const uint WaitObject0 = 0;
    private const uint HidpStatusSuccess = 0x00110000;

    public static IReadOnlyList<HidFeatureDevice> Enumerate(
        IReadOnlyCollection<HidFeatureDeviceFilter> filters)
    {
        HidDGetHidGuid(out var hidGuid);
        using var deviceInfoSet = new SafeDeviceInfoSetHandle(
            SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface));
        if (deviceInfoSet.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось перечислить HID-устройства.");

        var devices = new List<HidFeatureDevice>();
        for (uint index = 0; ; index++)
        {
            var interfaceData = new SpDeviceInterfaceData
            {
                Size = (uint)Marshal.SizeOf<SpDeviceInterfaceData>()
            };
            if (!SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorNoMoreItems)
                    return devices;

                DisposeDevices(devices);
                throw new Win32Exception(error, "Не удалось перечислить HID-интерфейсы.");
            }

            var path = GetDevicePath(deviceInfoSet, ref interfaceData);
            if (path is null)
                continue;

            var pathFilters = filters.Where(filter => MatchesPath(path, filter)).ToArray();
            if (pathFilters.Length == 0)
                continue;

            var handle = CreateFileW(
                path,
                GenericRead | GenericWrite,
                ShareRead | ShareWrite,
                IntPtr.Zero,
                OpenExisting,
                RequiresOverlappedIo(pathFilters) ? FileFlagOverlapped : 0,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            if (!TryMatchDevice(handle, pathFilters, out var matchedFilter, out var productName))
            {
                handle.Dispose();
                continue;
            }

            devices.Add(new HidFeatureDevice(handle, path, productName, matchedFilter));
        }
    }

    internal static byte[]? SendOutputReportAndRead(
        SafeFileHandle handle,
        HidFeatureDeviceFilter filter,
        byte[] report,
        int timeoutMilliseconds)
    {
        if (!filter.UsesOutputReport
            || report.Length != filter.OutputReportByteLength
            || timeoutMilliseconds <= 0)
        {
            return null;
        }

        return ReadInputReport(handle, filter, timeoutMilliseconds,
            () => HidDSetOutputReport(handle, report, report.Length));
    }

    internal static byte[]? ReadInputReport(
        SafeFileHandle handle,
        HidFeatureDeviceFilter filter,
        int timeoutMilliseconds,
        Func<bool>? sendRequest)
    {
        if (!filter.UsesInputReport || timeoutMilliseconds <= 0)
            return null;

        var response = new byte[filter.InputReportByteLength];
        var overlapped = new NativeOverlapped();
        overlapped.Event = CreateEventW(IntPtr.Zero, true, false, null);
        if (overlapped.Event == IntPtr.Zero)
            return null;

        var responsePin = GCHandle.Alloc(response, GCHandleType.Pinned);

        try
        {
            if (!ReadFile(handle, responsePin.AddrOfPinnedObject(), (uint)response.Length, IntPtr.Zero, ref overlapped)
                && Marshal.GetLastWin32Error() != ErrorIoPending)
            {
                return null;
            }

            if (sendRequest is not null && !sendRequest())
            {
                CancelIoEx(handle, ref overlapped);
                _ = GetOverlappedResult(handle, ref overlapped, out _, true);
                return null;
            }

            if (WaitForSingleObject(overlapped.Event, (uint)timeoutMilliseconds) != WaitObject0)
            {
                CancelIoEx(handle, ref overlapped);
                _ = GetOverlappedResult(handle, ref overlapped, out _, true);
                return null;
            }

            return GetOverlappedResult(handle, ref overlapped, out var bytesRead, false)
                && bytesRead > 0
                    ? response.AsSpan(0, checked((int)bytesRead)).ToArray()
                    : null;
        }
        finally
        {
            responsePin.Free();
            _ = CloseHandle(overlapped.Event);
        }
    }

    private static bool TryMatchDevice(
        SafeFileHandle handle,
        IReadOnlyCollection<HidFeatureDeviceFilter> filters,
        out HidFeatureDeviceFilter matchedFilter,
        out string productName)
    {
        var attributes = new HidAttributes
        {
            Size = (uint)Marshal.SizeOf<HidAttributes>()
        };
        if (!HidDGetAttributes(handle, ref attributes))
        {
            matchedFilter = default;
            productName = string.Empty;
            return false;
        }

        if (!HidDGetPreparsedData(handle, out var preparsedData))
        {
            matchedFilter = default;
            productName = string.Empty;
            return false;
        }

        try
        {
            if (HidPGetCaps(preparsedData, out var capabilities) != HidpStatusSuccess)
            {
                matchedFilter = default;
                productName = string.Empty;
                return false;
            }

            foreach (var filter in filters)
            {
                if (attributes.VendorId == filter.VendorId
                    && attributes.ProductId == filter.ProductId
                    && capabilities.UsagePage == filter.UsagePage
                    && (filter.Usage == 0 || capabilities.Usage == filter.Usage)
                    && (filter.UsesOutputReport
                        ? capabilities.InputReportByteLength == filter.InputReportByteLength
                            && capabilities.OutputReportByteLength == filter.OutputReportByteLength
                        : filter.UsesInputReport
                            ? capabilities.InputReportByteLength == filter.InputReportByteLength
                            : capabilities.FeatureReportByteLength == filter.FeatureReportByteLength))
                {
                    matchedFilter = filter;
                    productName = ReadProductName(handle);
                    return true;
                }
            }
        }
        finally
        {
            HidDFreePreparsedData(preparsedData);
        }

        matchedFilter = default;
        productName = string.Empty;
        return false;
    }

    private static string? GetDevicePath(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDeviceInterfaceData interfaceData)
    {
        _ = SetupDiGetDeviceInterfaceDetailW(
            deviceInfoSet,
            ref interfaceData,
            IntPtr.Zero,
            0,
            out var requiredSize,
            IntPtr.Zero);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || requiredSize < 6)
            return null;

        var detailData = Marshal.AllocHGlobal(checked((int)requiredSize));
        try
        {
            Marshal.WriteInt32(detailData, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetailW(
                deviceInfoSet,
                ref interfaceData,
                detailData,
                requiredSize,
                out _,
                IntPtr.Zero))
            {
                return null;
            }

            return Marshal.PtrToStringUni(IntPtr.Add(detailData, sizeof(int)));
        }
        finally
        {
            Marshal.FreeHGlobal(detailData);
        }
    }

    private static bool MatchesPath(string path, HidFeatureDeviceFilter filter)
    {
        var vendorProduct = $"VID_{filter.VendorId:X4}&PID_{filter.ProductId:X4}";
        var interfaceId = $"&MI_{filter.InterfaceNumber:X2}";
        return path.Contains(vendorProduct, StringComparison.OrdinalIgnoreCase)
            && (filter.InterfaceNumber < 0 || path.Contains(interfaceId, StringComparison.OrdinalIgnoreCase));
    }

    private static bool RequiresOverlappedIo(IReadOnlyCollection<HidFeatureDeviceFilter> filters) =>
        filters.Any(filter => filter.UsesInputReport);

    private static string ReadProductName(SafeFileHandle handle)
    {
        var buffer = new byte[512];
        return HidDGetProductString(handle, buffer, buffer.Length)
            ? Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim()
            : string.Empty;
    }

    private static void DisposeDevices(IEnumerable<HidFeatureDevice> devices)
    {
        foreach (var device in devices)
            device.Dispose();
    }

    [DllImport("hid.dll", EntryPoint = "HidD_GetHidGuid")]
    private static extern void HidDGetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", EntryPoint = "HidD_GetAttributes", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidDGetAttributes(SafeFileHandle handle, ref HidAttributes attributes);

    [DllImport("hid.dll", EntryPoint = "HidD_GetPreparsedData", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidDGetPreparsedData(SafeFileHandle handle, out IntPtr preparsedData);

    [DllImport("hid.dll", EntryPoint = "HidD_FreePreparsedData")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidDFreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", EntryPoint = "HidD_GetProductString", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidDGetProductString(SafeFileHandle handle, [Out] byte[] buffer, int bufferLength);

    [DllImport("hid.dll", EntryPoint = "HidD_SetFeature", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool HidDSetFeature(SafeFileHandle handle, [In] byte[] report, int reportLength);

    [DllImport("hid.dll", EntryPoint = "HidD_GetFeature", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool HidDGetFeature(SafeFileHandle handle, [Out] byte[] report, int reportLength);

    [DllImport("hid.dll", EntryPoint = "HidD_SetOutputReport", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool HidDSetOutputReport(SafeFileHandle handle, [In] byte[] report, int reportLength);

    [DllImport("hid.dll", EntryPoint = "HidP_GetCaps")]
    private static extern uint HidPGetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDeviceInterfaces", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        SafeDeviceInfoSetHandle deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        SafeDeviceInfoSetHandle deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "CreateEventW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(IntPtr eventAttributes, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll", EntryPoint = "ReadFile", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(
        SafeFileHandle file,
        IntPtr buffer,
        uint numberOfBytesToRead,
        IntPtr numberOfBytesRead,
        ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", EntryPoint = "GetOverlappedResult", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle file,
        ref NativeOverlapped overlapped,
        out uint numberOfBytesTransferred,
        bool wait);

    [DllImport("kernel32.dll", EntryPoint = "CancelIoEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle file, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", EntryPoint = "WaitForSingleObject", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOverlapped
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr Event;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        public uint Size;
        public ushort VendorId;
        public ushort ProductId;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint Size;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    private sealed class SafeDeviceInfoSetHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeDeviceInfoSetHandle(IntPtr handle) : base(ownsHandle: true) => SetHandle(handle);

        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }
}
