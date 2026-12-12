using ExHyperV.Extensions;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal static class ConsoleIpcTrust
{
    internal readonly record struct SignatureIdentity(uint Pid, long ProcessCreated, string ImagePath, string FinalPath,
        uint VolumeSerialNumber, uint FileIndexHigh, uint FileIndexLow, long FileLastWriteTime, long FileSize,
        string SidValue, string Thumbprint, bool ProtectedPath, ulong JournalId, long FileUsn)
    {
        internal ExtensionTrust.SignatureIdentity ToExtensionIdentity() =>
            new(Pid, ProcessCreated, ImagePath, FinalPath, VolumeSerialNumber, FileIndexHigh, FileIndexLow,
                FileLastWriteTime, FileSize, SidValue, Thumbprint, ProtectedPath, JournalId, FileUsn);

        internal bool Matches(SignatureIdentity other) => ToExtensionIdentity().Matches(other.ToExtensionIdentity());
    }

    internal sealed class SignatureCache
    {
        private readonly ExtensionTrust.SignatureCache inner = new();

        internal bool Contains(SignatureIdentity identity) => inner.Contains(identity.ToExtensionIdentity());

        internal void AddVerified(SignatureIdentity identity) => inner.AddVerified(identity.ToExtensionIdentity());
    }

    internal static void Verify(SafePipeHandle pipe, ConsoleIpcEndpoint endpoint, long openedAfter) =>
        ExtensionTrust.Verify(pipe, ToExtensionEndpoint(endpoint), openedAfter);

    internal static void VerifyImage(string image, ConsoleIpcEndpoint endpoint) =>
        ExtensionTrust.VerifyImage(image, ToExtensionEndpoint(endpoint));

    internal static bool TryReadFileRevision(SafeFileHandle file, out ulong journalId, out long fileUsn) =>
        ExtensionTrust.TryReadFileRevision(file, out journalId, out fileUsn);

    internal static bool IsProtected(string image) => ExtensionTrust.IsProtected(image);

    private static ExtensionEndpoint ToExtensionEndpoint(ConsoleIpcEndpoint endpoint) =>
        new(endpoint.Pipe, endpoint.Sid, endpoint.Thumbprint, endpoint.ProtectedPath);
}
