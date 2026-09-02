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

public sealed record OcrCapture(
    string HeaderText,
    string FullText,
    string WindowTitle,
    string ProcessName,
    string CaptureMethod);

public sealed class ScreenOcrService
{
    private const int DwmExtendedFrameBounds = 9;
    private IntPtr _lastExternalWindow;
    private readonly OcrEngine? _engine = OcrEngine.TryCreateFromUserProfileLanguages();

    public bool Available => _engine is not null;

    public async Task<OcrCapture?> ScanAsync(bool includeFullWindow, CancellationToken cancellationToken)
    {
        if (_engine is null) return null;
        var capture = CaptureTargetWindow();
        if (capture is null) return null;

        Bitmap? fullPrepared = null;
        try
        {
            var limit = GetOcrDimensionLimit();
            using var header = PrepareHeader(capture.Bitmap, limit);
            var headerText = await RecognizeAsync(header, "header", cancellationToken);
            var fullText = "";
            if (includeFullWindow)
            {
                try
                {
                    fullPrepared = ResizeToLimit(capture.Bitmap, limit);
                    fullText = await RecognizeAsync(fullPrepared ?? capture.Bitmap, "full", cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { AppLog.Write("OCR", "Full-window fallback failed", ex); }
            }

            AppLog.Write("OCR", $"Captured {capture.ProcessName} via {capture.CaptureMethod}; header={headerText.Length}, full={fullText.Length}");
            return new OcrCapture(headerText, fullText, capture.WindowTitle, capture.ProcessName, capture.CaptureMethod);
        }
        finally
        {
            fullPrepared?.Dispose();
            capture.Bitmap.Dispose();
        }
    }

    private CaptureFrame? CaptureTargetWindow()
    {
        var foreground = Native.GetForegroundWindow();
        if (IsEligibleExternalWindow(foreground)) _lastExternalWindow = foreground;

        var handle = IsEligibleExternalWindow(foreground) ? foreground : _lastExternalWindow;
        if (!IsEligibleExternalWindow(handle)) handle = FindTopExternalWindow();
        if (!IsEligibleExternalWindow(handle)) return null;
        _lastExternalWindow = handle;

        if (!TryGetBounds(handle, out var bounds)) return null;
        var title = GetWindowTitle(handle);
        Native.GetWindowThreadProcessId(handle, out var processId);
        var processName = GetProcessName(processId);

        var screenBitmap = TryCaptureVisibleScreen(bounds);
        if (screenBitmap is not null) return new CaptureFrame(screenBitmap, title, processName, "live screen");

        var printedBitmap = TryCaptureWindow(handle, bounds);
        return printedBitmap is null ? null : new CaptureFrame(printedBitmap, title, processName, "window fallback");
    }

    private static Bitmap? TryCaptureVisibleScreen(Rectangle bounds)
    {
        var virtualScreen = new Rectangle(
            Native.GetSystemMetrics(76),
            Native.GetSystemMetrics(77),
            Native.GetSystemMetrics(78),
            Native.GetSystemMetrics(79));
        var visible = Rectangle.Intersect(bounds, virtualScreen);
        if (visible.Width < 120 || visible.Height < 100) return null;

        Bitmap? bitmap = null;
        try
        {
            bitmap = new Bitmap(visible.Width, visible.Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(visible.Left, visible.Top, 0, 0, visible.Size, CopyPixelOperation.SourceCopy);
            if (!NearlyBlank(bitmap)) return bitmap;
        }
        catch (Exception ex) { AppLog.Write("OCR", "Live screen capture failed", ex); }
        bitmap?.Dispose();
        return null;
    }

    private static Bitmap? TryCaptureWindow(IntPtr handle, Rectangle bounds)
    {
        Bitmap? bitmap = null;
        try
        {
            bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            var hdc = graphics.GetHdc();
            bool printed;
            try { printed = Native.PrintWindow(handle, hdc, 2); }
            finally { graphics.ReleaseHdc(hdc); }
            if (printed && !NearlyBlank(bitmap)) return bitmap;
        }
        catch (Exception ex) { AppLog.Write("OCR", "Window fallback capture failed", ex); }
        bitmap?.Dispose();
        return null;
    }

    private static Bitmap PrepareHeader(Bitmap source, int limit)
    {
        var cropWidth = Math.Min(source.Width, Math.Max(640, (int)Math.Round(source.Width * .76)));
        var cropHeight = Math.Min(source.Height, Math.Max(190, (int)Math.Round(source.Height * .32)));
        using var cropped = source.Clone(new Rectangle(0, 0, cropWidth, cropHeight), PixelFormat.Format32bppArgb);

        var desiredScale = Math.Clamp(660d / cropHeight, 1d, 2d);
        var maximumScale = limit / (double)Math.Max(cropWidth, cropHeight);
        var scale = Math.Max(.1, Math.Min(desiredScale, maximumScale));
        var width = Math.Max(1, (int)Math.Round(cropWidth * scale));
        var height = Math.Max(1, (int)Math.Round(cropHeight * scale));
        var prepared = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(prepared);
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.SmoothingMode = SmoothingMode.HighQuality;
        graphics.DrawImage(cropped, 0, 0, width, height);
        return prepared;
    }

    private static Bitmap? ResizeToLimit(Bitmap source, int limit)
    {
        var largest = Math.Max(source.Width, source.Height);
        if (largest <= limit) return null;
        var scale = limit / (double)largest;
        var resized = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(resized);
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(source, 0, 0, resized.Width, resized.Height);
        return resized;
    }

    private async Task<string> RecognizeAsync(Bitmap bitmap, string region, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "StockLens");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"ocr-{Environment.ProcessId}-{region}-{Guid.NewGuid():N}.png");
        try
        {
            bitmap.Save(path, ImageFormat.Png);
            cancellationToken.ThrowIfCancellationRequested();
            var file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync();
            var result = await _engine!.RecognizeAsync(softwareBitmap);
            cancellationToken.ThrowIfCancellationRequested();
            return string.Join("\n", result.Lines.Select(line => line.Text).Where(line => !string.IsNullOrWhiteSpace(line)));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static int GetOcrDimensionLimit()
    {
        var limit = 2400;
        try
        {
            if (OcrEngine.MaxImageDimension > 0) limit = Math.Min(limit, (int)OcrEngine.MaxImageDimension);
        }
        catch { }
        return Math.Max(1024, limit);
    }

    private static bool IsEligibleExternalWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero || !Native.IsWindow(handle) || !Native.IsWindowVisible(handle) || Native.IsIconic(handle)) return false;
        Native.GetWindowThreadProcessId(handle, out var processId);
        if (processId == Environment.ProcessId) return false;
        return TryGetBounds(handle, out _) && !string.IsNullOrWhiteSpace(GetWindowTitle(handle));
    }

    private static IntPtr FindTopExternalWindow()
    {
        var result = IntPtr.Zero;
        Native.EnumWindows((handle, _) =>
        {
            if (!IsEligibleExternalWindow(handle)) return true;
            result = handle;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    private static bool TryGetBounds(IntPtr handle, out Rectangle bounds)
    {
        var rect = new Native.Rect();
        if (Native.DwmGetWindowAttribute(handle, DwmExtendedFrameBounds, ref rect, Marshal.SizeOf<Native.Rect>()) != 0 && !Native.GetWindowRect(handle, ref rect))
        {
            bounds = Rectangle.Empty;
            return false;
        }
        bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return bounds.Width >= 300 && bounds.Height >= 180;
    }

    private static string GetWindowTitle(IntPtr handle)
    {
        var title = new StringBuilder(1024);
        Native.GetWindowText(handle, title, title.Capacity);
        return title.ToString().Trim();
    }

    private static string GetProcessName(int processId)
    {
        try { return Process.GetProcessById(processId).ProcessName; }
        catch { return "Unknown app"; }
    }

    private static bool NearlyBlank(Bitmap bitmap)
    {
        var visibleSamples = 0;
        var samples = 0;
        for (var x = 1; x <= 8; x++)
        for (var y = 1; y <= 8; y++)
        {
            var pixel = bitmap.GetPixel(Math.Min(bitmap.Width - 1, (bitmap.Width - 1) * x / 9), Math.Min(bitmap.Height - 1, (bitmap.Height - 1) * y / 9));
            if (pixel.R + pixel.G + pixel.B > 24) visibleSamples++;
            samples++;
        }
        return visibleSamples <= Math.Max(1, (int)(samples * .03));
    }

    private sealed record CaptureFrame(Bitmap Bitmap, string WindowTitle, string ProcessName, string CaptureMethod);

    private static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr hWnd, ref Rect rect);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, ref Rect value, int size);
    }
}
