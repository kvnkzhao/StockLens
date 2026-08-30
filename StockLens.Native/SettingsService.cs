using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StockLens;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public static string RootPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StockLens");
    public static string SettingsPath => Path.Combine(RootPath, "native-settings.json");

    public AppSettings LoadOrMigrate()
    {
        Directory.CreateDirectory(RootPath);
        if (File.Exists(SettingsPath)) return Load();
        var migrated = MigratePowerShellSettings();
        Save(migrated);
        return migrated;
    }

    public AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new(); }
        catch { return new(); }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(RootPath);
        var temporary = SettingsPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporary, SettingsPath, true);
    }

    public static string Protect(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var encrypted = ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(encrypted);
    }

    public static string Unprotect(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            byte[] encrypted;
            Encoding encoding;
            if (value.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                encrypted = Convert.FromBase64String(value[6..]);
                encoding = System.Text.Encoding.UTF8;
            }
            else
            {
                encrypted = Convert.FromHexString(value);
                // Windows PowerShell's ConvertFrom-SecureString serializes the
                // DPAPI plaintext as UTF-16LE, while the native app uses UTF-8.
                encoding = System.Text.Encoding.Unicode;
            }
            return encoding.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser)).TrimEnd('\0');
        }
        catch { return ""; }
    }

    private static AppSettings MigratePowerShellSettings()
    {
        var result = new AppSettings();
        var legacyPath = Path.Combine(RootPath, "settings.json");
        if (!File.Exists(legacyPath)) return result;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(legacyPath));
            var root = doc.RootElement;
            string Text(string name) => root.TryGetProperty(name, out var p) ? p.GetString() ?? "" : "";
            double Number(string name, double fallback) => root.TryGetProperty(name, out var p) && p.TryGetDouble(out var value) ? value : fallback;
            int Integer(string name, int fallback) => root.TryGetProperty(name, out var p) && p.TryGetInt32(out var value) ? value : fallback;
            bool Boolean(string name, bool fallback) => root.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : fallback;
            result.XBearerTokenProtected = ReprotectLegacy(Text("xBearerTokenProtected"));
            result.BenzingaApiKeyProtected = ReprotectLegacy(Text("benzingaApiKeyProtected"));
            result.OpenAiApiKeyProtected = ReprotectLegacy(Text("openAiApiKeyProtected"));
            result.SecContactEmail = Text("secContactEmail");
            result.OpenAiModel = string.IsNullOrWhiteSpace(Text("openAiModel")) ? result.OpenAiModel : Text("openAiModel");
            result.OpenAiMonthlyBudgetUsd = Number("openAiMonthlyBudgetUsd", result.OpenAiMonthlyBudgetUsd);
            result.XMonthlyBudgetUsd = Number("xMonthlyBudgetUsd", result.XMonthlyBudgetUsd);
            result.MinimumInfluencerFollowers = Integer("minimumInfluencerFollowers", result.MinimumInfluencerFollowers);
            result.MaxXResults = Integer("maxXResults", result.MaxXResults);
            result.ScanIntervalSeconds = Number("scanIntervalSeconds", result.ScanIntervalSeconds);
            result.RefreshIntervalSeconds = Integer("refreshIntervalSeconds", result.RefreshIntervalSeconds);
            result.SidebarWidth = Integer("sidebarWidth", result.SidebarWidth);
            result.AlwaysOnTop = Boolean("alwaysOnTop", result.AlwaysOnTop);
            result.FirstRunComplete = !string.IsNullOrWhiteSpace(result.SecContactEmail) || !string.IsNullOrWhiteSpace(result.XBearerTokenProtected);
        }
        catch { }
        return result;
    }

    private static string ReprotectLegacy(string value)
    {
        var clear = Unprotect(value);
        return string.IsNullOrWhiteSpace(clear) ? "" : Protect(clear);
    }
}
