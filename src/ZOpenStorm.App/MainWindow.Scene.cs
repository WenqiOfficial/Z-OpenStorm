using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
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
    private byte? outputBank;
    private bool Motion => uiSettings.AnimationsEnabled && !preferences.ReduceMotion && !accessibility.HighContrast;
    private string ModelFolder => Path.Combine(settingsRoot, "Models");
    private bool Red => preferences.Theme == 3;
    private SolidColorBrush Accent => (SolidColorBrush)Application.Current.Resources["StormAccent"];

    private void ApplyPalette()
    {
        bool light = Root.ActualTheme == ElementTheme.Light;
        var tint = Red ? Color.FromArgb(255, 255, 78, 86) : light
            ? Color.FromArgb(255, 0, 101, 147) : Color.FromArgb(255, 88, 213, 250);
        Accent.Color = accessibility.HighContrast ? uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent) : tint;
        var title = AppWindow.TitleBar;
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
        {
            var backgroundColor = light ? Microsoft.UI.Colors.White : Color.FromArgb(255, 17, 20, 26);
            title.BackgroundColor = title.ButtonBackgroundColor = backgroundColor;
            title.ForegroundColor = title.ButtonForegroundColor = light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
        }
        UpdateScene();
    }

    private async Task LoadScene()
    {
        int request = ++modelRequest;
        stage?.Dispose();
        ModelPanel.Visibility = Visibility.Collapsed;
        StageText.Visibility = Visibility.Visible;
        RestoreModelButton.IsEnabled = false;
        StageTitle.Text = session?.Identity.Name.Replace("NVIDIA ", "").Replace(" · 演示", "") ?? "Z-OpenStorm";
        StageSeries.Text = session?.Identity.IsBaselineBoard == true ? "ZOTAC   /   至尊 PLUS OC" : "Z-OPENSTORM";
        if (session == null) return;
        string key = CardModel.BoardKey(session.Identity);
        var custom = Path.Combine(ModelFolder, key + ".glb");
        RestoreModelButton.IsEnabled = File.Exists(custom);
        var path = File.Exists(custom) ? custom : Path.Combine(AppContext.BaseDirectory, "Assets", "Models", key + ".glb");
        if (!File.Exists(path)) return;
        try
        {
            var model = await Task.Run(() => CardModel.Load(path));
            if (request != modelRequest || closed || !AppWindow.IsVisible || background) return;
            if (model.Board != key) throw new InvalidDataException("模型与板卡编号不匹配。");
            ModelPanel.Visibility = Visibility.Visible;
            StageText.Visibility = ShowWhen(Stage.ActualWidth / Stage.Height >= 2.32);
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
        StageText.Visibility = Visibility.Visible;
        Warning($"无法显示显卡模型 · {message}");
    }

    private void UpdateStageVisibility()
    {
        stage?.Suspend(background || PageScroll.VerticalOffset > Stage.ActualHeight + 110);
    }

    private void UpdateScene()
    {
        if (stage == null || closed) return;
        var page = Navigation.SelectedItem as NavigationViewItem;
        var view = page == LightingNav ? (zone == 0 ? View.Logo : View.Rings) :
            page == PerformanceNav ? View.Performance : page == ProfilesNav ? View.Profiles :
            page == HomeNav ? View.Home : View.Settings;
        stage.SetView(view, Motion, Red);
        var profile = page == ProfilesNav ? SelectedProfile : null;
        var bank = page == LightingNav || drafts.Count > 0 ? Key.Bank : follower?.Bank ?? outputBank ?? Key.Bank;
        ZoneStyle? Lamp(byte index)
        {
            if (records.Length == 0 || !(profile?.Power ?? records[0].Power)) return null;
            var key = new ZoneKey(bank, index);
            if (profile == null) return StyleFor(key);
            return profile.Zones.FirstOrDefault(item => item.Key == key)?.Style ?? records.Single(r => r.Key == key).Style;
        }
        stage.SetLights(Lamp(0), Lamp(1), follower);
    }

    private void AnimatePage(FrameworkElement page)
    {
        if (!Motion) return;
        var visual = ElementCompositionPreview.GetElementVisual(page);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, new Vector3(0, 9, 0));
        animation.InsertKeyFrame(1, Vector3.Zero, visual.Compositor.CreateCubicBezierEasingFunction(new(.18f,.8f), new(.3f,1)));
        animation.Duration = TimeSpan.FromMilliseconds(235);
        ElementCompositionPreview.SetIsTranslationEnabled(page, true);
        visual.StartAnimation("Translation", animation);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, .35f);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(185);
        visual.StartAnimation("Opacity", fade);
    }

    private void StageSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (StageText == null) return;
        StageText.Visibility = ShowWhen(args.NewSize.Width / args.NewSize.Height >= 2.32 || ModelPanel.Visibility == Visibility.Collapsed);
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
                if (CardModel.Load(temp).Board != key) throw new InvalidDataException($"请选择板卡 {key} 的模型。");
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
