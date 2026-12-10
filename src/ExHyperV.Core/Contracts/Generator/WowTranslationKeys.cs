using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

internal static class WowTranslationKeys
{
    private const string Quoted = """(?:"(?:\\[\s\S]|[^"\\\r\n])*"|'(?:\\[\s\S]|[^'\\\r\n])*'|`(?:\\[\s\S]|[^`\\])*`)""";
    private static readonly Regex Cjk = new(@"[\u3400-\u9fff]");
    private static readonly Regex Comments = new(Quoted + @"|(?<comment>//[^\r\n]*|/\*[\s\S]*?\*/)");
    private static readonly Regex HtmlComments = new(@"<!--[\s\S]*?-->");
    private static readonly Regex Call = new(@"(?<![.\w$])(?:t|tf|tk)\(\s*");
    private static readonly Regex Attribute = new("""\bdata-i18n(?:-[\w-]+)?\s*=\s*(?:"([^"]*)"|'([^']*)')""");
    private static readonly Regex ArgumentToken = new(Quoted + @"|\?\?|\?\.|\|\||\S");
    private static readonly Regex Escape = new(@"\\(?:u\{([\da-fA-F]+)\}|u([\da-fA-F]{4})|x([\da-fA-F]{2})|(\r\n|[\s\S]))");

    internal static bool HasCjk(string text) => Cjk.IsMatch(text);

    internal static HashSet<string> Scan(string wowRoot)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in EnumerateSources(wowRoot))
        {
            string source = File.ReadAllText(file);
            source = Path.GetExtension(file) is ".astro" or ".html"
                ? HtmlComments.Replace(source, "")
                : Comments.Replace(source, match => match.Groups["comment"].Success ? " " : match.Value);
            foreach (Match call in Call.Matches(source))
                AddArgumentKeys(source, call.Index + call.Length, keys);
            foreach (Match match in Attribute.Matches(source))
            {
                string text = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                if (!text.Contains("${", StringComparison.Ordinal))
                    AddKey(WebUtility.HtmlDecode(text).ReplaceLineEndings("\n"), keys);
            }
        }
        return keys;
    }

    private static IEnumerable<string> EnumerateSources(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory))
            if (Path.GetExtension(file) is ".js" or ".ts" or ".astro" or ".html"
                && Path.GetFileName(file) is not ("i18n-en.js" or "i18n-core.g.js" or "fluent-glyph-fallback.js"))
                yield return file;
        foreach (string child in Directory.EnumerateDirectories(directory))
            if (Path.GetFileName(child) is not ("node_modules" or ".cache")
                && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                foreach (string file in EnumerateSources(child))
                    yield return file;
    }

    private static void AddArgumentKeys(string source, int start, HashSet<string> keys)
    {
        int depth = 0;
        bool expectBranch = true;
        string? pending = null;
        for (var match = ArgumentToken.Match(source, start); match.Success; match = match.NextMatch())
        {
            string token = match.Value;
            if (depth == 0)
            {
                if (pending is not null && token is ":" or "||" or "??" or ")" or ",")
                    AddKey(pending, keys);
                if (token is ")" or "," or "]" or "}")
                    return;
                pending = expectBranch && token.Length > 1 && token[0] is '"' or '\'' or '`'
                    && !(token[0] == '`' && token.Contains("${", StringComparison.Ordinal))
                    ? Escape.Replace(token[1..^1], DecodeEscape)
                    : null;
                expectBranch = token is "?" or ":" or "||" or "??";
            }
            if (token is "(" or "[" or "{")
                depth++;
            else if (token is ")" or "]" or "}")
                depth--;
        }
    }

    private static string DecodeEscape(Match match)
    {
        for (int i = 1; i <= 3; i++)
        {
            if (!match.Groups[i].Success)
                continue;
            int code = int.Parse(match.Groups[i].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return i == 1 ? char.ConvertFromUtf32(code) : ((char)code).ToString();
        }
        return match.Groups[4].Value switch
        {
            "n" => "\n", "r" => "\r", "t" => "\t", "b" => "\b", "f" => "\f", "v" => "\v", "0" => "\0",
            "\r\n" or "\r" or "\n" => "",
            var text => text
        };
    }

    private static void AddKey(string text, HashSet<string> keys)
    {
        if (HasCjk(text))
            keys.Add(text);
    }
}
