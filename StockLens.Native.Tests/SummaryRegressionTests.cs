using System.Net.Http;
using System.Text.Json;
using Xunit;

namespace StockLens.Tests;

public sealed class SummaryRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "StockLensTests", Guid.NewGuid().ToString("N"));
    private string LedgerPath => Path.Combine(_root, "native-openai-usage.json");
    private static AppSettings Settings() => new() { OpenAiApiKeyProtected = SettingsService.Protect("test-key"), OpenAiMonthlyBudgetUsd = 1 };
    private static MarketBundle Bundle(string ticker = "NVDA")
    {
        var bundle = new MarketBundle { Ticker = ticker, CompanyName = "Test Company" };
        bundle.News.Add(new("Reported earnings", "Revenue increased", "Example publisher", "2026-09-01", "https://example.com/earnings"));
        return bundle;
    }

    [Fact]
    public async Task IncompleteReasoningResponseCountsPaidUsageBeforeFailing()
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.True(body.RootElement.GetProperty("max_output_tokens").GetInt32() > 1800);
            Assert.True(File.Exists(LedgerPath));
            return await StubHandler.Reply("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[],"usage":{"input_tokens":1000,"output_tokens":1800}}""");
        }));
        var service = new SummaryService(http, _root);
        var settings = Settings();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SummarizeAsync(Bundle(), settings, default));
        Assert.Contains("incomplete", error.Message);
        Assert.Equal(.04, Math.Round(service.CurrentUsage(settings).EstimatedUsd, 6));
        settings.OpenAiMonthlyBudgetUsd = .05;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SummarizeAsync(Bundle(), settings, default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task MalformedSummaryStillCountsResponseTokens()
    {
        using var http = new HttpClient(new StubHandler((_, _) => StubHandler.Reply(Response("{invalid"))));
        var service = new SummaryService(http, _root);
        var settings = Settings();
        await Assert.ThrowsAsync<JsonException>(() => service.SummarizeAsync(Bundle(), settings, default));
        Assert.Equal(.008, Math.Round(service.CurrentUsage(settings).EstimatedUsd, 6));
    }

    [Fact]
    public async Task CachedSummaryKeepsSourceLinksAndInvalidatesWhenCoverageOrReasoningChanges()
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler((_, _) => { calls++; return StubHandler.Reply(Response()); }));
        var settings = Settings();
        var service = new SummaryService(http, _root);
        var bundle = Bundle();
        var first = await service.SummarizeAsync(bundle, settings, default);
        // A new service instance must be able to restore the entire citation catalogue from disk.
        var cached = await new SummaryService(http, _root).SummarizeAsync(bundle, settings, default);
        Assert.True(cached.FromCache);
        Assert.Equal(1, calls);
        Assert.Equal("N1", Assert.Single(cached.Sources).Id);
        Assert.Equal("https://example.com/earnings", cached.Sources[0].Url);
        Assert.Equal("Reported earnings", cached.Sources[0].Title);
        Assert.Equal("2026-09-01", cached.Sources[0].Date);
        bundle.AddError("SEC", "HTTP 403: filing unavailable");
        var changed = await service.SummarizeAsync(bundle, settings, default);
        Assert.False(changed.FromCache);
        Assert.False(first.SourceHash == changed.SourceHash);
        Assert.Equal(2, calls);
        settings.OpenAiReasoningEffort = "low";
        Assert.False((await service.SummarizeAsync(bundle, settings, default)).FromCache);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void SourcePayloadDistinguishesUnavailableProvidersAndPartialExcerpts()
    {
        var bundle = Bundle();
        bundle.AddError("X", "X is not configured");
        bundle.AddError("SEC", "Excerpt request blocked");
        bundle.Filings.Add(new("10-Q", "2026-09-01", "2026-06-30", "Quarterly report", "1", "https://www.sec.gov/example.htm", ""));
        using var doc = JsonDocument.Parse(SummaryService.BuildSourceJson(bundle));
        var providers = doc.RootElement.GetProperty("Providers").EnumerateArray().ToArray();
        Assert.Equal("unavailable", providers.Single(x => x.GetProperty("Provider").GetString() == "X").GetProperty("Status").GetString());
        var sec = providers.Single(x => x.GetProperty("Provider").GetString() == "SEC");
        Assert.Equal("partial", sec.GetProperty("Status").GetString());
        Assert.Contains("First 80", sec.GetProperty("Scope").GetString()!);
        Assert.Equal("Excerpt request blocked", sec.GetProperty("Errors")[0].GetString());
        var filing = doc.RootElement.GetProperty("Sources").EnumerateArray().Single(x => x.GetProperty("Id").GetString() == "SEC1");
        Assert.False(filing.GetProperty("Data").GetProperty("excerpt_available").GetBoolean());
    }

    [Fact]
    public async Task CancelledRequestRetainsItsReservationAcrossServiceInstances()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = new HttpClient(new StubHandler((_, token) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(token);
        }));
        var settings = Settings();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SummaryService(http, _root).SummarizeAsync(Bundle(), settings, cancellation.Token));
        Assert.True(new SummaryService(http, _root).CurrentUsage(settings).EstimatedUsd > .16);
    }

    [Fact]
    public async Task ConcurrentServicesShareTheSpendingGuard()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var http = new HttpClient(new StubHandler(async (_, token) =>
        {
            calls++;
            started.SetResult();
            await finish.Task.WaitAsync(token);
            return await StubHandler.Reply(Response(outputTokens: 8192));
        }));
        var settings = Settings();
        var first = new SummaryService(http, _root).SummarizeAsync(Bundle(), settings, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var ledger = JsonDocument.Parse(File.ReadAllText(LedgerPath));
        settings.OpenAiMonthlyBudgetUsd = ledger.RootElement.GetProperty("EstimatedUsd").GetDouble() + .01;
        var second = new SummaryService(http, _root).SummarizeAsync(Bundle("TSLA"), settings, default);
        finish.SetResult();
        await first;
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CorruptUsageLedgerBlocksNewPaidRequests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(LedgerPath, "{broken");
        using var http = new HttpClient(new StubHandler((_, _) => throw new Exception("No request should be sent")));
        var settings = Settings();
        var service = new SummaryService(http, _root);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SummarizeAsync(Bundle(), settings, default));
        Assert.False(service.CurrentUsage(settings).HasEstimate);
        Assert.Equal("{broken", File.ReadAllText(LedgerPath));
    }

    [Fact]
    public async Task UnknownCitationIsRejectedAfterUsageIsRecorded()
    {
        var summary = JsonSerializer.Serialize(new AiSummary { Overview = "Example", KeyTakeaways = [new() { Text = "Unsupported", SourceIds = ["N99"] }] });
        using var http = new HttpClient(new StubHandler((_, _) => StubHandler.Reply(Response(summary))));
        var service = new SummaryService(http, _root);
        var settings = Settings();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SummarizeAsync(Bundle(), settings, default));
        Assert.Contains("source citations", error.Message);
        Assert.True(service.CurrentUsage(settings).EstimatedUsd > 0);
        Assert.False(File.Exists(Path.Combine(_root, "cache", "native-summaries-v2", "NVDA.json")));
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("relative/path")]
    public void SourceLinksOnlyOpenWebPages(string url) => Assert.Equal("", MarketFormatting.SourceUrl(url));

    private static string Response(string? summary = null, int outputTokens = 200)
    {
        summary ??= JsonSerializer.Serialize(new AiSummary { Overview = "Revenue update", KeyTakeaways = [new() { Text = "Revenue increased", SourceIds = ["N1"] }] });
        return JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = summary } } } }, usage = new { input_tokens = 1000, output_tokens = outputTokens } });
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
