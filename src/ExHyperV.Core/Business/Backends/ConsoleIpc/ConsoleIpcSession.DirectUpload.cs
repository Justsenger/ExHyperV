using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed partial class ConsoleIpcSession
{
    private ConsoleDirectUpload? directInput, directMicrophone;

    private void AttachDirectUpload(IpcReader r)
    {
        ulong transfer = r.ReadUInt64();
        long mapping = r.ReadInt64(), signal = r.ReadInt64();
        ulong feature = r.ReadUInt64(), generation = r.ReadUInt64();
        int bytes = r.ReadInt32(), slots = r.ReadInt32(), stride = r.ReadInt32();
        if (feature is not (ConsoleIpcWire.DirectInput or ConsoleIpcWire.DirectMicrophone) ||
            (pipe!.Features & feature) == 0 || transfer == 0 || generation == 0 ||
            r.BaseStream.Position != r.BaseStream.Length || mapping == signal ||
            !ValidTransferredHandle(mapping) || !ValidTransferredHandle(signal))
            throw new IpcFailure(IpcFailure.Incompatible);
        if (transfer > lastTransfer)
        {
            lastTransfer = transfer;
            using var section = new SafeFileHandle((nint)mapping, true);
            var notify = new SafeWaitHandle((nint)signal, true);
            bool owned = false;
            try
            {
                bool input = feature == ConsoleIpcWire.DirectInput;
                if (!stopping && !SessionGrant.IsCancellationRequested && control.CanView && control.HasControl &&
                    generation == control.Generation && (input ? Has(ConsoleCapabilities.Input) : AudioInput != null))
                {
                    if (input && stride < 4132) throw new IpcFailure(IpcFailure.Incompatible);
                    ref var target = ref (input ? ref directInput : ref directMicrophone);
                    var next = new ConsoleDirectUpload(section, notify, generation, bytes, slots, stride);
                    owned = true;
                    target?.Dispose();
                    target = next;
                }
            }
            finally { if (!owned) notify.Dispose(); }
        }
        Queue(IpcMessage.TransferAck, w => w.Write(transfer));
    }

    private void CloseDirectUploads()
    {
        directInput?.Dispose();
        directInput = null;
        directMicrophone?.Dispose();
        directMicrophone = null;
    }
}
