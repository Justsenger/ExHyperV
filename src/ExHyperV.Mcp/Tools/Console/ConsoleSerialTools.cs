using System.ComponentModel;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools.Console;

[McpServerToolType]
public sealed class ConsoleSerialTools
{
    private readonly SerialConsoleSessions sessions;
    private readonly Action requireAdministrator;
    private readonly VmScopeGuard scopeGuard;
    private readonly bool readOnly;

    public ConsoleSerialTools(SerialConsoleSessions sessions, VmScopeGuard scopeGuard, McpLaunchOptions? launch = null)
        : this(sessions, ToolReply.RequireAdministrator, scopeGuard, launch)
    { }

    internal ConsoleSerialTools(SerialConsoleSessions sessions, Action requireAdministrator, VmScopeGuard? scopeGuard = null, McpLaunchOptions? launch = null)
    {
        this.sessions = sessions;
        this.requireAdministrator = requireAdministrator;
        this.scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
        this.readOnly = launch?.ReadOnly == true;
    }

    [McpServerTool(Name = "console_serial_connect", Title = "Connect VM Serial Console", Destructive = false, OpenWorld = false)]
    [Description("Connect directly to a Hyper-V VM COM1 or COM2 named-pipe serial console (reading pipe configuration automatically from Core) for zero-vision-token, 100% character-exact interaction with Linux, cloud-init, UEFI Shell, or Windows EMS.")]
    public Task<CallToolResult> Connect(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Serial port number: 1 (COM1, default) or 2 (COM2).")] int portNumber = 1,
        [Description("Optional explicit named-pipe path or short name, omit to read from VM COM configuration.")] string? pipePath = null,
        [Description("Named-pipe connection timeout in milliseconds (200 to 15000), default 3000.")] int connectTimeoutMs = 3000,
        [Description("Disconnect and replace an existing serial session on the same VM port in this process, default false.")] bool forceReplace = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);
        if (connectTimeoutMs is < 200 or > 15000)
            throw new ArgumentException(L.Get("Ser_ConnectTimeoutRange"));

