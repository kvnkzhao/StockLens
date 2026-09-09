namespace StockLens;

internal static class MarketFormatting
{
    internal static string SourceUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" ? uri.AbsoluteUri : "";

    internal static string InsiderDetails(InsiderItem item)
    {
        var shares = item.Shares is double count ? $"{count:N0} shares" : "Shares not reported";
        var price = item.PricePerShare is double value ? $"USD ${value:N2} per share" : "Price not reported";
        var total = item.EstimatedValue is double amount ? $"approx. USD ${amount:N0}" : "Value unavailable";
        return $"{shares} · {price} · {total} · {item.Date}";
    }
}
