using System.ComponentModel;
using System.Reflection;
using ExHyperV.Mcp.Localization;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;
using ModelContextProtocol.Protocol;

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

    internal static bool ReferencesAvailable(string text, IReadOnlySet<string> names) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"(?<![a-z0-9_])(?:vm|console|gpu|host|core|server|os)_[a-z0-9_]+")
            .All(m => names.Contains(m.Value));

    private sealed class DiscoveryPrompt(McpServerPrompt inner) : McpServerPrompt
    {
        public override Prompt ProtocolPrompt => inner.ProtocolPrompt;
        public override IReadOnlyList<object> Metadata => inner.Metadata;

        public override async ValueTask<GetPromptResult> GetAsync(RequestContext<GetPromptRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            var result = await inner.GetAsync(request, cancellationToken);
            if (result.Messages.FirstOrDefault()?.Content is TextContentBlock text)
                text.Text = L.Get("Access_Workflow") + "\n" + text.Text;
            return result;
        }
    }

    public static IReadOnlyList<McpServerPrompt> Create(IReadOnlySet<string>? tools = null, bool discover = false)
    {
        return typeof(McpPrompts)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.GetCustomAttribute<McpServerPromptAttribute>() is not null)
            .Where(m => tools == null || ReferencesAvailable(L.Get($"Prompt_{m.GetCustomAttribute<McpServerPromptAttribute>()!.Name}_Body"), tools))
            .Select(method =>
            {
                var attr = method.GetCustomAttribute<McpServerPromptAttribute>()!;
                string promptName = attr.Name ?? method.Name;
                var prompt = McpServerPrompt.Create(method, options: new() { SerializerOptions = McpJson.Protocol });
                prompt.ProtocolPrompt.Description = L.TryGet($"Prompt_{promptName}_Desc") ?? prompt.ProtocolPrompt.Description;
                if (prompt.ProtocolPrompt.Arguments is { } args)
                {
                    foreach (var arg in args)
                    {
                        if (L.TryGet($"Prompt_{promptName}_Arg_{arg.Name}") is { } localizedArg)
                            arg.Description = localizedArg;
                    }
                }
                return discover ? new DiscoveryPrompt(prompt) : prompt;
            })
            .ToArray();
    }
}
