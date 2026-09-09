using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xunit;

namespace StockLens.Tests;

public sealed class ProviderRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "StockLensTests", Guid.NewGuid().ToString("N"));
    private static FilingItem Filing => new("4", "2026-09-01", "2026-09-01", "Ownership", "0001-26-000001",
        "https://www.sec.gov/Archives/edgar/data/1/000126000001/xslF345X06/ownership.xml", "");

    [Fact]
    public async Task Form4FetchUsesRawXmlAndPreservesTransactionAmounts()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("company_tickers.json")) return StubHandler.Reply("""{"0":{"ticker":"NVDA","cik_str":1,"title":"NVIDIA"}}""");
            if (path.Contains("submissions")) return StubHandler.Reply("""{"filings":{"recent":{"accessionNumber":["0001-26-000001"],"form":["4"],"filingDate":["2026-09-01"],"reportDate":["2026-09-01"],"primaryDocument":["xslF345X06/ownership.xml"],"primaryDocDescription":["Ownership"]}}}""");
            Assert.Equal("/Archives/edgar/data/1/000126000001/ownership.xml", path);
            return StubHandler.Reply(Ownership("<value>12.50</value>"));
        }));
        var service = new MarketDataService(new TickerDetector([]), http, _root);
        var result = await service.FetchAsync("NVDA", new AppSettings { SecContactEmail = "test@example.com", OpenAiAutoSummarize = false }, default);
        var trade = Assert.Single(result.Insiders);
        Assert.Equal<double?>(100, trade.Shares);
        Assert.Equal<double?>(12.5, trade.PricePerShare);
        Assert.Equal<double?>(1250, trade.EstimatedValue);
        Assert.DoesNotContain(result.Errors, error => error.Provider == "SEC");
    }

    [Theory]
    [InlineData("")]
    [InlineData("<value>not reported</value>")]
    [InlineData("<value>NaN</value>")]
    public void UnknownInsiderPriceStaysUnknownWithFootnotes(string price)
    {
        var trade = Assert.Single(MarketDataService.ParseForm4(Ownership(price), Filing));
        Assert.Null(trade.PricePerShare);
        Assert.Null(trade.EstimatedValue);
        Assert.Contains("See transaction terms", trade.Notes);
        Assert.DoesNotContain("$0", MarketFormatting.InsiderDetails(trade));
        var bundle = new MarketBundle { Ticker = "NVDA" };
        bundle.Insiders.Add(trade);
        Assert.Contains("\"price_per_share\":null", SummaryService.BuildSourceJson(bundle));
    }

    [Fact]
    public void MissingSharesDoNotFallBackToTheTransactionDate()
    {
        var trade = Assert.Single(MarketDataService.ParseForm4(Ownership("<value>0</value>").Replace("<transactionShares><value>100</value></transactionShares>", ""), Filing));
        Assert.Null(trade.Shares);
        Assert.Equal<double?>(0, trade.PricePerShare);
        Assert.Null(trade.EstimatedValue);
    }

    [Fact]
    public async Task BlockedSecExcerptIsNotCachedAndLegacyErrorCacheIsIgnored()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cache", "sec-excerpts"));
        File.WriteAllText(Path.Combine(_root, "cache", "sec-excerpts", Filing.Accession + ".txt"), "Old SEC block page");
        var requests = 0;
        using var http = new HttpClient(new StubHandler((_, _) => ++requests == 1
            ? StubHandler.Reply("SEC request blocked", HttpStatusCode.Forbidden)
            : StubHandler.Reply("<html><body>Actual company filing</body></html>")));
        var service = new MarketDataService(new TickerDetector([]), http, _root);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetSecExcerptAsync(Filing, "test@example.com", default));
        Assert.False(File.Exists(Path.Combine(_root, "cache", "sec-excerpts-v2", Filing.Accession + ".txt")));
        Assert.Equal("Actual company filing", await service.GetSecExcerptAsync(Filing, "test@example.com", default));
        Assert.Equal("Actual company filing", await service.GetSecExcerptAsync(Filing, "test@example.com", default));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task VerifiedAndParodyAccountsCannotBypassFollowerFilter()
    {
        using var http = new HttpClient(new StubHandler((_, _) => StubHandler.Reply("""
            {"data":[{"id":"1","author_id":"1","text":"parody"},{"id":"2","author_id":"2","text":"small account"},{"id":"3","author_id":"3","text":"qualified opinion"}],
             "includes":{"users":[
              {"id":"1","username":"parody_exec_test","description":"CEO","verified":true,"parody":true,"public_metrics":{"followers_count":1000000}},
              {"id":"2","username":"small_exec_test","description":"CEO","verified":true,"parody":false,"public_metrics":{"followers_count":25}},
              {"id":"3","username":"large_exec_test","description":"CEO","verified":true,"parody":false,"public_metrics":{"followers_count":100000}}
             ]}}
            """)));
        var service = new MarketDataService(new TickerDetector([]), http, _root);
        var result = await service.FetchAsync("NVDA", new AppSettings { XBearerTokenProtected = SettingsService.Protect("test-token"), OpenAiAutoSummarize = false }, default);
        var post = Assert.Single(result.XPosts);
        Assert.Equal("large_exec_test", post.Username);
        Assert.False(post.Trusted);
        Assert.Equal("role stated in biography", post.Classification);
        var sources = SummaryService.BuildSourceJson(result);
        Assert.Contains("Self-described Executive", sources);
        Assert.Contains("role stated in biography", sources);
    }

    private static string Ownership(string price) => $$"""
        <ownershipDocument><reportingOwner><reportingOwnerId><rptOwnerName>Test Owner</rptOwnerName></reportingOwnerId></reportingOwner>
          <nonDerivativeTable><nonDerivativeTransaction>
            <transactionDate><value>2026-09-01</value></transactionDate><transactionCoding><transactionCode>P</transactionCode></transactionCoding>
            <transactionAmounts><transactionShares><value>100</value></transactionShares>
              <transactionPricePerShare>{{price}}<footnoteId id="F1"/></transactionPricePerShare></transactionAmounts>
          </nonDerivativeTransaction></nonDerivativeTable><footnotes><footnote id="F1">See transaction terms.</footnote></footnotes>
        </ownershipDocument>
        """;

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}

internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request, cancellationToken);
    internal static Task<HttpResponseMessage> Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
}
