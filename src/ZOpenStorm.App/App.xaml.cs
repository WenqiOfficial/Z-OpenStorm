using Microsoft.UI.Xaml;

namespace ZOpenStorm.App;

public partial class App : Application
{
    private MainWindow? window;
    private Mutex? instance;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool demo = Environment.GetCommandLineArgs().Contains("--demo", StringComparer.OrdinalIgnoreCase);
        instance = new Mutex(false, $"Local\\ZOpenStorm.UI.{(demo ? "Demo" : "Hardware")}", out bool first);
        if (!first) { TrayIcon.ActivateExisting(demo); Exit(); return; }
        window = new MainWindow(demo);
        window.Activate();
    }
}