        var session = await sessions.ConnectAsync(vmId, portNumber, pipePath, connectTimeoutMs, cancellationToken, forceReplace);
        bool succeeded = false;
        try
        {
            using var lease = sessions.Use(session.SerialSessionId);
            await Task.Delay(80, cancellationToken);
            var result = ToolReply.Result(new
            {
                session = session.Snapshot(),
                initialText = session.Read(8192, clear: false, stripAnsi: true)
            });
            succeeded = true;
            return result;
        }
        finally
        {
            if (!succeeded)
            {
                try { await sessions.DisconnectAsync(session.SerialSessionId); } catch { }
            }
        }
    });

    [McpServerTool(Name = "console_serial_send", Title = "Send Command or Key to Serial Console", Destructive = true, OpenWorld = false)]
    [Description("Send text commands or terminal control keys (such as Ctrl+C, Ctrl+D, Esc, Up/Down, or F2 for UEFI, GRUB, and Linux troubleshooting) to a connected serial console, optionally waiting for a literal prompt and returning newly received output.")]
    public Task<CallToolResult> Send(
        [Description("serialSessionId returned by console_serial_connect.")] Guid serialSessionId,
        [Description("Text to send (optional when specialKey is set).")] string? text = null,
        [Description("Append a newline after text, default true.")] bool appendNewline = true,
        [Description("Line ending style: lf (\\n, default), crlf (\\r\\n), or cr (\\r).")] string lineEnding = "lf",
        [Description("Optional literal text (such as a shell prompt) to wait for before returning.")] string? waitForText = null,
        [Description("Maximum wait after sending in milliseconds (0 to 30000), defaults to 5000 when waitForText is set or 200 otherwise.")] int? waitMs = null,
        [Description("Strip ANSI terminal escape sequences, default true.")] bool stripAnsi = true,
        [Description("Optional control key or VT100 sequence (Ctrl+C, Ctrl+D, Ctrl+], Esc, Enter, Tab, Backspace, Up/Down/Left/Right, F1 to F12), mutually exclusive with text.")] string? specialKey = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (text is { Length: > 65536 }) throw new ArgumentException(L.Get("Inp_TypeTooLong"));
        bool hasSpecial = !string.IsNullOrWhiteSpace(specialKey);
        if (!hasSpecial && text is null)
            throw new ArgumentException(L.Get("Ser_TextOrSpecialKeyRequired"));
        string ending = (lineEnding ?? "lf").Trim().ToLowerInvariant() switch
        {
            "lf" => "\n",
            "crlf" => "\r\n",
            "cr" => "\r",
            _ => throw new ArgumentException(L.Get("Ser_InvalidLineEnding"))
        };
        int effectiveWait = waitMs ?? (!string.IsNullOrEmpty(waitForText) ? 5000 : 200);
        if (effectiveWait is < 0 or > 30000) throw new ArgumentException(L.Get("Inp_WaitMs30sRange"));

        using var lease = sessions.Use(serialSessionId);
        var session = (ManagedSerialSession)lease.Value;
        await scopeGuard.DemandVmIdAsync(session.VmId, cancellationToken);
        long beforeChars = session.TotalCharsReceived;
        if (hasSpecial)
            await session.SendSpecialKeyAsync(specialKey!, cancellationToken);
        else
            await session.SendAsync(text!, appendNewline, ending, cancellationToken);

        bool matched = true;
        string output;
        if (!string.IsNullOrEmpty(waitForText))
        {
            (matched, output) = await session.WaitForTextAsync(waitForText, beforeChars, effectiveWait, stripAnsi, cancellationToken);
        }
        else
        {
            if (effectiveWait > 0) await Task.Delay(effectiveWait, cancellationToken);
            output = session.ReadSince(beforeChars, 16384, stripAnsi);
        }

        return ToolReply.Result(new
        {
            accepted = true,
            matched,
            output,
            session = session.Snapshot()
        });
    });

    [McpServerTool(Name = "console_serial_read", Title = "Read Serial Console Buffer", ReadOnly = true, OpenWorld = false)]
    [Description("Read recent plain-text output from a connected VM serial console, optionally clearing the buffer and stripping ANSI escape sequences.")]
    public Task<CallToolResult> Read(
        [Description("serialSessionId returned by console_serial_connect.")] Guid serialSessionId,
        [Description("Maximum characters to return (64 to 131072), default 16384.")] int maxChars = 16384,
        [Description("Clear the buffer after reading, default false.")] bool clear = false,
        [Description("Strip ANSI terminal escape sequences, default true.")] bool stripAnsi = true,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (clear && readOnly) throw new UnauthorizedAccessException(L.Get("Con_SerialClearReadOnlyBlocked"));
        if (maxChars is < 64 or > 131072) throw new ArgumentException(L.Get("Ser_MaxCharsRange"));
        using var lease = sessions.Use(serialSessionId);
        var session = (ManagedSerialSession)lease.Value;
        await scopeGuard.DemandVmIdAsync(session.VmId, cancellationToken);
        return ToolReply.Result(new
        {
            text = session.Read(maxChars, clear, stripAnsi),
            session = session.Snapshot()
        });
    });

    [McpServerTool(Name = "console_serial_wait", Title = "Wait for Serial Console Text", ReadOnly = true, OpenWorld = false)]
    [Description("Wait locally at zero token cost until literal text specified by the caller (such as a login prompt, shell prompt, or boot completion marker) appears in the serial console output.")]
    public Task<CallToolResult> Wait(
        [Description("serialSessionId returned by console_serial_connect.")] Guid serialSessionId,
        [Description("Target literal text to wait for.")] string untilText,
        [Description("Maximum wait timeout in milliseconds (100 to 60000), default 15000.")] int timeoutMs = 15000,
        [Description("Strip ANSI terminal escape sequences, default true.")] bool stripAnsi = true,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (string.IsNullOrEmpty(untilText)) throw new ArgumentException(L.Get("Ser_UntilTextRequired"));
        if (timeoutMs is < 100 or > 60000) throw new ArgumentException(L.Get("Vis_Timeout60sRange"));

        using var lease = sessions.Use(serialSessionId);
        var session = (ManagedSerialSession)lease.Value;
        await scopeGuard.DemandVmIdAsync(session.VmId, cancellationToken);
        var (matched, text) = await session.WaitForTextAsync(untilText, null, timeoutMs, stripAnsi, cancellationToken);
        return ToolReply.Result(new
        {
            matched,
            timedOut = !matched && !session.IsDisconnected,
            text = text.Length > 16384 ? text[^16384..] : text,
            session = session.Snapshot()
        });
    });

    [McpServerTool(Name = "console_serial_disconnect", Title = "Disconnect VM Serial Console", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Close the VM serial named-pipe session and release its handle.")]
    public Task<CallToolResult> Disconnect(
        [Description("serialSessionId returned by console_serial_connect.")] Guid serialSessionId,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (scopeGuard.IsRestricted)
            await scopeGuard.DemandVmIdAsync(sessions.Get(serialSessionId).VmId, cancellationToken);
        await sessions.DisconnectAsync(serialSessionId);
        return ToolReply.Result(new { disconnected = true, serialSessionId });
    });
}
