using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using ZOpenStorm.App.Scene;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    internal async Task ExportLayouts()
    {
        var output = Path.GetFullPath("artifacts/layouts");
        try
        {
            Directory.CreateDirectory(output);
            PageGrid.Loaded -= FirstLoad;
            var name = Environment.GetCommandLineArgs()[1];
            preferences = preferences with { ReduceMotion = true, Theme = name == "performance" ? 3 : 2 };
            ApplyPreferences();
            var device = new ReplayDevice();
            session = new DeviceSession(device, new LocalStore(settingsRoot, device.Identity));
            var report = DeviceReport.Read(session, []) with
            {
                FanLimits = new(2, 25, 100),
                Tuning = [
                    new(TuningParameter.CoreOffset, -300, 300, 0),
                    new(TuningParameter.MemoryOffset, -500, 1000, 0),
                    new(TuningParameter.PowerLimit, 150000, 340000, 300000),
                    new(TuningParameter.AcousticThreshold, 65, 88, 84)
                ]
            };
            var light = new ZoneStyle(Red ? "#FF172A" : "#34E2FD", 100, 0, ColorIndex: LightPalette.Custom);
            SetRecords(report.Records.Select(record => record.Key switch
            {
                { Bank: 1, Zone: 1 } when name == "lighting" => record.WithStyle(light.SelectColor(LightPalette.FullColor)),
                { Bank: 1, Zone: < 2 } => record.WithStyle(light),
                _ => record
            }).ToArray());
            ConfigurePerformance(report);
            if (name == "performance") CoolingMode.SelectedIndex = 2;
            var now = DateTimeOffset.UtcNow;
            for (int i = 60; i >= 0; i--)
            {
                var load = (uint)(40 + 26 * Math.Sin(i * .21) + 8 * Math.Cos(i * .65));
                history.Add(report.Sensors with
                {
                    Time = now.AddSeconds(-i), Celsius = 55 + (int)load / 7,
                    Performance = report.Sensors.Performance! with { GpuPercent = load, PowerWatts = 42 + load * 2 }
                });
            }
            DisplaySensors(history[^1]);
            PaintEditor();
            var example = LightingProfile.Capture("日常", session.Identity.Key, records, report.Tuning, []);
            var alternative = LightingProfile.Capture("游戏", session.Identity.Key, records.Select(record =>
                record.Key is { Bank: 1, Zone: 0 } ? record.WithStyle(light.SelectColor(0)) : record).ToArray(),
                report.Tuning.Select(range => range.Parameter == TuningParameter.CoreOffset
                    ? range with { Current = 60 } : range).ToArray(), [new(0, [new(0, 60)])]);
            profiles = ProfileLibrary.Empty with { Profiles = [example, alternative], DefaultId = example.Id };
            activeProfile = example.Id;
            RefreshProfiles(name == "profiles" ? alternative.Id : example.Id);
            EnableControls();
            SetStageIdentity();
            ModelPanel.Visibility = Visibility.Visible;
            var model = CardModel.Load(Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "openstorm.glb"));
            stage = new CardStage(ModelPanel, StageError);
            stage.Sample(sample);
            var frame = new Image { Stretch = Stretch.Fill };
            Stage.Children.Insert(1, frame);
            // Let WinUI attach the hidden root before the first layout pass.
            await Task.Delay(100);
            foreach (int width in new[] { 1200, 640 })
            {
                Root.Width = width;
                Root.Height = 800;
                Navigation.IsPaneOpen = width >= Navigation.ExpandedModeThresholdWidth;
                Root.UpdateLayout();
                Navigation.SelectedItem = name switch
                {
                    "home" or "interaction" => HomeNav,
                    "performance" or "motion" => PerformanceNav,
                    "lighting" => LightingNav,
                    "profiles" => ProfilesNav,
                    "settings" => Navigation.SettingsItem,
                    _ => throw new ArgumentException(name)
                };
                Navigation.IsPaneOpen = width >= Navigation.ExpandedModeThresholdWidth;
                await Task.Delay(400);
                ArrangeScene();
                Root.UpdateLayout();
                UpdateScene();
                if (name == "interaction")
                {
                    await VerifyEdits(output);
                    return;
                }
                if (name == "motion")
                {
                    var folder = Directory.CreateDirectory(Path.Combine(output, "motion"));
                    for (int i = 0; i <= 30; i++)
                    {
                        int ms = (int)Math.Round(i * MotionTiming.Disassembly / 30d);
                        var view = (WriteableBitmap)stage.CaptureTransition(model, View.Home, View.Performance, ms);
                        await SavePixels(view.PixelBuffer, view.PixelWidth, view.PixelHeight, Path.Combine(folder.FullName, $"frame-{i:D2}.png"));
                    }
                    Console.WriteLine($"31 WARP frames · {folder.FullName}");
                    return;
                }
                frame.Source = stage.Capture(model);
                Root.UpdateLayout();
                DrawCharts();
                DrawCoolingCurve();
                var target = new RenderTargetBitmap();
                await target.RenderAsync(Root, width, 800);
                var path = Path.Combine(output, $"{name}-{width}.png");
                await SavePixels(await target.GetPixelsAsync(), target.PixelWidth, target.PixelHeight, path);
                Console.WriteLine(path);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        finally
        {
            stage?.Dispose();
            Application.Current.Exit();
        }
    }

    private sealed class EditorReplay : ReplayDevice
    {
        public bool Offline { get; set; }
        public int Writes { get; private set; }
        public override ZoneRecord ReadZone(ZoneKey key) =>
            Offline ? throw new IOException("Offline") : base.ReadZone(key);
        public override void WriteZone(ZoneRecord record)
        {
            Writes++;
            base.WriteZone(record);
        }
    }

    // Use the real WinUI editors and a fresh replay journal. Never touch a saved demo profile.
    private async Task VerifyEdits(string output)
    {
        static void Check(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
            Console.WriteLine($"OK · {message}");
        }

        var replay = new EditorReplay();
        string root = Path.Combine(output, $"replay-{Guid.NewGuid():N}");
        var store = new LocalStore(root, replay.Identity);
        session = new DeviceSession(replay, store);
        try
        {
            var baseline = session.ReadRecords();
            SetRecords(baseline);
            Navigation.SelectedItem = LightingNav;
            BankBox.SelectedIndex = 1;
            PaintEditor();
            var logo = Key;
            sample = sample with { Time = DateTimeOffset.UtcNow.AddSeconds(-6) };
            bool sampled = false;
            await PickCustomColor(StyleFor(logo), async _ =>
            {
                await PollAsync();
                sampled = pickingColor && !busy && sample.Celsius.HasValue && !sample.IsStale(DateTimeOffset.UtcNow);
                return LightColorPicker.ParseRgb("#853AFF");
            });
            Check(sampled && drafts[logo].Color == "#853AFF", "Custom color keeps telemetry sampling");
            await PickCustomColor(StyleFor(logo), _ => Task.FromResult<Windows.UI.Color?>(null));
            Check(drafts[logo].Color == "#853AFF", "Cancel preserves the previous draft");
            BankBox.SelectedIndex = 0;
            var idle = Key;
            HexBox.Text = "#12";
            Check(incompleteColors.GetValueOrDefault(idle) == "#12", $"HEX captured in bank {idle.Bank} before navigation");
            BankBox.SelectedIndex = 1;
            BankBox.SelectedIndex = 0;
            Check(invalidHex && HexBox.Text == "#12" && !ApplyButton.IsEnabled, $"Incomplete HEX stays with its bank · {Key.Bank} · {HexBox.Text}");
            ChooseColor(LightPalette.FullColor);
            BankBox.SelectedIndex = 1;
            Navigation.SelectedItem = HomeNav;
            await ApplyLights(HomeApplyButton);
            Check(replay.ReadZone(logo).Style.Color == "#853AFF" && replay.ReadZone(idle) == baseline[0] &&
                drafts.Count == 1 && drafts[idle].IsFullColor, "Home applies only the visible zone");
            await UpdateRecords(session.Undo, "", discardDrafts: false);
            Check(records.SequenceEqual(baseline) && drafts[idle].IsFullColor, "Hardware undo keeps pending edits");

            int writes = replay.Writes;
            replay.Offline = true;
            await Work(() => ApplyLights(SaveLightsButton));
            Check(reconnect && RetryLightsButton.Visibility == Visibility.Visible && drafts[idle].IsFullColor,
                "Failed write and readback offer a retry without discarding edits");
            replay.Offline = false;
            await Work(ReloadLights);
            Check(!reconnect && records.SequenceEqual(baseline) && drafts[idle].IsFullColor && replay.Writes == writes,
                "Reload restores the same device without repeating a write");

            Navigation.SelectedItem = PerformanceNav;
            CoolingMode.SelectedIndex = (int)FanMode.Curve;
            Root.UpdateLayout();
            SetCurvePoint(curveNodes[1], 100);
            Check(curveNodes[1].Editor.Value == curveNodes[2].Editor.Value, "Curve drag stops at the adjacent point");
            curveNodes[1].Editor.Value = 90;
            Check(!ApplyFanButton.IsEnabled && coolingLine?.Points.Count == 4, "Invalid input retains the visible curve");
            SetCurvePoint(curveNodes[1], 53);
            CoolingChannel.SelectedIndex = 1;
            Check(CoolingMode.SelectedIndex == 0 && !ApplyFanButton.IsEnabled && HasCoolingDraft, "Channels have separate drafts");
            CoolingChannel.SelectedIndex = 0;
            Check(curveNodes[1].Editor.Value == 53 && ApplyFanButton.IsEnabled, "Returning to a channel restores its edits");
            tuningInputs[TuningParameter.CoreOffset].Value = 25;
            ShowTuning(currentTuning, preserveDrafts: true);
            Check(HasTuningDraft && tuningInputs[TuningParameter.CoreOffset].Value == 25, "Readback preserves pending tuning");
            var partial = new LightingProfile(Guid.NewGuid(), "局部", replay.Identity.Key, null,
                [new(logo, new ZoneStyle("#58D5FA", 85, 0, ColorIndex: LightPalette.Custom))]);
            profiles = profiles with { ManualId = partial.Id, Profiles = [partial] };
            Check(!ConflictingDrafts(partial).Any(), "A partial profile ignores unrelated edits");
            await ApplyProfileRecords(partial, "");
            Check(drafts[idle].IsFullColor && HasTuningDraft && HasCoolingDraft, "Partial apply leaves unrelated edits intact");
            ClearLightingDrafts();
            CancelTuning(this, new RoutedEventArgs());
            profiles = profiles with { Automatic = true, ManualId = null, DefaultId = partial.Id };
            await CheckAutomaticProfile();
            Check(!automaticEvaluated && HasCoolingDraft && !HasTuningDraft, "A cooling draft alone blocks automatic switching");
            DiscardCoolingDrafts();
            Check(!HasPendingEdits, "Discard restores the applied state");

            preferences = preferences with { ReduceMotion = false };
            Navigation.SelectedItem = HomeNav;
            Root.Width = 640;
            Navigation.IsPaneOpen = false;
            Root.UpdateLayout();
            OpenFans(HomeFanShortcut, new RoutedEventArgs());
            Root.UpdateLayout();
            for (int i = 0; i < 20 && stage?.IsSuspended != true; i++) await Task.Delay(20);
            double offset = PageScroll.VerticalOffset;
            Check(activePage == FansPage && offset > Stage.ActualHeight && stage?.IsSuspended == true,
                $"Narrow fan shortcut scrolls to the controls and suspends the offscreen stage · {offset}");
            Navigation.SelectedItem = LightingNav;
            Navigation.SelectedItem = HomeNav;
            Root.UpdateLayout();
            for (int i = 0; i < 20 && PageScroll.VerticalOffset >= 1; i++) await Task.Delay(20);
            Check(activePage == HomePage && PageScroll.VerticalOffset < 1, "Home returns to its own scroll position");
            Navigation.SelectedItem = PerformanceNav;
            Root.UpdateLayout();
            for (int i = 0; i < 20 && (Math.Abs(PageScroll.VerticalOffset - offset) > 1 || stage?.IsSuspended != true); i++)
                await Task.Delay(20);
            Check(activePage == FansPage && Math.Abs(PageScroll.VerticalOffset - offset) <= 1 && stage?.IsSuspended == true,
                "Rapid navigation restores the performance page position");
            OpenPerformance(HomePage, new RoutedEventArgs());
            Root.UpdateLayout();
            for (int i = 0; i < 20 && stage?.IsSuspended != false; i++) await Task.Delay(20);
            Check(PageScroll.VerticalOffset < 1 && stage?.IsSuspended == false,
                "An explicit trend shortcut returns to the visible stage");
        }
        finally
        {
            if (Directory.Exists(store.DirectoryPath))
            {
                File.Delete(Path.Combine(store.DirectoryPath, "change.json"));
                File.Delete(Path.Combine(store.DirectoryPath, "original.json"));
                Directory.Delete(store.DirectoryPath);
                Directory.Delete(root);
            }
        }
    }

    private static async Task SavePixels(IBuffer buffer, int width, int height, string path)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporary).AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                using var pixels = DataReader.FromBuffer(buffer);
                var data = new byte[pixels.UnconsumedBufferLength];
                pixels.ReadBytes(data);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)width, (uint)height, 96, 96, data);
                await encoder.FlushAsync();
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
