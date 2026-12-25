using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ExHyperV.Tools;

namespace ExHyperV.Infrastructure.Interop;

/// <summary>Windows GDI+ codecs used by screenshots, clipboard DIB bitmaps, and console frames.</summary>
internal static partial class WindowsImageCodec
{
    private const int Bgr24 = 0x21808;
    private const int Bgra32 = 0x26200A;
    private const int UnitPixel = 2;
    private const int InterpolationModeHighQualityBicubic = 7;
    private const int PixelOffsetModeHalf = 4;
    private static readonly Guid Jpeg = new("557cf401-1a04-11d3-9a73-0000f81ef32e");
    private static readonly Guid Png = new("557cf406-1a04-11d3-9a73-0000f81ef32e");
    private static readonly Guid Quality = new("1d5be4b5-fa4a-452d-9cdd-5db35105e7eb");
    private static readonly Lazy<GdiplusLifetime> Lifetime = new(() => new GdiplusLifetime(), LazyThreadSafetyMode.ExecutionAndPublication);

    internal static (int Width, int Height) Dimensions(byte[] encoded)
        => WithImage(encoded, image =>
        {
            Check(GdipGetImageWidth(image, out int width));
            Check(GdipGetImageHeight(image, out int height));
            return (width, height);
        });

    internal static byte[] JpegFromEncoded(byte[] encoded, int width, int height)
        => WithImage(encoded, source =>
        {
            Check(GdipCreateBitmapFromScan0(width, height, 0, Bgr24, 0, out var bitmap));
            try
            {
                Check(GdipGetImageGraphicsContext(bitmap, out var graphics));
                // Graphics.DrawImageUnscaled(image, x, y) uses this overload, including its DPI semantics.
                try { Check(GdipDrawImageI(graphics, source, 0, 0)); }
                finally { GdipDeleteGraphics(graphics); }
                return Save(bitmap, Jpeg, 80);
            }
            finally { GdipDisposeImage(bitmap); }
        });

    internal static byte[] JpegFromBgr24(byte[] pixels, int width, int height, int stride)
        => EncodePixels(pixels, width, height, stride, Bgr24, Jpeg, 80);

    internal static byte[] PngFromBgra32(byte[] pixels, int width, int height, int stride)
        => EncodePixels(pixels, width, height, stride, Bgra32, Png, 100);

    internal static unsafe byte[] CropAndEncodeBgra32(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int stride,
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        int targetW,
        int targetH,
        bool jpeg,
        int quality = 85,
        Action<nint>? overlay = null)
    {
        int rowBytes = checked(width * 4);
        if (width <= 0 || height <= 0 || stride < rowBytes || pixels.Length < checked((height - 1) * stride + rowBytes))
            throw new ArgumentException("Invalid pixel buffer.");
        if (cropX < 0 || cropY < 0 || cropW <= 0 || cropH <= 0 || (long)cropX + cropW > width || (long)cropY + cropH > height)
            throw new ArgumentOutOfRangeException(nameof(cropW), "Crop rectangle exceeds source bounds.");
        if (targetW <= 0 || targetH <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetW), "Target dimensions must be positive.");

        _ = Lifetime.Value;
        byte[]? alignedCopy = null;
        if ((stride & 3) != 0)
        {
            int aligned = checked((rowBytes + 3) & ~3);
            alignedCopy = new byte[checked(aligned * height)];
            for (int y = 0; y < height; y++)
                pixels.Slice(y * stride, rowBytes).CopyTo(alignedCopy.AsSpan(y * aligned, rowBytes));
            stride = aligned;
        }

