using Microsoft.UI.Xaml;
using System.IO;
using System.Threading;

namespace Tomos;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\Tomos_Windows_SingleInstance_Mutex";

    private Window? _window;
    private Mutex? _instanceMutex;

    public static string? InitialOpenFilePath { get; private set; }

    public App()
    {
        this.InitializeComponent();

        this.UnhandledException += (_, e) =>
        {
            LogDiagnostic($"UI UNHANDLED EXCEPTION: {e.Exception}");
            e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogDiagnostic($"APPDOMAIN UNHANDLED EXCEPTION (terminating={e.IsTerminating}): {e.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogDiagnostic($"UNOBSERVED TASK EXCEPTION: {e.Exception}");
            e.SetObserved();
        };
    }

    public static void LogDiagnostic(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tomos");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "tomos.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Capture optional file path passed via Open With / double-click (.epub, .pdf, .cbz)
        var cliArgs = Environment.GetCommandLineArgs();
        if (cliArgs.Length > 1 && File.Exists(cliArgs[1]))
        {
            InitialOpenFilePath = cliArgs[1];
        }

        bool createdNew;
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out createdNew);
        }
        catch
        {
            createdNew = true;
        }

        if (!createdNew && string.IsNullOrEmpty(InitialOpenFilePath))
        {
            try { _instanceMutex?.Dispose(); } catch { }
            _instanceMutex = null;
        }

        _window = new MainWindow();
        _window.Activate();
    }
}
