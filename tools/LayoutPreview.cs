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
            CoolingMode.SelectedIndex = 2;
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
            profiles = ProfileLibrary.Empty with { Profiles = [example], DefaultId = example.Id };
            activeProfile = example.Id;
            RefreshProfiles();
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
                    "home" => HomeNav,
                    "performance" => PerformanceNav,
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
                frame.Source = stage.Capture(model);
                Root.UpdateLayout();
                DrawCharts();
                DrawCoolingCurve();
                var target = new RenderTargetBitmap();
                await target.RenderAsync(Root, width, 800);
                var path = Path.Combine(output, $"{name}-{width}.png");
                await SaveLayout(target, path);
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

    private static async Task SaveLayout(RenderTargetBitmap target, string path)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporary).AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                using var pixels = DataReader.FromBuffer(await target.GetPixelsAsync());
                var data = new byte[pixels.UnconsumedBufferLength];
                pixels.ReadBytes(data);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)target.PixelWidth, (uint)target.PixelHeight, 96, 96, data);
                await encoder.FlushAsync();
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