        ReadOnlySpan<byte> sourceSpan = alignedCopy ?? pixels;
        fixed (byte* scan = sourceSpan)
        {
            Check(GdipCreateBitmapFromScan0(width, height, stride, Bgra32, (nint)scan, out nint sourceBitmap));
            try
            {
                bool directPng = !jpeg && overlay is null
                    && cropX == 0 && cropY == 0 && cropW == width && cropH == height
                    && targetW == width && targetH == height;
                if (directPng)
                    return Save(sourceBitmap, Png, quality);

                int targetFormat = jpeg ? Bgr24 : Bgra32;
                Check(GdipCreateBitmapFromScan0(targetW, targetH, 0, targetFormat, 0, out nint targetBitmap));
                try
                {
                    Check(GdipGetImageGraphicsContext(targetBitmap, out nint graphics));
                    try
                    {
                        Check(GdipSetInterpolationMode(graphics, InterpolationModeHighQualityBicubic));
                        Check(GdipSetPixelOffsetMode(graphics, PixelOffsetModeHalf));
                        Check(GdipDrawImageRectRectI(
                            graphics, sourceBitmap,
                            0, 0, targetW, targetH,
                            cropX, cropY, cropW, cropH,
                            UnitPixel, 0, 0, 0));
                        overlay?.Invoke(graphics);
                    }
                    finally { GdipDeleteGraphics(graphics); }
                    return Save(targetBitmap, jpeg ? Jpeg : Png, quality);
                }
                finally { GdipDisposeImage(targetBitmap); }
            }
            finally { GdipDisposeImage(sourceBitmap); }
        }
    }

    internal static byte[] PngFromDib(ReadOnlySpan<byte> dib, int? maxWidth = null)
    {
        if (dib.Length < 40)
            throw new ArgumentException("Invalid DIB payload.");

        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize is not (40 or 52 or 56 or 108 or 124) || headerSize > dib.Length)
            throw new ArgumentException("Invalid DIB header size.");

        int width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        int signedHeight = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
        if (width is < 1 or > 8192 || signedHeight is < -8192 or 0 or > 8192
            || (long)width * Math.Abs(signedHeight) * 4 > 64 * 1024 * 1024)
            throw new ArgumentException("Invalid DIB dimensions.");

        ushort planes = BinaryPrimitives.ReadUInt16LittleEndian(dib[12..]);
        ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        int compression = BinaryPrimitives.ReadInt32LittleEndian(dib[16..]);
        uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib[32..]);
        if (planes != 1 || bitCount is not (1 or 4 or 8 or 16 or 24 or 32)
            || compression is not (0 or 3 or 6)
            || (compression != 0 && bitCount is not (16 or 32))
            || (compression == 6 && headerSize == 52)
            || clrUsed > 65536 || (bitCount <= 8 && clrUsed > (1u << bitCount)))
            throw new ArgumentException("Invalid DIB pixel format.");

        int colors = clrUsed == 0 && bitCount <= 8 ? 1 << bitCount : (int)clrUsed;
        int maskBytes = headerSize == 40 ? compression switch { 3 => 12, 6 => 16, _ => 0 } : 0;
        int offset = checked(headerSize + maskBytes + colors * 4);
        int rowBytes = checked(((width * bitCount + 31) / 32) * 4);
        if (offset > dib.Length || checked(rowBytes * Math.Abs(signedHeight)) > dib.Length - offset)
            throw new ArgumentException("Truncated DIB pixel data.");

        int pixelOffset = checked(14 + offset);
        byte[] bmp = new byte[checked(14 + dib.Length)];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2, 4), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10, 4), pixelOffset);
        dib.CopyTo(bmp.AsSpan(14));

        return WithImage(bmp, srcImage =>
        {
            Check(GdipGetImageWidth(srcImage, out int w));
            Check(GdipGetImageHeight(srcImage, out int h));
            if (w <= 0 || h <= 0)
                throw new InvalidOperationException("Invalid DIB dimensions.");

            if (maxWidth is int limit and > 0 && w > limit)
            {
                int targetW = limit;
                int targetH = Math.Max(1, (int)Math.Round(h * ((double)targetW / w)));
                Check(GdipCreateBitmapFromScan0(targetW, targetH, 0, Bgra32, 0, out nint scaledBitmap));
                try
                {
                    Check(GdipGetImageGraphicsContext(scaledBitmap, out nint graphics));
                    try
                    {
                        Check(GdipSetInterpolationMode(graphics, InterpolationModeHighQualityBicubic));
                        Check(GdipSetPixelOffsetMode(graphics, PixelOffsetModeHalf));
                        Check(GdipDrawImageRectRectI(graphics, srcImage, 0, 0, targetW, targetH, 0, 0, w, h, UnitPixel, 0, 0, 0));
                    }
                    finally { GdipDeleteGraphics(graphics); }
                    return Save(scaledBitmap, Png, 100);
                }
                finally { GdipDisposeImage(scaledBitmap); }
            }

            return Save(srcImage, Png, 100);
        });
    }

    private static unsafe byte[] EncodePixels(byte[] pixels, int width, int height, int stride, int format, Guid encoder, int quality)
    {
        int rowBytes = checked(width * (format == Bgr24 ? 3 : 4));
        if (width <= 0 || height <= 0 || stride < rowBytes || pixels.Length < checked((height - 1) * stride + rowBytes))
            throw new ArgumentException("Invalid pixel buffer.");
        _ = Lifetime.Value;
        // GDI+ requires DWORD-aligned scanlines. A ConsoleFrame can have arbitrary row padding.
        if ((stride & 3) != 0)
        {
            int aligned = checked((rowBytes + 3) & ~3);
            var copy = new byte[checked(aligned * height)];
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(pixels, y * stride, copy, y * aligned, rowBytes);
            pixels = copy;
            stride = aligned;
        }
        fixed (byte* scan = pixels)
        {
            Check(GdipCreateBitmapFromScan0(width, height, stride, format, (nint)scan, out var bitmap));
            try { return Save(bitmap, encoder, quality); }
            finally { GdipDisposeImage(bitmap); }
        }
    }

    private static T WithImage<T>(byte[] data, Func<nint, T> read)
    {
        ArgumentNullException.ThrowIfNull(data);
        _ = Lifetime.Value;
        using var input = NativeComStream.Create();
        input.Write(data);
        input.Seek(SeekOrigin.Begin);
        Check(GdipLoadImageFromStream(input.Pointer, out var image));
        try { Check(GdipImageForceValidation(image)); return read(image); }
        finally { GdipDisposeImage(image); }
    }

    private static unsafe byte[] Save(nint bitmap, Guid codec, int qualityValue)
    {
        using var output = NativeComStream.Create();
        uint quality = (uint)Math.Clamp(qualityValue, 1, 100);
        var parameters = new EncoderParameters { Count = 1, Parameter = new Parameter { Id = Quality, Values = 1, Type = 4, Value = (nint)(&quality) } };
        Check(GdipSaveImageToStream(bitmap, output.Pointer, in codec, codec == Jpeg ? (nint)(&parameters) : 0));
        var bytes = new byte[checked((int)output.Seek(SeekOrigin.End))];
        output.Seek(SeekOrigin.Begin);
        if (output.Read(bytes, bytes.Length) != bytes.Length) throw new EndOfStreamException();
        return bytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput { internal uint Version; internal nint Callback; internal int SuppressThread, SuppressCodecs; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameter { internal Guid Id; internal uint Values, Type; internal nint Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct EncoderParameters { internal uint Count; internal Parameter Parameter; }

    private sealed class GdiplusLifetime
    {
        private readonly nuint token;
        internal GdiplusLifetime() { var input = new StartupInput { Version = 1 }; Check(GdiplusStartup(out token, in input, 0)); }
        ~GdiplusLifetime() { if (token != 0) { try { GdiplusShutdown(token); } catch { } } }
    }

    internal static void Check(int status)
    {
        if (status == 0) return;
        if (status == 3) throw new OutOfMemoryException();
        if (status is 2 or 13) throw new ArgumentException($"Invalid image or GDI+ parameter ({status}).");
        throw new ExternalException($"Windows image codec failed ({status}).");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdiplusStartup(out nuint token, in StartupInput input, nint output);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial void GdiplusShutdown(nuint token);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint pixels, out nint bitmap);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipGetImageGraphicsContext(nint bitmap, out nint graphics);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipSetInterpolationMode(nint graphics, int interpolationMode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipSetPixelOffsetMode(nint graphics, int pixelOffsetMode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipDrawImageI(nint graphics, nint image, int x, int y);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipDrawImageRectRectI(
        nint graphics, nint image,
        int dstx, int dsty, int dstwidth, int dstheight,
        int srcx, int srcy, int srcwidth, int srcheight,
        int srcUnit, nint imageAttributes, nint callback, nint callbackData);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipDeleteGraphics(nint graphics);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipLoadImageFromStream(nint input, out nint image);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipImageForceValidation(nint image);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipGetImageWidth(nint image, out int width);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipGetImageHeight(nint image, out int height);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipSaveImageToStream(nint image, nint output, in Guid clsid, nint parameters);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")] private static partial int GdipDisposeImage(nint image);
}
