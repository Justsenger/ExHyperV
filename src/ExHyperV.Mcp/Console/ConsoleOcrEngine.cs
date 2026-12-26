using System.Buffers;
using System.Runtime.InteropServices;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed record ConsoleOcrWord(
    string Text,
    int X, int Y, int Width, int Height,
    int NormalizedX, int NormalizedY, int NormalizedWidth, int NormalizedHeight,
    int CenterX, int CenterY);

public sealed record ConsoleOcrLine(
    string Text,
    int X, int Y, int Width, int Height,
    int NormalizedX, int NormalizedY, int NormalizedWidth, int NormalizedHeight,
    int CenterX, int CenterY,
    IReadOnlyList<ConsoleOcrWord>? Words);

public sealed record ConsoleOcrResult(
    string UsedLanguage,
    IReadOnlyList<string> AvailableLanguages,
    int GuestWidth,
    int GuestHeight,
    int CropX,
    int CropY,
    int CropWidth,
    int CropHeight,
    long FrameSequence,
    string FullText,
    IReadOnlyList<ConsoleOcrLine> Lines);

public interface IConsoleOcrEngine
{
    Task<ConsoleOcrResult> RecognizeAsync(
        ConsoleFrame frame,
        ConsoleCropRect? crop = null,
        string? languageTag = null,
        bool includeWords = true,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Calls Windows 10/11 built-in WinRT Windows.Media.Ocr directly via COM vtables without extra packages or TFM changes.
/// Returns raw recognized text and coordinates so the AI itself interprets any guest OS language.
/// </summary>
internal sealed partial class WindowsConsoleOcrEngine : IConsoleOcrEngine
{
    private static readonly Guid IidCryptographicBufferStatics = new("320b7e22-3cb0-4cdf-8663-1d28910065eb");
    private static readonly Guid IidSoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IidLanguageFactory = new("9b0252ac-0c27-44f8-b792-9793fb66c63e");
    private static readonly Guid IidOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid IidClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private const int BitmapPixelFormatBgra8 = 87;
    private const int BitmapAlphaModeIgnore = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRtRect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [ThreadStatic]
    private static bool threadWinRtInitialized;

    public Task<ConsoleOcrResult> RecognizeAsync(
        ConsoleFrame frame,
        ConsoleCropRect? crop = null,
        string? languageTag = null,
        bool includeWords = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);

        int cropX = 0, cropY = 0, cropW = frame.Width, cropH = frame.Height;
        if (crop is not null)
        {
            if (crop.X < 0 || crop.Y < 0 || crop.Width <= 0 || crop.Height <= 0
                || (long)crop.X + crop.Width > frame.Width || (long)crop.Y + crop.Height > frame.Height)
            {
                throw new ArgumentException(L.Format("Err_CropOutOfBounds", frame.Width, frame.Height));
            }
            cropX = crop.X;
            cropY = crop.Y;
            cropW = crop.Width;
            cropH = crop.Height;
        }

        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            string trimmedLang = languageTag.Trim();
            if (trimmedLang.Length > 64 || !trimmedLang.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                throw new ArgumentException(L.Format("Ocr_InvalidLangTag", languageTag));
        }

        // Downscale oversized (>4096px) frames for OcrEngine limits.
        // Upscale small local crops 3x (and full <=2048px frames 2x) with edge-clamped border padding
        // so small 96-DPI UI text and glyphs touching crop boundaries stay crisp for Windows.Media.Ocr.
        const int maxOcrDim = 4096;
        int ocrW = cropW;
        int ocrH = cropH;
        double scaleBackX = 1.0;
        double scaleBackY = 1.0;
        int padPx = 0;
        if (cropW > maxOcrDim || cropH > maxOcrDim)
        {
            double factor = Math.Min((double)maxOcrDim / cropW, (double)maxOcrDim / cropH);
            ocrW = Math.Max(1, (int)Math.Floor(cropW * factor));
            ocrH = Math.Max(1, (int)Math.Floor(cropH * factor));
            scaleBackX = (double)cropW / ocrW;
            scaleBackY = (double)cropH / ocrH;
        }
        else if (crop is not null && cropW >= 8 && cropH >= 8 && cropW <= 1280 && cropH <= 640
            && cropW * 3 + 16 <= maxOcrDim && cropH * 3 + 16 <= maxOcrDim)
        {
            ocrW = cropW * 3;
            ocrH = cropH * 3;
            scaleBackX = 1.0 / 3.0;
            scaleBackY = 1.0 / 3.0;
            padPx = 8;
        }
        else if (cropW >= 8 && cropH >= 8 && cropW * 2 <= maxOcrDim && cropH * 2 <= maxOcrDim)
        {
            ocrW = cropW * 2;
            ocrH = cropH * 2;
            scaleBackX = 0.5;
            scaleBackY = 0.5;
            if (crop is not null && ocrW + 16 <= maxOcrDim && ocrH + 16 <= maxOcrDim)
                padPx = 8;
        }

        int bitmapW = ocrW + padPx * 2;
        int bitmapH = ocrH + padPx * 2;
        int byteCount = checked(bitmapW * bitmapH * 4);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] packed = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            ReadOnlySpan<byte> src = frame.Pixels;
            int dstRowBytes = bitmapW * 4;
            if (ocrW == cropW && ocrH == cropH && padPx == 0)
            {
                for (int y = 0; y < cropH; y++)
                    src.Slice((cropY + y) * frame.Stride + cropX * 4, dstRowBytes).CopyTo(packed.AsSpan(y * dstRowBytes, dstRowBytes));
            }
            else
            {
                for (int by = 0; by < bitmapH; by++)
                {
                    int y = Math.Clamp(by - padPx, 0, ocrH - 1);
                    double gy = y * scaleBackY;
                    int iy = (int)gy;
                    int sy0 = cropY + Math.Min(cropH - 1, iy);
                    int sy1 = Math.Min(cropY + cropH - 1, sy0 + 1);
                    int wy1 = (int)Math.Round((gy - iy) * 256.0);
                    int wy0 = 256 - wy1;
                    int srcRow0 = sy0 * frame.Stride;
                    int srcRow1 = sy1 * frame.Stride;
                    int dstRow = by * dstRowBytes;
                    for (int bx = 0; bx < bitmapW; bx++)
                    {
                        int x = Math.Clamp(bx - padPx, 0, ocrW - 1);
                        double gx = x * scaleBackX;
                        int ix = (int)gx;
                        int sx0 = cropX + Math.Min(cropW - 1, ix);
                        int sx1 = Math.Min(cropX + cropW - 1, sx0 + 1);
                        int wx1 = (int)Math.Round((gx - ix) * 256.0);
                        int wx0 = 256 - wx1;
                        int w00 = wx0 * wy0;
                        int w01 = wx1 * wy0;
                        int w10 = wx0 * wy1;
                        int w11 = wx1 * wy1;
                        int p00 = srcRow0 + sx0 * 4;
                        int p01 = srcRow0 + sx1 * 4;
                        int p10 = srcRow1 + sx0 * 4;
                        int p11 = srcRow1 + sx1 * 4;
                        int dOff = dstRow + bx * 4;
                        packed[dOff] = (byte)((src[p00] * w00 + src[p01] * w01 + src[p10] * w10 + src[p11] * w11 + 32768) >> 16);
                        packed[dOff + 1] = (byte)((src[p00 + 1] * w00 + src[p01 + 1] * w01 + src[p10 + 1] * w10 + src[p11 + 1] * w11 + 32768) >> 16);
                        packed[dOff + 2] = (byte)((src[p00 + 2] * w00 + src[p01 + 2] * w01 + src[p10 + 2] * w10 + src[p11 + 2] * w11 + 32768) >> 16);
                        packed[dOff + 3] = 255;
                    }
                }
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(packed);
            throw;
        }

        int guestW = frame.Width;
        int guestH = frame.Height;
        long sequence = frame.Sequence;
        GC.KeepAlive(frame);

        return Task.Run(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return RecognizePacked(packed, byteCount, guestW, guestH, cropX, cropY, cropW, cropH, bitmapW, bitmapH, padPx, scaleBackX, scaleBackY, sequence, languageTag, includeWords, cancellationToken);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(packed);
            }
        }, CancellationToken.None);
    }

    private static unsafe ConsoleOcrResult RecognizePacked(
        byte[] bgra,
        int bgraLength,
        int guestW, int guestH,
        int cropX, int cropY, int cropW, int cropH,
        int ocrW, int ocrH,
        int padPx,
        double scaleBackX, double scaleBackY,
        long sequence,
        string? languageTag,
        bool includeWords,
        CancellationToken cancellationToken)
    {
        try
        {
            EnsureWinRtInitialized();

            nint ocrStatics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
            try
            {
                uint maxDim = GetMaxImageDimension(ocrStatics);
                if (ocrW > maxDim || ocrH > maxDim)
                    throw new ArgumentException(L.Format("Ocr_MaxDimExceeded", maxDim));

                string[] availableLanguages = GetAvailableLanguages(ocrStatics);
                nint engine = CreateEngine(ocrStatics, languageTag, availableLanguages);
                if (engine == 0)
                {
                    string installed = availableLanguages.Length == 0 ? L.Get("Ocr_NoInstalledPacks") : string.Join(", ", availableLanguages);
                    throw new InvalidOperationException(L.Format("Ocr_InitFailed", installed));
                }

                try
                {
                    string usedLanguage = GetEngineLanguageTag(engine);
                    nint bitmap = CreateSoftwareBitmap(bgra, bgraLength, ocrW, ocrH);
                    bool completed = false;
                    try
                    {
                        nint asyncOp = StartRecognizeAsync(engine, bitmap);
                        try
                        {
                            WaitAsyncOperation(asyncOp, cancellationToken);
                            completed = true;
                            nint ocrResult = GetAsyncResult(asyncOp);
                            try
                            {
                                return ReadOcrResult(ocrResult, usedLanguage, availableLanguages, guestW, guestH, cropX, cropY, cropW, cropH, padPx, scaleBackX, scaleBackY, sequence, includeWords);
                            }
                            finally { Release(ocrResult); }
                        }
                        finally
                        {
                            if (completed) TryClose(asyncOp);
                            Release(asyncOp);
                        }
                    }
                    finally
                    {
                        if (completed) TryClose(bitmap);
                        Release(bitmap);
                    }
                }
                finally { Release(engine); }
            }
            finally { Release(ocrStatics); }
        }
        catch (COMException ex) when (ex.HResult is unchecked((int)0x80040154) or unchecked((int)0x80040111))
        {
            throw new NotSupportedException(L.Get("Ocr_Unavailable"), ex);
        }
        catch (DllNotFoundException ex)
        {
            throw new NotSupportedException(L.Get("Ocr_Unavailable"), ex);
        }
    }

    private static unsafe ConsoleOcrResult ReadOcrResult(
        nint ocrResult,
        string usedLanguage,
        string[] availableLanguages,
        int guestW, int guestH,
        int cropX, int cropY, int cropW, int cropH,
        int padPx,
        double scaleBackX, double scaleBackY,
        long sequence,
        bool includeWords)
    {
        // IOcrResult: slot 6 get_Lines, slot 8 get_Text
        string fullText = GetHStringProperty(ocrResult, 8);
        nint linesView = GetPointerProperty(ocrResult, 6);
        var lines = new List<ConsoleOcrLine>();
        int maxValidX = Math.Max(0, guestW - 1);
        int maxValidY = Math.Max(0, guestH - 1);
        try
        {
            uint lineCount = VectorViewSize(linesView);
            for (uint i = 0; i < lineCount; i++)
            {
                nint lineObj = VectorViewGetAt(linesView, i);
                try
                {
                    // IOcrLine: slot 6 get_Words, slot 7 get_Text
                    string lineText = GetHStringProperty(lineObj, 7);
                    nint wordsView = GetPointerProperty(lineObj, 6);
                    var words = includeWords ? new List<ConsoleOcrWord>() : null;
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    try
                    {
                        uint wordCount = VectorViewSize(wordsView);
                        for (uint w = 0; w < wordCount; w++)
                        {
                            nint wordObj = VectorViewGetAt(wordsView, w);
                            try
                            {
                                // IOcrWord: slot 6 get_BoundingRect, slot 7 get_Text
                                WinRtRect rect = GetBoundingRect(wordObj);
                                double wx1 = cropX + Math.Max(0.0, rect.X - padPx) * scaleBackX;
                                double wy1 = cropY + Math.Max(0.0, rect.Y - padPx) * scaleBackY;
                                double ww = rect.Width * scaleBackX;
                                double wh = rect.Height * scaleBackY;
                                double wx2 = wx1 + ww;
                                double wy2 = wy1 + wh;
                                if (wx1 < minX) minX = wx1;
                                if (wy1 < minY) minY = wy1;
                                if (wx2 > maxX) maxX = wx2;
                                if (wy2 > maxY) maxY = wy2;

                                if (words is not null)
                                {
                                    string wordText = GetHStringProperty(wordObj, 7);
                                    int px = Math.Clamp((int)Math.Round(wx1), 0, maxValidX);
                                    int py = Math.Clamp((int)Math.Round(wy1), 0, maxValidY);
                                    int pw = Math.Clamp((int)Math.Round(ww), 1, Math.Max(1, guestW - px));
                                    int ph = Math.Clamp((int)Math.Round(wh), 1, Math.Max(1, guestH - py));
                                    words.Add(new ConsoleOcrWord(
                                        wordText, px, py, pw, ph,
                                        NormX(px, guestW), NormY(py, guestH), NormW(pw, guestW), NormH(ph, guestH),
                                        NormX(px + pw / 2.0, guestW), NormY(py + ph / 2.0, guestH)));
                                }
                            }
                            finally { Release(wordObj); }
                        }
                    }
                    finally { Release(wordsView); }

                    int lx = minX < double.MaxValue ? Math.Clamp((int)Math.Round(minX), 0, maxValidX) : Math.Clamp(cropX, 0, maxValidX);
                    int ly = minY < double.MaxValue ? Math.Clamp((int)Math.Round(minY), 0, maxValidY) : Math.Clamp(cropY, 0, maxValidY);
                    int lw = maxX > double.MinValue ? Math.Clamp((int)Math.Round(maxX - minX), 1, Math.Max(1, guestW - lx)) : 1;
                    int lh = maxY > double.MinValue ? Math.Clamp((int)Math.Round(maxY - minY), 1, Math.Max(1, guestH - ly)) : 1;
                    lines.Add(new ConsoleOcrLine(
                        lineText, lx, ly, lw, lh,
                        NormX(lx, guestW), NormY(ly, guestH), NormW(lw, guestW), NormH(lh, guestH),
                        NormX(lx + lw / 2.0, guestW), NormY(ly + lh / 2.0, guestH),
                        words));
                }
                finally { Release(lineObj); }
            }
        }
        finally { Release(linesView); }

        return new ConsoleOcrResult(usedLanguage, availableLanguages, guestW, guestH, cropX, cropY, cropW, cropH, sequence, fullText, lines);
    }

    private static int NormX(double x, int width) => width <= 1 ? 0 : Math.Clamp((int)Math.Round(x / (width - 1) * 1000.0), 0, 1000);
    private static int NormY(double y, int height) => height <= 1 ? 0 : Math.Clamp((int)Math.Round(y / (height - 1) * 1000.0), 0, 1000);
    private static int NormW(double w, int width) => width <= 0 ? 0 : Math.Clamp((int)Math.Round(w / width * 1000.0), 0, 1000);
    private static int NormH(double h, int height) => height <= 0 ? 0 : Math.Clamp((int)Math.Round(h / height * 1000.0), 0, 1000);

    private static void EnsureWinRtInitialized()
    {
        if (threadWinRtInitialized) return;
        int hr = RoInitialize(1); // RO_INIT_MULTITHREADED
        // S_OK (0), S_FALSE (1), or RPC_E_CHANGED_MODE (0x80010106) are all valid.
        if (hr < 0 && hr != unchecked((int)0x80010106))
            Marshal.ThrowExceptionForHR(hr);
        threadWinRtInitialized = true;
    }

    private static unsafe nint GetActivationFactory(string className, Guid iid)
    {
        nint hClass = CreateHString(className);
        try
        {
            CheckHr(RoGetActivationFactory(hClass, in iid, out nint factory));
            return factory;
        }
        finally { DeleteHString(hClass); }
    }

    private static unsafe uint GetMaxImageDimension(nint ocrStatics)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint*, int>)GetSlot(ocrStatics, 6);
        uint value = 0;
        CheckHr(fn(ocrStatics, &value));
        return value;
    }

    private static unsafe string[] GetAvailableLanguages(nint ocrStatics)
    {
        nint list = GetPointerProperty(ocrStatics, 7);
        if (list == 0) return [];
        try
        {
            uint count = VectorViewSize(list);
            var tags = new string[count];
            for (uint i = 0; i < count; i++)
            {
                nint lang = VectorViewGetAt(list, i);
                try { tags[i] = GetHStringProperty(lang, 6); }
                finally { Release(lang); }
            }
            return tags;
        }
        finally { Release(list); }
    }

    private static unsafe nint CreateEngine(nint ocrStatics, string? languageTag, string[] availableLanguages)
    {
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            nint lang = CreateLanguage(languageTag.Trim());
            try
            {
                var tryCreate = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)GetSlot(ocrStatics, 9);
                nint engine = 0;
                CheckHr(tryCreate(ocrStatics, lang, &engine));
                if (engine == 0)
                {
                    string installed = availableLanguages.Length == 0 ? L.Get("Ocr_NoneWord") : string.Join(", ", availableLanguages);
                    throw new ArgumentException(L.Format("Ocr_LangNotInstalled", languageTag, installed));
                }
                return engine;
            }
            finally { Release(lang); }
        }

        // Prefer user profile languages, then fall back to the first available OCR recognizer language.
        var tryFromProfile = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetSlot(ocrStatics, 10);
        nint profileEngine = 0;
        CheckHr(tryFromProfile(ocrStatics, &profileEngine));
        if (profileEngine != 0) return profileEngine;

        if (availableLanguages.Length > 0)
            return CreateEngine(ocrStatics, availableLanguages[0], availableLanguages);
        return 0;
    }

    private static unsafe nint CreateLanguage(string tag)
    {
        nint factory = 0;
        nint hTag = 0;
        try
        {
            factory = GetActivationFactory("Windows.Globalization.Language", IidLanguageFactory);
            hTag = CreateHString(tag);
            var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)GetSlot(factory, 6);
            nint lang = 0;
            CheckHr(fn(factory, hTag, &lang));
            return lang;
        }
        finally
        {
            DeleteHString(hTag);
            Release(factory);
        }
    }

    private static string GetEngineLanguageTag(nint engine)
    {
        nint lang = GetPointerProperty(engine, 7);
        if (lang == 0) return string.Empty;
        try { return GetHStringProperty(lang, 6); }
        finally { Release(lang); }
    }

    private static unsafe nint CreateSoftwareBitmap(byte[] bgra, int bgraLength, int width, int height)
    {
        nint cryptoStatics = 0;
        nint bitmapStatics = 0;
        nint buffer = 0;
        try
        {
            cryptoStatics = GetActivationFactory("Windows.Security.Cryptography.CryptographicBuffer", IidCryptographicBufferStatics);
            bitmapStatics = GetActivationFactory("Windows.Graphics.Imaging.SoftwareBitmap", IidSoftwareBitmapStatics);
            var createBuf = (delegate* unmanaged[Stdcall]<nint, uint, byte*, nint*, int>)GetSlot(cryptoStatics, 9);
            fixed (byte* ptr = bgra)
                CheckHr(createBuf(cryptoStatics, (uint)bgraLength, ptr, &buffer));

            var createBmp = (delegate* unmanaged[Stdcall]<nint, nint, int, int, int, int, nint*, int>)GetSlot(bitmapStatics, 10);
            nint bitmap = 0;
            CheckHr(createBmp(bitmapStatics, buffer, BitmapPixelFormatBgra8, width, height, BitmapAlphaModeIgnore, &bitmap));
            return bitmap;
        }
        finally
        {
            Release(buffer);
            Release(bitmapStatics);
            Release(cryptoStatics);
        }
    }

    private static unsafe nint StartRecognizeAsync(nint engine, nint bitmap)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)GetSlot(engine, 6);
        nint op = 0;
        CheckHr(fn(engine, bitmap, &op));
        return op;
    }

    private static unsafe void WaitAsyncOperation(nint asyncOp, CancellationToken cancellationToken)
    {
        nint asyncInfo = QueryInterface(asyncOp, IidAsyncInfo);
        try
        {
            var getStatus = (delegate* unmanaged[Stdcall]<nint, int*, int>)GetSlot(asyncInfo, 7);
            var getError = (delegate* unmanaged[Stdcall]<nint, int*, int>)GetSlot(asyncInfo, 8);
            var cancel = (delegate* unmanaged[Stdcall]<nint, int>)GetSlot(asyncInfo, 9);

            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancel(asyncInfo);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int status = 0;
                CheckHr(getStatus(asyncInfo, &status));
                if (status == 1) return; // Completed
                if (status == 2) throw new OperationCanceledException();
                if (status == 3) // Error
                {
                    int errHr = 0;
                    getError(asyncInfo, &errHr);
                    Marshal.ThrowExceptionForHR(errHr != 0 ? errHr : unchecked((int)0x80004005));
                }
                Thread.Sleep(5);
            }
        }
        finally { Release(asyncInfo); }
    }

    private static unsafe nint GetAsyncResult(nint asyncOp)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetSlot(asyncOp, 8);
        nint result = 0;
        CheckHr(fn(asyncOp, &result));
        return result;
    }

    private static unsafe nint GetPointerProperty(nint obj, int slot)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetSlot(obj, slot);
        nint value = 0;
        CheckHr(fn(obj, &value));
        return value;
    }

    private static unsafe string GetHStringProperty(nint obj, int slot)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetSlot(obj, slot);
        nint hstr = 0;
        CheckHr(fn(obj, &hstr));
        if (hstr == 0) return string.Empty;
        try
        {
            uint len = 0;
            char* buf = WindowsGetStringRawBuffer(hstr, &len);
            return buf is null || len == 0 ? string.Empty : new string(buf, 0, (int)len);
        }
        finally { DeleteHString(hstr); }
    }

    private static unsafe WinRtRect GetBoundingRect(nint wordObj)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, WinRtRect*, int>)GetSlot(wordObj, 6);
        WinRtRect rect = default;
        CheckHr(fn(wordObj, &rect));
        return rect;
    }

    private static unsafe uint VectorViewSize(nint view)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint*, int>)GetSlot(view, 7);
        uint size = 0;
        CheckHr(fn(view, &size));
        return size;
    }

    private static unsafe nint VectorViewGetAt(nint view, uint index)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)GetSlot(view, 6);
        nint item = 0;
        CheckHr(fn(view, index, &item));
        return item;
    }

    private static unsafe nint QueryInterface(nint obj, Guid iid)
    {
        var qi = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetSlot(obj, 0);
        nint target = 0;
        CheckHr(qi(obj, &iid, &target));
        return target;
    }

    private static unsafe void TryClose(nint obj)
    {
        if (obj == 0) return;
        var qi = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetSlot(obj, 0);
        Guid iid = IidClosable;
        nint closable = 0;
        if (qi(obj, &iid, &closable) == 0 && closable != 0)
        {
            try { ((delegate* unmanaged[Stdcall]<nint, int>)GetSlot(closable, 6))(closable); }
            finally { Release(closable); }
        }
    }

    private static unsafe void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)GetSlot(obj, 2))(obj);
    }

    private static unsafe nint GetSlot(nint obj, int slot) => ((nint*)*(nint*)obj)[slot];

    private static unsafe nint CreateHString(string value)
    {
        fixed (char* ptr = value)
        {
            CheckHr(WindowsCreateString(ptr, (uint)value.Length, out nint hstr));
            return hstr;
        }
    }

    private static void DeleteHString(nint hstr)
    {
        if (hstr != 0) WindowsDeleteString(hstr);
    }

    private static void CheckHr(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("api-ms-win-core-winrt-l1-1-0.dll")]
    private static partial int RoInitialize(int initType);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("api-ms-win-core-winrt-l1-1-0.dll")]
    private static partial int RoGetActivationFactory(nint activatableClassId, in Guid iid, out nint factory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    private static unsafe partial int WindowsCreateString(char* sourceString, uint length, out nint hstring);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    private static partial int WindowsDeleteString(nint hstring);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    private static unsafe partial char* WindowsGetStringRawBuffer(nint hstring, uint* length);
}
