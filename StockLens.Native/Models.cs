using System.Text.Json.Serialization;

namespace StockLens;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public bool FirstRunComplete { get; set; }
    public string XBearerTokenProtected { get; set; } = "";
    public string BenzingaApiKeyProtected { get; set; } = "";
    public string OpenAiApiKeyProtected { get; set; } = "";
    public string SecContactEmail { get; set; } = "";
    public string OpenAiModel { get; set; } = "gpt-5.6-sol";
    public string OpenAiReasoningEffort { get; set; } = "medium";
    public bool OpenAiAutoSummarize { get; set; } = true;
    public double OpenAiMonthlyBudgetUsd { get; set; } = 25;
    public double XMonthlyBudgetUsd { get; set; } = 100;
    public int MinimumInfluencerFollowers { get; set; } = 10000;
    public int MaxXResults { get; set; } = 25;
    public double ScanIntervalSeconds { get; set; } = 2;
    public int RefreshIntervalSeconds { get; set; } = 120;
    public int SidebarWidth { get; set; } = 460;
    public bool AlwaysOnTop { get; set; } = true;
    [JsonIgnore] public string XBearerToken => SettingsService.Unprotect(XBearerTokenProtected);
    [JsonIgnore] public string BenzingaApiKey => SettingsService.Unprotect(BenzingaApiKeyProtected);
    [JsonIgnore] public string OpenAiApiKey => SettingsService.Unprotect(OpenAiApiKeyProtected);
}

public sealed record TickerEntry(string Ticker, long Cik, string Title);
public sealed record TickerCandidate(string Ticker, double Confidence, string Reason, string Company);
public sealed record ProviderError(string Provider, string Message);
public sealed record XPost(string Text, string CreatedAt, string Username, string DisplayName, string Category, int InfluenceScore, long Followers, bool Trusted, string Classification, string Url);
public sealed record NewsItem(string Title, string Summary, string Author, string CreatedAt, string Url);
public sealed record FilingItem(string Form, string FilingDate, string ReportDate, string Description, string Accession, string Url, string Excerpt);
public sealed record InsiderItem(string Owner, string Transaction, string Date, double? Shares, double? PricePerShare, double? EstimatedValue, string Url, string Notes = "");
public sealed record RatingItem(string Date, string Action, string Firm, string Analyst, string RatingPrior, string RatingCurrent, string PricePrior, string PriceCurrent, string Url);
public sealed record UsageInfo(double EstimatedUsd, double MonthlyLimit, string Month, bool HasEstimate = true);
public sealed record SourceCitation(string Id, string Title, string Date, string Url);

public sealed class MarketBundle
{
    public string Ticker { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<XPost> XPosts { get; } = [];
    public List<NewsItem> News { get; } = [];
    public List<FilingItem> Filings { get; } = [];
    public List<InsiderItem> Insiders { get; } = [];
    public List<RatingItem> Ratings { get; } = [];
    public List<ProviderError> Errors { get; } = [];
    public void AddError(string provider, string message) { lock (Errors) Errors.Add(new(provider, message)); }
    public UsageInfo XUsage { get; set; } = new(0, 0, DateTime.UtcNow.ToString("yyyy-MM"));
    public UsageInfo AiUsage { get; set; } = new(0, 0, DateTime.UtcNow.ToString("yyyy-MM"));
    public AiSummaryResult? AiSummary { get; set; }
}

public sealed class AiSummaryResult
{
    public string Model { get; set; } = "";
    public string GeneratedAt { get; set; } = "";
    public string SourceHash { get; set; } = "";
    public bool FromCache { get; set; }
    public List<SourceCitation> Sources { get; set; } = [];
    public AiSummary Summary { get; set; } = new();
}

public sealed class AiSummary
{
    [JsonPropertyName("overview")] public string Overview { get; set; } = "";
    [JsonPropertyName("market_tone")] public string MarketTone { get; set; } = "insufficient_data";
    [JsonPropertyName("confidence")] public string Confidence { get; set; } = "low";
    [JsonPropertyName("key_takeaways")] public List<AiBullet> KeyTakeaways { get; set; } = [];
    [JsonPropertyName("catalysts")] public List<AiBullet> Catalysts { get; set; } = [];
    [JsonPropertyName("risks")] public List<AiBullet> Risks { get; set; } = [];
    [JsonPropertyName("sec_and_insiders")] public List<AiBullet> SecAndInsiders { get; set; } = [];
    [JsonPropertyName("sentiment_and_analysts")] public List<AiBullet> SentimentAndAnalysts { get; set; } = [];
    [JsonPropertyName("data_gaps")] public List<string> DataGaps { get; set; } = [];
    [JsonPropertyName("disclaimer")] public string Disclaimer { get; set; } = "";
}

public sealed class AiBullet
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("source_ids")] public List<string> SourceIds { get; set; } = [];
}
