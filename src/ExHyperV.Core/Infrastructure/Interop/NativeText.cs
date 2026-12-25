namespace ExHyperV.Tools;

internal static class NativeText
{
    // Bound the scan by the supplied buffer even if a native writer omitted the terminator.
    internal static ReadOnlySpan<char> UntilNull(ReadOnlySpan<char> buffer)
    {
        int end = buffer.IndexOf('\0');
        return end < 0 ? buffer : buffer[..end];
    }
}
