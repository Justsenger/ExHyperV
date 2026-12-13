using System.Net;
using System.Net.Http;
using System.Text.Json;
using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.Extensions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class ExtensionOffersTests
{
    private const string Source = "https://exhyperv.com/catalog.json";
    private static readonly string[] Origins = ["https://exhyperv.com"];
    private const string Json = """
        {"modules":[
          {"slotId":"Console","name":"Console","description":"Display","version":"1","pageUrl":"https://exhyperv.com/display"},
          {"slotId":"console","name":"Duplicate","description":"Other","version":"2","pageUrl":"https://exhyperv.com/other"},
          {"slotId":"tools","name":"Tools","nameEn":"Utilities","description":"Tools","version":"1","pageUrl":"https://exhyperv.com/tools"},
          {"slotId":"bad","name":"Wrong origin","description":"Excluded","version":"1","pageUrl":"https://exhyperv.com.invalid/tools"}
        ]}
        """;

    [TestMethod]
    public void OfflineInstalledModulesNeverAppearAsOffers()
    {
        using var doc = JsonDocument.Parse(Json);
        var offers = new ExtensionOffers(CatalogState.Ready, ExtensionCatalogClient.Parse(doc.RootElement, true, Origins));
        Assert.HasCount(2, offers.Items);
        var available = offers.Available([new ExtensionModule("CONSOLE", "", "", "", "offline", "unknown", [], [], null, null)]);
        var only = available.Single();
        Assert.AreEqual("Utilities", only.Name);
        Assert.AreEqual("https://exhyperv.com/tools", only.Page.AbsoluteUri);
    }

    [TestMethod]
    public async Task OnlyAFreshSuccessfulRequestSuppliesOffers()
    {
        using var handler = new Feed();
        using var http = new HttpClient(handler);
        ExtensionCatalogClient Client(string url) => new(http, url, Origins);
        Assert.AreEqual(CatalogState.Disabled, (await Client("").FetchAsync(false, default)).State);
        Assert.AreEqual(CatalogState.Failed, (await Client("file:///feed").FetchAsync(false, default)).State);
        Assert.AreEqual(0, handler.Calls);

        var feed = Client(Source);
        var first = await feed.FetchAsync(false, default);
        Assert.AreEqual(CatalogState.Ready, first.State);
        Assert.HasCount(2, first.Available([]).ToArray());
        Assert.IsTrue(handler.NoCache);
        handler.Offline = true;
        var offline = await feed.FetchAsync(false, default);
        Assert.AreEqual(2, handler.Calls);
        Assert.AreEqual(CatalogState.Failed, offline.State);
        Assert.IsEmpty(offline.Items);
        Assert.IsEmpty((first with { State = CatalogState.Failed }).Available([]).ToArray());

        handler.Offline = false;
        Assert.HasCount(2, (await feed.FetchAsync(true, default)).Items);
        Assert.AreEqual(3, handler.Calls);
        await Assert.ThrowsAsync<OperationCanceledException>(() => feed.FetchAsync(false, new CancellationToken(true)));
    }

    private sealed class Feed : HttpMessageHandler
    {
        internal int Calls;
        internal bool Offline;
        internal bool NoCache;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            NoCache = request.Headers.CacheControl is { NoCache: true, NoStore: true };
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json) });
        }
    }
}
