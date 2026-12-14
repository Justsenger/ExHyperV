using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

internal static class NativeArchive
{
    internal static void Create(string directory, string archive, string rid, int quality = 11)
    {
        if (quality is < 0 or > 11)
            throw new ArgumentOutOfRangeException(nameof(quality), "Brotli quality must be between 0 and 11.");
        int window = quality >= 10 ? 24 : 22;
        var expectedMachine = rid switch
        {
            "win-arm64" => Machine.Arm64,
            "win-x64" => Machine.Amd64,
            _ => throw new ArgumentException("Unsupported desktop architecture.", nameof(rid))
        };
        foreach (var name in new[] { "ExHyperV.exe", "resources.pri", "Microsoft.ui.xaml.dll", "Microsoft.WindowsAppRuntime.dll" })
            if (!File.Exists(Path.Combine(directory, name))) throw new FileNotFoundException(name);
        using var contents = new MemoryStream();
        using var writer = new BinaryWriter(contents, Encoding.Unicode, leaveOpen: true);
        // Cluster files by extension so native C++ DLLs share Brotli's 24-bit sliding window.
        var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .OrderBy(path => Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();
        writer.Write(files.Length);
        var codeRanges = new List<(int Offset, int Length)>();
        foreach (var path in files)
        {
            string relative = Path.GetRelativePath(directory, path);
            byte[] name = Encoding.Unicode.GetBytes(relative);
            writer.Write(name.Length);
            writer.Write(name);
            using var file = File.OpenRead(path);
            writer.Write(checked((int)file.Length));
            if (Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
                bool isInboxStartupLauncher = relative.Equals("ExHyperV.Startup.exe", StringComparison.OrdinalIgnoreCase);
                if (isInboxStartupLauncher)
                {
                    if (pe.PEHeaders.CorHeader == null || pe.PEHeaders.CoffHeader.Machine != Machine.I386)
                        throw new InvalidDataException($"Unexpected startup launcher image: {relative}");
                }
                else
                {
                    if (pe.PEHeaders.CorHeader != null || pe.PEHeaders.CoffHeader.Machine != expectedMachine)
                        throw new InvalidDataException($"Unexpected managed or wrong-architecture image: {relative}");
                    var code = pe.PEHeaders.SectionHeaders.FirstOrDefault(s => s.Name == ".text");
                    if (code.SizeOfRawData > 0 && (long)code.PointerToRawData + code.SizeOfRawData <= file.Length)
                    {
                        codeRanges.Add((checked((int)contents.Position + code.PointerToRawData), code.SizeOfRawData));
                    }
                }
                file.Position = 0;
            }
            file.CopyTo(contents);
        }
        if (codeRanges.Count == 0 || codeRanges.Count > 256)
            throw new InvalidDataException($"Unexpected native code range count: {codeRanges.Count}");
        byte[] data = contents.ToArray();
        var digest = SHA256.HashData(data);
        // Encode branch destinations as section offsets across every native image.
        // Calls to the same target then compress together; the launcher restores exact bytes before checking SHA-256.
        foreach (var (offset, rangeLength) in codeRanges)
            EncodeBranches(data.AsSpan(offset, rangeLength), expectedMachine);
        var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        if (!BrotliEncoder.TryCompress(data, compressed, out int length, quality: quality, window: window))
            throw new InvalidDataException("Portable payload compression failed.");
        using var output = new BinaryWriter(File.Create(archive));
        output.Write(data.Length);
        output.Write(codeRanges.Count);
        foreach (var (offset, rangeLength) in codeRanges)
        {
            output.Write(offset);
            output.Write(rangeLength);
        }
        output.Write(digest);
        output.Write(compressed, 0, length);
        Console.WriteLine($"{rid}: {files.Length} files ({codeRanges.Count} BCJ ranges), {data.Length:N0} bytes, compressed {length:N0} bytes");
    }

    private static void EncodeBranches(Span<byte> text, Machine machine)
    {
        if (machine == Machine.Arm64)
        {
            for (int i = 0; i + 4 <= text.Length; i += 4)
            {
                uint instruction = BinaryPrimitives.ReadUInt32LittleEndian(text[i..]);
                if (instruction >> 26 == 0x25)
                    BinaryPrimitives.WriteUInt32LittleEndian(text[i..], 0x94000000u | ((instruction + (uint)(i / 4)) & 0x03ffffffu));
            }
            return;
        }
        for (int i = 0; i + 5 <= text.Length; i++)
        {
            if (text[i] is not (0xe8 or 0xe9)) continue;
            if (text[i + 4] is 0 or 255)
            {
                int relative = BinaryPrimitives.ReadInt32LittleEndian(text[(i + 1)..]);
                int address = unchecked((relative + i + 5) << 7) >> 7;
                BinaryPrimitives.WriteInt32LittleEndian(text[(i + 1)..], address);
            }
            // Skip the complete operand even when it is not encoded, so overlapping
            // opcode-like data cannot change the candidate boundaries during decoding.
            i += 4;
        }
    }
}
