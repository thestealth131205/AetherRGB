using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AetherRGB.App;

/// <summary>
/// Passt Fenster beim Öffnen in den Arbeitsbereich ihres Monitors ein. Die Fenstergrößen in XAML sind für
/// 100 % Windows-Skalierung gedacht; bei 150 % auf einem Full-HD-Laptop bleiben nur ~1280 × 690 DIP übrig, und ein
/// 1500 × 880 großes Fenster (bzw. eine Mindestgröße von 1180 × 720) ragt dann über den Bildschirmrand hinaus.
/// Inhalte, die nicht mehr passen, scrollen bzw. skalieren (ScrollViewer/Viewbox auf den Seiten).
/// </summary>
internal static class WindowFit
{
    public static void FitToWorkArea(Window window)
    {
        // Rahmenlose Fenster (Sensor-Panel im Vollbild) setzen ihre Position selbst.
        if (window.WindowStyle == WindowStyle.None) return;
        try
        {
            if (WorkArea(window) is not { } area) return;

            // Mindestgröße zuerst, sonst lässt WPF das Verkleinern nicht zu.
            if (window.MinWidth > area.Width) window.MinWidth = area.Width;
            if (window.MinHeight > area.Height) window.MinHeight = area.Height;
            if (window.WindowState != WindowState.Normal) return; // minimiert gestartet: beim Wiederherstellen erneut

            if (window.SizeToContent != SizeToContent.Manual &&
                (window.ActualWidth > area.Width || window.ActualHeight > area.Height))
                window.SizeToContent = SizeToContent.Manual;

            double width = double.IsNaN(window.Width) ? window.ActualWidth : window.Width;
            double height = double.IsNaN(window.Height) ? window.ActualHeight : window.Height;
            bool resized = false;
            if (width > area.Width) { window.Width = width = area.Width; resized = true; }
            if (height > area.Height) { window.Height = height = area.Height; resized = true; }

            // Nach dem Verkleinern neu zentrieren (CenterScreen/CenterOwner hat mit der alten Größe gerechnet),
            // ansonsten nur zurück in den sichtbaren Bereich schieben.
            if (resized)
            {
                window.Left = area.Left + (area.Width - width) / 2;
                window.Top = area.Top + (area.Height - height) / 2;
            }
            else
            {
                window.Left = Math.Clamp(window.Left, area.Left, Math.Max(area.Left, area.Right - width));
                window.Top = Math.Clamp(window.Top, area.Top, Math.Max(area.Top, area.Bottom - height));
            }
        }
        catch
        {
            // Rein kosmetisch — ein Fehler hier darf kein Fenster am Öffnen hindern.
        }
    }

    /// <summary>Arbeitsbereich (ohne Taskleiste) des Monitors, auf dem das Fenster liegt, in WPF-Einheiten (DIP).</summary>
    private static Rect? WorkArea(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || PresentationSource.FromVisual(window)?.CompositionTarget is not { } target) return null;
        var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
        var toDip = target.TransformFromDevice;
        return new Rect(toDip.Transform(new Point(info.rcWork.Left, info.rcWork.Top)),
                        toDip.Transform(new Point(info.rcWork.Right, info.rcWork.Bottom)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hmon, ref MONITORINFO info);
}
