using Xunit;

namespace StockLens.Tests;

public sealed class CoreTests
{
    [Theory]
    [InlineData(" nasdaq:nvda ", "NVDA")]
    [InlineData("$brk.b", "BRK.B")]
    [InlineData("not a ticker", "")]
    public void NormalizesTicker(string input, string expected) => Assert.Equal(expected, TickerDetector.Normalize(input));

    [Fact]
    public void DpapiRoundTripUsesCurrentWindowsUser()
    {
        const string secret = "temporary-test-secret";
        Assert.Equal(secret, SettingsService.Unprotect(SettingsService.Protect(secret)));
    }

    [Fact]
    public void OpenAiSourcePayloadExcludesScreenData()
    {
        var bundle = new MarketBundle { Ticker = "NVDA", CompanyName = "NVIDIA" };
        bundle.News.Add(new("Product update", "Collected market text", "Example", "2026-08-30", ""));
        var json = SummaryService.BuildSourceJson(bundle);
        Assert.Contains("Collected market text", json);
        Assert.DoesNotContain("screenshot", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ocr", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("windowtitle", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SourceHashInputDoesNotContainRefreshTimestamp()
    {
        var first = new MarketBundle { Ticker = "NVDA", CompanyName = "NVIDIA", GeneratedAt = DateTimeOffset.UtcNow };
        first.News.Add(new("Headline", "Same source", "Example", "2026-08-30", ""));
        var second = new MarketBundle { Ticker = "NVDA", CompanyName = "NVIDIA", GeneratedAt = DateTimeOffset.UtcNow.AddHours(2) };
        second.News.Add(new("Headline", "Same source", "Example", "2026-08-30", ""));
        Assert.Equal(SummaryService.BuildSourceJson(first), SummaryService.BuildSourceJson(second));
    }

    [Fact]
    public void TradingViewHeaderPrefersTickerOverInterfaceWords()
    {
        var detector = Detector("NVDA", "OPEN", "NOW");
        var capture = new OcrCapture(
            "OPEN\nSAVE\nNVDA\nNVIDIA Corporation\nNASDAQ",
            "OPEN CHART PRICE VOLUME SAVE",
            "Supercharts — TradingView",
            "TradingView",
            "live screen");

        var candidates = detector.Detect(capture);

        Assert.NotEmpty(candidates);
        Assert.Equal("NVDA", candidates[0].Ticker);
        Assert.DoesNotContain(candidates, item => item.Ticker is "OPEN" or "NOW");
    }

    [Fact]
    public void CommonShortInterfaceWordsAreNotTickerEvidence()
    {
        var detector = Detector("IT", "ON", "NOW");
        var capture = new OcrCapture("IT ON NOW", "IT ON NOW", "TradingView", "TradingView", "live screen");

        Assert.Empty(detector.Detect(capture));
    }

    [Fact]
    public void ExplicitExchangeLabelCanUseOtherwiseAmbiguousTicker()
    {
        var detector = Detector("NOW");
        var capture = new OcrCapture("NYSE:NOW", "", "TradingView", "TradingView", "live screen");

        Assert.Equal("NOW", Assert.Single(detector.Detect(capture)).Ticker);
    }

    private static TickerDetector Detector(params string[] tickers) =>
        new(tickers.Select(ticker => new TickerEntry(ticker, 1, ticker + " Corp")));
}
