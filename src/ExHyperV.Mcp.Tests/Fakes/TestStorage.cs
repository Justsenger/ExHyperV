using System.Security.Principal;
using ExHyperV.Mcp.Hosting;

namespace ExHyperV.Mcp.Tests.Fakes;

internal static class TestStorage
{
    public static string CreatePath()
    {
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        string root = Path.Combine(AppContext.BaseDirectory, elevated ? "mcp-test-state-admin" : "mcp-test-state-user");
        LocalFilePaths.EnsurePrivateDirectory(root);
        return Path.Combine(root, Guid.NewGuid().ToString("N"));
    }

    public static void Delete(string path)
    {
        for (int i = 0; i < 10 && Directory.Exists(path); i++)
        {
            try { Directory.Delete(path, recursive: true); return; }
            catch (IOException) when (i < 9) { Thread.Sleep(50); }
        }
    }
}
