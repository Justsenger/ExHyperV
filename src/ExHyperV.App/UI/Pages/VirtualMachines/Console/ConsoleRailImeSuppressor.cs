using System.Runtime.InteropServices;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

/// <summary>
/// Disables host IMM32 and TSF (Text Services Framework) input method composition on the
/// dedicated RAIL proxy window thread so typing into guest apps never triggers a duplicate
/// host IME candidate window alongside the guest IME, while keeping host IME intact on the
/// main WinUI thread (for example, the App Launcher search box).
/// </summary>
internal sealed unsafe class ConsoleRailImeSuppressor : IDisposable
{
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;
    private const uint CoInitApartmentThreaded = 0x2;
    private const uint TfPopfAll = 0x0001;
    private const ushort VtI4 = 3;

    private static readonly Guid IidCompartmentMgr = new("7dcf57ac-18ad-438b-824d-979bffb74b7c");
    private static readonly Guid GuidKeyboardDisabled = new("71a5b253-1951-466b-9fbc-9c8808fa84f2");
    private static readonly Guid GuidEmptyContext = new("d7487dbf-804e-41c5-894d-ad96fd4eea13");

    private readonly bool ownsComInit;
    private nint threadMgr;
    private nint disabledDocMgr;
    private bool threadMgrActivated;
    private bool disposed;

    private ConsoleRailImeSuppressor(bool ownsComInit, nint threadMgr, bool threadMgrActivated, nint disabledDocMgr)
    {
        this.ownsComInit = ownsComInit;
        this.threadMgr = threadMgr;
        this.threadMgrActivated = threadMgrActivated;
        this.disabledDocMgr = disabledDocMgr;
    }

    internal bool IsTsfActive => !disposed && threadMgr != 0 && disabledDocMgr != 0;

    internal static bool ShouldTranslateMessage(uint message) =>
        message is not (WmKeyDown or WmKeyUp or WmSysKeyDown or WmSysKeyUp);

    internal static ConsoleRailImeSuppressor CreateForCurrentThread()
    {
        // Disable legacy IMM32 for this dedicated STA thread only (0 = current thread).
        try { _ = ImmDisableIME(0); } catch { }

        bool ownsCom = false;
        nint tm = 0;
        bool activated = false;
        nint dm = 0;

        try
        {
            int hrCo = CoInitializeEx(0, CoInitApartmentThreaded);
            ownsCom = hrCo is 0 or 1; // S_OK or S_FALSE

            if (TF_CreateThreadMgr(out tm) == 0 && tm != 0)
            {
                uint clientId = 0;
                if (CallActivate(tm, &clientId) == 0)
                {
                    activated = true;
                    if (CallCreateDocumentMgr(tm, &dm) == 0 && dm != 0)
                    {
                        nint ctx = 0;
                        uint editCookie = 0;
                        if (CallCreateContext(dm, clientId, 0, 0, &ctx, &editCookie) == 0 && ctx != 0)
                        {
                            try
                            {
                                bool disabledOk = TrySetDisabledCompartments(ctx, clientId);
                                if (disabledOk && CallPush(dm, ctx) == 0)
                                    return new ConsoleRailImeSuppressor(ownsCom, tm, activated, dm);
                            }
                            finally
                            {
                                ReleaseCom(ctx);
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to IMM32-only suppression if TSF is unavailable on this host OS.
        }

        if (dm != 0)
        {
            _ = CallPop(dm, TfPopfAll);
            ReleaseCom(dm);
        }
        if (tm != 0)
        {
            if (activated) _ = CallDeactivate(tm);
            ReleaseCom(tm);
        }
        return new ConsoleRailImeSuppressor(ownsCom, 0, false, 0);
    }

    internal void AttachWindow(nint hwnd)
    {
        if (disposed || hwnd == 0) return;
        try { _ = ImmAssociateContextEx(hwnd, 0, 0); } catch { }
        if (threadMgr == 0 || disabledDocMgr == 0) return;
        nint prev = 0;
        if (CallAssociateFocus(threadMgr, hwnd, disabledDocMgr, &prev) == 0 && prev != 0)
            ReleaseCom(prev);
    }

    internal void EnsureFocus()
    {
        if (disposed || threadMgr == 0 || disabledDocMgr == 0) return;
        _ = CallSetFocus(threadMgr, disabledDocMgr);
    }

    internal void DetachWindow(nint hwnd)
    {
        if (disposed || hwnd == 0 || threadMgr == 0) return;
        nint prev = 0;
        if (CallAssociateFocus(threadMgr, hwnd, 0, &prev) == 0 && prev != 0)
            ReleaseCom(prev);
    }

    internal bool TryReadDisabledCompartments(out int keyboardDisabled, out int emptyContext)
    {
        keyboardDisabled = 0;
        emptyContext = 0;
        if (disposed || disabledDocMgr == 0) return false;
        nint ctx = 0;
        if (CallGetTop(disabledDocMgr, &ctx) != 0 || ctx == 0) return false;
        try
        {
            Guid iid = IidCompartmentMgr;
            nint cm = 0;
            if (CallQueryInterface(ctx, &iid, &cm) != 0 || cm == 0) return false;
            try
            {
                return TryGetCompartmentI4(cm, GuidKeyboardDisabled, out keyboardDisabled) &&
                       TryGetCompartmentI4(cm, GuidEmptyContext, out emptyContext);
            }
            finally
            {
                ReleaseCom(cm);
            }
        }
        finally
        {
            ReleaseCom(ctx);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        if (disabledDocMgr != 0)
        {
            _ = CallPop(disabledDocMgr, TfPopfAll);
            ReleaseCom(disabledDocMgr);
            disabledDocMgr = 0;
        }
        if (threadMgr != 0)
        {
            if (threadMgrActivated)
            {
                _ = CallDeactivate(threadMgr);
                threadMgrActivated = false;
            }
            ReleaseCom(threadMgr);
            threadMgr = 0;
        }
        if (ownsComInit)
            CoUninitialize();
    }

    private static bool TrySetDisabledCompartments(nint ctx, uint clientId)
    {
        Guid iid = IidCompartmentMgr;
        nint cm = 0;
        if (CallQueryInterface(ctx, &iid, &cm) != 0 || cm == 0) return false;
        try
        {
            return TrySetCompartmentI4(cm, clientId, GuidKeyboardDisabled, 1) &&
                   TrySetCompartmentI4(cm, clientId, GuidEmptyContext, 1);
        }
        finally
        {
            ReleaseCom(cm);
        }
    }

    private static bool TrySetCompartmentI4(nint compMgr, uint clientId, Guid guid, int value)
    {
        nint comp = 0;
        if (CallGetCompartment(compMgr, &guid, &comp) != 0 || comp == 0) return false;
        try
        {
            var variant = new VariantI4 { Vt = VtI4, LVal = value };
            return CallSetValue(comp, clientId, &variant) == 0;
        }
        finally
        {
            ReleaseCom(comp);
        }
    }

    private static bool TryGetCompartmentI4(nint compMgr, Guid guid, out int value)
    {
        value = 0;
        nint comp = 0;
        if (CallGetCompartment(compMgr, &guid, &comp) != 0 || comp == 0) return false;
        try
        {
            VariantI4 variant = default;
            if (CallGetValue(comp, &variant) != 0 || variant.Vt != VtI4) return false;
            value = variant.LVal;
            return true;
        }
        finally
        {
            ReleaseCom(comp);
        }
    }

    private static void ReleaseCom(nint ptr)
    {
        if (ptr == 0) return;
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)ptr)[2])(ptr);
    }

    private static int CallQueryInterface(nint ptr, Guid* iid, nint* result) =>
        ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)ptr)[0])(ptr, iid, result);

