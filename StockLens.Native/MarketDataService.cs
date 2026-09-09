using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StockLens;

public sealed class MarketDataService
{
    private readonly HttpClient _http;
    private readonly string _rootPath;
    private readonly TickerDetector _detector;
    private readonly SummaryService _summary;

    public MarketDataService(TickerDetector detector) : this(detector, new HttpClient { Timeout = TimeSpan.FromSeconds(90) }, SettingsService.RootPath) { }
    internal MarketDataService(TickerDetector detector, HttpClient http, string rootPath)
    {
        _detector = detector; _http = http; _rootPath = rootPath;
        _summary = new SummaryService(_http, rootPath);
        Directory.CreateDirectory(rootPath);
    }

    public async Task<int> WarmupTickerIndexAsync(AppSettings settings, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(settings.SecContactEmail)) await RefreshSecIndexAsync(settings.SecContactEmail, token);
        return _detector.Index.Count;
    }

    public async Task<MarketBundle> FetchAsync(string ticker, AppSettings settings, CancellationToken token)
    {
        ticker = TickerDetector.Normalize(ticker);
        if (ticker.Length == 0) throw new ArgumentException("Enter a valid US ticker.");
        var bundle = new MarketBundle
        {
            Ticker = ticker,
            CompanyName = ticker,
            GeneratedAt = DateTimeOffset.UtcNow,
            XUsage = CurrentXUsage(settings)
        };
        await FetchSecAsync(bundle, settings, token);
        await Task.WhenAll(FetchXAsync(bundle, settings, token), FetchBenzingaAsync(bundle, settings, token));
        if (settings.OpenAiAutoSummarize)
        {
            try
            {
                bundle.AiSummary = await _summary.SummarizeAsync(bundle, settings, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                bundle.AddError("OpenAI", ex.Message);
            }
        }
        bundle.AiUsage = _summary.CurrentUsage(settings);
        bundle.GeneratedAt = DateTimeOffset.UtcNow;
        return bundle;
    }

    private async Task FetchSecAsync(MarketBundle bundle, AppSettings settings, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(settings.SecContactEmail))
        {
            bundle.AddError("SEC", "Add a contact email in Settings.");
            return;
        }
        try
        {
            await RefreshSecIndexAsync(settings.SecContactEmail, token);
            if (!_detector.Index.TryGetValue(bundle.Ticker, out var company) || company.Cik <= 0) throw new InvalidOperationException($"SEC ticker mapping does not contain '{bundle.Ticker}'.");
            bundle.CompanyName = company.Title;
            using var request = SecRequest($"https://data.sec.gov/submissions/CIK{company.Cik:D10}.json", settings.SecContactEmail);
            using var response = await _http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
            var recent = doc.RootElement.GetProperty("filings").GetProperty("recent");
            var accessions = recent.GetProperty("accessionNumber").EnumerateArray().ToArray();
            var forms = recent.GetProperty("form").EnumerateArray().ToArray();
            var filed = recent.GetProperty("filingDate").EnumerateArray().ToArray();
            var reports = recent.GetProperty("reportDate").EnumerateArray().ToArray();
            var documents = recent.GetProperty("primaryDocument").EnumerateArray().ToArray();
            var descriptions = recent.GetProperty("primaryDocDescription").EnumerateArray().ToArray();
            var form4 = new List<FilingItem>();
            for (var i = 0; i < Math.Min(accessions.Length, 80); i++)
            {
                var form = forms[i].GetString() ?? "";
                var accession = accessions[i].GetString() ?? "";
                var url = $"https://www.sec.gov/Archives/edgar/data/{company.Cik}/{accession.Replace("-", "")}/{documents[i].GetString()}";
                var item = new FilingItem(form, filed[i].GetString() ?? "", reports[i].GetString() ?? "", descriptions[i].GetString() ?? "SEC filing", accession, url, "");
                if (form is "4" or "4/A" && form4.Count < 6) form4.Add(item);
                else if (form is not ("3" or "3/A" or "4" or "4/A" or "5" or "5/A") && bundle.Filings.Count < 20) bundle.Filings.Add(item);
            }
            for (var i = 0; i < Math.Min(3, bundle.Filings.Count); i++)
            {
                try { bundle.Filings[i] = bundle.Filings[i] with { Excerpt = await GetSecExcerptAsync(bundle.Filings[i], settings.SecContactEmail, token) }; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { bundle.AddError("SEC", $"Excerpt unavailable for {bundle.Filings[i].Accession}: {ex.Message}"); }
            }
            foreach (var filing in form4)
            {
                try
                {
                    using var formRequest = SecRequest(GetOwnershipDocumentUrl(filing.Url), settings.SecContactEmail);
                    using var formResponse = await _http.SendAsync(formRequest, token);
                    formResponse.EnsureSuccessStatusCode();
                    var xml = await formResponse.Content.ReadAsStringAsync(token);
                    bundle.Insiders.AddRange(ParseForm4(xml, filing));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { bundle.AddError("SEC", $"Insider transactions unavailable for {filing.Accession}: {ex.Message}"); }
            }
            bundle.Insiders.Sort((a, b) => string.CompareOrdinal(b.Date, a.Date));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { bundle.AddError("SEC", ex.Message); }
    }

    private async Task RefreshSecIndexAsync(string email, CancellationToken token)
    {
        var cache = Path.Combine(_rootPath, "cache", "sec-company-tickers.json");
        if (File.Exists(cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < TimeSpan.FromHours(24)) return;
        using var request = SecRequest("https://www.sec.gov/files/company_tickers.json", email);
        using var response = await _http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        var entries = new List<TickerEntry>();
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            var value = property.Value;
            var ticker = TickerDetector.Normalize(value.GetProperty("ticker").GetString());
            if (ticker.Length > 0) entries.Add(new(ticker, value.GetProperty("cik_str").GetInt64(), value.GetProperty("title").GetString() ?? ticker));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        File.WriteAllText(cache, JsonSerializer.Serialize(entries.Select(x => new { ticker = x.Ticker, cik = x.Cik, title = x.Title })));
        _detector.ReplaceSecIndex(entries);
    }

    internal async Task<string> GetSecExcerptAsync(FilingItem filing, string email, CancellationToken token)
    {
        // Ignore legacy cache entries, which may contain permanently cached HTTP error pages.
        var directory = Path.Combine(_rootPath, "cache", "sec-excerpts-v2"); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Regex.Replace(filing.Accession, "[^A-Za-z0-9_-]", "") + ".txt");
        if (File.Exists(path)) return await File.ReadAllTextAsync(path, token);
        using var request = SecRequest(filing.Url, email);
        using var response = await _http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(token);
        if (Regex.IsMatch(html, @"(?is)<title>\s*SEC\.gov\s*\|\s*(Your Request Originates|Request Rate Threshold|Access Denied)"))
            throw new InvalidOperationException("SEC returned a request-block page instead of a filing.");
        var text = Regex.Replace(html, @"(?is)<(script|style|noscript).*?</\1>", " ");
        text = System.Net.WebUtility.HtmlDecode(Regex.Replace(text, @"(?is)<[^>]+>", " "));
        text = Regex.Replace(text, @"\s+", " ").Trim();
        if (text.Length > 8000) text = text[..8000];
        await File.WriteAllTextAsync(path, text, token);
        return text;
    }

    internal static string GetOwnershipDocumentUrl(string url) =>
        Regex.Replace(url, @"/xslF345[^/]+/", "/", RegexOptions.IgnoreCase);

    internal static IEnumerable<InsiderItem> ParseForm4(string xmlText, FilingItem filing)
    {
        var document = XDocument.Parse(xmlText);
        if (document.Root?.Name.LocalName != "ownershipDocument") throw new InvalidOperationException("SEC did not return an ownership XML document.");
        static IEnumerable<XElement> Desc(XContainer node, string name) => node.Descendants().Where(x => x.Name.LocalName == name);
        static string Value(XContainer node, string name) => Desc(node, name).FirstOrDefault()?.Value ?? "";
        var owner = string.Join(", ", Desc(document, "rptOwnerName").Select(x => x.Value).Where(x => x.Length > 0));
        var footnotes = Desc(document, "footnote").Where(x => x.Attribute("id") is not null)
            .GroupBy(x => (string)x.Attribute("id")!).ToDictionary(x => x.Key, x => x.First().Value.Trim());
        static double? Amount(XContainer transaction, string field)
        {
            var node = Desc(transaction, field).FirstOrDefault();
            return node is not null && double.TryParse(Value(node, "value"), NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? value : null;
        }
        foreach (var transaction in Desc(document, "nonDerivativeTransaction"))
        {
            var code = Value(transaction, "transactionCode");
            if (code is not ("P" or "S")) continue;
            var shares = Amount(transaction, "transactionShares");
            var price = Amount(transaction, "transactionPricePerShare");
            double? total = shares * price;
            total = total is double amount && double.IsFinite(amount) ? Math.Round(amount, 2) : null;
            var date = Desc(transaction, "transactionDate").FirstOrDefault();
            var notes = string.Join(" ", Desc(transaction, "footnoteId").Select(x => (string?)x.Attribute("id") ?? "")
                .Distinct().Where(footnotes.ContainsKey).Select(id => footnotes[id]));
            if (filing.Form == "4/A") notes = "Amended Form 4; may revise an earlier transaction. " + notes;
            yield return new(string.IsNullOrWhiteSpace(owner) ? "Unknown insider" : owner, code == "P" ? "Purchase" : "Sale",
                date is null ? "" : Value(date, "value"), shares, price, total, filing.Url, notes.Trim());
        }
    }

    private async Task FetchBenzingaAsync(MarketBundle bundle, AppSettings settings, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(settings.BenzingaApiKey)) { bundle.AddError("Benzinga", "Benzinga is not configured. News and ratings remain optional."); return; }
        try
        {
            using var newsRequest = new HttpRequestMessage(HttpMethod.Get, $"https://api.benzinga.com/api/v2/news?tickers={Uri.EscapeDataString(bundle.Ticker)}&pageSize=20&page=0&displayOutput=abstract&sort=created%3Adesc&importance=high");
            newsRequest.Headers.Authorization = new AuthenticationHeaderValue("token", settings.BenzingaApiKey);
            using var newsResponse = await _http.SendAsync(newsRequest, token); newsResponse.EnsureSuccessStatusCode();
            using var news = JsonDocument.Parse(await newsResponse.Content.ReadAsStreamAsync(token));
            foreach (var item in news.RootElement.EnumerateArray()) bundle.News.Add(new(GetText(item, "title"), GetText(item, "teaser"), GetText(item, "author"), GetText(item, "created"), GetText(item, "url")));

            var from = DateTime.UtcNow.AddDays(-120).ToString("yyyy-MM-dd");
            var ratingsUrl = $"https://api.benzinga.com/api/v2.1/calendar/ratings?pagesize=50&parameters%5Btickers%5D={Uri.EscapeDataString(bundle.Ticker)}&parameters%5Bdate_from%5D={from}";
            using var ratingsRequest = new HttpRequestMessage(HttpMethod.Get, ratingsUrl); ratingsRequest.Headers.Authorization = new AuthenticationHeaderValue("token", settings.BenzingaApiKey);
            using var ratingsResponse = await _http.SendAsync(ratingsRequest, token); ratingsResponse.EnsureSuccessStatusCode();
            using var ratings = JsonDocument.Parse(await ratingsResponse.Content.ReadAsStreamAsync(token));
            if (ratings.RootElement.TryGetProperty("ratings", out var array)) foreach (var item in array.EnumerateArray())
            {
                var action = GetText(item, "action_company"); if (action is not ("Upgrades" or "Downgrades")) continue;
                bundle.Ratings.Add(new(GetText(item, "date"), action, GetText(item, "analyst"), GetText(item, "analyst_name"), GetText(item, "rating_prior"), GetText(item, "rating_current"), GetText(item, "pt_prior"), GetText(item, "pt_current"), GetText(item, "url")));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { bundle.AddError("Benzinga", ex.Message); }
    }

    private async Task FetchXAsync(MarketBundle bundle, AppSettings settings, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(settings.XBearerToken)) { bundle.AddError("X", "Add an X bearer token in Settings."); return; }
        try
        {
            var usage = LoadXUsage();
            var worstCase = Math.Clamp(settings.MaxXResults, 10, 100) * .015;
            if (usage.EstimatedUsd + worstCase > settings.XMonthlyBudgetUsd) throw new InvalidOperationException($"The next X request could exceed the monthly spending guard (USD {settings.XMonthlyBudgetUsd:N2}).");
            var trusted = LoadTrustedAccounts();
            var filters = new List<string> { "is:verified" };
            filters.AddRange(trusted.Keys.Take(8).Select(x => "from:" + x));
            var query = "(($" + bundle.Ticker + $" OR {bundle.Ticker}) ({string.Join(" OR ", filters)}) lang:en -is:retweet)";
            var fields = "tweet.fields=author_id,created_at,public_metrics&expansions=author_id&user.fields=name,username,description,public_metrics,verified,parody";
            var url = $"https://api.x.com/2/tweets/search/recent?query={Uri.EscapeDataString(query)}&max_results={Math.Clamp(settings.MaxXResults, 10, 100)}&{fields}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.XBearerToken);
            using var response = await _http.SendAsync(request, token); response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
            var users = new Dictionary<string, JsonElement>();
            if (doc.RootElement.TryGetProperty("includes", out var includes) && includes.TryGetProperty("users", out var usersArray)) foreach (var user in usersArray.EnumerateArray()) users[GetText(user, "id")] = user.Clone();
            if (doc.RootElement.TryGetProperty("data", out var posts)) foreach (var post in posts.EnumerateArray())
            {
                if (!users.TryGetValue(GetText(post, "author_id"), out var user)) continue;
                var username = GetText(user, "username"); var description = GetText(user, "description");
                var followers = user.TryGetProperty("public_metrics", out var metrics) && metrics.TryGetProperty("followers_count", out var followerNode) ? followerNode.GetInt64() : 0;
                var isTrusted = trusted.TryGetValue(username, out var category);
                category ??= ClassifyRole(description);
                if (user.TryGetProperty("parody", out var parody) && parody.ValueKind == JsonValueKind.True) continue;
                if (category is null || (!isTrusted && followers < settings.MinimumInfluencerFollowers)) continue;
                var score = Math.Min(100, (isTrusted ? 70 : 38) + (followers >= 1_000_000 ? 25 : followers >= 250_000 ? 20 : followers >= 50_000 ? 14 : 8));
                var id = GetText(post, "id");
                bundle.XPosts.Add(new(GetText(post, "text"), GetText(post, "created_at"), username, GetText(user, "name"), category, score, followers, isTrusted, isTrusted ? "trusted catalogue" : "role stated in biography", $"https://x.com/{username}/status/{id}"));
            }
            bundle.XPosts.Sort((a, b) => b.InfluenceScore.CompareTo(a.InfluenceScore));
            var postCount = doc.RootElement.TryGetProperty("data", out var postArray) ? postArray.GetArrayLength() : 0;
            var userCount = doc.RootElement.TryGetProperty("includes", out var includeNode) && includeNode.TryGetProperty("users", out var userArray) ? userArray.GetArrayLength() : 0;
            usage.EstimatedUsd = Math.Round(usage.EstimatedUsd + postCount * .005 + userCount * .010, 4);
            SaveXUsage(usage);
            bundle.XUsage = new(usage.EstimatedUsd, settings.XMonthlyBudgetUsd, usage.Month);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { bundle.AddError("X", ex.Message); }
    }

    private static HttpRequestMessage SecRequest(string url, string email)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"StockLens/1.1 ({email})");
        request.Headers.Accept.ParseAdd("application/json, application/xml, text/xml, text/html");
        return request;
    }
    private static string GetText(JsonElement node, string name) => node.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";
    private static Dictionary<string, string> LoadTrustedAccounts()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "trusted-accounts.json")));
            foreach (var item in doc.RootElement.EnumerateArray()) result[(GetText(item, "username").TrimStart('@'))] = GetText(item, "category");
        }
        catch { }
        return result;
    }
    private static string? ClassifyRole(string bio)
    {
        if (Regex.IsMatch(bio, @"\b(senator|congress|representative|governor|politician|minister)\b", RegexOptions.IgnoreCase)) return "Politician";
        if (Regex.IsMatch(bio, @"\b(ceo|chief executive|cfo|cto|founder|chair|company president)\b", RegexOptions.IgnoreCase)) return "Executive";
        if (Regex.IsMatch(bio, @"\b(investor|venture capitalist|portfolio manager|fund manager|hedge fund|asset manager)\b", RegexOptions.IgnoreCase)) return "Investor";
        if (Regex.IsMatch(bio, @"\b(equity analyst|research analyst|financial analyst|market analyst|investment strategist)\b", RegexOptions.IgnoreCase)) return "Analyst";
        return null;
    }

    private string XUsagePath => Path.Combine(_rootPath, "native-x-usage.json");
    private XUsageState LoadXUsage()
    {
        var month = DateTime.UtcNow.ToString("yyyy-MM");
        try
        {
            var state = JsonSerializer.Deserialize<XUsageState>(File.ReadAllText(XUsagePath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (state?.Month == month) return state;
        }
        catch { }
        return new() { Month = month };
    }
    private void SaveXUsage(XUsageState state) => File.WriteAllText(XUsagePath, JsonSerializer.Serialize(state));
    private UsageInfo CurrentXUsage(AppSettings settings) { var state = LoadXUsage(); return new(state.EstimatedUsd, settings.XMonthlyBudgetUsd, state.Month); }
    private sealed class XUsageState { public string Month { get; set; } = ""; public double EstimatedUsd { get; set; } }
}
