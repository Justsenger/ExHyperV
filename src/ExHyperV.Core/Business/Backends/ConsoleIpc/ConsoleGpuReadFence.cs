namespace ExHyperV.ConsoleIpc;

internal sealed unsafe class ConsoleGpuReadFence : IDisposable
{
    private nint fence, context4, query, context3;
    private AutoResetEvent? completedEvent;
    private ulong target;
    private bool firstRead = true, eventArmed;
    internal string Failure { get; private set; } = "";
    internal string Kind => fence != 0 ? "Fence" : context3 != 0 ? "Flush1_3D" : "FlushPoll";
    internal int LastDeviceRemovedHr { get; private set; }

    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];
    private static nint QueryInterface(nint obj, Guid iid)
    {
        nint result = 0;
        return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &result) >= 0 ? result : 0;
    }

    internal static int GetDeviceRemovedReason(nint device) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Slot(device, 39))(device);

    private static void Release(ref nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
        obj = 0;
    }

    private bool Initialize(nint device, nint context)
    {
        nint device5 = QueryInterface(device, new("8ffde202-a0e7-45df-9e01-e837801b5ea0"));
        try
        {
            if (device5 != 0)
            {
                context4 = QueryInterface(context, new("917600da-f58c-4c33-98d8-3e15b390fa24"));
                if (context4 != 0)
                {
                    Guid iid = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");
                    nint created = 0;
                    int hr = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)Slot(device5, 68))(
                        device5, 0, 0, &iid, &created);
                    if (hr >= 0)
                    {
                        fence = created;
                        completedEvent = new(false);
                        return true;
                    }
                    Release(ref context4);
                }
            }
        }
        finally { Release(ref device5); }

        ulong description = 0; // D3D11_QUERY_EVENT
        nint result = 0;
        int create = ((delegate* unmanaged[Stdcall]<nint, ulong*, nint*, int>)Slot(device, 24))(device, &description, &result);
        if (create < 0) { Failure = $"CreateQuery-{create:X8}"; return false; }
        query = result;
        context3 = QueryInterface(context, new("b4e3c01d-e79e-4637-91b2-510e9f4c9b8f"));
        if (context3 != 0) completedEvent = new(false);
        return true;
    }

    internal bool Wait(nint device, nint context)
    {
        Failure = "";
        LastDeviceRemovedHr = 0;
        eventArmed = false;
        int timeout = firstRead ? 1000 : 350;
        if ((fence != 0 || query != 0 || Initialize(device, context)) &&
            (fence != 0 ? WaitFence(context, timeout) : WaitQuery(context, timeout)))
        {
            firstRead = false;
            return true;
        }
        LastDeviceRemovedHr = GetDeviceRemovedReason(device);
        if (Failure.Length == 0) Failure = firstRead ? "FirstReadTimeout" : "ReadTimeout";
        return false;
    }

    private bool WaitFence(nint context, int timeout)
    {
        target++;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Slot(context4, 147))(context4, fence, target);
        if (hr < 0) { Failure = $"Signal-{hr:X8}"; return false; }
        completedEvent!.Reset();
        hr = ((delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)Slot(fence, 9))(
            fence, target, completedEvent.SafeWaitHandle.DangerousGetHandle());
        ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 111))(context);
        if (hr < 0) { Failure = $"SetEventOnCompletion-{hr:X8}"; return false; }
        eventArmed = true;
        long deadline = Environment.TickCount64 + timeout;
        while (true)
        {
            ulong completed = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(fence, 8))(fence);
            if (completed == ulong.MaxValue) return false;
            if (completed >= target) return true;
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) return false;
            _ = completedEvent.WaitOne((int)remaining);
        }
    }

    private static bool Completed(nint fence, ulong target)
    {
        ulong value = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(fence, 8))(fence);
        return value != ulong.MaxValue && value >= target;
    }

    private bool WaitQuery(nint context, int timeout)
    {
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Slot(context, 28))(context, query);
        long limit = Environment.TickCount64 + timeout;
        if (completedEvent is { } signal)
        {
            signal.Reset();
            ((delegate* unmanaged[Stdcall]<nint, int, nint, void>)Slot(context3, 144))(
                context3, 1, signal.SafeWaitHandle.DangerousGetHandle());
            signal.WaitOne(timeout);
        }
        else ((delegate* unmanaged[Stdcall]<nint, void>)Slot(context, 111))(context);
        SpinWait wait = default;
        do
        {
            int complete = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int*, uint, uint, int>)Slot(context, 29))(
                context, query, &complete, sizeof(int), 1);
            if (hr == 0 && complete != 0) return true;
            if (hr < 0) { Failure = $"GetData-{hr:X8}"; return false; }
            wait.SpinOnce();
        } while (Environment.TickCount64 < limit);
        return false;
    }

    internal PendingReadTracker? DetachPendingFence()
    {
        if (!eventArmed || fence == 0 || completedEvent == null) return null;
        var tracker = new PendingReadTracker(fence, target, completedEvent);
        fence = 0;
        Release(ref context4);
        completedEvent = null;
        eventArmed = false;
        return tracker;
    }

    internal sealed class PendingReadTracker(nint ownedFence, ulong target, AutoResetEvent signal) : IDisposable
    {
        private nint fence = ownedFence;
        internal WaitHandle WaitHandle => signal;
        internal bool IsComplete => Completed(fence, target);
        public void Dispose() { Release(ref fence); signal.Dispose(); }
    }

    public void Dispose()
    {
        Release(ref fence);
        Release(ref context4);
        Release(ref query);
        Release(ref context3);
        completedEvent?.Dispose();
        completedEvent = null;
        firstRead = true;
        target = 0;
        eventArmed = false;
    }
}
