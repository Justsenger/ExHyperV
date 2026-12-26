using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Vm;

internal sealed class CredentialUnavailableException() : Exception(L.Get("Guest_Credential"));

internal sealed class GuestCredentials
{
    private readonly string directory;
    private readonly SemaphoreSlim gate = new(1, 1);
    public GuestCredentials() : this(Path.Combine(InvocationJournal.StateDirectory, "credentials")) { }
    internal GuestCredentials(string directory) => this.directory = directory;

    internal static string Name(string name)
    {
        if (name is not { Length: >= 1 and <= 64 } || name.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')))
            throw new CredentialUnavailableException();
        return name.ToLowerInvariant();
    }

    private string FileName(string name) => LocalFilePaths.ValidateIsoSource(
        Path.Combine(directory, $"credential-{Name(name)}.bin"), [directory]);

    internal async Task<T> AccessAsync<T>(Func<T> action, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            LocalFilePaths.EnsurePrivateDirectory(directory);
            using var identity = WindowsIdentity.GetCurrent();
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(directory).SetAccessControl(acl);
            token.ThrowIfCancellationRequested();
            return action();
        }
        catch (OperationCanceledException) { throw; }
        catch { throw new CredentialUnavailableException(); }
        finally { gate.Release(); }
    }

    internal string Save(string name, string userName, string password)
    {
        string file = FileName(name);
        if (string.IsNullOrWhiteSpace(userName) || userName.Length > 256 || password is null || password.Length > 1024)
            throw new CredentialUnavailableException();
        string temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        byte[] plain = Encoding.UTF8.GetBytes(McpJson.Serialize(new { userName, password }));
        try
        {
            byte[] data = ProtectedData.Protect(plain, Encoding.UTF8.GetBytes(Name(name)), DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(data);
            File.Move(temp, file, overwrite: true);
            return Name(name);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            File.Delete(temp);
        }
    }

    internal Task<JsonElement> ReadAsync(string name, CancellationToken token) => AccessAsync(() =>
    {
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(FileName(name)), Encoding.UTF8.GetBytes(Name(name)), DataProtectionScope.CurrentUser);
        try { using var data = JsonDocument.Parse(plain); return data.RootElement.Clone(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }, token);

    internal string[] List() => Directory.EnumerateFiles(directory, "credential-*.bin")
        .Select(file => Name(Path.GetFileNameWithoutExtension(file)["credential-".Length..])).Order().ToArray();

    internal string Remove(string name)
    {
        File.Delete(FileName(name));
        return Name(name);
    }

    internal static CallToolResult Unavailable() => ToolReply.Result(new
    {
        errorKind = "CredentialUnavailable", error = L.Get("Guest_Credential")
    }, failed: true);
}
