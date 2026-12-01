namespace ExHyperV.Mcp.Tests.Fakes;

internal static class TestStorage
{
    public static string CreatePath() => Path.Combine(Path.GetTempPath(), "ExHyperV.Mcp.Tests", Guid.NewGuid().ToString("N"));

    public static void Delete(string path)
    {
        for (int i = 0; i < 10 && Directory.Exists(path); i++)
        {
            try { Directory.Delete(path, recursive: true); return; }
            catch (IOException) when (i < 9) { Thread.Sleep(50); }
        }
    }
}
