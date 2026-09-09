using Xunit;

namespace StockLens.Tests;

public sealed class ReviewRegressionTests
{
    [Fact]
    public void SlowRefreshIsNotCancelledByAnotherTimerTick()
    {
        var gate = new RefreshGate();
        var now = DateTimeOffset.UtcNow;
        Assert.True(gate.TryBegin("NVDA", out var request));
        Assert.False(gate.IsDue("NVDA", now.AddMinutes(5)));
        Assert.False(gate.TryBegin("NVDA", out _));
        gate.Complete(request, now, TimeSpan.FromSeconds(120));
        Assert.False(gate.IsDue("NVDA", now.AddSeconds(119)));
        Assert.True(gate.IsDue("NVDA", now.AddSeconds(120)));
    }

    [Fact]
    public void OldTickerCompletionCannotReleaseNewTickerRequest()
    {
        var gate = new RefreshGate();
        Assert.True(gate.TryBegin("NVDA", out var oldRequest));
        Assert.True(gate.TryBegin("TSLA", out var currentRequest));
        gate.Complete(oldRequest, DateTimeOffset.UtcNow, TimeSpan.Zero);
        Assert.False(gate.IsCurrent(oldRequest));
        Assert.True(gate.IsCurrent(currentRequest));
        Assert.False(gate.TryBegin("TSLA", out _));
    }

    [Fact]
    public void ChartHeaderWinsOverUnrelatedScreenCashtag()
    {
        var detector = new TickerDetector(new[] { new TickerEntry("NVDA", 1, "NVIDIA"), new TickerEntry("TSLA", 2, "Tesla") });
        var found = detector.Detect(new OcrCapture("NVDA\nNVIDIA Corporation\nNASDAQ", "$TSLA", "Supercharts — TradingView", "TradingView", "fixture"));
        Assert.Equal("NVDA", Assert.Single(found).Ticker);
    }

    [Theory]
    [InlineData("BA")]
    [InlineData("V")]
    [InlineData("NOW")]
    public void FinanceTitleSupportsRealShortAndAmbiguousTickers(string ticker)
    {
        var detector = new TickerDetector(new[] { new TickerEntry(ticker, 1, "Company") });
        var found = detector.Detect(new OcrCapture(ticker + "\nNYSE", "", ticker + " 200.00 — TradingView", "TradingView", "fixture"));
        Assert.Equal(ticker, Assert.Single(found).Ticker);
    }
}
