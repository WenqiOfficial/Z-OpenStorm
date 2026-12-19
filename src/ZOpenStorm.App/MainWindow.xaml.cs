using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow : Window
{
    private readonly bool demo;
    private readonly string settingsRoot;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<ZoneKey, ZoneStyle> drafts = [];
    private sealed record FanRow(TextBlock Value, ProgressBar Duty);
    private readonly SortedDictionary<uint, (FanRow Home, FanRow Performance)> fanRows = [];
    private Discovery discovery = new([], []);
    private DeviceSession? session;
    private FollowService? follower;
    private TrayIcon? tray;
    private ZoneRecord[] records = [];
    private Telemetry sample = Telemetry.Unavailable;
    private bool syncing = true, busy, polling, closed;
    private bool reconnect;
    private bool writingRecords, closeAfterWrite;
    private CancellationTokenSource? readCancellation;
    private byte zone;
    private byte? outputBank;
    private byte audioLevel;
    private byte? ActiveBank => LoadSwitch.IsOn ? follower?.Bank : outputBank;
    private ZoneKey Key => new((byte)Math.Max(0, BankBox.SelectedIndex), zone);
    private bool CanApplyOutput => !LoadSwitch.IsOn &&
        (drafts.Count == 0 || drafts.Keys.Any(key => key.Bank == Key.Bank));

    public MainWindow(bool demo)
    {
        this.demo = demo;
        settingsRoot = demo ? Environment.GetEnvironmentVariable("ZOPENSTORM_DEMO_DATA")
                ?? Path.Combine(Path.GetTempPath(), "Z-OpenStorm", Guid.NewGuid().ToString("N"))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Z-OpenStorm");
        InitializeComponent();
        HomeColors.Selected += ChooseColor;
        ZoneColors.Selected += ChooseColor;
        ConfigureControlColors();
        CreateInstruments();
        ModeBox.ItemsSource = ZoneStyle.Effects;
        Title = demo ? "Z-OpenStorm · 演示设备" : "Z-OpenStorm";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "OpenStorm.ico"));
        Status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => ShowStatus());
        Navigation.DisplayModeChanged += UpdateNavigationInsets;
        UpdateNavigationInsets(Navigation, null);
        Navigation.SelectedItem = HomeNav;
        PageGrid.Loaded += FirstLoad;
        PageScroll.ViewChanged += (_, _) => UpdateStageVisibility();
        ModelPanel.CompositionScaleChanged += (_, _) => stage?.Invalidate();
        timer.Tick += Poll;
        AppWindow.Closing += (_, e) =>
        {
            if (writingRecords) { e.Cancel = true; closeAfterWrite = true; }
            else if (preferences.CloseToTray && !exiting && TryHideToTray()) e.Cancel = true;
            else
            {
                try { session?.Fans?.Dispose(); }
                catch (Exception ex)
                {
                    e.Cancel = true;
                    exiting = false;
                    ShowWindow();
                    Warning(ex.Message);
                    return;
                }
                readCancellation?.Cancel();
            }
        };
        AppWindow.Changed += (_, _) => UpdateVisibility();
        Closed += OnClosed;
    }

    private void UpdateNavigationInsets(NavigationView navigation, NavigationViewDisplayModeChangedEventArgs? args)
    {
        var left = navigation.DisplayMode == NavigationViewDisplayMode.Minimal ? 52 : 20;
        CommandBar.Padding = new Thickness(left, 12, 20, 10);
        ArrangeCommands();
    }

    private void LayoutCommands(object sender, SizeChangedEventArgs args) => ArrangeCommands();

    private void ArrangeCommands()
    {
        var available = CommandBar.ActualWidth - CommandBar.Padding.Left - CommandBar.Padding.Right;
        bool narrow = available < 450;
        Grid.SetRow(Commands, narrow ? 1 : 0);
        Grid.SetColumn(Commands, narrow ? 0 : 2);
        Grid.SetColumnSpan(Commands, narrow ? 3 : 1);
        HomeProfile.MaxWidth = available < 620 ? Math.Clamp(available - 180, 68, 128) : 184;
        DeviceBox.MaxWidth = Math.Clamp(available - (narrow ? 72 : 364), 88, 260);
    }

    private async void FirstLoad(object sender, RoutedEventArgs args)
    {
        PageGrid.Loaded -= FirstLoad;
        ResizeInitialWindow();
        InitializePreferences();
        syncing = false;
        await Work(Scan, cancellable: true);
        if (!closed)
        {
            timer.Start();
            if (preferences.StartMinimized && !Resuming && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                presenter.Minimize();
        }
    }
    private async Task Scan()
    {
        var previous = session?.Identity.Key;
        var follow = (Load: LoadSwitch.IsOn, Audio: MusicSwitch.IsOn);
        await StopFollowing();
        discovery = await Task.Run(() => DeviceCatalog.Scan(demo)).WaitAsync(readCancellation?.Token ?? default);
        if (closed) return;
        syncing = true;
        var identities = discovery.Devices.Select(d => d.Identity).ToArray();
        DeviceBox.ItemsSource = identities;
        DeviceBox.SelectedItem = identities.FirstOrDefault(d => d.Key == previous) ?? identities.FirstOrDefault(d => d.HasLighting) ?? identities.FirstOrDefault();
        syncing = false;
        await BindDevice();
        if (!closed && !paused && previous != null && session?.Identity.Key == previous && records.Length == 6 &&
            (follow.Load || follow.Audio))
            StartFollowing(follow.Load, follow.Audio);
        if (discovery.Issues.Count > 0) Warning(string.Join("\n", discovery.Issues));
    }
    private async Task BindDevice()
    {
        session?.Fans?.ReleaseControl();
        await StopFollowing();
        var previous = session?.Identity.Key;
        session = null;
        reconnect = false;
        SetRecords([]);
        fanRows.Clear();
        TuningRows.Children.Clear();
        CoolingPanel.Visibility = TuningPanel.Visibility = Visibility.Collapsed;
        FanRows.Children.Clear();
        HomeFanRows.Children.Clear();
        currentTuning = [];
        tuningInputs.Clear();
        currentCooling = [];
        history.Clear();
        sample = Telemetry.Unavailable;
        var i = DeviceBox.SelectedIndex;
        if (i < 0)
        {
            drafts.Clear();
            DeviceDetail.Text = "未检测到 NVIDIA 显卡";
            LoadProfiles();
            SetPresets([]);
            DisplaySensors(sample);
            await LoadScene();
            return;
        }
        var device = discovery.Devices[i];
        var selected = new DeviceSession(device, new(settingsRoot, device.Identity));
        var report = await Task.Run(() => DeviceReport.Read(selected, [])).WaitAsync(readCancellation?.Token ?? default);
        if (closed) return;
        session = selected;
        SetRecords(report.Records);
        if (previous != selected.Identity.Key || records.Length == 0) drafts.Clear();
        else foreach (var record in records)
            if (drafts.TryGetValue(record.Key, out var draft) && draft == record.Style) drafts.Remove(record.Key);
        if (report.Issues.Length > 0) Warning(string.Join("\n", report.Issues));
        int channels = BoardCatalog.Resolve(device.Identity)?.FanChannels ?? 0;
        for (uint channel = 1; channel <= channels; channel++) AddChannel(channel);
        ConfigurePerformance(report);
        DisplaySensors(report.Sensors);
        if (records.Length > 0)
        {
            if (drafts.Count == 0 && outputBank is byte selectedBank)
            {
                syncing = true;
                BankBox.SelectedIndex = selectedBank;
                syncing = false;
            }
            PaintEditor();
        }
        LoadProfiles();
        SetPresets(session.Store.Presets());
        await LoadScene();
        Status.Text = "";
    }
    private async Task Work(Func<Task> operation, bool cancellable = false)
    {
        if (busy || closed) return;
        busy = true;
        if (cancellable) readCancellation = new();
        if (Notice != null) Notice.IsOpen = false;
        EnableControls();
        try { await operation(); }
        catch (OperationCanceledException) when (cancellable)
        {
            if (!closed) Status.Text = "已取消检测";
        }
        catch (Exception ex) { if (!closed) Warning(ex.GetBaseException().Message); }
        finally
        {
            readCancellation?.Dispose();
            readCancellation = null;
            busy = false;
            if (!closed) EnableControls();
            if (closeAfterWrite && !closed)
            {
                closeAfterWrite = false;
                if (exiting) RequestExit();
                else if (!preferences.CloseToTray || !TryHideToTray()) RequestExit();
            }
        }
    }
    private void CancelRead(object sender, RoutedEventArgs args) => readCancellation?.Cancel();
    private void Warning(string text)
    {
        Notice.Message = text;
        Notice.IsOpen = true;
    }
    private void ShowStatus() => StatusStrip.Visibility = busy || Status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    private void EnableControls()
    {
        var lighting = session != null && records.Length == 6;
        ShowStatus();
        Progress.IsActive = busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelReadButton.Visibility = readCancellation != null ? Visibility.Visible : Visibility.Collapsed;
        LightingPage.IsEnabled = lighting && !busy;
        DeviceBox.IsEnabled = discovery.Devices.Count > 1 && !busy;
        DeviceBox.Visibility = ShowWhen(discovery.Devices.Count > 1);
        DeviceBadge.Visibility = ShowWhen(discovery.Devices.Count <= 1);
        DeviceBadge.Text = DeviceName ?? "未检测到显卡";
        DetectButton.IsEnabled = !busy;
        TuningPanel.IsHitTestVisible = CoolingPanel.IsHitTestVisible = !busy;
        ExportButton.IsEnabled = !busy;
        ImportModelButton.IsEnabled = !busy && session != null;
        RestoreButton.IsEnabled = lighting && !busy && session!.HasBackup;
        UndoButton.IsEnabled = lighting && !busy && session!.CanUndo;
        DiscardLightButton.IsEnabled = lighting && !busy && HasLightingDraft;
        bool ready = lighting && !busy && records[0].Power && ValidLightingInput;
        bool switchBank = lighting && CanApplyOutput && outputBank != Key.Bank;
        string action = "应用";
        if (switchBank) action = drafts.Count == 0 ? "输出此方案" : "应用并输出";
        else if (LoadSwitch.IsOn || (drafts.Count > 0 && !drafts.Keys.Any(key => key.Bank == ActiveBank)))
            action = "保存灯效";
        ApplyButton.Content = HomeApplyButton.Content = action;
        ApplyButton.IsEnabled = HomeApplyButton.IsEnabled = ready && (drafts.Count > 0 || switchBank);
        SaveLightsButton.IsEnabled = ready && drafts.Count > 0;
        HomeLightControls.IsEnabled = !busy;
        HomeLightControls.Visibility = ShowWhen(lighting);
        HomeLightingUnavailable.Visibility = ShowWhen(!lighting);
        NoGpuButton.Visibility = ShowWhen(session == null);
        NoGpuButton.IsEnabled = !busy;
        OutputIdleButton.IsEnabled = OutputLoadButton.IsEnabled = lighting && !busy && !LoadSwitch.IsOn;
        LoadSwitch.IsEnabled = MusicSwitch.IsEnabled = lighting && !busy && !paused;
        TrayButton.IsEnabled = follower != null;
        LightingNav.IsEnabled = LightingShortcut.IsEnabled = lighting;
        InstrumentBar.Visibility = ShowWhen(session != null);
        SceneToggle.Visibility = ShowWhen(session != null);
        QuickProfiles.Visibility = ShowWhen(CanProfile);
        QuickProfiles.IsEnabled = !busy && !profileLoadError;
        ProfilesNav.IsEnabled = CanProfile;
        PerformanceNav.IsEnabled = session != null;
        if (Navigation.SelectedItem is NavigationViewItem { IsEnabled: false }) Navigation.SelectedItem = HomeNav;
        EnableProfileControls();
    }
    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (LightingPage == null) return;
        var item = args.SelectedItem as NavigationViewItem;
        TitleText.Text = args.IsSettingsSelected ? "设置" : item?.Content as string ?? "主页";
        HomePage.Visibility = ShowWhen(item == HomeNav);
        LightingPage.Visibility = ShowWhen(item == LightingNav);
        FansPage.Visibility = ShowWhen(item == PerformanceNav);
        ProfilesPage.Visibility = ShowWhen(item == ProfilesNav);
        DevicePage.Visibility = ShowWhen(args.IsSettingsSelected);
        EditLayoutButton.Visibility = HomePage.Visibility;
        ArrangeScene();
        PageScroll.ChangeView(null, 0, null, true);
        if (syncing) return;
        if (item == HomeNav) SelectActiveBank();
        AnimatePage(args.IsSettingsSelected ? DevicePage : item == LightingNav ? LightingPage :
            item == PerformanceNav ? FansPage : item == ProfilesNav ? ProfilesPage : HomePage);
        UpdateScene();
        DrawCharts();
    }
    private static Visibility ShowWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private async void RefreshDevices(object sender, RoutedEventArgs args) => await Work(Scan, cancellable: true);
    private async void SelectDevice(object sender, SelectionChangedEventArgs args)
    {
        if (syncing || busy) return;
        await Work(async () =>
        {
            if ((HasLightingDraft || HasTuningDraft) && !await Confirm("切换显卡并丢弃待应用的修改？", null, "切换"))
            {
                syncing = true;
                DeviceBox.SelectedItem = discovery.Devices.Select(device => device.Identity).FirstOrDefault(id => id.Key == session?.Identity.Key);
                syncing = false;
                return;
            }
            await BindDevice();
        }, cancellable: true);
    }
    private void SetRecords(ZoneRecord[] updated)
    {
        records = updated;
        outputBank = ZoneRecord.SelectedBank(updated);
        audioLevel = updated.LastOrDefault()?.AudioLevel ?? 0;
    }
    private void SelectActiveBank()
    {
        if (records.Length > 0 && !HasLightingDraft && ActiveBank is byte bank && BankBox.SelectedIndex != bank)
            BankBox.SelectedIndex = bank;
    }
    private void SelectBank(object sender, SelectionChangedEventArgs args)
    {
        if (!syncing && records.Length > 0) PaintEditor();
    }
    private void SelectZone(object sender, SelectionChangedEventArgs args)
    {
        if (syncing || records.Length == 0 || ZoneChoices.SelectedIndex < 0) return;
        zone = (byte)ZoneChoices.SelectedIndex;
        PaintEditor();
    }
    private ZoneStyle StyleFor(ZoneKey key) => drafts.TryGetValue(key, out var style)
        ? style : records.Single(r => r.Key == key).Style;
    private bool invalidHex;
    private bool ValidLightingInput => !invalidHex && ModeBox.SelectedIndex >= 0;
    private void PaintEditor(bool updateHex = true)
    {
        syncing = true;
        try
        {
            var style = StyleFor(Key);
            ZoneTitle.Text = ZoneName(Key);
            ZoneChoices.SelectedIndex = zone;
            PowerSwitch.IsOn = records[0].Power;
            ModeBox.SelectedIndex = style.Mode < ZoneStyle.Effects.Count ? style.Mode : -1;
            EffectSpeed.Value = style.Speed;
            DirectionBox.SelectedIndex = style.Direction <= 4 ? style.Direction : 0;
            Brightness.Value = Math.Min(100, (int)style.Brightness);
            HexBox.Visibility = ShowWhen(!style.IsFullColor);
            if (updateHex)
            {
                if (invalidHex) Status.Text = "";
                invalidHex = false;
                HexBox.Text = style.IsFullColor ? "" : style.Color;
            }
            HomeColors.ShowSelection(style);
            ZoneColors.ShowSelection(style);
            HomeSwatch.Background = LightColorPicker.Swatch(style);
            PresetBox.SelectedIndex = HomePresetBox.SelectedIndex = -1;
            PaintLightSwatches(style);
        }
        finally { syncing = false; }
        EnableControls();
    }
    private static string ZoneName(ZoneKey key) => key.Bank == 0 ? $"区域 {key.Zone}" : key.Zone == 0 ? "Logo" : "顶部风扇圈";
    private void PaintLightSwatches(ZoneStyle style)
    {
        Brush Lamp(byte index)
        {
            var lamp = StyleFor(new(Key.Bank, index));
            return !records[0].Power || lamp.Brightness == 0
                ? new SolidColorBrush(Color.FromArgb(255, 114, 114, 114)) : LightColorPicker.Swatch(lamp);
        }
        LogoLabel.Text = ZoneName(new(Key.Bank, 0));
        RingLabel.Text = ZoneName(new(Key.Bank, 1));
        LogoColor.Background = Lamp(0);
        RingColor.Background = Lamp(1);
        AutomationProperties.SetName(LogoButton, LogoLabel.Text);
        AutomationProperties.SetName(RingButton, RingLabel.Text);
        HomeBrightness.Value = Math.Min(100, (int)style.Brightness);
        QuickValue.Text = BrightnessValue.Text = $"{style.Brightness}%";
        AnimationControls.Visibility = ShowWhen(style.Mode is not (0 or 5));
        DirectionBox.Visibility = ShowWhen(style.Mode is 2 or 8 or 9 or 10 or 11 or 12);
        EffectSpeed.Visibility = ShowWhen(style.Mode != 11);
        UpdateScene();
    }
    private void EditDraft()
    {
        if (syncing || records.Length == 0 || ModeBox.SelectedIndex < 0) return;
        var style = StyleFor(Key) with
        {
            Brightness = (byte)Brightness.Value, Mode = (byte)ModeBox.SelectedIndex,
            Speed = (byte)EffectSpeed.Value, Direction = (byte)Math.Max(0, DirectionBox.SelectedIndex)
        };
        StoreDraft(style);
        syncing = true;
        try { PaintLightSwatches(style); }
        finally { syncing = false; }
        EnableControls();
    }
    private void StoreDraft(ZoneStyle style)
    {
        if (style == records.Single(r => r.Key == Key).Style) drafts.Remove(Key);
        else drafts[Key] = style;
        Status.Text = invalidHex ? "请输入六位 HEX 颜色值" :
            style.Brightness == 0 && drafts.ContainsKey(Key) ? "亮度为 0%，此灯区将熄灭" :
            drafts.Count > 0 ? $"待应用 · {drafts.Count} 个灯区" : "";
    }
    private void SetDraft(ZoneStyle style, bool updateHex = true)
    {
        invalidHex = false;
        StoreDraft(style);
        PaintEditor(updateHex);
    }
    private void EditHex(object sender, TextChangedEventArgs args)
    {
        if (syncing || records.Length == 0 || HexBox.Visibility == Visibility.Collapsed) return;
        var style = StyleFor(Key);
        if (!invalidHex && HexBox.Text == style.Color) return;
        if (LightColorPicker.ParseRgb(HexBox.Text) is not Color color)
        {
            invalidHex = true;
            Status.Text = "请输入六位 HEX 颜色值";
            EnableControls();
            return;
        }
        SetDraft(style.SelectColor(LightPalette.Custom, Hex(color)), updateHex: false);
    }
    private void EditMode(object sender, SelectionChangedEventArgs args) => EditDraft();
    private void EditBrightness(object sender, RangeBaseValueChangedEventArgs args) => EditDraft();
    private void EditHomeBrightness(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!syncing && Brightness != null && records.Length > 0) Brightness.Value = args.NewValue;
    }
    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private async void ChooseColor(byte index)
    {
        if (syncing || busy || records.Length == 0) return;
        var style = StyleFor(Key);
        if (index != LightPalette.Custom)
        {
            SetDraft(style.SelectColor(index));
            return;
        }
        await Work(async () =>
        {
            var initial = style.IsFullColor || (style.Brightness == 0 && style.Color is "#010101" or "#000000")
                ? Microsoft.UI.Colors.White : LightColorPicker.ParseRgb(style.Color)!.Value;
            var picker = new ColorPicker
            {
                Color = initial, PreviousColor = initial, IsAlphaEnabled = false,
                IsColorSliderVisible = true, IsMoreButtonVisible = false,
                IsColorChannelTextInputVisible = true, IsHexInputVisible = true,
                ColorSpectrumComponents = ColorSpectrumComponents.HueSaturation
            };
            var dialog = new ContentDialog
            {
                XamlRoot = PageGrid.XamlRoot, Title = "自定义颜色", Content = picker,
                PrimaryButtonText = "确定", CloseButtonText = "取消"
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
                SetDraft(style.SelectColor(LightPalette.Custom, Hex(picker.Color)));
        });
    }
    private void Darken(object sender, RoutedEventArgs args) => Brightness.Value = 0;
    private void DiscardLights(object sender, RoutedEventArgs args)
    {
        drafts.Clear();
        PaintEditor();
        Status.Text = "";
    }
    private async Task UpdateRecords(Func<ZoneRecord[]> operation, string message, bool discardDrafts = true, bool editLighting = true)
    {
        if (session == null) return;
        writingRecords = true;
        try
        {
            var updated = await Task.Run(operation);
            if (editLighting) SetRecords(updated);
        }
        catch
        {
            if (!editLighting) throw;
            try { SetRecords(await Task.Run(session.ReadRecords)); }
            catch { SetRecords([]); reconnect = true; }
            if (!closed && records.Length > 0) PaintEditor();
            throw;
        }
        finally { writingRecords = false; }
        if (closed) return;
        if (editLighting && discardDrafts) drafts.Clear();
        if (editLighting) PaintEditor();
        Status.Text = message;
        UpdateProfileState();
    }
    private async void Apply(object sender, RoutedEventArgs args)
    {
        var pending = new Dictionary<ZoneKey, ZoneStyle>(drafts);
        byte bank = Key.Bank;
        bool applyOutput = sender is Button button && (button == ApplyButton || button == HomeApplyButton) && CanApplyOutput;
        await Work(async () =>
        {
            if (pending.Count > 0)
                await UpdateRecords(() => session!.Apply(pending), "灯光已保存");
            if (applyOutput && outputBank != bank && !closed && !closeAfterWrite) await SwitchOutput(bank);
        });
    }
    private async void Undo(object sender, RoutedEventArgs args) =>
        await Work(() => UpdateRecords(session!.Undo, "已撤销"));
    private async void TogglePower(object sender, RoutedEventArgs args)
    {
        if (syncing || session == null || records.Length == 0) return;
        bool enabled = PowerSwitch.IsOn;
        await Work(() => UpdateRecords(() => session.Power(enabled), enabled ? "整卡灯光已开启" : "整卡灯光已关闭", false));
    }
    private async void Restore(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = "恢复首次修改前的灯光？", Content = session!.Identity.Name,
            PrimaryButtonText = "恢复", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await UpdateRecords(session.RestoreOriginal, "已恢复初始灯光");
    });
    private void ChoosePreset(object sender, SelectionChangedEventArgs args)
    {
        if (syncing || sender is not ComboBox { SelectedItem: Preset preset } || records.Length == 0) return;
        SetDraft(preset.Style);
    }
    private async void SavePreset(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (!ValidLightingInput) throw new FormatException("请先选择有效的颜色和灯效。");
        var name = new TextBox { Header = "名称", MaxLength = 64 };
        var dialog = new ContentDialog { XamlRoot = PageGrid.XamlRoot, Title = "保存灯光预设", Content = name,
            PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        session!.Store.SavePreset(name.Text, StyleFor(Key));
        SetPresets(session.Store.Presets());
        Status.Text = "预设已保存";
    });
    private async void SelectOutput(object sender, RoutedEventArgs args) =>
        await Work(() => SwitchOutput((Button)sender == OutputIdleButton ? (byte)0 : (byte)1));

    private async Task SwitchOutput(byte bank)
    {
        writingRecords = true;
        outputBank = null;
        try
        {
            await Task.Run(() => session!.RequestBank(bank));
            outputBank = bank;
            SelectActiveBank();
            Status.Text = bank == 0 ? "已切换到待机方案" : "已切换到负载方案";
        }
        finally
        {
            writingRecords = false;
            UpdateScene();
        }
    }
    private async Task StopFollowing()
    {
        await ReleaseFollower();
        if (closed) return;
        syncing = true;
        LoadSwitch.IsOn = MusicSwitch.IsOn = false;
        syncing = false;
        UpdateScene();
    }
    private async Task ReleaseFollower()
    {
        var previous = follower;
        follower = null;
        if (previous != null) await previous.DisposeAsync();
        outputBank = previous?.Bank ?? outputBank;
        audioLevel = previous?.Level ?? audioLevel;
        UpdateScene();
    }
    private void StartFollowing(bool load, bool audio)
    {
        if (session == null || (!load && !audio)) return;
        syncing = true;
        LoadSwitch.IsOn = load;
        MusicSwitch.IsOn = audio;
        syncing = false;
        follower = new(session, load, audio, preferences.AudioEndpoint);
        UpdateScene();
    }
    private async void ChangeFollowing(object sender, RoutedEventArgs args)
    {
        if (syncing || busy || session == null) return;
        await Work(async () =>
        {
            await ReleaseFollower();
            if (closed) return;
            if (!paused && (LoadSwitch.IsOn || MusicSwitch.IsOn))
                StartFollowing(LoadSwitch.IsOn, MusicSwitch.IsOn);
            if (HomePage.Visibility == Visibility.Visible) SelectActiveBank();
        });
    }
    private void HideToTray(object sender, RoutedEventArgs args) => TryHideToTray();
    private bool TryHideToTray()
    {
        try
        {
            if (TryLeaveIdleIcon())
            {
                DispatcherQueue.TryEnqueue(Close);
                return true;
            }
            tray ??= new TrayIcon(this, async () => { await Work(PauseBackground); ShowWindow(); }, RequestExit);
            tray.Show();
            AppWindow.Hide();
            UpdateVisibility();
            return true;
        }
        catch (Exception ex) { Warning(ex.Message); return false; }
    }
    internal void ShowWindow()
    {
        tray?.Hide();
        AppWindow.Show();
        Activate();
    }
    private bool background;
    private void UpdateVisibility()
    {
        if (closed) return;
        bool hidden = !AppWindow.IsVisible || AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
            { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized };
        if (background == hidden) return;
        background = hidden;
        UpdateStageVisibility();
        if (background) stage?.Dispose();
        else if (session != null) _ = LoadScene();
        timer.Stop();
        if (!hidden || profiles.Automatic) timer.Start();
        if (!hidden) Poll(this, EventArgs.Empty);
    }

    private void AddChannel(uint id)
    {
        if (fanRows.ContainsKey(id)) return;
        int index = fanRows.Keys.TakeWhile(k => k < id).Count();
        FanRow BuildRow(StackPanel parent, bool home)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = home ? $"通道 {id}" : $"风扇通道 {id}", VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(label);
            var value = new TextBlock { Style = (Style)Application.Current.Resources["InstrumentReading"], FontSize = 16 };
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            var duty = new ProgressBar { Minimum = 0, Maximum = 100, Foreground = Accent, Height = 5 };
            var row = new StackPanel { Spacing = 4, Children = { grid, duty } };
            parent.Children.Insert(index, row);
            return new(value, duty);
        }
        fanRows[id] = (BuildRow(HomeFanRows, true), BuildRow(FanRows, false));
        ArrangePerformance();
    }
    private void DisplaySensors(Telemetry reading)
    {
        sample = reading;
        if (session?.Fans is { Status.Length: > 0 } control)
        {
            if (!control.Active && currentCooling.Length > 0)
            {
                currentCooling = [];
                DisplayCooling();
                UpdateProfileState();
            }
            FanState.Text = control.Status;
        }
        stage?.Sample(reading);
        UpdateSceneContext();
        foreach (var fan in reading.Fans) AddChannel(fan.Channel);
        foreach (var (id, (home, performance)) in fanRows)
        {
            var fan = reading.Fan(id);
            var value = fan == null ? "—" : $"{fan.Rpm} RPM" + (fan.DutyPercent is { } dutyPercent ? $"  ·  {dutyPercent}%" : "");
            home.Value.Text = performance.Value.Text = value;
            home.Duty.Visibility = performance.Duty.Visibility = ShowWhen(fan?.DutyPercent != null);
            home.Duty.Value = performance.Duty.Value = fan?.DutyPercent ?? 0;
            AutomationProperties.SetName(performance.Value, fan == null ? $"通道 {id} 暂不可用" : $"通道 {id} 每分钟 {fan.Rpm} 转");
            AutomationProperties.SetName(home.Value, $"通道 {id}   {value}");
        }
        DisplayPerformance(reading);
        if (session == null) return;
        var idCard = session.Identity;
        var duty = string.Join("    ", reading.Fans.Select(f => $"通道 {f.Channel}  {f.DutyPercent?.ToString() ?? "—"}%"));
        DeviceDetail.Text = $"PCI    {idCard.Pci}\n总线 / 插槽    {idCard.BusLabel}\n控制器    {(idCard.Controller.Length > 0 ? idCard.Controller : "未识别")}\nVBIOS    {idCard.Bios}\nNVIDIA 驱动    {idCard.Driver}\nP-State    {(reading.PState.HasValue ? $"P{reading.PState}" : "—")}\n驱动占空比    {duty}";
    }
    private async void Poll(object? sender, object args)
    {
        if (closed) return;
        if (background)
        {
            await CheckAutomaticProfile();
            return;
        }
        if (sample.IsStale(DateTimeOffset.UtcNow)) DisplaySensors(Telemetry.Unavailable);
        if (busy || polling) return;
        if (reconnect) { await Work(Scan, cancellable: true); return; }
        if (session is not { } current) return;
        polling = true;
        try
        {
            var reading = await Task.Run(current.SampleRecent);
            if (!closed && !background && ReferenceEquals(current, session)) DisplaySensors(reading);
        }
        catch (Exception ex)
        {
            if (!closed && ReferenceEquals(current, session))
            {
                DisplaySensors(Telemetry.Unavailable);
                Warning(ex.Message);
                reconnect = true;
            }
        }
        finally { polling = false; }
        if (!closed)
        {
            if (follower != null)
            {
                if (!busy && HomePage.Visibility == Visibility.Visible) SelectActiveBank();
                UpdateScene();
            }
            await CheckAutomaticProfile();
        }
    }
    private async void ExportReport(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        string json = session == null ? DeviceReport.Format(new { devices = Array.Empty<object>(), discovery.Issues })
            : DeviceReport.Format(await Task.Run(() => DeviceReport.Read(session, discovery.Issues)));
        if (closed) return;
        var preview = new TextBox { Text = json, IsReadOnly = true, AcceptsReturn = true, MaxHeight = 380,
            FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap };
        ScrollViewer.SetVerticalScrollBarVisibility(preview, ScrollBarVisibility.Auto);
        var dialog = new ContentDialog { XamlRoot = PageGrid.XamlRoot, Title = "设备诊断报告", Content = preview,
            PrimaryButtonText = "保存…", CloseButtonText = "返回" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var picker = new FileSavePicker { SuggestedFileName = demo ? "Z-OpenStorm-demo" : "Z-OpenStorm-device" };
        picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;
        await Windows.Storage.FileIO.WriteTextAsync(file, json);
        Status.Text = "报告已导出";
    });
    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        timer.Stop();
        stage?.Dispose();
        session?.Fans?.Dispose();
        tray?.Dispose();
        follower?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
