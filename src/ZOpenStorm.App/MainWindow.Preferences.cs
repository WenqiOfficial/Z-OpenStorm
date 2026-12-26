using System.Reflection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Graphics;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private sealed record Preferences(int Version, string[] Modules, int Theme, int Interval, int History,
        bool StartMinimized, bool CloseToTray, string? AudioEndpoint, bool ReduceMotion = false, bool HideModel = false);

    private Preferences preferences = new(1, DefaultModules, 2, 0, 0, false, false, null);
    private string PreferencesPath => Path.Combine(settingsRoot, "interface.json");
    private bool syncingPreferences = true;
    private bool exiting;
    private static readonly string Launcher = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Z-OpenStorm.exe"));
    private static bool Portable => Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) == "Runtime" && File.Exists(Launcher);
    private static bool Resuming => Environment.GetCommandLineArgs().Contains("--resume");

    private bool TryLeaveIdleIcon()
    {
        if (!Portable || demo || busy || pickingColor || checkingProfiles || paused || follower != null || HasPendingEdits || session?.Fans?.Active == true ||
            profiles.Automatic || profileLoadError || profileFault || discovery.Devices.Count > 1) return false;

        var signal = $@"Local\ZOpenStorm-{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, signal);
        using var icon = System.Diagnostics.Process.Start(Launcher, "--idle " + signal);
        if (icon == null) return false;
        if (!ready.WaitOne(1500))
        {
            if (!icon.HasExited) icon.Kill();
            return false;
        }
        exiting = true;
        return true;
    }
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private void ResizeInitialWindow()
    {
        var scale = PageGrid.XamlRoot.RasterizationScale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.WorkArea;
        int width = (int)Math.Round(1200 * scale);
        int height = (int)Math.Round(820 * scale);
        if (area is { } work)
        {
            width = Math.Min(width, work.Width);
            height = Math.Min(height, work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        }
        else AppWindow.Resize(new SizeInt32(width, height));
    }

    private void LayoutSettings(object sender, SizeChangedEventArgs args)
    {
        bool wide = args.NewSize.Width >= 842;
        Grid.SetColumn(AdvancedSettings, wide ? 1 : 0);
        Grid.SetRow(AdvancedSettings, wide ? 0 : 1);
        DevicePage.ColumnDefinitions[1].Width = wide ? new GridLength(.9, GridUnitType.Star) : GridLength.Auto;
        DevicePage.ColumnSpacing = wide ? 12 : 0;
    }

    private void InitializePreferences()
    {
        try
        {
            var loaded = JsonFile.Load<Preferences>(PreferencesPath);
            if (loaded is { Version: 1, Modules: not null })
            {
                preferences = loaded with
                {
                    Modules = loaded.Modules.Where(DefaultModules.Contains).Distinct().ToArray(),
                    Theme = Math.Clamp(loaded.Theme, 0, 3),
                    Interval = Math.Clamp(loaded.Interval, 0, 2),
                    History = Math.Clamp(loaded.History, 0, 2)
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Warning("主页布局和应用设置暂不可读。");
        }
        ApplyPreferences();
        ConfigureAudioChoices([]);
        LoginSwitch.IsEnabled = !demo;
        if (!demo)
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
            LoginSwitch.IsOn = key?.GetValue("Z-OpenStorm") is string;
        }
        syncingPreferences = false;
        AppVersion.Text = $"Z-OpenStorm {typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]}";
        ArrangeHome(force: true);
    }

    private void ApplyPreferences()
    {
        MotionSwitch.IsOn = preferences.ReduceMotion;
        ThemeChoice.SelectedIndex = preferences.Theme;
        SampleChoice.SelectedIndex = preferences.Interval;
        HistoryChoice.SelectedIndex = preferences.History;
        MinimizedSwitch.IsOn = preferences.StartMinimized;
        CloseToTraySwitch.IsOn = preferences.CloseToTray;
        Root.RequestedTheme = preferences.Theme switch { 1 => ElementTheme.Light, 2 or 3 => ElementTheme.Dark, _ => ElementTheme.Default };
        ApplyPalette();
        timer.Interval = TimeSpan.FromSeconds(preferences.Interval + 1);
    }

    private void SavePreferences(Preferences value)
    {
        JsonFile.Save(PreferencesPath, value);
        preferences = value;
    }

    private void ChangePreferences(object sender, RoutedEventArgs args)
    {
        if (syncingPreferences) return;
        try
        {
            SavePreferences(preferences with
            {
                Theme = ThemeChoice.SelectedIndex, ReduceMotion = MotionSwitch.IsOn, Interval = SampleChoice.SelectedIndex, History = HistoryChoice.SelectedIndex,
                StartMinimized = MinimizedSwitch.IsOn, CloseToTray = CloseToTraySwitch.IsOn
            });
            ApplyPreferences();
            DrawCharts();
        }
        catch (Exception ex)
        {
            syncingPreferences = true;
            ApplyPreferences();
            syncingPreferences = false;
            Warning(ex.Message);
        }
    }

    private void ChangeLogin(object sender, RoutedEventArgs args)
    {
        if (syncingPreferences || demo) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
            if (LoginSwitch.IsOn)
                key.SetValue("Z-OpenStorm", $"\"{(Portable ? Launcher : Environment.ProcessPath)}\"");
            else
                key.DeleteValue("Z-OpenStorm", false);
        }
        catch (Exception ex)
        {
            syncingPreferences = true;
            LoginSwitch.IsOn = !LoginSwitch.IsOn;
            syncingPreferences = false;
            Warning(ex.Message);
        }
    }

    private async void LoadAudioChoices(object sender, object args)
    {
        if (demo) return;
        try
        {
            var choices = await Task.Run(AudioDevices.Playback);
            if (!closed) ConfigureAudioChoices(choices);
        }
        catch (Exception ex) { if (!closed) Warning(ex.Message); }
    }

    private void ConfigureAudioChoices(IEnumerable<PlaybackDevice> devices)
    {
        bool wasSyncing = syncingPreferences;
        syncingPreferences = true;
        List<PlaybackDevice> choices = [new(null, "系统默认")];
        choices.AddRange(devices);
        if (preferences.AudioEndpoint is { } saved && choices.All(choice => choice.Id != saved))
            choices.Add(new(saved, "已选设备暂不可用"));
        AudioChoice.ItemsSource = choices;
        AudioChoice.SelectedItem = choices.First(choice => choice.Id == preferences.AudioEndpoint);
        syncingPreferences = wasSyncing;
    }

    private async void ChangeAudioChoice(object sender, SelectionChangedEventArgs args)
    {
        if (syncingPreferences || AudioChoice.SelectedItem is not PlaybackDevice selected ||
            selected.Id == preferences.AudioEndpoint) return;
        await Work(async () =>
        {
            SavePreferences(preferences with { AudioEndpoint = selected.Id });
            if (!MusicSwitch.IsOn || session == null) return;
            await ReleaseFollower();
            if (!closed) StartFollowing(LoadSwitch.IsOn, true);
        });
    }

    private void SetPresets(IReadOnlyList<Preset> presets)
    {
        bool wasSyncing = syncing;
        syncing = true;
        PresetBox.ItemsSource = HomePresetBox.ItemsSource = presets;
        syncing = wasSyncing;
    }

    private async Task<bool> Confirm(string title, string? details, string action)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = title, Content = details,
            PrimaryButtonText = action, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void ShowLicense(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        var text = await File.ReadAllTextAsync(path);
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = "许可证", CloseButtonText = "关闭",
            Content = new TextBox { IsReadOnly = true, Text = text, TextWrapping = TextWrapping.Wrap, MaxHeight = 390 }
        };
        if (!closed) await dialog.ShowAsync();
    });

    private Task PauseBackground() => ToggleBackground();
    private async void ChangeBackground(object sender, RoutedEventArgs args) => await Work(ToggleBackground);
    private void ExitApplication(object sender, RoutedEventArgs args) => RequestExit();
    private bool confirmingExit;
    private async void RequestExit()
    {
        if (writingRecords) { exiting = true; closeAfterWrite = true; return; }
        if (closed || confirmingExit || pickingColor) return;
        exiting = false;
        if (HasPendingEdits)
        {
            if (busy) return;
            confirmingExit = true;
            try
            {
                if (background) ShowWindow();
                if (!await Confirm("放弃未应用的修改并退出？", "已应用的灯光和性能设置不受影响。", "放弃并退出")) return;
            }
            catch (Exception ex) { if (!closed) Warning(ex.Message); return; }
            finally { confirmingExit = false; }
        }
        try { session?.Fans?.ReleaseControl(); }
        catch (Exception ex) { exiting = false; ShowWindow(); Warning(ex.Message); return; }
        exiting = true;
        Close();
    }
}
