using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Me71Tuner.App;

public partial class App : Application
{
    /// <summary>Shown in window titles and dialogs.</summary>
    public const string ProductName = "Kennfeld";

    protected override void OnStartup(StartupEventArgs e)
    {
        // Implicit styles don't reach Window subclasses, so every window (main, tools, dialogs) gets the dark
        // background, text color and font here, plus a dark Windows title bar.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
        base.OnStartup(e);
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || e.OriginalSource != window)
        {
            return;
        }
        window.Background = (Brush)window.FindResource("WindowBrush");
        window.Foreground = (Brush)window.FindResource("TextBrush");
        window.FontFamily = new FontFamily("Segoe UI");
        if (window.FontSize < 13)
        {
            window.FontSize = 13;
        }
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        UseDarkTitleBar(window);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void UseDarkTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }
            var on = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE is 20 on Windows 10 20H1+ and 11, 19 on older Windows 10 builds.
            if (DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, 19, ref on, sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows: keep the normal title bar.
        }
    }
}
