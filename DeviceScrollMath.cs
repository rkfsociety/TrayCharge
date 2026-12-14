namespace BluetoothBatteryTray;

// Pure geometry shared by the rendered scroll rail and its input handling.
internal static class DeviceScrollMath
{
    internal static int MaxOffset(int contentHeight, int viewportHeight) =>
        Math.Max(0, contentHeight - Math.Max(0, viewportHeight));

    internal static (int Top, int Length) Thumb(int contentHeight, int viewportHeight, int trackHeight, int offset, int minLength)
    {
        if (trackHeight <= 0)
            return (0, 0);
        var max = MaxOffset(contentHeight, viewportHeight);
        if (max == 0 || contentHeight <= 0)
            return (0, trackHeight);
        var length = Math.Clamp((int)Math.Round(trackHeight * (double)Math.Max(0, viewportHeight) / contentHeight),
            Math.Clamp(minLength, 1, trackHeight), trackHeight);
        var top = (int)Math.Round((trackHeight - length) * (double)Math.Clamp(offset, 0, max) / max);
        return (top, length);
    }

    internal static int OffsetFromThumb(int position, int travel, int maxOffset) =>
        travel <= 0 || maxOffset <= 0 ? 0
            : (int)Math.Round(Math.Clamp(position, 0, travel) * (double)maxOffset / travel);
}
