using System.Text;

namespace StockLens;

public static class AppLog
{
    private static readonly object Gate = new();
    public static string LogPath => Path.Combine(SettingsService.RootPath, "logs", "stocklens.log");

    public static void Write(string area, string message, Exception? exception = null)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.GetDirectoryName(LogPath)!;
                Directory.CreateDirectory(directory);
                RotateIfNeeded();
                var line = new StringBuilder()
                    .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                    .Append(" [").Append(area).Append("] ").Append(message.ReplaceLineEndings(" "));
                if (exception is not null) line.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message.ReplaceLineEndings(" "));
                File.AppendAllText(LogPath, line.AppendLine().ToString());
            }
        }
        catch { }
    }

    private static void RotateIfNeeded()
    {
        if (!File.Exists(LogPath) || new FileInfo(LogPath).Length < 1_000_000) return;
        var previous = Path.Combine(Path.GetDirectoryName(LogPath)!, "stocklens.previous.log");
        File.Move(LogPath, previous, true);
    }
}
