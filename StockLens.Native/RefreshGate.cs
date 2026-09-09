namespace StockLens;

/// <summary>Coordinates ticker refreshes independently from OCR and manual selection.</summary>
internal sealed class RefreshGate
{
    private string _ticker = "";
    private int _version;
    private bool _busy;
    private DateTimeOffset _nextRefresh = DateTimeOffset.MinValue;

    public bool IsDue(string ticker, DateTimeOffset now) =>
        ticker.Length > 0 && !(_busy && _ticker == ticker) && (ticker != _ticker || now >= _nextRefresh);

    public bool TryBegin(string ticker, out int version)
    {
        version = _version;
        if (_busy && _ticker == ticker) return false;
        _ticker = ticker;
        _busy = true;
        version = ++_version;
        return true;
    }

    public bool IsCurrent(int version) => version == _version;

    public void Complete(int version, DateTimeOffset now, TimeSpan delay)
    {
        if (!IsCurrent(version)) return;
        _busy = false;
        _nextRefresh = now + delay;
    }
}