    // ITfThreadMgr vtable: 3=Activate, 4=Deactivate, 5=CreateDocumentMgr, 8=SetFocus, 9=AssociateFocus
    private static int CallActivate(nint tm, uint* clientId) =>
        ((delegate* unmanaged[Stdcall]<nint, uint*, int>)(*(nint**)tm)[3])(tm, clientId);

    private static int CallDeactivate(nint tm) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)tm)[4])(tm);

    private static int CallCreateDocumentMgr(nint tm, nint* docMgr) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)tm)[5])(tm, docMgr);

    private static int CallSetFocus(nint tm, nint docMgr) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)tm)[8])(tm, docMgr);

    private static int CallAssociateFocus(nint tm, nint hwnd, nint docMgr, nint* prevDocMgr) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)(*(nint**)tm)[9])(tm, hwnd, docMgr, prevDocMgr);

    // ITfDocumentMgr vtable: 3=CreateContext, 4=Push, 5=Pop, 6=GetTop
    private static int CallCreateContext(nint dm, uint clientId, uint flags, nint punk, nint* ctx, uint* editCookie) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint*, uint*, int>)(*(nint**)dm)[3])(dm, clientId, flags, punk, ctx, editCookie);

    private static int CallPush(nint dm, nint ctx) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)dm)[4])(dm, ctx);

    private static int CallPop(nint dm, uint flags) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, int>)(*(nint**)dm)[5])(dm, flags);

    private static int CallGetTop(nint dm, nint* ctx) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)dm)[6])(dm, ctx);

    // ITfCompartmentMgr vtable: 3=GetCompartment
    private static int CallGetCompartment(nint cm, Guid* guid, nint* comp) =>
        ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)cm)[3])(cm, guid, comp);

    // ITfCompartment vtable: 3=SetValue, 4=GetValue
    private static int CallSetValue(nint comp, uint clientId, VariantI4* variant) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, VariantI4*, int>)(*(nint**)comp)[3])(comp, clientId, variant);

    private static int CallGetValue(nint comp, VariantI4* variant) =>
        ((delegate* unmanaged[Stdcall]<nint, VariantI4*, int>)(*(nint**)comp)[4])(comp, variant);

    [StructLayout(LayoutKind.Sequential)]
    private struct VariantI4
    {
        public ushort Vt, Reserved1, Reserved2, Reserved3;
        public int LVal;
        public int Pad1;
        public nint Pad2;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint dwCoInit);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmDisableIME(uint idThread);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmAssociateContextEx(nint hWnd, nint hIMC, uint dwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("msctf.dll", ExactSpelling = true)]
    private static extern int TF_CreateThreadMgr(out nint pptim);
}
