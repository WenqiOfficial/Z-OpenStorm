using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using Windows.UI;
using ZOpenStorm.App.Scene;
using ZOpenStorm.Core;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private CardStage? stage;
    private int modelRequest;
    private bool Motion => uiSettings.AnimationsEnabled && !preferences.ReduceMotion && !accessibility.HighContrast;
    private string ModelFolder => Path.Combine(settingsRoot, "Models");
    private bool Red => preferences.Theme == 3;
    private SolidColorBrush Accent => (SolidColorBrush)Application.Current.Resources["StormAccent"];
    private readonly SolidColorBrush hoverAccent = new() { Opacity = .90 };
    private readonly SolidColorBrush pressedAccent = new() { Opacity = .80 };

    private void ConfigureControlColors()
    {
        Root.ActualThemeChanged += (_, _) => ApplyPalette();
        if (accessibility.HighContrast) return;
        var colors = Root.Resources;
        foreach (var key in new[] { "SliderThumbBackground", "SliderTrackValueFill", "AccentButtonBackground",
            "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "ToggleSwitchFillOn", "ToggleSwitchStrokeOn" })
        {
            colors[key] = Accent;
            colors[key + "PointerOver"] = hoverAccent;
            colors[key + "Pressed"] = pressedAccent;
        }
        colors["NavigationViewSelectionIndicatorForeground"] = Accent;
        colors["ListViewItemSelectionIndicatorBrush"] = Accent;
    }

    private void ApplyPalette()
    {
        bool light = Root.ActualTheme == ElementTheme.Light;
        var tint = Red ? Color.FromArgb(255, 255, 78, 86) : light
            ? Color.FromArgb(255, 0, 101, 147) : Color.FromArgb(255, 88, 213, 250);
        Accent.Color = accessibility.HighContrast ? uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent) : tint;
        hoverAccent.Color = pressedAccent.Color = Accent.Color;
        var title = AppWindow.TitleBar;
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
        {
            var backgroundColor = light ? Microsoft.UI.Colors.White : Color.FromArgb(255, 17, 20, 26);
            title.BackgroundColor = title.ButtonBackgroundColor = backgroundColor;
            title.ForegroundColor = title.ButtonForegroundColor = light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
        }
        UpdateScene();
    }

    private string? DeviceName => session?.Identity.Name.Replace("NVIDIA GeForce ", "").Replace(" · 演示", "");

    private void SetStageIdentity()
    {
        StageTitle.Text = DeviceName ?? "Z-OpenStorm";
        StageSeries.Text = session?.Identity.IsBaselineBoard == true ? "ZOTAC   /   至尊 PLUS OC" : "Z-OPENSTORM";
    }

    private async Task LoadScene()
    {
        int request = ++modelRequest;
        stage?.Dispose();
        ModelPanel.Visibility = Visibility.Collapsed;
        RestoreModelButton.IsEnabled = false;
        SetStageIdentity();
        ArrangeScene();
        if (session == null) return;
        string key = CardModel.BoardKey(session.Identity);
        var custom = Path.Combine(ModelFolder, key + ".glb");
        var hasCustom = File.Exists(custom);
        RestoreModelButton.IsEnabled = hasCustom;
        if (preferences.HideModel) return;
        var standard = Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "openstorm.glb");
        try
        {
            CardModel model;
            try
            {
                model = await Task.Run(() => CardModel.Load(hasCustom ? custom : standard));
                if (!model.Supports(key)) throw new InvalidDataException("模型与板卡编号不匹配。");
            }
            catch (Exception ex) when (hasCustom)
            {
                if (request != modelRequest || closed) return;
                Warning($"已使用通用模型 · {ex.Message}");
                model = await Task.Run(() => CardModel.Load(standard));
            }
            if (request != modelRequest || closed || !AppWindow.IsVisible || background) return;
            ModelPanel.Visibility = Visibility.Visible;
            ArrangeScene();
            stage ??= new(ModelPanel, StageError);
            stage.Attach(model);
            stage.Sample(sample);
            UpdateScene();
            UpdateStageVisibility();
        }
        catch (Exception ex) { if (!closed && request == modelRequest) StageError(ex.Message); }
    }

    private void StageError(string message)
    {
        ModelPanel.Visibility = Visibility.Collapsed;
        ArrangeScene();
        Warning($"无法显示显卡模型 · {message}");
    }

    private async void ToggleScene(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        SavePreferences(preferences with { HideModel = !preferences.HideModel });
        await LoadScene();
        PageScroll.ChangeView(null, 0, null, true);
    });

    private void LayoutScene(object sender, SizeChangedEventArgs args) => ArrangeScene();

    private void ArrangeScene()
    {
        var page = Navigation.SelectedItem as NavigationViewItem;
        bool home = page == HomeNav, performance = page == PerformanceNav;
        bool visible = session != null && !preferences.HideModel;
        bool wide = SceneLayout.ActualWidth >= 780;
        bool beside = wide && visible && ModelPanel.Visibility == Visibility.Visible;
        string action = preferences.HideModel ? "展开 3D 显卡" : "收起 3D 显卡";
        SceneToggleIcon.Glyph = preferences.HideModel ? "\uE70D" : "\uE70E";
        AutomationProperties.SetName(SceneToggle, action);
        ToolTipService.SetToolTip(SceneToggle, action);
        SceneLayout.Visibility = ShowWhen(visible || performance);
        Stage.Visibility = ShowWhen(visible && (!performance || ModelPanel.Visibility == Visibility.Visible));
        // Keep the swap chain stable while changing views. Only resizing the window changes its height.
        Stage.Height = wide ? 190 : 156;
        PerformanceChart.Height = beside ? 88 : 52;
        StageText.Visibility = ShowWhen(!performance && (wide || ModelPanel.Visibility != Visibility.Visible));
        StageActions.Visibility = ShowWhen(home);
        TuneShortcut.Content = currentTuning.Length == 0 ? "性能趋势" : "性能调校";
        FanShortcut.Content = CoolingPanel.Visibility == Visibility.Visible ? "风扇控制" : "风扇转速";
        FanShortcut.Visibility = ThermalPanel.Visibility;
        HomeFanShortcut.Content = CoolingPanel.Visibility == Visibility.Visible ? "风扇控制  ›" : "查看转速  ›";
        HomeFanShortcut.IsEnabled = session != null && ThermalPanel.Visibility == Visibility.Visible;
        PerformanceGraph.Visibility = ShowWhen(performance);
        Grid.SetColumnSpan(PerformanceGraph, beside ? 1 : 2);
        Grid.SetRow(PerformanceGraph, !beside && Stage.Visibility == Visibility.Visible ? 1 : 0);
        UpdateSceneContext();
        UpdateStageVisibility();
    }

    private void UpdateSceneContext()
    {
        if (session == null || StageText.Visibility != Visibility.Visible) return;
        var page = Navigation.SelectedItem as NavigationViewItem;
        if (page == LightingNav)
        {
            StageSeries.Text = Key.Bank != ActiveBank || drafts.ContainsKey(Key) ? "灯光预览" : "当前输出";
            StageTitle.Text = ZoneName(Key);
            var style = records.Length > 0 ? StyleFor(Key) : null;
            StageContext.Text = style == null ? "等待读取" : !records[0].Power ? "整卡灯光已关闭" :
                $"{BankName(Key.Bank)}  /  {EffectName(style.Mode)}  /  {(style.IsFullColor ? "全彩" : style.Color)}  /  {style.Brightness}%";
        }
        else if (page == ProfilesNav)
        {
            StageSeries.Text = SelectedProfile == null ? "设备方案" : "方案预览";
            StageTitle.Text = SelectedProfile?.Name ?? DeviceName;
            StageContext.Text = SelectedProfile?.HasLighting == true && ActiveBank is byte bank
                ? $"灯光 · {BankName(bank)}方案" : DeviceName;
        }
        else
        {
            SetStageIdentity();
            StageContext.Text = page == HomeNav ? sample.Fans.Count == 0 ? Memory(sample.Performance?.MemoryTotalBytes) :
                $"{Memory(sample.Performance?.MemoryTotalBytes)}    /    {sample.Fans.Count} 路风扇" : session.Identity.Pci;
        }
    }

    private void UpdateStageVisibility()
    {
        bool offscreen = PageScroll.VerticalOffset > Stage.ActualHeight + 12;
        stage?.Suspend(background || preferences.HideModel || offscreen);
        bool identityVisible = session != null && !offscreen && Stage.Visibility == Visibility.Visible && StageText.Visibility == Visibility.Visible &&
            (activePage == HomePage || activePage == DevicePage);
        DeviceBadge.Visibility = ShowWhen(discovery.Devices.Count <= 1 && !identityVisible);
    }

    private void UpdateLightingState()
    {
        if (records.Length == 0) return;
        var active = ActiveBank;
        string state = active switch { 0 => "输出 · 待机", 1 => "输出 · 负载", _ => "输出待确认" };
        if (!records[0].Power) state = "整卡灯光已关闭";
        else if (active.HasValue && records.Where(record => record.Key.Bank == active && record.Key.Zone < 2)
            .All(record => record.Style.Brightness == 0)) state += " · 亮度 0%";
        OutputState.Text = state;

        var style = StyleFor(Key);
        string preview = Key.Bank != active || drafts.Keys.Any(key => key.Bank == Key.Bank) ? "预览 · " : "";
        HomeZone.Text = $"{preview}{(Key.Bank == 0 ? "待机" : "负载")} · {ZoneName(Key)} · {EffectName(style.Mode)}";
        if (style.Mode is 5 or 11 && !MusicSwitch.IsOn && (follower?.Level ?? audioLevel) == 0)
            HomeZone.Text += " · 无音频";
        string status = paused ? "灯光跟随与自动切换已暂停" : follower?.Status ?? "";
        if (style.Mode is 6 or 7 or 8)
            status = (status.Length > 0 ? status + " · " : "") + $"{EffectName(style.Mode)}预览自动变色，所选颜色会保留。";
        if (!paused && !MusicSwitch.IsOn && style.Mode is 5 or 11)
            status = (status.Length > 0 ? status + " · " : "") + $"{EffectName(style.Mode)} · 音乐跟随已关闭";
        FollowStatus.Text = status;
        FollowStatus.Visibility = ShowWhen(status.Length > 0);
    }

    private void UpdateScene()
    {
        if (closed) return;
        UpdateLightingState();
        UpdateSceneContext();
        if (stage == null || preferences.HideModel) return;
        var page = Navigation.SelectedItem as NavigationViewItem;
        var layout = session?.Identity is { HasLighting: true } id ? BoardCatalog.Resolve(id)?.Lights : null;
        var lightView = zone == layout?.Rear ? View.Rear : zone == layout?.Fans ? View.Rings : View.Side;
        var view = page == LightingNav ? lightView :
            page == PerformanceNav ? View.Performance : page == ProfilesNav ? View.Profiles :
            page == HomeNav ? View.Home : View.Settings;
        var focus = view != View.Performance ? HardwareFocus.None : selectedMetric switch
        {
            0 or 3 => HardwareFocus.Core,
            1 => HardwareFocus.Cooling,
            _ => HardwareFocus.Board
        };
        stage.SetView(view, Motion, Red, focus);
        var profile = page == ProfilesNav ? SelectedProfile : null;
        var bank = page == LightingNav || (page == HomeNav && HasLightingDraft) ? Key.Bank : ActiveBank;
        ZoneStyle? Lamp(byte? index)
        {
            if (index is not byte channel || bank is not byte selected || records.Length != 6 ||
                !(profile?.Power ?? records[0].Power)) return null;
            var key = new ZoneKey(selected, channel);
            if (page == LightingNav || page == HomeNav) return StyleFor(key);
            return profile?.Zones.FirstOrDefault(item => item.Key == key)?.Style ?? records.Single(r => r.Key == key).Style;
        }
        stage.SetLights(Lamp(layout?.Side), Lamp(layout?.Fans), Lamp(layout?.Rear), follower, audioLevel);
    }

    private void StageSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (StageText == null) return;
        stage?.Invalidate();
    }

    private async void ImportModel(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (session == null) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".glb");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file == null || closed) return;
        var key = CardModel.BoardKey(session.Identity);
        Directory.CreateDirectory(ModelFolder);
        var temp = Path.Combine(ModelFolder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await Task.Run(() =>
            {
                using (var input = File.OpenRead(file.Path))
                {
                    if (input.Length > 16777216) throw new InvalidDataException("模型超过 16 MiB。");
                    using var copy = File.Create(temp);
                    input.CopyTo(copy);
                }
                if (!CardModel.Load(temp).Supports(key)) throw new InvalidDataException($"请选择通用模型或板卡 {key} 的模型。");
            });
            if (closed) return;
            File.Move(temp, Path.Combine(ModelFolder, key + ".glb"), true);
            await LoadScene();
        }
        finally { File.Delete(temp); }
    });

    private async void RestoreModel(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (session == null) return;
        File.Delete(Path.Combine(ModelFolder, CardModel.BoardKey(session.Identity) + ".glb"));
        await LoadScene();
    });
}
