using System.Text.Json;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Tests.Console;

[TestClass]
public sealed class ConsoleRecordingTests
{
    [TestMethod]
    public async Task EventsProduceContinuousNumbersAndMonotonicArrivalTimes()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false);
            string output = Path.Combine(root, "frames");
            var recording = ConsoleRecording.RunAsync(fake, output, TimeSpan.FromMilliseconds(500), 2, default);
            for (int n = 0; n < 5; n++) fake.EmitPatternFrame(16, 16, 5 + n * 3);
            var result = await recording;
            Assert.IsFalse(result.IsError == true);
            Assert.AreEqual(fake.BackendId, result.StructuredContent!.Value.GetProperty("backend").GetString());
            var lines = File.ReadAllLines(Path.Combine(output, "frames.jsonl")).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, lines.Select(l => l.GetProperty("sequence").GetInt32()).ToArray());
            var times = lines.Select(l => l.GetProperty("qpc").GetInt64()).ToArray();
            CollectionAssert.AreEqual(times.Order().ToArray(), times);
            Assert.HasCount(3, Directory.GetFiles(output, "*.png"));
            await fake.DisposeAsync();
        }
        finally { Directory.Delete(root, true); }
    }
}
