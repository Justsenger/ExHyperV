using System.Text;
using ExHyperV.Services;

internal static partial class ApiDocument
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static string FixturesDirectory(string coreRoot) =>
        Path.Combine(coreRoot, "Contracts", "Fixtures");

    private static int WriteFixtures(string coreRoot)
    {
        string directory = FixturesDirectory(coreRoot);
        Directory.CreateDirectory(directory);
        var files = VmWorkspaceFixtureCatalog.BuildFiles();
        foreach (var (fileName, content) in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string destination = Path.Combine(directory, fileName);
            byte[] expectedBytes = Utf8NoBom.GetBytes(content);
            File.WriteAllBytes(destination, expectedBytes);
        }
        return files.Count;
    }

    private static int CheckFixtures(string coreRoot)
    {
        string directory = FixturesDirectory(coreRoot);
        var files = VmWorkspaceFixtureCatalog.BuildFiles();
        var drift = new List<string>();
        foreach (var (fileName, content) in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string target = Path.Combine(directory, fileName);
            if (!File.Exists(target))
            {
                drift.Add($"缺少夹具文件：Contracts/Fixtures/{fileName}");
                continue;
            }

            byte[] expectedBytes = Utf8NoBom.GetBytes(content);
            byte[] actualBytes = File.ReadAllBytes(target);
            if (!actualBytes.AsSpan().SequenceEqual(expectedBytes))
                drift.Add($"夹具文件已漂移：Contracts/Fixtures/{fileName}");
        }

        if (drift.Count > 0)
            throw new InvalidOperationException("工作区夹具产物已过期，请运行 --write。\n" + string.Join("\n", drift));

        return files.Count;
    }
}
