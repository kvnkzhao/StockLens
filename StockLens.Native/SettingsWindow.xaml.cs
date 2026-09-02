using System.Globalization;
using System.Windows;

namespace StockLens;

public partial class SettingsWindow : Window
{
    private readonly SettingsService _service;
    private readonly AppSettings _settings;
    private readonly bool _firstRun;

    public SettingsWindow(SettingsService service, AppSettings settings, bool firstRun = false)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowAppearance.ApplyDark(this);
        _service = service;
        _settings = settings;
        _firstRun = firstRun;
        CancelButton.Visibility = firstRun ? Visibility.Collapsed : Visibility.Visible;
        IntroText.Text = firstRun
            ? "Welcome. Existing StockLens settings were imported where possible. Add or confirm the details below—there are no PowerShell prompts."
            : "Update connections and preferences. Leave a secret blank to keep its current value.";
        SecEmailBox.Text = settings.SecContactEmail;
        AutoSummaryBox.IsChecked = settings.OpenAiAutoSummarize;
        AiBudgetBox.Text = settings.OpenAiMonthlyBudgetUsd.ToString(CultureInfo.InvariantCulture);
        XBudgetBox.Text = settings.XMonthlyBudgetUsd.ToString(CultureInfo.InvariantCulture);
        ScanIntervalBox.Text = settings.ScanIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        TopmostBox.IsChecked = settings.AlwaysOnTop;
        if (!string.IsNullOrWhiteSpace(settings.XBearerTokenProtected)) XTokenBox.Password = "••••••••";
        if (!string.IsNullOrWhiteSpace(settings.BenzingaApiKeyProtected)) BenzingaKeyBox.Password = "••••••••";
        if (!string.IsNullOrWhiteSpace(settings.OpenAiApiKeyProtected)) OpenAiKeyBox.Password = "••••••••";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SecEmailBox.Text) && !SecEmailBox.Text.Contains('@'))
        {
            StatusText.Text = "Enter a valid SEC contact email.";
            return;
        }
        if (!double.TryParse(AiBudgetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var aiBudget) || aiBudget < 0 ||
            !double.TryParse(XBudgetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var xBudget) || xBudget < 0 ||
            !double.TryParse(ScanIntervalBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var interval))
        {
            StatusText.Text = "Check the numeric settings.";
            return;
        }

        static bool IsPlaceholder(string value) => value == "••••••••";
        if (!string.IsNullOrWhiteSpace(XTokenBox.Password) && !IsPlaceholder(XTokenBox.Password)) _settings.XBearerTokenProtected = SettingsService.Protect(XTokenBox.Password);
        if (!string.IsNullOrWhiteSpace(BenzingaKeyBox.Password) && !IsPlaceholder(BenzingaKeyBox.Password)) _settings.BenzingaApiKeyProtected = SettingsService.Protect(BenzingaKeyBox.Password);
        if (!string.IsNullOrWhiteSpace(OpenAiKeyBox.Password) && !IsPlaceholder(OpenAiKeyBox.Password)) _settings.OpenAiApiKeyProtected = SettingsService.Protect(OpenAiKeyBox.Password);
        _settings.SecContactEmail = SecEmailBox.Text.Trim();
        _settings.OpenAiAutoSummarize = AutoSummaryBox.IsChecked == true;
        _settings.OpenAiMonthlyBudgetUsd = aiBudget;
        _settings.XMonthlyBudgetUsd = xBudget;
        _settings.ScanIntervalSeconds = Math.Clamp(interval, 1, 10);
        _settings.AlwaysOnTop = TopmostBox.IsChecked == true;
        _settings.FirstRunComplete = true;
        _service.Save(_settings);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
