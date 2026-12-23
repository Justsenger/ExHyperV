using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
internal sealed class GuestCredentialTools(GuestCredentials store)
{
    [McpServerTool(Name = "guest_credential_set", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Set(string userName, string password, string credentialRef = "admin",
        int timeoutSeconds = 10, CancellationToken cancellationToken = default) =>
        Run(() => new { credentialRef = store.Save(credentialRef, userName, password) }, timeoutSeconds, cancellationToken);

    [McpServerTool(Name = "guest_credential_list", ReadOnly = true, OpenWorld = false)]
    public Task<CallToolResult> List(int timeoutSeconds = 10, CancellationToken cancellationToken = default) =>
        Run(() => new { names = store.List() }, timeoutSeconds, cancellationToken);

    [McpServerTool(Name = "guest_credential_remove", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Remove(string credentialRef = "admin", int timeoutSeconds = 10,
        CancellationToken cancellationToken = default) =>
        Run(() => new { credentialRef = store.Remove(credentialRef) }, timeoutSeconds, cancellationToken);

    private async Task<CallToolResult> Run(Func<object> action, int seconds, CancellationToken token)
    {
        if (seconds is < 1 or > 3600) return ToolReply.Error(L.Get("Access_InvalidArgs"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { return ToolReply.Result(await store.AccessAsync(action, deadline.Token)); }
        catch (CredentialUnavailableException) { return GuestCredentials.Unavailable(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return ToolReply.Error(L.Get("Guest_Timeout")); }
    }
}
