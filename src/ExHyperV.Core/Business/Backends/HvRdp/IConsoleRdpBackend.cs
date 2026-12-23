namespace ExHyperV.Services;

internal interface IConsoleRdpBackend
{
    // Implementations lend frameCallback a frame, then dispose that source lease in finally.
    // A callback may Retain it independently of this connection's lifetime.
    IConsoleRdpSession Create(ConsoleConnectionOptions options, Action<uint, byte[], uint, uint> callback, Action<ConsoleFrame> frameCallback);
}
