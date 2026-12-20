using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Me71Tuner.App;

public partial class App : Application
{
    /// <summary>Shown in window titles and dialogs.</summary>
    public const string ProductName = "ME7 Workshop";

    protected override void OnStartup(StartupEventArgs e)
    {
        // Implicit styles don't reach Window subclasses, so every window (main, tools, dialogs) gets the dark
        // background, text color and font here, plus a dark Windows title bar.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
        if (e.Args.Contains("--smoke-test"))
        {
            // CI check: the main window and a themed dialog must load and render, then the app exits 0.
            DispatcherUnhandledException += (_, args) =>
            {
                Console.Error.WriteLine(args.Exception);
                args.Handled = true;
                Shutdown(1);
            };
            base.OnStartup(e);
            // A laptop-sized window: the map list must still get real room under the Car setup panel.
            var main = new MainWindow { SmokeTest = true, Height = 720, Width = 1280 };
            main.ContentRendered += (_, _) =>
            {
                if (main.MapListHeight < 150)
                {
                    Console.Error.WriteLine($"Map list is only {main.MapListHeight:0} px tall at 1280x720.");
                    Shutdown(2);
                    return;
                }
                var help = new HelpWindow("Smoke test", "Theme check") { Owner = main };
                help.ContentRendered += (_, _) => Shutdown(0);
                help.Show();
            };
            main.Show();
            return;
        }
        base.OnStartup(e);
        // Any error nobody caught: log it, tell the user, and keep the app (and the open tune) running.
        DispatcherUnhandledException += (_, args) =>
        {
            var log = LogError(args.Exception);
            MessageBox.Show(
                "Something went wrong, but your work is still open:\n\n" + args.Exception.Message
                + (log is null ? "" : $"\n\nDetails were saved to {log}."),
                ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                LogError(ex);
            }
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogError(args.Exception);
            args.SetObserved();
        };
        new MainWindow().Show();
    }

    /// <summary>Appends an error to %AppData%\ME7 Workshop\errors.log. Returns the log path, or null if it couldn't be written.</summary>
    private static string? LogError(Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppSettings.FolderName);
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "errors.log");
            System.IO.File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
            return path;
        }
        catch (Exception)
        {
            return null;
        }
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
