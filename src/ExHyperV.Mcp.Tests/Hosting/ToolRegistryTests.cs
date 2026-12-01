using System.ComponentModel;
using System.Reflection;
using ExHyperV.Mcp.Hosting;

namespace ExHyperV.Mcp.Tests.Hosting;

[TestClass]
public sealed class ToolRegistryTests
{
    [TestMethod]
    public void ToolsetAndReadOnlyPoliciesFilterConsoleAndVmToolsCorrectly()
    {
        var consoleOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--toolsets", "console"]));
        string[] expectedConsole =
        [
            "console_audio_capture", "console_audio_send", "console_batch", "console_capture_scroll",
            "console_click_text", "console_clipboard_get", "console_clipboard_set", "console_connect",
            "console_disconnect", "console_key", "console_mouse", "console_ocr", "console_reconnect",
            "console_resize", "console_rollback", "console_screenshot", "console_serial_connect",
            "console_serial_disconnect", "console_serial_read", "console_serial_send", "console_serial_wait",
            "console_sessions", "console_trace", "console_type", "console_wait"
        ];
        foreach (string name in expectedConsole)
            Assert.IsTrue(consoleOnly.Any(tool => tool.ProtocolTool.Name == name), name);
        Assert.IsFalse(consoleOnly.Any(tool => tool.ProtocolTool.Name is "vm_power" or "host_gpus" or "vm_iso_mount_files" or "vm_kvp_read" or "vm_checkpoint_create"));

        var readOnlyConsole = ToolRegistry.Create(McpLaunchOptions.Parse(["--read-only", "--toolsets", "console"]));
        foreach (string allowed in new[] { "console_sessions", "console_trace", "console_screenshot", "console_ocr", "console_wait", "console_clipboard_get", "console_audio_capture", "console_disconnect", "console_serial_read", "console_serial_wait", "console_serial_disconnect" })
            Assert.IsTrue(readOnlyConsole.Any(tool => tool.ProtocolTool.Name == allowed), allowed);
        foreach (string blocked in new[] { "console_connect", "console_reconnect", "console_rollback", "console_batch", "console_capture_scroll", "console_click_text", "console_resize", "console_mouse", "console_key", "console_type", "console_clipboard_set", "console_audio_send", "console_serial_connect", "console_serial_send" })
            Assert.IsFalse(readOnlyConsole.Any(tool => tool.ProtocolTool.Name == blocked), blocked);

        var vmOnly = ToolRegistry.Create(McpLaunchOptions.Parse(["--toolsets", "vm"]));
        foreach (string name in new[] { "vm_iso_mount_files", "vm_iso_eject_files", "vm_checkpoint_list", "vm_checkpoint_create", "vm_checkpoint_apply", "vm_checkpoint_delete", "vm_kvp_read", "vm_kvp_set", "vm_kvp_remove" })
            Assert.IsTrue(vmOnly.Any(tool => tool.ProtocolTool.Name == name), name);

        var readOnlyVm = ToolRegistry.Create(McpLaunchOptions.Parse(["--read-only", "--toolsets", "vm"]));
        foreach (string allowed in new[] { "vm_iso_eject_files", "vm_checkpoint_list", "vm_kvp_read" })
            Assert.IsTrue(readOnlyVm.Any(tool => tool.ProtocolTool.Name == allowed), allowed);
        foreach (string blocked in new[] { "vm_iso_mount_files", "vm_checkpoint_create", "vm_checkpoint_apply", "vm_checkpoint_delete", "vm_kvp_set", "vm_kvp_remove" })
            Assert.IsFalse(readOnlyVm.Any(tool => tool.ProtocolTool.Name == blocked), blocked);
    }

    [TestMethod]
    public void ProfilesAndInteractiveJournalBypassBehaveCorrectly()
    {
        var cuProfile = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "computer-use"]));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "console_connect"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "console_rollback"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_query"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_query_fields"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_checkpoint_create"));
        Assert.IsTrue(cuProfile.Any(t => t.ProtocolTool.Name == "vm_kvp_read"));
        Assert.IsFalse(cuProfile.Any(t => t.ProtocolTool.Name is "core_api_call" or "gpu_deployment_create" or "host_usb_devices"));

        var vmOpsProfile = ToolRegistry.Create(McpLaunchOptions.Parse(["--profile", "vm-ops"]));
        Assert.IsTrue(vmOpsProfile.Any(t => t.ProtocolTool.Name == "vm_query"));
        Assert.IsTrue(vmOpsProfile.Any(t => t.ProtocolTool.Name == "host_gpus"));
        Assert.IsFalse(vmOpsProfile.Any(t => t.ProtocolTool.Name.StartsWith("console_", StringComparison.Ordinal)));

        Assert.IsTrue(ToolRegistry.IsInteractiveIo("console_mouse"));
        Assert.IsFalse(ToolRegistry.IsInteractiveIo("vm_power"));

        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse([]));
        var mouseTool = allTools.Single(t => t.ProtocolTool.Name == "console_mouse");
        Assert.IsFalse(mouseTool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));
        var powerTool = allTools.Single(t => t.ProtocolTool.Name == "vm_power");
        Assert.IsTrue(powerTool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("requestKey", out _));
    }

    [TestMethod]
    public void AllRegisteredToolSchemasAndPromptsContainZeroForbiddenPunctuation()
    {
        var allTools = ToolRegistry.Create(McpLaunchOptions.Parse([]));
        foreach (var tool in allTools)
        {
            string desc = tool.ProtocolTool.Description ?? string.Empty;
            string input = tool.ProtocolTool.InputSchema.GetRawText();
            Assert.IsFalse(desc.Contains('；') || desc.Contains('·'), $"工具 {tool.ProtocolTool.Name} 描述包含禁用标点：{desc}");
            Assert.IsFalse(input.Contains('；') || input.Contains('·'), $"工具 {tool.ProtocolTool.Name} 参数 Schema 包含禁用标点。");
        }

        foreach (var method in typeof(McpPrompts).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            string? desc = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
            if (desc is not null)
                Assert.IsFalse(desc.Contains('；') || desc.Contains('·'), $"Prompt {method.Name} 描述包含禁用标点：{desc}");
        }
    }
}
