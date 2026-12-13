using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ExHyperV.App.Backend.Local;

internal sealed partial class HvDirectSession
{
    private const uint DestServer = 2;

    private const uint MsgSessionCapability = 0x00010002;
    private const uint MsgCreateRunspacePool = 0x00010004;
    private const uint MsgRunspacePoolStateInfo = 0x00021005;
    private const uint MsgCreatePowerShell = 0x00021006;
    private const uint MsgPowerShellOutput = 0x00041004;
    private const uint MsgPowerShellErrorRecord = 0x00041005;
    private const uint MsgPowerShellStateInfo = 0x00041006;

    private const int MaxReassemblyBytes = 16 * 1024 * 1024;

    private enum PacketKind { Data, DataAck, CommandAck, CloseAck, SignalAck, Other }
    private readonly record struct Packet(PacketKind Kind, Guid PsGuid, byte[]? RawData);
    private readonly record struct PsrpMessage(uint MessageType, Guid PipelineId, string Xml);

    internal IReadOnlyList<string> RunScript(
        string script,
        Action<string>? onStringOutput,
        CancellationToken token,
        int timeoutMs = DefaultCommandTimeoutMs)
    {
        token.ThrowIfCancellationRequested();
        socket.ReceiveTimeout = timeoutMs;
        socket.SendTimeout = timeoutMs;

        using var cancelReg = token.Register(static s => ((HvDirectSession)s!).AbortImmediate(), this);
        try
        {
            var pipelineId = Guid.NewGuid();
            var outputs = new List<string>();

            writer.WriteLine($"<Command PSGuid='{pipelineId}' />");
            while (true)
            {
                var packet = ReadPacket();
                if (packet.Kind == PacketKind.CommandAck && packet.PsGuid == pipelineId) break;
            }

            string escapedCmd = EscapeCliXmlString(script);
            string createPipelineXml =
                "<Obj RefId=\"0\"><TN RefId=\"0\"><T>System.Management.Automation.PSCustomObject</T><T>System.Object</T></TN><MS>" +
                "<Obj N=\"PowerShell\" RefId=\"1\"><MS><Obj N=\"Cmds\" RefId=\"2\"><TN RefId=\"1\"><T>System.Collections.Generic.List`1[[System.Management.Automation.PSObject, System.Management.Automation, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35]]</T><T>System.Object</T></TN><LST>" +
                "<Obj RefId=\"3\"><MS>" +
                $"<S N=\"Cmd\">{escapedCmd}</S>" +
                "<B N=\"IsScript\">true</B><Nil N=\"UseLocalScope\" />" +
                "<Obj N=\"MergeMyResult\" RefId=\"4\"><TN RefId=\"2\"><T>System.Management.Automation.Runspaces.PipelineResultTypes</T><T>System.Enum</T><T>System.ValueType</T><T>System.Object</T></TN><ToString>None</ToString><I32>0</I32></Obj>" +
                "<Obj N=\"MergeToResult\" RefId=\"5\"><TNRef RefId=\"2\" /><ToString>None</ToString><I32>0</I32></Obj>" +
                "<Obj N=\"MergePreviousResults\" RefId=\"6\"><TNRef RefId=\"2\" /><ToString>None</ToString><I32>0</I32></Obj>" +
                "<Obj N=\"Args\" RefId=\"7\"><TNRef RefId=\"1\" /><LST /></Obj>" +
                "</MS></Obj></LST></Obj>" +
                "<B N=\"IsNested\">false</B><Nil N=\"History\" /><B N=\"RedirectShellErrorOutputPipe\">true</B></MS></Obj>" +
                "<B N=\"NoInput\">true</B>" +
                "<Obj N=\"HostInfo\" RefId=\"8\"><MS><B N=\"_isHostNull\">true</B><B N=\"_isHostUINull\">true</B><B N=\"_isHostRawUINull\">true</B><B N=\"_useRunspaceHost\">false</B></MS></Obj>" +
                "<Obj N=\"ApartmentState\" RefId=\"9\"><TN RefId=\"3\"><T>System.Threading.ApartmentState</T><T>System.Enum</T><T>System.ValueType</T><T>System.Object</T></TN><ToString>Unknown</ToString><I32>2</I32></Obj>" +
                "<Obj N=\"RemoteStreamOptions\" RefId=\"10\"><TN RefId=\"4\"><T>System.Management.Automation.RemoteStreamOptions</T><T>System.Enum</T><T>System.ValueType</T><T>System.Object</T></TN><ToString>0</ToString><I32>0</I32></Obj>" +
                "<B N=\"AddToHistory\">false</B><B N=\"IsNested\">false</B>" +
                "</MS></Obj>";

            SendPsrpMessage(pipelineId, MsgCreatePowerShell, createPipelineXml);

            string? errorXml = null;
            bool completed = false;
            while (!completed)
            {
                var packet = ReadPacket();
                if (packet.Kind != PacketKind.Data || packet.RawData == null) continue;
                writer.WriteLine($"<DataAck PSGuid='{packet.PsGuid}' />");
                foreach (var msg in ProcessFragments(packet.RawData))
                {
                    if (msg.PipelineId != pipelineId) continue;
                    if (msg.MessageType == MsgPowerShellOutput)
                    {
                        string? text = ExtractStringValue(msg.Xml);
                        if (text != null)
                        {
                            outputs.Add(text);
                            onStringOutput?.Invoke(text);
                        }
                    }
                    else if (msg.MessageType == MsgPowerShellErrorRecord)
                    {
                        errorXml = msg.Xml;
                    }
                    else if (msg.MessageType == MsgPowerShellStateInfo)
                    {
                        int state = ExtractIntProperty(msg.Xml, "PipelineState");
                        if (state is 4 or 5 or 6)
                        {
                            completed = true;
                            if (state != 4)
                                errorXml ??= $"PipelineState={state}";
                        }
                    }
                }
            }

            writer.WriteLine($"<Close PSGuid='{pipelineId}' />");
            while (true)
            {
                var packet = ReadPacket();
                if (packet.Kind == PacketKind.CloseAck && packet.PsGuid == pipelineId) break;
            }

            if (errorXml != null)
                throw new InvalidOperationException("Guest app catalog query failed.");

            return outputs;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
    }

    private void OpenRunspacePool()
    {
        const string capXml =
            "<Obj RefId=\"0\"><MS>" +
            "<Version N=\"protocolversion\">2.3</Version>" +
            "<Version N=\"PSVersion\">2.0</Version>" +
            "<Version N=\"SerializationVersion\">1.1.0.1</Version>" +
            "</MS></Obj>";

        const string initRpXml =
            "<Obj RefId=\"0\"><TN RefId=\"0\"><T>System.Management.Automation.PSCustomObject</T><T>System.Object</T></TN><MS>" +
            "<I32 N=\"MinRunspaces\">1</I32><I32 N=\"MaxRunspaces\">1</I32>" +
            "<Obj N=\"PSThreadOptions\" RefId=\"1\"><TN RefId=\"1\"><T>System.Management.Automation.Runspaces.PSThreadOptions</T><T>System.Enum</T><T>System.ValueType</T><T>System.Object</T></TN><ToString>Default</ToString><I32>0</I32></Obj>" +
            "<Obj N=\"ApartmentState\" RefId=\"2\"><TN RefId=\"2\"><T>System.Threading.ApartmentState</T><T>System.Enum</T><T>System.ValueType</T><T>System.Object</T></TN><ToString>Unknown</ToString><I32>2</I32></Obj>" +
            "<Nil N=\"ApplicationArguments\" />" +
            "<Obj N=\"HostInfo\" RefId=\"3\"><MS><B N=\"_isHostNull\">true</B><B N=\"_isHostUINull\">true</B><B N=\"_isHostRawUINull\">true</B><B N=\"_useRunspaceHost\">false</B></MS></Obj>" +
            "</MS></Obj>";

        // Serialize SessionCapability before CreateRunspacePool so the guest OOP server's
        // ThreadPool cannot process CreateRunspacePool ahead of capability negotiation.
        SendPsrpMessage(Guid.Empty, MsgSessionCapability, capXml);

        bool sentCreateRp = false;
        while (true)
        {
            var packet = ReadPacket();
            if (packet.Kind != PacketKind.Data || packet.RawData == null) continue;
            writer.WriteLine($"<DataAck PSGuid='{packet.PsGuid}' />");
            if (packet.PsGuid != Guid.Empty) continue;
            foreach (var msg in ProcessFragments(packet.RawData))
            {
                if (msg.MessageType == MsgSessionCapability && !sentCreateRp)
                {
                    sentCreateRp = true;
                    SendPsrpMessage(Guid.Empty, MsgCreateRunspacePool, initRpXml);
                }
                else if (msg.MessageType == MsgRunspacePoolStateInfo)
                {
                    int state = ExtractIntProperty(msg.Xml, "RunspaceState");
                    if (state == 2) return;
                    throw new InvalidOperationException($"Guest RunspacePool failed to open (state={state}).");
                }
            }
        }
    }

    private void SendPsrpMessage(Guid pipelineId, uint messageType, string xml)
    {
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xml);
        byte[] payload = new byte[40 + 3 + xmlBytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), DestServer);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), messageType);
        runspacePoolId.ToByteArray().CopyTo(payload, 8);
        pipelineId.ToByteArray().CopyTo(payload, 24);
        payload[40] = 0xEF;
        payload[41] = 0xBB;
        payload[42] = 0xBF;
        xmlBytes.CopyTo(payload, 43);

        const int maxChunk = 32700;
        long objId = nextObjectId++;
        long fragId = 0;
        int offset = 0;
        while (offset < payload.Length)
        {
            int len = Math.Min(maxChunk, payload.Length - offset);
            byte flags = (byte)((fragId == 0 ? 1 : 0) | (offset + len >= payload.Length ? 2 : 0));

            byte[] frag = new byte[21 + len];
            BinaryPrimitives.WriteInt64BigEndian(frag.AsSpan(0, 8), objId);
            BinaryPrimitives.WriteInt64BigEndian(frag.AsSpan(8, 8), fragId);
            frag[16] = flags;
            BinaryPrimitives.WriteInt32BigEndian(frag.AsSpan(17, 4), len);
            Buffer.BlockCopy(payload, offset, frag, 21, len);

            writer.WriteLine($"<Data Stream='Default' PSGuid='{pipelineId}'>{Convert.ToBase64String(frag)}</Data>");
            offset += len;
            fragId++;
        }
    }

    private Packet ReadPacket()
    {
        string? line = reader.ReadLine();
        if (line == null) throw new EndOfStreamException("HVSocket stream closed.");
        var elem = XElement.Parse(line);
        string? guidAttr = elem.Attribute("PSGuid")?.Value;
        Guid psGuid = string.IsNullOrEmpty(guidAttr) ? Guid.Empty : Guid.Parse(guidAttr);
        return elem.Name.LocalName switch
        {
            "Data" => new Packet(PacketKind.Data, psGuid, Convert.FromBase64String(elem.Value)),
            "DataAck" => new Packet(PacketKind.DataAck, psGuid, null),
            "CommandAck" => new Packet(PacketKind.CommandAck, psGuid, null),
            "CloseAck" => new Packet(PacketKind.CloseAck, psGuid, null),
            "SignalAck" => new Packet(PacketKind.SignalAck, psGuid, null),
            _ => new Packet(PacketKind.Other, psGuid, null)
        };
    }

    private IEnumerable<PsrpMessage> ProcessFragments(byte[] raw)
    {
        int pos = 0;
        while (pos + 21 <= raw.Length)
        {
            long objId = BinaryPrimitives.ReadInt64BigEndian(raw.AsSpan(pos, 8));
            byte flags = raw[pos + 16];
            int blobLen = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(pos + 17, 4));
            pos += 21;
            if (blobLen < 0 || pos + blobLen > raw.Length)
                throw new InvalidDataException("Truncated PSRP fragment.");

            bool isStart = (flags & 1) != 0;
            bool isEnd = (flags & 2) != 0;
            byte[]? assembled = null;

            if (isStart && isEnd)
            {
                assembled = raw.AsSpan(pos, blobLen).ToArray();
            }
            else
            {
                if (isStart || !reassembly.TryGetValue(objId, out var ms))
                {
                    if (reassembly.Remove(objId, out var old)) old.Dispose();
                    ms = new MemoryStream();
                    reassembly[objId] = ms;
                }
                if (ms.Length + blobLen > MaxReassemblyBytes)
                    throw new InvalidDataException("PSRP message exceeded size limit.");
                ms.Write(raw, pos, blobLen);
                if (isEnd)
                {
                    assembled = ms.ToArray();
                    ms.Dispose();
                    reassembly.Remove(objId);
                }
            }
            pos += blobLen;

            if (assembled != null && assembled.Length >= 40)
            {
                uint msgType = BinaryPrimitives.ReadUInt32LittleEndian(assembled.AsSpan(4, 4));
                var pid = new Guid(assembled.AsSpan(24, 16));
                int xmlStart = 40;
                if (assembled.Length >= 43 && assembled[40] == 0xEF && assembled[41] == 0xBB && assembled[42] == 0xBF)
                    xmlStart = 43;
                string xml = Encoding.UTF8.GetString(assembled, xmlStart, assembled.Length - xmlStart);
                yield return new PsrpMessage(msgType, pid, xml);
            }
        }
    }

    private static int ExtractIntProperty(string xml, string propName)
    {
        var doc = XElement.Parse(xml);
        var el = doc.Descendants().FirstOrDefault(e => (string?)e.Attribute("N") == propName);
        if (el == null) return -1;
        if (int.TryParse(el.Value, out int direct)) return direct;
        var i32 = el.Element("I32");
        return i32 != null && int.TryParse(i32.Value, out int nested) ? nested : -1;
    }

    private static string? ExtractStringValue(string xml)
    {
        var doc = XElement.Parse(xml);
        if (doc.Name.LocalName == "S") return UnescapeCliXmlString(doc.Value);
        var s = doc.Element("S");
        return s != null ? UnescapeCliXmlString(s.Value) : null;
    }

    internal static string EscapeCliXmlString(string text)
    {
        string preEscaped = Regex.Replace(text, "_x([0-9A-Fa-f]{4})_", "_x005F_x$1_");
        var sb = new StringBuilder(preEscaped.Length + 32);
        foreach (char c in preEscaped)
        {
            if (c < 0x20 && c != '\t')
                sb.Append($"_x{(int)c:X4}_");
            else if (c == '&') sb.Append("&amp;");
            else if (c == '<') sb.Append("&lt;");
            else if (c == '>') sb.Append("&gt;");
            else if (c == '"') sb.Append("&quot;");
            else if (c == '\'') sb.Append("&apos;");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string UnescapeCliXmlString(string text) =>
        Regex.Replace(text, "_x([0-9A-Fa-f]{4})_",
            m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
}
