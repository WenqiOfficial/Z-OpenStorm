using Microsoft.UI.Xaml;

namespace ZOpenStorm.App;

public partial class App : Application
{
    private MainWindow? window;
#if !STORM_PREVIEW
    private Mutex? instance;
#endif
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#if STORM_PREVIEW
        window = new MainWindow(true);
        _ = window.ExportLayouts();
#else
        bool demo = Environment.GetCommandLineArgs().Contains("--demo", StringComparer.OrdinalIgnoreCase);
        instance = new Mutex(false, $"Local\\ZOpenStorm.UI.{(demo ? "Demo" : "Hardware")}", out bool first);
        if (!first) { TrayIcon.ActivateExisting(demo); Exit(); return; }
        window = new MainWindow(demo);
        window.Activate();
#endif
    }
}
