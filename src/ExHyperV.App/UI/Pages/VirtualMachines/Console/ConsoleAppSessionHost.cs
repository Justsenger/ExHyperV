using System.Runtime.InteropServices;
using System.Text;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal static class ConsoleAppSessionCredentials
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const uint CredUiWinGeneric = 0x00000001;
    private const uint CredUiWinCheckbox = 0x00000002;
    private const uint ErrorSuccess = 0;
    private const int ErrorNotFound = 1168;
    private const string TargetPrefix = "ExHyperV:AppSession:";
    // Older builds wrote the entry before receiving a guest logon result.
    // Reuse only the account name until the user confirms it once in CredUI.
    private const string ConfirmedEntry = "ExHyperV RemoteApp v1";

    internal sealed record Credentials(string Username, string Password)
    {
        public override string ToString() => nameof(Credentials);

        internal void Split(out string? domain, out string user)
        {
            string trimmed = Username.Trim();
            int slash = trimmed.IndexOf('\\');
            if (slash > 0 && slash < trimmed.Length - 1)
            {
                string rawDomain = trimmed[..slash];
                user = trimmed[(slash + 1)..];
                // Strip host machine name or "." so guest Windows resolves it as a local guest account.
                domain = rawDomain == "." || string.Equals(rawDomain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : rawDomain;
            }
            else
            {
                domain = null;
                user = trimmed;
            }
        }
    }

    internal sealed record PromptResult(Credentials? Credentials, bool Remember, bool PasswordRequired = false);

    private static string CredentialTarget(Guid vmId) => TargetPrefix + vmId.ToString("D");

    internal static PromptResult PromptNative(nint parentHwnd, string caption, string message, string? initialUsername,
        bool defaultRemember, bool rejected)
    {
        var uiInfo = new CredUiInfo
        {
            Size = Marshal.SizeOf<CredUiInfo>(),
            ParentHwnd = parentHwnd,
            CaptionText = caption,
            MessageText = message
        };

        nint inBuf = 0;
        uint inBufSize = 0;
        if (!string.IsNullOrWhiteSpace(initialUsername))
        {
            uint needed = 0;
            CredPackAuthenticationBufferW(0, initialUsername, "", 0, ref needed);
            if (needed > 0 && needed <= 65536)
            {
                inBuf = Marshal.AllocCoTaskMem((int)needed);
                inBufSize = needed;
                if (!CredPackAuthenticationBufferW(0, initialUsername, "", inBuf, ref inBufSize))
                {
                    Marshal.FreeCoTaskMem(inBuf);
                    inBuf = 0;
                    inBufSize = 0;
                }
            }
        }

        uint authPackage = 0;
        bool save = defaultRemember;
        nint outBuf = 0;
        uint outBufSize = 0;
        try
        {
            // PowerShell Direct needs a guest username and password. The host's
            // Hello PIN and smart card providers cannot supply that password.
            uint result = CredUIPromptForWindowsCredentialsW(
                ref uiInfo,
                rejected ? 1326u : 0u, // ERROR_LOGON_FAILURE
                ref authPackage,
                inBuf,
                inBufSize,
                out outBuf,
                out outBufSize,
                ref save,
                CredUiWinGeneric | CredUiWinCheckbox);
            if (result != ErrorSuccess || outBuf == 0 || outBufSize == 0)
                return new(null, false);

            uint userCap = 513, domainCap = 257, passCap = 513;
            char[] userBuf = new char[userCap];
            char[] domainBuf = new char[domainCap];
            char[] passBuf = new char[passCap];
            try
            {
                if (!CredUnPackAuthenticationBufferW(0, outBuf, outBufSize,
                        userBuf, ref userCap, domainBuf, ref domainCap, passBuf, ref passCap))
                    return new(null, false, PasswordRequired: true);
                string user = ExtractNullTerminated(userBuf);
                // PowerShell Direct requires a guest password. Do not forward
                // a local certificate, Windows Hello identity or empty secret.
                if (string.IsNullOrWhiteSpace(user) || CredIsMarshaledCredentialW(user) || passBuf[0] == '\0')
                    return new(null, false, PasswordRequired: true);
                string domain = ExtractNullTerminated(domainBuf);
                string pass = ExtractNullTerminated(passBuf);
                string fullUser = !string.IsNullOrWhiteSpace(domain)
                    && !string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                    && domain != "."
                    && !user.Contains('\\')
                    && !user.Contains('@')
                    ? $"{domain}\\{user}"
                    : user;
                return new(new Credentials(fullUser, pass), save);
            }
            finally
            {
                Array.Clear(userBuf);
                Array.Clear(domainBuf);
                Array.Clear(passBuf);
            }
        }
        finally
        {
            if (inBuf != 0)
            {
                if (inBufSize > 0) Marshal.Copy(new byte[inBufSize], 0, inBuf, (int)inBufSize);
                Marshal.FreeCoTaskMem(inBuf);
            }
            if (outBuf != 0)
            {
                if (outBufSize > 0) Marshal.Copy(new byte[outBufSize], 0, outBuf, (int)outBufSize);
                CoTaskMemFree(outBuf);
            }
        }
    }

    private static string ExtractNullTerminated(char[] buffer)
    {
        int end = Array.IndexOf(buffer, '\0');
        return end < 0 ? new string(buffer) : new string(buffer, 0, end);
    }

    internal static bool TryLoad(Guid vmId, bool allowSaved, out string? account, out Credentials? credentials)
    {
        account = null;
        credentials = null;
        if (!CredReadW(CredentialTarget(vmId), CredTypeGeneric, 0, out nint ptr) || ptr == 0)
            return false;
        try
        {
            var raw = Marshal.PtrToStructure<NativeCredential>(ptr);
            string username = raw.UserName != 0 ? Marshal.PtrToStringUni(raw.UserName) ?? "" : "";
            if (string.IsNullOrWhiteSpace(username)) return false;
            account = username;
            if (!allowSaved || raw.Comment == 0 || Marshal.PtrToStringUni(raw.Comment) != ConfirmedEntry ||
                raw.CredentialBlob == 0 || raw.CredentialBlobSize is 0 or > 65536 || (raw.CredentialBlobSize & 1) != 0)
                return true;
            string password = Marshal.PtrToStringUni(raw.CredentialBlob, (int)raw.CredentialBlobSize / 2);
            credentials = new Credentials(username, password);
            return true;
        }
        finally
        {
            CredFree(ptr);
        }
    }

    internal static bool TrySave(Guid vmId, Credentials credentials)
    {
        string target = CredentialTarget(vmId);
        byte[] blob = Encoding.Unicode.GetBytes(credentials.Password);
        nint targetPtr = 0, userPtr = 0, blobPtr = 0, commentPtr = 0;
        try
        {
            targetPtr = Marshal.StringToCoTaskMemUni(target);
            commentPtr = Marshal.StringToCoTaskMemUni(ConfirmedEntry);
            userPtr = Marshal.StringToCoTaskMemUni(credentials.Username);
            if (blob.Length > 0)
            {
                blobPtr = Marshal.AllocCoTaskMem(blob.Length);
                Marshal.Copy(blob, 0, blobPtr, blob.Length);
            }
            var native = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                Comment = commentPtr,
                UserName = userPtr,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine
            };
            return CredWriteW(ref native, 0);
        }
        finally
        {
            Array.Clear(blob);
            if (blobPtr != 0)
            {
                if (blob.Length > 0) Marshal.Copy(new byte[blob.Length], 0, blobPtr, blob.Length);
                Marshal.FreeCoTaskMem(blobPtr);
            }
            if (userPtr != 0) Marshal.FreeCoTaskMem(userPtr);
            if (commentPtr != 0) Marshal.FreeCoTaskMem(commentPtr);
            if (targetPtr != 0) Marshal.FreeCoTaskMem(targetPtr);
        }
    }

    internal static bool Delete(Guid vmId) =>
        CredDeleteW(CredentialTarget(vmId), CredTypeGeneric, 0) || Marshal.GetLastWin32Error() == ErrorNotFound;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CredUiInfo
    {
        public int Size;
        public nint ParentHwnd;
        public string? MessageText;
        public string? CaptionText;
        public nint BannerBitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("credui.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CredUIPromptForWindowsCredentialsW(
        ref CredUiInfo uiInfo,
        uint authError,
        ref uint authPackage,
        nint inAuthBuffer,
        uint inAuthBufferSize,
        out nint outAuthBuffer,
        out uint outAuthBufferSize,
        [MarshalAs(UnmanagedType.Bool)] ref bool save,
        uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredPackAuthenticationBufferW(
        uint flags,
        string userName,
        string password,
        nint packedCredentials,
        ref uint packedCredentialsSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredUnPackAuthenticationBufferW(
        uint flags,
        nint authBuffer,
        uint authBufferSize,
        [Out] char[]? userName,
        ref uint maxUserName,
        [Out] char[]? domainName,
        ref uint maxDomainName,
        [Out] char[]? password,
        ref uint maxPassword);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredIsMarshaledCredentialW(string userName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoTaskMemFree(nint ptr);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string targetName, uint type, uint flags, out nint credential);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(ref NativeCredential credential, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string targetName, uint type, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(nint buffer);
}
