using System.ComponentModel;
using System.Reflection;
using ExHyperV.Mcp.Localization;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Hosting;

[McpServerPromptType]
public sealed class McpPrompts
{
    [McpServerPrompt(Name = "computer_use_workflow")]
    [Description("High-efficiency Computer Use workflow guide for VM desktop control (Set-of-Mark annotations, direct OCR text click, batching, changed-region crops, and coordinate alignment).")]
    public static ChatMessage ComputerUseWorkflow(
        [Description("Optional target VM name or GUID.")] string? vm = null)
    {
        string target = string.IsNullOrWhiteSpace(vm) ? L.Get("Prompt_computer_use_workflow_DefaultVm") : vm.Trim();
        return new ChatMessage(ChatRole.User, L.Format("Prompt_computer_use_workflow_Body", target));
    }

    [McpServerPrompt(Name = "safe_system_change")]
    [Description("Checkpoint snapshot and rollback workflow before making high-risk guest OS changes (registry, drivers, group policy, or network configuration).")]
    public static ChatMessage SafeSystemChange(
        [Description("Description of the high-risk task to perform.")] string task) =>
        new(ChatRole.User, L.Format("Prompt_safe_system_change_Body", task));

    [McpServerPrompt(Name = "serial_troubleshoot")]
    [Description("Zero-vision-token serial console troubleshooting workflow for headless Linux, UEFI Shell, or Windows EMS.")]
    public static ChatMessage SerialTroubleshoot(
        [Description("Target virtual machine GUID.")] string vmId) =>
        new(ChatRole.User, L.Format("Prompt_serial_troubleshoot_Body", vmId));

    [McpServerPrompt(Name = "gpu_pv_setup")]
    [Description("Guided workflow for configuring and deploying GPU-PV partitioning to a virtual machine.")]
    public static ChatMessage GpuPvSetup(
        [Description("Target virtual machine GUID.")] string vmId) =>
        new(ChatRole.User, L.Format("Prompt_gpu_pv_setup_Body", vmId));

    public static IReadOnlyList<McpServerPrompt> Create()
    {
        return typeof(McpPrompts)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.GetCustomAttribute<McpServerPromptAttribute>() is not null)
            .Select(method =>
            {
                var attr = method.GetCustomAttribute<McpServerPromptAttribute>()!;
                string promptName = attr.Name ?? method.Name;
                var prompt = McpServerPrompt.Create(method);
                prompt.ProtocolPrompt.Description = L.TryGet($"Prompt_{promptName}_Desc") ?? prompt.ProtocolPrompt.Description;
                if (prompt.ProtocolPrompt.Arguments is { } args)
                {
                    foreach (var arg in args)
                    {
                        if (L.TryGet($"Prompt_{promptName}_Arg_{arg.Name}") is { } localizedArg)
                            arg.Description = localizedArg;
                    }
                }
                return prompt;
            })
            .ToArray();
    }
}
