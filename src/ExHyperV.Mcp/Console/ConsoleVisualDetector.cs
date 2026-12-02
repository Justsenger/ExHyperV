using System.Text;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

internal static class ConsoleVisualDetector
{
    public static List<ConsoleScreenMark> BuildMarksFromOcr(
        ConsoleOcrResult ocr,
        ConsoleFrame? frameForIcons = null,
        ConsoleCropRect? crop = null,
        bool includeIcons = false,
        int maxIcons = 18)
    {
        var marks = new List<ConsoleScreenMark>();
        int nextId = 1;
        int guestW = ocr.GuestWidth;
        int guestH = ocr.GuestHeight;

        foreach (var line in ocr.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text) || line.Width <= 0 || line.Height <= 0) continue;

            if (line.Words is { Count: > 1 } words)
            {
                // Split wide horizontal gaps (e.g. "OK      Cancel" on the same row) into distinct clickable marks.
                double gapThreshold = Math.Max(line.Height * 1.45, 24.0);
                var cluster = new List<ConsoleOcrWord> { words[0] };
                for (int i = 1; i < words.Count; i++)
                {
                    var prev = words[i - 1];
                    var curr = words[i];
                    int gap = curr.X - (prev.X + prev.Width);
                    if (gap > gapThreshold)
                    {
                        AddWordClusterMark(marks, ref nextId, cluster, guestW, guestH);
                        cluster.Clear();
                    }
                    cluster.Add(curr);
                }
                if (cluster.Count > 0)
                    AddWordClusterMark(marks, ref nextId, cluster, guestW, guestH);
            }
            else
            {
                marks.Add(CreateMark(nextId++, "text", line.Text, line.X, line.Y, line.Width, line.Height, guestW, guestH));
            }
        }

        if (includeIcons && frameForIcons is not null && maxIcons > 0)
        {
            var iconBoxes = DetectIconCandidates(frameForIcons, crop, marks, maxIcons);
            foreach (var (box, isWideButton) in iconBoxes)
            {
                string kind = isWideButton ? "button" : "icon";
                string label = isWideButton ? "[button]" : "[icon]";
                marks.Add(CreateMark(nextId++, kind, label, box.X, box.Y, box.Width, box.Height, guestW, guestH));
            }
        }

        return marks;
    }

    public static List<ConsoleOcrLine> SplitOcrLineSegments(ConsoleOcrResult ocr)
    {
        var segments = new List<ConsoleOcrLine>(ocr.Lines.Count);
        foreach (var line in ocr.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text) || line.Width <= 0 || line.Height <= 0) continue;
            if (line.Words is not { Count: > 1 } words)
            {
                segments.Add(line);
                continue;
            }

            double gapThreshold = Math.Max(line.Height * 1.45, 24.0);
            var cluster = new List<ConsoleOcrWord> { words[0] };
            for (int i = 1; i < words.Count; i++)
            {
                int gap = words[i].X - (words[i - 1].X + words[i - 1].Width);
                if (gap > gapThreshold)
                {
                    segments.Add(BuildLineFromCluster(cluster, ocr.GuestWidth, ocr.GuestHeight));
                    cluster.Clear();
                }
                cluster.Add(words[i]);
            }
            if (cluster.Count > 0)
                segments.Add(BuildLineFromCluster(cluster, ocr.GuestWidth, ocr.GuestHeight));
        }
        return segments;
    }

    private static ConsoleOcrLine BuildLineFromCluster(List<ConsoleOcrWord> cluster, int guestW, int guestH)
    {
        int x1 = cluster.Min(w => w.X);
        int y1 = cluster.Min(w => w.Y);
        int x2 = cluster.Max(w => w.X + w.Width);
        int y2 = cluster.Max(w => w.Y + w.Height);
        int w = Math.Max(1, x2 - x1);
        int h = Math.Max(1, y2 - y1);
        string text = JoinOcrWords(cluster, h);
        return new ConsoleOcrLine(
            text, x1, y1, w, h,
            NormPos(x1, guestW), NormPos(y1, guestH), NormSpan(w, guestW), NormSpan(h, guestH),
            NormPos(x1 + w / 2.0, guestW), NormPos(y1 + h / 2.0, guestH),
            cluster.ToArray());
    }

    private static void AddWordClusterMark(List<ConsoleScreenMark> marks, ref int nextId, List<ConsoleOcrWord> cluster, int guestW, int guestH)
    {
        int x1 = cluster.Min(w => w.X);
        int y1 = cluster.Min(w => w.Y);
        int x2 = cluster.Max(w => w.X + w.Width);
        int y2 = cluster.Max(w => w.Y + w.Height);
        int h = Math.Max(1, y2 - y1);
        string text = JoinOcrWords(cluster, h);
        if (string.IsNullOrWhiteSpace(text)) return;
        marks.Add(CreateMark(nextId++, "text", text, x1, y1, Math.Max(1, x2 - x1), h, guestW, guestH));
    }

    internal static string JoinOcrWords(IReadOnlyList<ConsoleOcrWord> words, int lineHeight = 0)
    {
        if (words.Count == 0) return string.Empty;
        if (words.Count == 1) return words[0].Text.Trim();

        var sb = new StringBuilder();
        double tightCjkGap = Math.Max(6.0, lineHeight * 0.55);
        ConsoleOcrWord? prev = null;
        foreach (var word in words)
        {
            string part = word.Text.Trim();
            if (part.Length == 0) continue;
            if (sb.Length > 0 && prev is not null)
            {
                char left = sb[^1];
                char right = part[0];
                int gap = word.X - (prev.X + prev.Width);
                bool bothCjk = IsCjkOrFullwidth(left) && IsCjkOrFullwidth(right);
                bool tightPunct = IsTightPunctuation(left) || IsTightPunctuation(right);
                if (!((bothCjk || tightPunct) && gap <= tightCjkGap))
                    sb.Append(' ');
            }
            sb.Append(part);
            prev = word;
        }
        return sb.ToString();
    }

    private static bool IsCjkOrFullwidth(char ch) =>
        ch is (>= '\u3040' and <= '\u30FF')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF')
            or (>= '\uF900' and <= '\uFAFF')
            or (>= '\u3001' and <= '\u303F')
            or (>= '\uFF01' and <= '\uFF60');

    private static bool IsTightPunctuation(char ch) =>
        ch is '(' or ')' or '[' or ']' or ':' or '/' or '\\' or '-' or '.';

    private static ConsoleScreenMark CreateMark(int id, string kind, string text, int x, int y, int w, int h, int guestW, int guestH)
    {
        int clampedX = Math.Clamp(x, 0, Math.Max(0, guestW - 1));
        int clampedY = Math.Clamp(y, 0, Math.Max(0, guestH - 1));
        int clampedW = Math.Clamp(w, 1, Math.Max(1, guestW - clampedX));
        int clampedH = Math.Clamp(h, 1, Math.Max(1, guestH - clampedY));
        int guestCx = Math.Clamp((int)Math.Round(clampedX + clampedW / 2.0), 0, Math.Max(0, guestW - 1));
        int guestCy = Math.Clamp((int)Math.Round(clampedY + clampedH / 2.0), 0, Math.Max(0, guestH - 1));
        return new ConsoleScreenMark(
            id, text, clampedX, clampedY, clampedW, clampedH,
            NormPos(clampedX + clampedW / 2.0, guestW), NormPos(clampedY + clampedH / 2.0, guestH),
            kind, guestCx, guestCy);
    }

    // Pure C# lightweight cell-gradient connected-component detector for non-text icons, close buttons, toggles, checkboxes, and unlabeled/missed dialog buttons.
    private static List<(ConsoleCropRect Rect, bool IsWideButton)> DetectIconCandidates(
        ConsoleFrame frame,
        ConsoleCropRect? crop,
        IReadOnlyList<ConsoleScreenMark> existingTextMarks,
        int maxIcons)
    {
        int rx = crop?.X ?? 0;
        int ry = crop?.Y ?? 0;
        int rw = crop?.Width ?? frame.Width;
        int rh = crop?.Height ?? frame.Height;
        if (rw < 32 || rh < 32) return [];

        const int cell = 6;
        int cols = rw / cell;
        int rows = rh / cell;
        if (cols < 4 || rows < 4) return [];

        ReadOnlySpan<byte> pixels = frame.Pixels;
        int stride = frame.Stride;
        bool[] active = new bool[cols * rows];

        for (int cy = 0; cy < rows; cy++)
        {
            int py = ry + cy * cell + cell / 2;
            int rowOff = py * stride;
            int rowBelowOff = Math.Min(frame.Height - 1, py + 2) * stride;
            for (int cx = 0; cx < cols; cx++)
            {
                int px = rx + cx * cell + cell / 2;
                int off = rowOff + px * 4;
                int rightOff = rowOff + Math.Min(frame.Width - 1, px + 2) * 4;
                int downOff = rowBelowOff + px * 4;

                int grad = Math.Abs(pixels[off] - pixels[rightOff])
                    + Math.Abs(pixels[off + 1] - pixels[rightOff + 1])
                    + Math.Abs(pixels[off + 2] - pixels[rightOff + 2])
                    + Math.Abs(pixels[off] - pixels[downOff])
                    + Math.Abs(pixels[off + 1] - pixels[downOff + 1])
                    + Math.Abs(pixels[off + 2] - pixels[downOff + 2]);
                if (grad >= 105) active[cy * cols + cx] = true;
            }
        }
        GC.KeepAlive(frame);

        bool[] visited = new bool[cols * rows];
        var queue = new Queue<int>(64);
        var found = new List<(ConsoleCropRect Rect, bool IsWideButton, double Score)>();

        for (int idx = 0; idx < active.Length; idx++)
        {
            if (!active[idx] || visited[idx]) continue;
            visited[idx] = true;
            queue.Clear();
            queue.Enqueue(idx);

            int minC = idx % cols, maxC = minC;
            int minR = idx / cols, maxR = minR;
            int count = 0;

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                count++;
                int c = cur % cols;
                int r = cur / cols;
                if (c < minC) minC = c;
                if (c > maxC) maxC = c;
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;

                for (int dr = -1; dr <= 1; dr++)
                {
                    int nr = r + dr;
                    if ((uint)nr >= (uint)rows) continue;
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        int nc = c + dc;
                        if ((uint)nc >= (uint)cols) continue;
                        int nIdx = nr * cols + nc;
                        if (active[nIdx] && !visited[nIdx])
                        {
                            visited[nIdx] = true;
                            queue.Enqueue(nIdx);
                        }
                    }
                }
            }

            if (count < 3) continue;
            int cellW = maxC - minC + 1;
            int cellH = maxR - minR + 1;
            int bx = rx + minC * cell;
            int by = ry + minR * cell;
            int bw = cellW * cell;
            int bh = cellH * cell;

            double aspect = (double)bw / bh;
            bool isCompactIcon = bw is >= 16 and <= 84 && bh is >= 16 and <= 84 && aspect is >= 0.45 and <= 2.6;
            bool isWideButton = !isCompactIcon && bw is > 84 and <= 260 && bh is >= 22 and <= 56 && aspect is > 2.0 and <= 6.8;
            if (!isCompactIcon && !isWideButton) continue;

            // Isolation check: real UI icons and dialog buttons sit on a calm, color-uniform surrounding background,
            // whereas textured wallpaper photos (rocks, foliage, buildings) have noisy edges and high color variance in the outer halo.
            int haloCells = 0;
            int haloActive = 0;
            double sumR = 0, sumG = 0, sumB = 0;
            double sumR2 = 0, sumG2 = 0, sumB2 = 0;
            int hMinR = Math.Max(0, minR - 2), hMaxR = Math.Min(rows - 1, maxR + 2);
            int hMinC = Math.Max(0, minC - 2), hMaxC = Math.Min(cols - 1, maxC + 2);
            for (int r = hMinR; r <= hMaxR; r++)
            for (int c = hMinC; c <= hMaxC; c++)
            {
                if (r >= minR - 1 && r <= maxR + 1 && c >= minC - 1 && c <= maxC + 1) continue;
                haloCells++;
                if (active[r * cols + c]) haloActive++;
                int hpy = ry + r * cell + cell / 2;
                int hpx = rx + c * cell + cell / 2;
                int hOff = hpy * stride + hpx * 4;
                double pb = pixels[hOff], pg = pixels[hOff + 1], pr = pixels[hOff + 2];
                sumB += pb; sumG += pg; sumR += pr;
                sumB2 += pb * pb; sumG2 += pg * pg; sumR2 += pr * pr;
            }
            double haloDensity = haloCells > 0 ? (double)haloActive / haloCells : 0.0;
            double maxHaloDensity = isWideButton ? 0.08 : 0.10;
            if (haloDensity > maxHaloDensity) continue;
            if (haloCells >= 6)
            {
                double meanB = sumB / haloCells, meanG = sumG / haloCells, meanR = sumR / haloCells;
                double varB = sumB2 / haloCells - meanB * meanB;
                double varG = sumG2 / haloCells - meanG * meanG;
                double varR = sumR2 / haloCells - meanR * meanR;
                double avgVar = (varB + varG + varR) / 3.0;
                double maxAvgVar = isWideButton ? 160.0 : 110.0;
                if (avgVar > maxAvgVar) continue;
            }

            double fillRatio = (double)count / (cellW * cellH);
            double minFill = isWideButton ? 0.14 : 0.22;
            if (fillRatio < minFill) continue;

            var rect = new ConsoleCropRect(bx, by, bw, bh);
            if (!OverlapsAny(rect, existingTextMarks))
            {
                double score = fillRatio * (1.0 - haloDensity * 3.0) * Math.Min(count, 24);
                found.Add((rect, isWideButton, score));
            }
        }
        GC.KeepAlive(frame);

        return found
            .OrderByDescending(item => item.Score)
            .Take(maxIcons)
            .Select(item => (item.Rect, item.IsWideButton))
            .OrderBy(r => r.Rect.Y / 24)
            .ThenBy(r => r.Rect.X)
            .ToList();
    }

    private static bool OverlapsAny(ConsoleCropRect candidate, IReadOnlyList<ConsoleScreenMark> marks)
    {
        int x1 = candidate.X, y1 = candidate.Y, x2 = x1 + candidate.Width, y2 = y1 + candidate.Height;
        int candArea = candidate.Width * candidate.Height;
        foreach (var m in marks)
        {
            int ix1 = Math.Max(x1, m.X - 4);
            int iy1 = Math.Max(y1, m.Y - 4);
            int ix2 = Math.Min(x2, m.X + m.Width + 4);
            int iy2 = Math.Min(y2, m.Y + m.Height + 4);
            if (ix2 <= ix1 || iy2 <= iy1) continue;
            int inter = (ix2 - ix1) * (iy2 - iy1);
            if (inter * 4 >= candArea) return true;
        }
        return false;
    }

    private static int NormPos(double value, int total) => total <= 1 ? 0 : Math.Clamp((int)Math.Round(value / (total - 1) * 1000.0), 0, 1000);
    private static int NormSpan(double span, int total) => total <= 0 ? 0 : Math.Clamp((int)Math.Round(span / total * 1000.0), 0, 1000);

    public static void MergeScrollLines(List<string> accumulated, IReadOnlyList<string> nextPage)
    {
        if (nextPage.Count == 0) return;
        if (accumulated.Count == 0)
        {
            accumulated.AddRange(nextPage);
            return;
        }

        // Suffix-prefix overlap alignment: finds the longest overlapping boundary between previous accumulated tail and nextPage head
        // without dropping legitimate duplicate lines elsewhere in code, logs, or settings (e.g. multiple "}" or "On"/"Off").
        int maxOverlap = Math.Min(accumulated.Count, nextPage.Count);
        int overlap = 0;
        for (int k = maxOverlap; k >= 1; k--)
        {
            bool match = true;
            for (int i = 0; i < k; i++)
            {
                if (!string.Equals(accumulated[accumulated.Count - k + i], nextPage[i], StringComparison.OrdinalIgnoreCase))
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                overlap = k;
                break;
            }
        }

        for (int i = overlap; i < nextPage.Count; i++)
            accumulated.Add(nextPage[i]);
    }

    public static List<string> FilterStationaryScrollLines(
        IReadOnlyList<ConsoleOcrLine> currentLines,
        IReadOnlyList<ConsoleOcrLine>? previousLines)
    {
        var result = new List<string>(currentLines.Count);
        foreach (var curr in currentLines)
        {
            string trimmed = curr.Text.Trim();
            if (trimmed.Length == 0) continue;

            if (previousLines is { Count: > 0 })
            {
                string normCurr = StripWhitespace(trimmed);
                bool stationary = false;
                if (normCurr.Length > 0)
                {
                    foreach (var prev in previousLines)
                    {
                        if (Math.Abs(curr.CenterY - prev.CenterY) <= 10
                            && Math.Abs(curr.CenterX - prev.CenterX) <= 10
                            && string.Equals(normCurr, StripWhitespace(prev.Text), StringComparison.OrdinalIgnoreCase))
                        {
                            stationary = true;
                            break;
                        }
                    }
                }
                if (stationary) continue;
            }
            result.Add(trimmed);
        }
        return result;
    }

    public static string[] ParseTargetCandidates(string? primary, IReadOnlyList<string>? anyOf = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();

        void AddTokens(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string part in raw.Split(["||"], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (seen.Add(part))
                    list.Add(part);
            }
        }

        if (anyOf is { Count: > 0 })
        {
            foreach (string item in anyOf)
                AddTokens(item);
        }
        AddTokens(primary);
        return list.ToArray();
    }

    public static bool ContainsAnyLiteralText(string haystack, IReadOnlyList<string> needles, bool ignoreSpaces)
    {
        foreach (string needle in needles)
        {
            if (ContainsLiteralText(haystack, needle, ignoreSpaces))
                return true;
        }
        return false;
    }

    public static bool MatchesAnyLiteralText(string candidate, IReadOnlyList<string> needles, bool exact, bool ignoreSpaces)
    {
        foreach (string needle in needles)
        {
            if (MatchesLiteralText(candidate, needle, exact, ignoreSpaces))
                return true;
        }
        return false;
    }

    public static bool HasChineseImeBadge(IEnumerable<string> rawTexts)
    {
        const string zhong = "\u4E2D";
        const string pinyin = "\u62FC";
        const string zhuyin = "\u6CE8";
        const string engChar = "\u82F1";

        bool hasZhong = false;
        bool hasBadge = false;
        bool hasEng = false;
        foreach (string raw in rawTexts)
        {
            string token = raw.Replace(" ", string.Empty, StringComparison.Ordinal).Trim();
            if (token.Length == 0) continue;
            if (token == zhong || (token.Contains(zhong, StringComparison.Ordinal) && !token.Contains(engChar, StringComparison.Ordinal)))
                hasZhong = true;
            if (token == pinyin || token == zhuyin || token.Contains(pinyin, StringComparison.Ordinal))
                hasBadge = true;
            if (token == engChar || token.StartsWith("ENG", StringComparison.OrdinalIgnoreCase))
                hasEng = true;
        }
        return hasZhong && hasBadge && !hasEng;
    }

    public static async Task<bool> DetectChineseImeBadgeAsync(
        ManagedConsoleSession session,
        IConsoleOcrEngine ocrEngine,
        ConsoleSessionSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (session.IsDisconnected
            || snapshot.LastFrameSequence <= 0
            || snapshot.GuestWidth < 400
            || snapshot.GuestHeight < 300)
        {
            return false;
        }

        int cropW = Math.Clamp(snapshot.GuestWidth / 4, 240, snapshot.GuestWidth);
        int cropH = Math.Clamp(snapshot.GuestHeight / 10, 64, snapshot.GuestHeight);
        var imeCrop = new ConsoleCropRect(snapshot.GuestWidth - cropW, snapshot.GuestHeight - cropH, cropW, cropH);
        var ocr = await session.RecognizeOcrAsync(ocrEngine, imeCrop, null, includeWords: true, cancellationToken);
        if (ocr is null) return false;

        return HasChineseImeBadge(SplitOcrLineSegments(ocr).Select(seg => seg.Text));
    }

    public static bool ContainsLiteralText(string haystack, string needle, bool ignoreSpaces)
    {
        if (string.IsNullOrEmpty(needle)) return true;
        if (string.IsNullOrEmpty(haystack)) return false;
        if (!ignoreSpaces)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
            return NormalizeCompatibility(haystack).Contains(NormalizeCompatibility(needle), StringComparison.OrdinalIgnoreCase);
        }
        if (StripWhitespace(haystack).Contains(StripWhitespace(needle), StringComparison.OrdinalIgnoreCase)) return true;
        return StripWhitespace(NormalizeCompatibility(haystack)).Contains(StripWhitespace(NormalizeCompatibility(needle)), StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesLiteralText(string candidate, string needle, bool exact, bool ignoreSpaces)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(needle)) return false;
        string left = ignoreSpaces ? StripWhitespace(candidate) : candidate.Trim();
        string right = ignoreSpaces ? StripWhitespace(needle) : needle.Trim();
        if (right.Length == 0) return false;
        bool direct = exact
            ? string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            : left.Contains(right, StringComparison.OrdinalIgnoreCase);
        if (direct) return true;

        string normLeft = ignoreSpaces ? StripWhitespace(NormalizeCompatibility(candidate)) : NormalizeCompatibility(candidate).Trim();
        string normRight = ignoreSpaces ? StripWhitespace(NormalizeCompatibility(needle)) : NormalizeCompatibility(needle).Trim();
        if (normRight.Length == 0) return false;
        return exact
            ? string.Equals(normLeft, normRight, StringComparison.OrdinalIgnoreCase)
            : normLeft.Contains(normRight, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeCompatibility(string value)
        => value.Normalize(NormalizationForm.FormKC);

    private static string StripWhitespace(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char ch in value)
        {
            if (!char.IsWhiteSpace(ch)) sb.Append(ch);
        }
        return sb.ToString();
    }
}
