using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<TuningParameter, int> initialValues = [];
    private TuningRange[] currentTuning = [];
    private FanSchedule[] currentCooling = [];
    private static IReadOnlyList<int> CurveTemperatures => FanSchedule.Temperatures;

    private void ConfigurePerformance(DeviceReport report)
    {
        initialValues.Clear();
        currentCooling = [];
        ShowTuning(report.Tuning);
        if (report.FanLimits is not { } limits) return;
        CoolingPanel.Visibility = Visibility.Visible;
        CoolingChannel.ItemsSource = Enumerable.Range(1, limits.Count).Select(i => $"NVML 风扇 {i}").ToArray();
        CoolingChannel.SelectedIndex = CoolingMode.SelectedIndex = 0;
        FanDuty.Minimum = limits.MinPercent;
        FanDuty.Maximum = limits.MaxPercent;
        FanDuty.Value = Math.Clamp(65, limits.MinPercent, limits.MaxPercent);
        CurveEditor.Children.Clear();
        int[] defaults = [35, 45, 70, 100];
        for (int i = 0; i < CurveTemperatures.Count; i++)
        {
            var input = new NumberBox
            {
                Header = $"{CurveTemperatures[i]} °C · %", Minimum = limits.MinPercent, Maximum = limits.MaxPercent,
                Value = Math.Clamp(defaults[i], limits.MinPercent, limits.MaxPercent),
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            input.ValueChanged += (_, _) => DrawCoolingCurve();
            Grid.SetColumn(input, i);
            CurveEditor.Children.Add(input);
        }
        DisplayCooling();
    }

    private static string CoolingText(CurvePoint[] points) => points.Length switch
    {
        0 => "驱动自动",
        1 => $"固定 {points[0].DutyPercent}%",
        _ => string.Join("  ·  ", points.Select(p => $"{p.Celsius} °C / {p.DutyPercent}%"))
    };

    private void DisplayCooling()
    {
        if (CoolingChannel.SelectedIndex < 0 || CurveEditor.Children.Count != CurveTemperatures.Count) return;
        var points = currentCooling.FirstOrDefault(item => item.Channel == CoolingChannel.SelectedIndex)?.Points ?? [];
        CoolingMode.SelectedIndex = points.Length switch { 0 => 0, 1 => 1, _ => 2 };
        if (points.Length == 1) FanDuty.Value = points[0].DutyPercent;
        if (points.Length == CurveTemperatures.Count)
            for (int i = 0; i < points.Length; i++) ((NumberBox)CurveEditor.Children[i]).Value = points[i].DutyPercent;
        FanState.Text = CoolingText(points);
    }

    private void ShowCooling(object sender, SelectionChangedEventArgs args)
    {
        if (CurveEditor == null) return;
        if (ReferenceEquals(sender, CoolingChannel)) DisplayCooling();
        FixedFan.Visibility = ShowWhen(CoolingMode.SelectedIndex == 1);
        CurvePanel.Visibility = ShowWhen(CoolingMode.SelectedIndex == 2);
        ApplyFanButton.IsEnabled = CoolingMode.SelectedIndex >= 0;
        DrawCoolingCurve();
    }

    private void ResizeCoolingChart(object sender, SizeChangedEventArgs args) => DrawCoolingCurve();

    private void DrawCoolingCurve()
    {
        if (CurveEditor == null || CoolingMode.SelectedIndex != 2 || CurveEditor.Children.Count != CurveTemperatures.Count) return;
        var width = CurveChart.ActualWidth;
        var height = CurveChart.ActualHeight;
        if (width < 16 || height < 16) return;
        if (CurveChart.Children.Count == 0)
        {
            CurveChart.Children.Add(new Polyline { Stroke = Accent, StrokeThickness = 2 });
            for (int i = 0; i < CurveTemperatures.Count; i++)
            {
                CurveChart.Children.Add(new Line { Stroke = Accent, Opacity = .18, StrokeThickness = 1 });
                CurveChart.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = Accent });
            }
        }
        var line = (Polyline)CurveChart.Children[0];
        line.Points.Clear();
        double previous = 0;
        for (int i = 0; i < CurveTemperatures.Count; i++)
        {
            var value = ((NumberBox)CurveEditor.Children[i]).Value;
            if (!double.IsFinite(value) || value < previous)
            {
                CurveChart.Opacity = 0;
                CurveHint.Text = "请按温度从低到高填写持平或递增的占空比。";
                ApplyFanButton.IsEnabled = false;
                return;
            }
            previous = value;
            var x = (i + .5) * width / CurveTemperatures.Count;
            var y = 6 + (height - 12) * (1 - value / 100);
            var guide = (Line)CurveChart.Children[1 + i * 2];
            guide.X1 = guide.X2 = x;
            guide.Y1 = y;
            guide.Y2 = height;
            var handle = CurveChart.Children[2 + i * 2];
            Canvas.SetLeft(handle, x - 5);
            Canvas.SetTop(handle, y - 5);
            line.Points.Add(new Point(x, y));
        }
        CurveChart.Opacity = 1;
        CurveHint.Text = "80 °C 起全速，85 °C 时恢复驱动自动控制";
        ApplyFanButton.IsEnabled = true;
    }

    private void DutyChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (DutyValue != null) DutyValue.Text = $"{args.NewValue:0}%";
    }

    private async void ApplyCooling(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (session?.Fans is not { } fans || CoolingChannel.SelectedIndex < 0) return;
        uint channel = (uint)CoolingChannel.SelectedIndex;
        var mode = (FanMode)CoolingMode.SelectedIndex;
        int duty = (int)FanDuty.Value;
        CurvePoint[] curve = [];
        if (mode == FanMode.Curve)
        {
            curve = CurveEditor.Children.Cast<NumberBox>().Select((box, i) =>
                new CurvePoint(CurveTemperatures[i], checked((int)Math.Round(box.Value)))).ToArray();
        }
        var summary = mode == FanMode.Manual ? $"固定 {duty}%" : CoolingText(curve);
        if (mode != FanMode.Automatic && !await Confirm($"接管风扇 {channel+1}？",
            $"{summary}\n80 °C 起全速，85 °C 或正常退出时恢复驱动自动控制。", "应用")) return;
        writingRecords = true;
        try
        {
            await Task.Run(() =>
            {
                switch (mode)
                {
                    case FanMode.Automatic: fans.RestoreAutomatic(channel); break;
                    case FanMode.Manual: fans.SetDuty(channel, duty); break;
                    case FanMode.Curve: fans.SetCurve(channel, curve); break;
                }
            });
            currentCooling = fans.Capture();
            DisplayCooling();
            UpdateProfileState();
        }
        finally { writingRecords = false; }
    });

    private static (string Title, string Unit, int Scale) TuningLabel(TuningParameter parameter) => parameter switch
    {
        TuningParameter.CoreOffset => ("核心偏移 · P0", "MHz", 1),
        TuningParameter.MemoryOffset => ("显存偏移 · P0", "MHz", 1),
        TuningParameter.PowerLimit => ("功耗上限", "W", 1000),
        _ => ("声学温度目标", "°C", 1)
    };

    private void ShowTuning(TuningRange[] ranges)
    {
        currentTuning = ranges;
        TuningPanel.Visibility = ShowWhen(ranges.Length > 0);
        TuningRows.Children.Clear();
        foreach (var range in ranges)
        {
            initialValues.TryAdd(range.Parameter, range.Current);
            var (title, unit, scale) = TuningLabel(range.Parameter);
            var editor = new NumberBox
            {
                Header = $"{title}  /  {unit}", Minimum = range.Minimum/(double)scale, Maximum = range.Maximum/(double)scale,
                Value = range.Current/(double)scale, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
            };
            var apply = new Button { Content = "应用", VerticalAlignment = VerticalAlignment.Bottom, IsEnabled = false };
            var reset = new Button { Content = "初值", VerticalAlignment = VerticalAlignment.Bottom };
            reset.Click += (_, _) => editor.Value = initialValues[range.Parameter]/(double)scale;
            editor.ValueChanged += (_, _) => apply.IsEnabled = double.IsFinite(editor.Value) && editor.Value*scale != range.Current;
            apply.Click += async (_, _) => await Work(async () =>
            {
                if (session is not { } current) return;
                int value = checked((int)Math.Round(editor.Value*scale));
                if (!await Confirm(title, $"{range.Current/(double)scale} → {value/(double)scale} {unit}", "应用")) return;
                writingRecords = true;
                try
                {
                    await Task.Run(() => current.Tune(range, value));
                    Status.Text = $"{title} · {value/(double)scale} {unit}";
                }
                finally
                {
                    try
                    {
                        ShowTuning(await Task.Run(current.Tuning));
                        UpdateProfileState();
                    }
                    finally { writingRecords = false; }
                }
            });
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(reset, 1);
            Grid.SetColumn(apply, 2);
            row.Children.Add(editor);
            row.Children.Add(reset);
            row.Children.Add(apply);
            TuningRows.Children.Add(row);
        }
    }
}
