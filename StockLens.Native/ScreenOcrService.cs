using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace StockLens;

public sealed record OcrCapture(string Text, string WindowTitle);

public sealed class ScreenOcrService
{
    private IntPtr _lastExternalWindow;
    private readonly OcrEngine? _engine = OcrEngine.TryCreateFromUserProfileLanguages();
    public bool Available => _engine is not null;

    public async Task<OcrCapture?> ScanAsync(CancellationToken cancellationToken)
    {
        if (_engine is null) return null;
        var capture = CaptureForeground();
        if (capture is null) return null;
        var path = Path.Combine(Path.GetTempPath(), "StockLens", $"ocr-{Environment.ProcessId}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Bitmap? resized = null;
        try
        {
            var limit = 2400;
            try { if (OcrEngine.MaxImageDimension > 0) limit = Math.Min(limit, (int)OcrEngine.MaxImageDimension); } catch { }
            var bitmap = capture.Value.Bitmap;
            var largest = Math.Max(bitmap.Width, bitmap.Height);
            var output = bitmap;
            if (largest > limit)
            {
                var scale = limit / (double)largest;
                resized = new Bitmap(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
                using var graphics = Graphics.FromImage(resized);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(bitmap, 0, 0, resized.Width, resized.Height);
                output = resized;
            }
            output.Save(path, ImageFormat.Png);
            cancellationToken.ThrowIfCancellationRequested();
            var file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync();
            var result = await _engine.RecognizeAsync(softwareBitmap);
            return new OcrCapture(result.Text ?? "", capture.Value.Title);
        }
        finally
        {
            resized?.Dispose();
            capture.Value.Bitmap.Dispose();
            try { File.Delete(path); } catch { }
        }
    }

    private (Bitmap Bitmap, string Title)? CaptureForeground()
    {
        var handle = Native.GetForegroundWindow();
        if (handle != IntPtr.Zero)
        {
            Native.GetWindowThreadProcessId(handle, out var processId);
            if (processId != Environment.ProcessId) _lastExternalWindow = handle;
        }
        if (handle == IntPtr.Zero || GetProcessId(handle) == Environment.ProcessId) handle = _lastExternalWindow;
        if (handle == IntPtr.Zero || !Native.IsWindow(handle) || Native.IsIconic(handle)) return null;
        var rect = new Native.Rect();
        if (Native.DwmGetWindowAttribute(handle, 9, ref rect, Marshal.SizeOf<Native.Rect>()) != 0 && !Native.GetWindowRect(handle, ref rect)) return null;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width < 120 || height < 100) return null;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        var printed = false;
        var hdc = graphics.GetHdc();
        try { printed = Native.PrintWindow(handle, hdc, 2); }
        finally { graphics.ReleaseHdc(hdc); }
        if (!printed || NearlyBlank(bitmap))
        {
            graphics.Clear(Color.Black);
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
        }
        var title = new StringBuilder(1024);
        Native.GetWindowText(handle, title, title.Capacity);
        return (bitmap, title.ToString());
    }

    private static int GetProcessId(IntPtr handle) { Native.GetWindowThreadProcessId(handle, out var id); return (int)id; }
    private static bool NearlyBlank(Bitmap bitmap)
    {
        var bright = 0; var samples = 0;
        for (var x = 1; x <= 8; x++) for (var y = 1; y <= 8; y++)
        {
            var pixel = bitmap.GetPixel(Math.Min(bitmap.Width - 1, (bitmap.Width - 1) * x / 9), Math.Min(bitmap.Height - 1, (bitmap.Height - 1) * y / 9));
            if (pixel.R + pixel.G + pixel.B > 12) bright++;
            samples++;
        }
        return bright <= Math.Max(1, (int)(samples * .03));
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr hWnd, ref Rect rect);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, ref Rect value, int size);
    }
}
