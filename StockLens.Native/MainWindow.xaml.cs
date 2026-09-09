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
    private readonly List<DetectionObservation> _recentDetections = [];
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _fetchCancellation;
    private bool _paused, _manual, _scanBusy;
    private string _currentTicker = "";
    private int _scanCycle;
    private readonly RefreshGate _refreshGate = new();
    private string _displayedTicker = "";

    public MainWindow(SettingsService settingsService, AppSettings settings)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _settings = settings;
        _market = new MarketDataService(_detector);
        Width = settings.SidebarWidth;
        Topmost = settings.AlwaysOnTop;
        var work = SystemParameters.WorkArea;
        Height = Math.Max(660, work.Height - 24);
        Left = Math.Max(work.Left, work.Right - Width - 12);
        Top = work.Top + 12;
        _scanTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(settings.ScanIntervalSeconds, 1, 10));
        _scanTimer.Tick += ScanTimer_Tick;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        RenderWelcome();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowAppearance.ApplyDark(this);
        _scanTimer.Start();
        if (_ocr.Available) SetScanState("SCANNING", ScanVisualState.Active);
        else SetScanState("OCR OFF", ScanVisualState.Error);
        _ = WarmTickerIndexAsync();
        _ = ScanOnceAsync(force: true);
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _scanTimer.Stop();
        _closing.Cancel();
        _fetchCancellation?.Cancel();
        _fetchCancellation?.Dispose();
        _closing.Dispose();
    }

    private async Task WarmTickerIndexAsync()
    {
        try
        {
            var count = await _market.WarmupTickerIndexAsync(_settings, _closing.Token);
            if (_currentTicker.Length == 0) FooterStatus.Text = $"{count:N0} US symbols ready";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Write("SEC", "Ticker-index warm-up failed", ex);
            if (_currentTicker.Length == 0) FooterStatus.Text = $"Using {_detector.Index.Count:N0} cached symbols";
        }
    }

    private async void ScanTimer_Tick(object? sender, EventArgs e)
    {
        // Manual selection and Pause affect OCR, not the freshness of the selected stock.
        if (!_closing.IsCancellationRequested && _refreshGate.IsDue(_currentTicker, DateTimeOffset.UtcNow))
            _ = FetchAsync(_currentTicker);
        await ScanOnceAsync();
    }

    private async Task ScanOnceAsync(bool force = false)
    {
        if ((!force && (_paused || _manual)) || _scanBusy || _closing.IsCancellationRequested) return;
        _scanBusy = true;
        try
        {
            var includeFullWindow = force || ++_scanCycle % 4 == 0;
            var capture = await _ocr.ScanAsync(includeFullWindow, _closing.Token);
            if (capture is null)
            {
                DetectionText.Text = _ocr.Available
                    ? "Click TradingView once, then StockLens will keep following that window."
                    : "Windows OCR is unavailable. Add the English OCR language capability in Windows Settings.";
                return;
            }

            var candidates = _detector.Detect(capture);
            PruneDetections();
            if (candidates.Count == 0)
            {
                _recentDetections.Clear();
                DetectionText.Text = $"Scanning {FriendlyAppName(capture)} · no reliable ticker yet";
                return;
            }

            var best = candidates[0];
            var ambiguous = candidates.Count > 1 && best.Confidence - candidates[1].Confidence < .06;
            if (ambiguous)
            {
                _recentDetections.Clear();
                DetectionText.Text = $"Ignoring an uncertain read: {best.Ticker} or {candidates[1].Ticker} · keeping {_currentTicker.DefaultIfEmpty("current symbol")}";
                return;
            }
            if (best.Confidence < .80)
            {
                _recentDetections.Clear();
                DetectionText.Text = $"Possible {best.Ticker} in {FriendlyAppName(capture)}, but confidence is too low ({best.Confidence:P0})";
                return;
            }

            if (_recentDetections.Count > 0 && _recentDetections[^1].Ticker != best.Ticker)
                _recentDetections.Clear();
            _recentDetections.Add(new DetectionObservation(best.Ticker, best.Confidence, DateTimeOffset.UtcNow));
            var confirmations = _recentDetections.Count(item => item.Ticker.Equals(best.Ticker, StringComparison.OrdinalIgnoreCase));
            DetectionText.Text = $"{best.Ticker} · {best.Reason} · {confirmations}/2 checks · {capture.CaptureMethod}";
            AppLog.Write("Detect", $"Candidate={best.Ticker}, confidence={best.Confidence:F2}, reason={best.Reason}, confirmations={confirmations}, app={capture.ProcessName}");

            if (best.Ticker == _currentTicker)
            {
                return;
            }
            if (confirmations >= 2)
            {
                _recentDetections.Clear();
                await OpenTickerAsync(best.Ticker, manual: false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetScanState("OCR ERROR", ScanVisualState.Error);
            DetectionText.Text = ex.Message;
            AppLog.Write("OCR", "Automatic scan failed", ex);
        }
        finally { _scanBusy = false; }
    }

    private void PruneDetections()
    {
        var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(Math.Max(10, _settings.ScanIntervalSeconds * 5));
        _recentDetections.RemoveAll(item => item.SeenAt < cutoff);
    }

    private Task OpenTickerAsync(string ticker, bool manual)
    {
        ticker = TickerDetector.Normalize(ticker);
        if (ticker.Length == 0)
        {
            DetectionText.Text = "Enter a valid ticker such as NVDA.";
            return Task.CompletedTask;
        }
        _manual = manual;
        _currentTicker = ticker;
        _recentDetections.Clear();
        TickerText.Text = ticker;
        if (_displayedTicker != ticker) CompanyText.Text = "Loading market data…";
        SetScanState(manual ? "MANUAL" : "SCANNING", manual ? ScanVisualState.Manual : ScanVisualState.Active);
        _ = FetchAsync(ticker);
        return Task.CompletedTask;
    }

    private async Task FetchAsync(string ticker)
    {
        ticker = TickerDetector.Normalize(ticker);
        if (ticker.Length == 0 || _closing.IsCancellationRequested || !_refreshGate.TryBegin(ticker, out var version)) return;
        _fetchCancellation?.Cancel();
        _fetchCancellation?.Dispose();
        _fetchCancellation = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var token = _fetchCancellation.Token;
        if (_displayedTicker == ticker) FooterStatus.Text = $"Refreshing {ticker}…";
        else ShowLoading(ticker);
        var nextDelay = TimeSpan.FromSeconds(30);
        try
        {
            var bundle = await _market.FetchAsync(ticker, _settings, token);
            if (token.IsCancellationRequested || !_refreshGate.IsCurrent(version) || ticker != _currentTicker) return;
            Render(bundle);
            _displayedTicker = ticker;
            nextDelay = TimeSpan.FromSeconds(Math.Clamp(_settings.RefreshIntervalSeconds, 10, 3600));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_refreshGate.IsCurrent(version)) return;
            ShowError(SummaryPanel, "StockLens", ex.Message);
            FooterStatus.Text = "Could not load market data";
            AppLog.Write("Market", $"Could not load {ticker}", ex);
        }
        finally { _refreshGate.Complete(version, DateTimeOffset.UtcNow, nextDelay); }
    }

    private void RenderWelcome()
    {
        foreach (var panel in Panels()) panel.Children.Clear();
        AddCard(SummaryPanel, "Focus a chart to begin", "Works with TradingView Desktop and other visible Windows apps", "StockLens reads the chart header locally, confirms the ticker twice, then loads your market brief.", "AUTO SCAN");
        AddCard(SummaryPanel, "Prefer manual control?", "Type a ticker above and select Open", "Use Auto whenever you want StockLens to resume following the chart on screen.", "TIP", "", "#31557D");
        AddEmpty(XPanel, "Influential X posts will appear here");
        AddEmpty(NewsPanel, "Major company headlines will appear here");
        AddEmpty(SecPanel, "SEC filings and insider trades will appear here");
        AddEmpty(RatingsPanel, "Analyst upgrades and downgrades will appear here");
    }

    private void Render(MarketBundle bundle)
    {
        foreach (var panel in Panels()) panel.Children.Clear();
        TickerText.Text = bundle.Ticker;
        CompanyText.Text = bundle.CompanyName;
        var errors = bundle.Errors.GroupBy(item => item.Provider).ToDictionary(group => group.Key, group => string.Join("\n", group.Select(item => item.Message).Distinct()));
        RenderSummary(bundle, errors);
        if (errors.TryGetValue("X", out var xError)) ShowError(XPanel, "X", xError);
        foreach (var post in bundle.XPosts) AddCard(XPanel, post.DisplayName, $"@{post.Username} · {Compact(post.Followers)} followers · influence {post.InfluenceScore}/100\n{post.Classification}", post.Text, post.Category, post.Url);
        if (bundle.XPosts.Count == 0 && !errors.ContainsKey("X")) AddEmpty(XPanel, "No qualifying influential posts found");
        if (errors.TryGetValue("Benzinga", out var benzingaError)) { ShowError(NewsPanel, "Benzinga", benzingaError); ShowError(RatingsPanel, "Benzinga", benzingaError); }
        foreach (var news in bundle.News) AddCard(NewsPanel, news.Title, $"{news.Author} · {FormatDate(news.CreatedAt)}", news.Summary, "NEWS", news.Url, "#31557D");
        if (bundle.News.Count == 0 && !errors.ContainsKey("Benzinga")) AddEmpty(NewsPanel, "No recent headlines returned");
        if (errors.TryGetValue("SEC", out var secError)) ShowError(SecPanel, "SEC", secError);
        AddHeading(SecPanel, "Insider purchases and sales");
        foreach (var insider in bundle.Insiders) AddCard(SecPanel, insider.Owner, MarketFormatting.InsiderDetails(insider), insider.Notes, insider.Transaction, insider.Url, insider.Transaction == "Purchase" ? "#226A55" : "#7A3547");
        AddHeading(SecPanel, "Recent filings");
        foreach (var filing in bundle.Filings) AddCard(SecPanel, string.IsNullOrWhiteSpace(filing.Description) ? "SEC filing" : filing.Description, $"Filed {filing.FilingDate} · report {filing.ReportDate}", filing.Excerpt, filing.Form, filing.Url, "#524889");
        foreach (var rating in bundle.Ratings) AddCard(RatingsPanel, string.IsNullOrWhiteSpace(rating.Analyst) ? rating.Firm : $"{rating.Firm} — {rating.Analyst}", $"{rating.RatingPrior} → {rating.RatingCurrent} · target ${rating.PricePrior} → ${rating.PriceCurrent} · {rating.Date}", "", rating.Action, rating.Url, rating.Action == "Upgrades" ? "#226A55" : "#7A3547");
        FooterStatus.Text = $"Updated {bundle.GeneratedAt.ToLocalTime():dd MMM, h:mm tt}";
        var aiUsage = bundle.AiUsage.HasEstimate ? $"AI ~${bundle.AiUsage.EstimatedUsd:N2}/${bundle.AiUsage.MonthlyLimit:N0}" : "AI usage unavailable";
        UsageText.Text = $"{aiUsage} · X ~${bundle.XUsage.EstimatedUsd:N2}/${bundle.XUsage.MonthlyLimit:N0}";
    }

    private void RenderSummary(MarketBundle bundle, Dictionary<string, string> errors)
    {
        if (errors.TryGetValue("OpenAI", out var error)) { ShowError(SummaryPanel, "OpenAI summary", error); return; }
        if (bundle.AiSummary is null) { AddEmpty(SummaryPanel, "AI summary disabled or unavailable"); return; }
        var result = bundle.AiSummary;
        var summary = result.Summary;
        AddCard(SummaryPanel, summary.Overview, $"{result.Model} · {summary.Confidence} confidence · {(result.FromCache ? "source data unchanged" : "new source data")}", "", summary.MarketTone);
        AddBullets("Key takeaways", summary.KeyTakeaways);
        AddBullets("Potential catalysts", summary.Catalysts);
        AddBullets("Risks and cautions", summary.Risks);
        AddBullets("SEC filings and insiders", summary.SecAndInsiders);
        AddBullets("Social and analyst view", summary.SentimentAndAnalysts);
        if (summary.DataGaps.Count > 0) { AddHeading(SummaryPanel, "Data gaps"); AddCard(SummaryPanel, "What may be missing", "", "• " + string.Join("\n• ", summary.DataGaps), "CHECK SOURCES"); }
        AddCard(SummaryPanel, "AI-generated overview", "", summary.Disclaimer, "NOT FINANCIAL ADVICE", "", "#553B65");

        void AddBullets(string heading, List<AiBullet> bullets)
        {
            if (bullets.Count == 0) return;
            AddHeading(SummaryPanel, heading);
            foreach (var bullet in bullets)
            {
                var card = AddCard(SummaryPanel, bullet.Text);
                foreach (var id in bullet.SourceIds.Distinct())
                {
                    var source = result.Sources.FirstOrDefault(item => item.Id == id);
                    if (source is null) continue;
                    var label = $"{id} · {source.Title} · {FormatDate(source.Date)}";
                    if (MarketFormatting.SourceUrl(source.Url).Length > 0) AddSourceButton(card, label, source.Url);
                    else card.Children.Add(new TextBlock { Text = label + " (link unavailable)", TextWrapping = TextWrapping.Wrap, FontSize = 10, Foreground = ResourceBrush("MutedBrush", "#71839B"), Margin = new Thickness(0, 8, 0, 0) });
                }
            }
        }
    }

    private IEnumerable<StackPanel> Panels() => [SummaryPanel, XPanel, NewsPanel, SecPanel, RatingsPanel];

    private void ShowLoading(string ticker)
    {
        FooterStatus.Text = $"Loading {ticker}…";
        foreach (var panel in Panels())
        {
            panel.Children.Clear();
            AddCard(panel, $"Loading {ticker}", "Collecting current sources", "", "PLEASE WAIT");
        }
    }

    private static void AddEmpty(Panel panel, string text) => AddCard(panel, text, "", "", "NO RESULTS", "", "#34465C");
    private static void ShowError(Panel panel, string provider, string message) => AddCard(panel, $"{provider} unavailable", "", message, "CHECK SETTINGS", "", "#793541");

    private static void AddHeading(Panel panel, string text)
    {
        panel.Children.Add(new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = ResourceBrush("MutedBrush", "#71839B"),
            Margin = new Thickness(5, 13, 5, 5)
        });
    }

    private static StackPanel AddCard(Panel panel, string title, string metadata = "", string body = "", string badge = "", string url = "", string badgeColor = "#255B49")
    {
        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(badge))
        {
            var badgeText = new TextBlock { Text = badge.ToUpperInvariant(), FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            stack.Children.Add(new Border { Background = ColorBrush(badgeColor), CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 0, 8), Child = badgeText });
        }
        stack.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = ResourceBrush("TextBrush", "#F3F7FC") });
        if (!string.IsNullOrWhiteSpace(metadata)) stack.Children.Add(new TextBlock { Text = metadata, TextWrapping = TextWrapping.Wrap, FontSize = 10, Foreground = ResourceBrush("MutedBrush", "#71839B"), Margin = new Thickness(0, 5, 0, 0) });
        if (!string.IsNullOrWhiteSpace(body)) stack.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = ResourceBrush("SecondaryTextBrush", "#B2C0D1"), LineHeight = 17, Margin = new Thickness(0, 9, 0, 0) });
        if (MarketFormatting.SourceUrl(url).Length > 0) AddSourceButton(stack, "Open source  ›", url);
        panel.Children.Add(new Border
        {
            Background = ResourceBrush("SurfaceBrush", "#0E1726"),
            BorderBrush = ResourceBrush("BorderBrush", "#20314A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(14, 12, 14, 12),
            Child = stack
        });
        return stack;
    }

    private static void AddSourceButton(Panel panel, string label, string url)
    {
        var safeUrl = MarketFormatting.SourceUrl(url);
        if (safeUrl.Length == 0) return;
        var button = new Button
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(-3, 9, 0, -3),
            ToolTip = safeUrl, Style = Application.Current.TryFindResource("GhostButtonStyle") as Style
        };
        button.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                AppLog.Write("Source", "Could not open source link", ex);
                MessageBox.Show("Could not open the source in your browser.", "StockLens", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        };
        panel.Children.Add(button);
    }

    private void SetScanState(string text, ScanVisualState state)
    {
        ScanStatus.Text = text;
        var (foregroundKey, tintKey, fallback, tintFallback) = state switch
        {
            ScanVisualState.Error => ("DangerBrush", "DangerTintBrush", "#FF7E8B", "#44242E"),
            ScanVisualState.Paused => ("WarningBrush", "WarningTintBrush", "#F2C76E", "#40351E"),
            ScanVisualState.Manual => ("AccentBrush", "AccentTintBrush", "#6296FF", "#243A61"),
            _ => ("PositiveBrush", "PositiveTintBrush", "#4AD99B", "#173B34")
        };
        var foreground = ResourceBrush(foregroundKey, fallback);
        ScanStatus.Foreground = foreground;
        ScanDot.Fill = foreground;
        ScanStatusPill.Background = ResourceBrush(tintKey, tintFallback);
    }

    private static SolidColorBrush ResourceBrush(string key, string fallback) => Application.Current.TryFindResource(key) as SolidColorBrush ?? ColorBrush(fallback);
    private static SolidColorBrush ColorBrush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    private static string Compact(double value) => value >= 1e9 ? $"{value / 1e9:0.#}B" : value >= 1e6 ? $"{value / 1e6:0.#}M" : value >= 1e3 ? $"{value / 1e3:0.#}K" : $"{value:0}";
    private static string FormatDate(string text) => DateTimeOffset.TryParse(text, out var date) ? date.ToLocalTime().ToString("dd MMM, h:mm tt", CultureInfo.CurrentCulture) : text;
    private static string FriendlyAppName(OcrCapture capture) => capture.ProcessName.Equals("TradingView", StringComparison.OrdinalIgnoreCase) ? "TradingView" : capture.ProcessName;

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseButton.Content = _paused ? "Resume" : "Pause";
        SetScanState(_paused ? "PAUSED" : _manual ? "MANUAL" : "SCANNING", _paused ? ScanVisualState.Paused : _manual ? ScanVisualState.Manual : ScanVisualState.Active);
        DetectionText.Text = _paused ? "Automatic screen scanning is paused." : "Automatic screen scanning resumed.";
    }

    private async void ScanNow_Click(object sender, RoutedEventArgs e) => await ScanOnceAsync(force: true);
    private void Refresh_Click(object sender, RoutedEventArgs e) { if (_currentTicker.Length > 0) _ = FetchAsync(_currentTicker); }
    private async void ManualOpen_Click(object sender, RoutedEventArgs e) => await OpenTickerAsync(ManualTicker.Text, manual: true);
    private async void ManualTicker_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) await OpenTickerAsync(ManualTicker.Text, manual: true); }

    private void UseAuto_Click(object sender, RoutedEventArgs e)
    {
        _manual = false;
        _recentDetections.Clear();
        ManualTicker.Clear();
        SetScanState(_paused ? "PAUSED" : "SCANNING", _paused ? ScanVisualState.Paused : ScanVisualState.Active);
        DetectionText.Text = "Automatic ticker detection resumed. Keep TradingView visible.";
        if (!_paused) _ = ScanOnceAsync(force: true);
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_settingsService, _settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _settings = _settingsService.Load();
        Topmost = _settings.AlwaysOnTop;
        _scanTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.ScanIntervalSeconds, 1, 10));
        DetectionText.Text = "Settings saved.";
        _ = WarmTickerIndexAsync();
    }

    private sealed record DetectionObservation(string Ticker, double Confidence, DateTimeOffset SeenAt);
    private enum ScanVisualState { Active, Paused, Manual, Error }
}

internal static class StringExtensions
{
    public static string DefaultIfEmpty(this string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
