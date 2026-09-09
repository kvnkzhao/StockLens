using System.Text.Json;
using System.Text.RegularExpressions;

namespace StockLens;

public sealed class TickerDetector
{
    private readonly Dictionary<string, TickerEntry> _index = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Cashtag = new(@"(?<![A-Z0-9])\$\s*([A-Z][A-Z0-9.\-]{0,9})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex StrongExchange = new(@"\b(?:NASDAQ|NYSE|NYSEARCA|AMEX|OTC|OTCQX|OTCQB)\s*:\s*([A-Z][A-Z0-9.\-]{0,9})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AnyExchange = new(@"\b(?:NASDAQ|NYSE|NYSEARCA|AMEX|OTC|OTCQX|OTCQB)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Token = new(@"(?<![A-Z0-9])([A-Z][A-Z0-9.\-]{0,9})(?![A-Z0-9])", RegexOptions.Compiled);
    private static readonly Regex FinanceApp = new(@"TRADINGVIEW|THINKORSWIM|WEBULL|IBKR|INTERACTIVE\s+BROKERS|ETRADE|FIDELITY|SCHWAB|MARKETWATCH|BLOOMBERG|YAHOO\s+FINANCE|FINVIZ|KOYFIN", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> PlainTokenStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALL", "AUTO", "BACK", "BUY", "CANCEL", "CHART", "CLOSE", "DATA", "DAY", "EDIT", "FULL", "HELP",
        "HIGH", "HOME", "IND", "INFO", "LAYOUT", "LOAD", "LONG", "LOW", "MARKET", "MENU", "MORE", "NEWS", "NOW",
        "OPEN", "ORDER", "PRICE", "RANGE", "SAVE", "SEARCH", "SELL", "SET", "SETTINGS", "SHORT", "STOCK", "TIME",
        "TRADE", "TRADING", "UTC", "VIEW", "VOL", "VOLUME", "WATCH", "WEEK", "YEAR"
    };

    public TickerDetector()
    {
        LoadBundledIndex();
        LoadCachedSecIndex();
    }

    internal TickerDetector(IEnumerable<TickerEntry> entries)
    {
        foreach (var entry in entries) _index[entry.Ticker] = entry;
    }

    public IReadOnlyDictionary<string, TickerEntry> Index => _index;

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var ticker = Regex.Replace(value.Trim().ToUpperInvariant(), @"^(NASDAQ|NYSE|NYSEARCA|AMEX|OTC|OTCQX|OTCQB):", "").TrimStart('$').Trim();
        return Regex.IsMatch(ticker, @"^[A-Z][A-Z0-9.\-]{0,9}$") ? ticker : "";
    }

    public List<TickerCandidate> Detect(OcrCapture capture)
    {
        var scores = new Dictionary<string, (double Score, string Reason)>(StringComparer.OrdinalIgnoreCase);
        var appContext = capture.ProcessName + " " + capture.WindowTitle;
        var isFinanceApp = FinanceApp.IsMatch(appContext);

        void Add(string value, double score, string reason, bool explicitSymbol = false)
        {
            var ticker = Normalize(value);
            if (!_index.ContainsKey(ticker)) return;
            if (!explicitSymbol && (ticker.Length < 3 || PlainTokenStopWords.Contains(ticker))) return;
            if (scores.TryGetValue(ticker, out var prior))
            {
                var strongestReason = score > prior.Score ? reason : prior.Reason;
                scores[ticker] = (Math.Min(1, Math.Max(prior.Score, score) + .012), strongestReason);
            }
            else scores[ticker] = (Math.Clamp(score, 0, 1), reason);
        }

        void AddExplicit(string text, double cashtagScore, double exchangeScore, string region)
        {
            foreach (Match match in Cashtag.Matches(text)) Add(match.Groups[1].Value, cashtagScore, $"{region} cashtag", true);
            foreach (Match match in StrongExchange.Matches(text)) Add(match.Groups[1].Value, exchangeScore, $"{region} exchange label", true);
        }

        AddExplicit(capture.WindowTitle, 1, 1, "window title");
        if (isFinanceApp)
        {
            var titleTokens = Tokens(capture.WindowTitle).ToList();
            // A leading symbol in a finance window title also supports short tickers.
            if (titleTokens.Count > 0) Add(titleTokens[0], .98, "finance window title", true);
        }
        if (scores.Count > 0) return Ranked();

        AddExplicit(capture.HeaderText, .99, .99, "chart header");

        var headerLines = Lines(capture.HeaderText).Take(18).ToList();
        for (var lineIndex = 0; lineIndex < headerLines.Count; lineIndex++)
        {
            var line = headerLines[lineIndex];
            var hasExchange = AnyExchange.IsMatch(line);
            var tokens = Tokens(line).ToList();
            for (var tokenIndex = 0; tokenIndex < tokens.Count; tokenIndex++)
            {
                if (hasExchange)
                {
                    Add(tokens[tokenIndex], .95 - Math.Min(.05, tokenIndex * .006), "exchange row", tokenIndex == 0);
                    continue;
                }
                if (!isFinanceApp || lineIndex > 9) continue;
                var positionPenalty = Math.Min(.13, lineIndex * .012 + tokenIndex * .004);
                var adjacentExchange = tokens.Count == 1 && lineIndex + 1 < headerLines.Count && AnyExchange.IsMatch(headerLines[lineIndex + 1]);
                Add(tokens[tokenIndex], .925 - positionPenalty, capture.ProcessName.Contains("TradingView", StringComparison.OrdinalIgnoreCase) ? "TradingView header" : "chart header", adjacentExchange);
            }
        }

        // Full-window mentions are fallback evidence and cannot override a chart identity.
        if (scores.Count > 0) return Ranked();
        AddExplicit(capture.FullText, .82, .82, "screen");

        if (isFinanceApp && !string.IsNullOrWhiteSpace(capture.FullText))
        {
            var repeated = Tokens(capture.FullText)
                .Select(Normalize)
                .Where(ticker => ticker.Length >= 3 && !PlainTokenStopWords.Contains(ticker) && _index.ContainsKey(ticker))
                .GroupBy(ticker => ticker, StringComparer.OrdinalIgnoreCase);
            foreach (var group in repeated)
            {
                if (group.Count() < 2) continue;
                Add(group.Key, Math.Min(.84, .70 + group.Count() * .035), "repeated chart text");
            }
        }

        return Ranked();

        List<TickerCandidate> Ranked() => scores
            .Select(item => new TickerCandidate(item.Key, item.Value.Score, item.Value.Reason, _index[item.Key].Title))
            .OrderByDescending(item => item.Confidence)
            .ThenByDescending(item => item.Ticker.Length)
            .ThenBy(item => item.Ticker)
            .ToList();
    }

    public List<TickerCandidate> Detect(string text, string windowTitle) =>
        Detect(new OcrCapture("", text, windowTitle, "", "test"));

    public void ReplaceSecIndex(IEnumerable<TickerEntry> entries)
    {
        foreach (var item in entries) _index[item.Ticker] = item;
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<string> Tokens(string text)
    {
        var upper = text.ToUpperInvariant();
        foreach (Match match in Token.Matches(upper)) yield return match.Groups[1].Value;
    }

    private void LoadBundledIndex()
    {
        var seed = Path.Combine(AppContext.BaseDirectory, "data", "us-tickers-seed.json");
        if (!File.Exists(seed)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(seed));
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var ticker = Normalize(item.GetProperty("ticker").GetString());
            if (ticker.Length > 0) _index[ticker] = new(ticker, item.TryGetProperty("cik", out var cik) ? cik.GetInt64() : 0, item.GetProperty("title").GetString() ?? ticker);
        }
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
        catch (Exception ex) { AppLog.Write("Ticker", "Cached SEC ticker index could not be loaded", ex); }
    }
}
