using System.Text.Json;
using System.Text.RegularExpressions;

namespace StockLens;

public sealed class TickerDetector
{
    private readonly Dictionary<string, TickerEntry> _index = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Cashtag = new(@"(?<![A-Z0-9])\$([A-Z][A-Z0-9.\-]{0,9})\b", RegexOptions.Compiled);
    private static readonly Regex Exchange = new(@"\b(?:NASDAQ|NYSE|NYSEARCA|AMEX|OTC)\s*:\s*([A-Z][A-Z0-9.\-]{0,9})\b", RegexOptions.Compiled);
    private static readonly Regex Token = new(@"(?<![A-Z0-9])([A-Z][A-Z0-9.\-]{1,5})\b", RegexOptions.Compiled);

    public TickerDetector()
    {
        var seed = Path.Combine(AppContext.BaseDirectory, "data", "us-tickers-seed.json");
        if (!File.Exists(seed)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(seed));
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var ticker = Normalize(item.GetProperty("ticker").GetString());
            if (ticker.Length > 0) _index[ticker] = new(ticker, item.TryGetProperty("cik", out var cik) ? cik.GetInt64() : 0, item.GetProperty("title").GetString() ?? ticker);
        }
        LoadCachedSecIndex();
    }

    public IReadOnlyDictionary<string, TickerEntry> Index => _index;
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var ticker = Regex.Replace(value.Trim().ToUpperInvariant(), @"^(NASDAQ|NYSE|NYSEARCA|AMEX|OTC):", "").TrimStart('$');
        return Regex.IsMatch(ticker, @"^[A-Z][A-Z0-9.\-]{0,9}$") ? ticker : "";
    }

    public List<TickerCandidate> Detect(string text, string windowTitle)
    {
        var combined = (windowTitle + "\n" + text).ToUpperInvariant();
        var scores = new Dictionary<string, (double Score, string Reason)>();
        void Add(string value, double score, string reason)
        {
            var ticker = Normalize(value);
            if (_index.ContainsKey(ticker) && (!scores.TryGetValue(ticker, out var prior) || prior.Score < score)) scores[ticker] = (score, reason);
        }
        foreach (Match m in Cashtag.Matches(combined)) Add(m.Groups[1].Value, 1, "cashtag");
        foreach (Match m in Exchange.Matches(combined)) Add(m.Groups[1].Value, .98, "exchange label");
        var financeTitle = Regex.IsMatch(windowTitle, "TradingView|MarketWatch|Bloomberg|Yahoo Finance", RegexOptions.IgnoreCase);
        foreach (Match m in Token.Matches(windowTitle.ToUpperInvariant())) Add(m.Groups[1].Value, financeTitle ? .92 : .78, "window title");
        var context = Regex.IsMatch(combined, @"\b(TRADINGVIEW|NASDAQ|NYSE|AMEX|MARKETWATCH|BLOOMBERG|CHART|VOLUME|SHARES|STOCK)\b");
        foreach (var group in Token.Matches(combined).Cast<Match>().Select(m => Normalize(m.Groups[1].Value)).Where(_index.ContainsKey).GroupBy(x => x))
        {
            var score = group.Count() >= 2 && context ? .84 : context && group.Key.Length >= 3 ? .72 : group.Count() >= 2 && group.Key.Length >= 3 ? .68 : 0;
            if (score > 0) Add(group.Key, score, "screen text");
        }
        return scores.Select(x => new TickerCandidate(x.Key, x.Value.Score, x.Value.Reason, _index[x.Key].Title)).OrderByDescending(x => x.Confidence).ThenBy(x => x.Ticker).ToList();
    }

    public void ReplaceSecIndex(IEnumerable<TickerEntry> entries)
    {
        foreach (var item in entries) _index[item.Ticker] = item;
    }

    private void LoadCachedSecIndex()
    {
        var path = Path.Combine(SettingsService.RootPath, "cache", "sec-company-tickers.json");
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var ticker = Normalize(item.GetProperty("ticker").GetString());
                if (ticker.Length > 0) _index[ticker] = new(ticker, item.GetProperty("cik").GetInt64(), item.GetProperty("title").GetString() ?? ticker);
            }
        }
        catch { }
    }
}
