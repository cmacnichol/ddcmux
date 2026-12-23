namespace DdcMux.Hardware.Win32;

internal readonly record struct DdcReadAttempt(
    bool Ok,
    int Error,
    uint Current,
    uint Maximum);

internal static class DdcReadRetry
{
    internal const int InvalidData = unchecked((int)0xC0262585);

    internal static DdcReadAttempt Execute(Func<DdcReadAttempt> read)
    {
        var first = read();
        return !first.Ok && first.Error == InvalidData ? read() : first;
    }
}
