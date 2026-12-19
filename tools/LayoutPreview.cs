using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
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
            preferences = preferences with { ReduceMotion = true };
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
            records = report.Records;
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
            StageSeries.Text = "ZOTAC   /   至尊 PLUS OC";
            StageTitle.Text = "RTX 2080 Ti";
            ModelPanel.Visibility = Visibility.Visible;
            // RenderTargetBitmap skips Direct3D swap chains. Use the same model's rendered views.
            var model = new Image { Stretch = Stretch.Uniform };
            Stage.Children.Insert(1, model);
            var name = Environment.GetCommandLineArgs()[1];
            (object? nav, string view) = name switch
            {
                "home" => (HomeNav, "front"),
                "performance" => (PerformanceNav, "exploded"),
                "lighting" => (LightingNav, "side"),
                "profiles" => (ProfilesNav, "front"),
                "settings" => (null, "rear"),
                _ => throw new ArgumentException(name)
            };
            using var file = File.OpenRead(Path.Combine("models", view + ".png"));
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(file.AsRandomAccessStream());
            model.Source = bitmap;
            foreach (int width in new[] { 1200, 640 })
            {
                Console.WriteLine($"{name}-{width}.png");
                Root.Width = width;
                Root.Height = 800;
                Navigation.IsPaneOpen = width >= Navigation.ExpandedModeThresholdWidth;
                model.Margin = new Thickness(width > 820 ? (width - Navigation.OpenPaneLength - 40) * .36 : 0, 0, 0, 0);
                Root.Measure(new Size(width, 800));
                Root.Arrange(new Rect(0, 0, width, 800));
                Root.UpdateLayout();
                Navigation.SelectedItem = nav ?? Navigation.SettingsItem;
                Navigation.IsPaneOpen = width >= Navigation.ExpandedModeThresholdWidth;
                await Task.Delay(400);
                ArrangeScene();
                Root.UpdateLayout();
                DrawCharts();
                DrawCoolingCurve();
                var target = new RenderTargetBitmap();
                await target.RenderAsync(Root, width, 800);
                using var stream = File.Create(Path.Combine(output, $"{name}-{width}.png")).AsRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                using var pixels = DataReader.FromBuffer(await target.GetPixelsAsync());
                var data = new byte[pixels.UnconsumedBufferLength];
                pixels.ReadBytes(data);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)target.PixelWidth, (uint)target.PixelHeight, 96, 96, data);
                await encoder.FlushAsync();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        finally { Application.Current.Exit(); }
    }
}
