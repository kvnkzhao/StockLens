using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace StockLens;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService;
    private AppSettings _settings;
    private readonly ScreenOcrService _ocr = new();
    private readonly TickerDetector _detector = new();
    private readonly MarketDataService _market;
    private readonly DispatcherTimer _scanTimer = new();
    private bool _paused, _manual, _scanBusy, _fetchBusy;
    private string _currentTicker = "", _lastCandidate = "";
    private int _candidateCount;
    private DateTimeOffset _lastFetch = DateTimeOffset.MinValue;
    private CancellationTokenSource _closing = new();

    public MainWindow(SettingsService settingsService, AppSettings settings)
    {
        InitializeComponent();
        _settingsService = settingsService; _settings = settings; _market = new(_detector);
        Width = settings.SidebarWidth; Topmost = settings.AlwaysOnTop;
        var work = SystemParameters.WorkArea; Height = Math.Max(620, work.Height - 24); Left = Math.Max(work.Left, work.Right - Width - 12); Top = work.Top + 12;
        _scanTimer.Interval = TimeSpan.FromSeconds(settings.ScanIntervalSeconds);
        _scanTimer.Tick += ScanTimer_Tick;
        Loaded += (_, _) => { _scanTimer.Start(); ScanStatus.Text = _ocr.Available ? "SCANNING" : "OCR UNAVAILABLE"; };
        Closed += (_, _) => { _scanTimer.Stop(); _closing.Cancel(); _closing.Dispose(); };
    }

    private async void ScanTimer_Tick(object? sender, EventArgs e)
    {
        if (_paused || _manual || _scanBusy) return;
        _scanBusy = true;
        try
        {
            var capture = await _ocr.ScanAsync(_closing.Token);
            if (capture is null) { DetectionText.Text = _ocr.Available ? "Focus TradingView or another window containing a ticker." : "Windows OCR is unavailable. Install an English OCR language capability."; return; }
            var candidates = _detector.Detect(capture.Text, capture.WindowTitle);
            if (candidates.Count == 0) { DetectionText.Text = $"Scanning {Shorten(capture.WindowTitle, 52)} — no confirmed ticker"; _candidateCount = 0; _lastCandidate = ""; return; }
            var best = candidates[0];
            if (_lastCandidate == best.Ticker) _candidateCount++; else { _lastCandidate = best.Ticker; _candidateCount = 1; }
            DetectionText.Text = $"Saw {best.Ticker} via {best.Reason} ({best.Confidence:P0}) — {_candidateCount}/2 confirmations";
            if (_candidateCount >= 2 && best.Ticker != _currentTicker) await OpenTickerAsync(best.Ticker, false);
            else if (_currentTicker.Length > 0 && DateTimeOffset.UtcNow - _lastFetch > TimeSpan.FromSeconds(_settings.RefreshIntervalSeconds)) await FetchAsync(_currentTicker);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ScanStatus.Text = "OCR ERROR"; DetectionText.Text = ex.Message; }
        finally { _scanBusy = false; }
    }

    private async Task OpenTickerAsync(string ticker, bool manual)
    {
        ticker = TickerDetector.Normalize(ticker);
        if (ticker.Length == 0) { DetectionText.Text = "Enter a valid ticker such as NVDA."; return; }
        _manual = manual; _currentTicker = ticker; TickerText.Text = ticker; CompanyText.Text = "Loading…";
        ScanStatus.Text = manual ? "MANUAL TICKER" : "SCANNING";
        await FetchAsync(ticker);
    }

    private async Task FetchAsync(string ticker)
    {
        if (_fetchBusy) return;
        _fetchBusy = true; ShowLoading(ticker);
        try { Render(await _market.FetchAsync(ticker, _settings, _closing.Token)); _lastFetch = DateTimeOffset.UtcNow; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError(SummaryPanel, "StockLens", ex.Message); FooterStatus.Text = "Could not load market data"; }
        finally { _fetchBusy = false; }
    }

    private void Render(MarketBundle bundle)
    {
        foreach (var panel in Panels()) panel.Children.Clear();
        TickerText.Text = bundle.Ticker; CompanyText.Text = bundle.CompanyName;
        var errors = bundle.Errors.ToDictionary(x => x.Provider, x => x.Message);
        RenderSummary(bundle, errors);
        if (errors.TryGetValue("X", out var xError)) ShowError(XPanel, "X", xError);
        foreach (var x in bundle.XPosts) AddCard(XPanel, x.DisplayName, $"@{x.Username} · {Compact(x.Followers)} followers · score {x.InfluenceScore}/100\n{x.Classification}", x.Text, x.Category, x.Url);
        if (bundle.XPosts.Count == 0 && !errors.ContainsKey("X")) AddEmpty(XPanel, "No qualifying influential posts found");
        if (errors.TryGetValue("Benzinga", out var bzError)) { ShowError(NewsPanel, "Benzinga", bzError); ShowError(RatingsPanel, "Benzinga", bzError); }
        foreach (var n in bundle.News) AddCard(NewsPanel, n.Title, $"{n.Author} · {FormatDate(n.CreatedAt)}", n.Summary, "News", n.Url);
        if (bundle.News.Count == 0 && !errors.ContainsKey("Benzinga")) AddEmpty(NewsPanel, "No recent headlines returned");
        if (errors.TryGetValue("SEC", out var secError)) ShowError(SecPanel, "SEC", secError);
        AddHeading(SecPanel, "Insider purchases and sales");
        foreach (var i in bundle.Insiders) AddCard(SecPanel, i.Owner, $"{Compact(i.Shares)} shares at USD ${i.PricePerShare:N2} · approx. ${i.EstimatedValue:N0} · {i.Date}", "", i.Transaction, i.Url, i.Transaction == "Purchase" ? "#226A49" : "#7A3E46");
        AddHeading(SecPanel, "Recent filings");
        foreach (var f in bundle.Filings) AddCard(SecPanel, string.IsNullOrWhiteSpace(f.Description) ? "SEC filing" : f.Description, $"Filed {f.FilingDate} · report {f.ReportDate}", "", f.Form, f.Url, "#594B86");
        foreach (var r in bundle.Ratings) AddCard(RatingsPanel, string.IsNullOrWhiteSpace(r.Analyst) ? r.Firm : $"{r.Firm} — {r.Analyst}", $"{r.RatingPrior} → {r.RatingCurrent} · target ${r.PricePrior} → ${r.PriceCurrent} · {r.Date}", "", r.Action, r.Url, r.Action == "Upgrades" ? "#226A49" : "#7A3E46");
        FooterStatus.Text = $"Updated {bundle.GeneratedAt.ToLocalTime():dd MMM, h:mm tt}";
        UsageText.Text = $"AI ${bundle.AiUsage.EstimatedUsd:N2}/${bundle.AiUsage.MonthlyLimit:N0} · X ${bundle.XUsage.EstimatedUsd:N2}/${bundle.XUsage.MonthlyLimit:N0}";
    }

    private void RenderSummary(MarketBundle bundle, Dictionary<string, string> errors)
    {
        if (errors.TryGetValue("OpenAI", out var error)) { ShowError(SummaryPanel, "OpenAI summary", error); return; }
        if (bundle.AiSummary is null) { AddEmpty(SummaryPanel, "AI summary disabled or unavailable"); return; }
        var result = bundle.AiSummary; var summary = result.Summary;
        AddCard(SummaryPanel, summary.Overview, $"{result.Model} · {summary.Confidence} confidence · {(result.FromCache ? "source data unchanged" : "new source data")}", "", summary.MarketTone);
        AddBullets("Key takeaways", summary.KeyTakeaways); AddBullets("Potential catalysts", summary.Catalysts); AddBullets("Risks and cautions", summary.Risks); AddBullets("SEC filings and insiders", summary.SecAndInsiders); AddBullets("Social and analyst view", summary.SentimentAndAnalysts);
        if (summary.DataGaps.Count > 0) { AddHeading(SummaryPanel, "Data gaps"); AddCard(SummaryPanel, "What may be missing", "", string.Join("\n• ", summary.DataGaps), "Check sources"); }
        AddCard(SummaryPanel, "AI-generated overview", "", summary.Disclaimer, "Not financial advice", "", "#553B65");
        void AddBullets(string heading, List<AiBullet> bullets) { if (bullets.Count == 0) return; AddHeading(SummaryPanel, heading); foreach (var b in bullets) AddCard(SummaryPanel, b.Text, "Sources: " + string.Join(", ", b.SourceIds)); }
    }

    private IEnumerable<StackPanel> Panels() => [SummaryPanel, XPanel, NewsPanel, SecPanel, RatingsPanel];
    private void ShowLoading(string ticker) { FooterStatus.Text = $"Loading {ticker}…"; foreach (var p in Panels()) { p.Children.Clear(); AddCard(p, $"Loading {ticker} data…", "", "", "Please wait"); } }
    private static void AddEmpty(Panel panel, string text) => AddCard(panel, text, "", "", "No results", "", "#384553");
    private static void ShowError(Panel panel, string provider, string message) => AddCard(panel, $"{provider} unavailable", "", message, "Configuration or API error", "", "#793541");
    private static void AddHeading(Panel panel, string text) { panel.Children.Add(new TextBlock { Text = text.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brush("#748493"), Margin = new Thickness(9, 11, 9, 4) }); }
    private static void AddCard(Panel panel, string title, string metadata = "", string body = "", string badge = "", string url = "", string badgeColor = "#255B45")
    {
        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(badge)) { var badgeText = new TextBlock { Text = badge.ToUpperInvariant(), FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }; stack.Children.Add(new Border { Background = Brush(badgeColor), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 0, 7), Child = badgeText }); }
        stack.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush("#F2F5F7") });
        if (!string.IsNullOrWhiteSpace(metadata)) stack.Children.Add(new TextBlock { Text = metadata, TextWrapping = TextWrapping.Wrap, FontSize = 10, Foreground = Brush("#82909E"), Margin = new Thickness(0, 4, 0, 0) });
        if (!string.IsNullOrWhiteSpace(body)) stack.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Brush("#C4CED7"), LineHeight = 17, Margin = new Thickness(0, 8, 0, 0) });
        if (!string.IsNullOrWhiteSpace(url)) { var button = new Button { Content = "Open source ›", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 0), Tag = url }; button.Click += (_, _) => Process.Start(new ProcessStartInfo((string)button.Tag) { UseShellExecute = true }); stack.Children.Add(button); }
        panel.Children.Add(new Border { Background = Brush("#111820"), BorderBrush = Brush("#263442"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Margin = new Thickness(6, 4, 6, 4), Padding = new Thickness(12, 10, 12, 10), Child = stack });
    }
    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    private static string Compact(double n) => n >= 1e9 ? $"{n / 1e9:0.#}B" : n >= 1e6 ? $"{n / 1e6:0.#}M" : n >= 1e3 ? $"{n / 1e3:0.#}K" : $"{n:0}";
    private static string FormatDate(string text) => DateTimeOffset.TryParse(text, out var d) ? d.ToLocalTime().ToString("dd MMM, h:mm tt", CultureInfo.CurrentCulture) : text;
    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + "…";

    private void Pause_Click(object sender, RoutedEventArgs e) { _paused = !_paused; PauseButton.Content = _paused ? "Resume" : "Pause"; ScanStatus.Text = _paused ? "PAUSED" : _manual ? "MANUAL TICKER" : "SCANNING"; }
    private async void Refresh_Click(object sender, RoutedEventArgs e) { if (_currentTicker.Length > 0) await FetchAsync(_currentTicker); }
    private async void ManualOpen_Click(object sender, RoutedEventArgs e) => await OpenTickerAsync(ManualTicker.Text, true);
    private async void ManualTicker_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) await OpenTickerAsync(ManualTicker.Text, true); }
    private void UseAuto_Click(object sender, RoutedEventArgs e) { _manual = false; ManualTicker.Clear(); ScanStatus.Text = _paused ? "PAUSED" : "SCANNING"; DetectionText.Text = "Automatic ticker detection resumed."; }
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_settingsService, _settings) { Owner = this };
        if (dialog.ShowDialog() == true) { _settings = _settingsService.Load(); Topmost = _settings.AlwaysOnTop; _scanTimer.Interval = TimeSpan.FromSeconds(_settings.ScanIntervalSeconds); DetectionText.Text = "Settings saved."; }
    }
}
