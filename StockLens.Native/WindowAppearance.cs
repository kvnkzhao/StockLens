using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace StockLens;

public static class WindowAppearance
{
    public static void ApplyDark(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var enabled = 1;
            Native.DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
            var rounded = 2;
            Native.DwmSetWindowAttribute(handle, 33, ref rounded, sizeof(int));
        }
        catch (Exception ex) { AppLog.Write("UI", "Could not enable the Windows dark title bar", ex); }
    }

    private static class Native
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    }
}
