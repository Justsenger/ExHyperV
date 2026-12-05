namespace ExHyperV.ConsoleIpc;

// Called on the consuming immediate-context thread, after its last GPU read.
internal sealed unsafe class ConsoleGpuReadFence : IDisposable
{
    private nint query;
    private nint context3;
    private AutoResetEvent? completedEvent;
    private bool firstRead = true;
    internal string Failure { get; private set; } = "";
    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    internal bool Wait(nint device, nint context)
    {
        Failure = "";
        if (query == 0)
        {
            // D3D11_QUERY_EVENT, with no miscellaneous flags.
            ulong description = 0;
            nint created = 0;
            int create = ((delegate* unmanaged[Stdcall]<nint, ulong*, nint*, int>)Slot(device, 24))(device, &description, &created);
            if (create < 0) { Failure = $"CreateQuery-{create:X8}"; return false; }
            query = created;
            Guid iid = new("b4e3c01d-e79e-4637-91b2-510e9f4c9b8f");
            nint newer = 0;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(context, 0))(context, &iid, &newer) >= 0)
            {
                context3 = newer;
                completedEvent = new(false);
            }
        }
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Slot(context, 28))(context, query);
        int timeout = firstRead ? 1000 : 350;
        long limit = Environment.TickCount64 + timeout;
        if (completedEvent is { } signal)
        {
            // Flush1 wakes this consumer when the submitted work has completed.
            // GetData below still proves that this frame's own read finished.
            ((delegate* unmanaged[Stdcall]<nint, int, nint, void>)Slot(context3, 144))(
                context3, 0, signal.SafeWaitHandle.DangerousGetHandle());
            signal.WaitOne(timeout);
        }
        else ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 111))(context);
        SpinWait wait = default;
        do
        {
            int complete = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int*, uint, uint, int>)Slot(context, 29))(
                context, query, &complete, sizeof(int), 1); // D3D11_ASYNC_GETDATA_DONOTFLUSH
            if (hr == 0 && complete != 0) { firstRead = false; return true; }
            if (hr < 0) { Failure = $"GetData-{hr:X8}"; return false; }
            wait.SpinOnce();
        } while (Environment.TickCount64 < limit);
        Failure = firstRead ? "FirstReadTimeout" : "ReadTimeout";
        return false;
    }

    public void Dispose()
    {
        if (query != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(query, 2))(query);
        if (context3 != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(context3, 2))(context3);
        context3 = 0;
        completedEvent?.Dispose();
        completedEvent = null;
        query = 0;
        firstRead = true;
    }
}
