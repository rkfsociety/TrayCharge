namespace BluetoothBatteryTray;

internal static class BluetoothAddressNormalizer
{
    internal static bool TryNormalizeAddress(string rawAddress, out string address)
    {
        var candidate = rawAddress.Trim();
        if (candidate.Length == 17
            && candidate[2] is ':' or '-')
        {
            var separator = candidate[2];
            if (candidate[5] != separator
                || candidate[8] != separator
                || candidate[11] != separator
                || candidate[14] != separator)
            {
                address = string.Empty;
                return false;
            }

            candidate = candidate.Replace(separator.ToString(), string.Empty, StringComparison.Ordinal);
        }

        if (candidate.Length == 12 && candidate.All(Uri.IsHexDigit))
        {
            address = candidate.ToUpperInvariant();
            return true;
        }

        address = string.Empty;
        return false;
    }
}
