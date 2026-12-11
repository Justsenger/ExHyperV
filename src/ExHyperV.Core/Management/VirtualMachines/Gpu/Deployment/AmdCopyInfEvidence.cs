using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ExHyperV.Services;

// Exact release identities from successful native staging. Only primary CopyINF
// references can use these observations. Include and Needs retain normal resolution.
internal sealed record AmdCopyInfEvidence(string Catalog, string CatalogHash, string[] Omitted,
    Dictionary<string, AmdCopyInfEvidence.SignedCompanion> Companions)
{
    internal sealed record SignedCompanion(string InfHash, string Catalog, string CatalogHash);

    private static readonly Lazy<Dictionary<string, AmdCopyInfEvidence>> Releases = new(() =>
    {
        using var stream = typeof(AmdCopyInfEvidence).Assembly.GetManifestResourceStream("ExHyperV.Assets.amd-copyinf.json");
        return JsonSerializer.Deserialize<Dictionary<string, AmdCopyInfEvidence>>(stream!)!;
    });

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool MatchesCatalog(string inf, string catalog, string hash)
    {
        string path = Path.Combine(Path.GetDirectoryName(inf)!, catalog);
        return File.Exists(path) && Hash(path) == hash;
    }

    internal static AmdCopyInfEvidence? Find(string inf) =>
        Releases.Value.TryGetValue(Hash(inf), out var release) && MatchesCatalog(inf, release.Catalog, release.CatalogHash)
            ? release : null;

    internal static string ReferenceKey(string reference) =>
        (reference.StartsWith(@".\", StringComparison.Ordinal) ? reference[2..] : reference).ToLowerInvariant();

    internal bool TryResolve(string reference, List<string> candidates, out List<string> matches)
    {
        matches = [];
        if (!Companions.TryGetValue(ReferenceKey(reference), out var expected)) return false;
        foreach (string candidate in candidates.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (Hash(candidate) == expected.InfHash && MatchesCatalog(candidate, expected.Catalog, expected.CatalogHash))
            {
                // Identical INF and catalog identify the same signed driver package.
                matches.Add(candidate);
                break;
            }
        }
        return true;
    }
}
