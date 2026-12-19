using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<TuningParameter, int> initialValues = [];
    private readonly Dictionary<int, string> appliedModes = [];
    private static readonly int[] CurveTemperatures = [35, 50, 65, 80];

    private void ConfigurePerformance(DeviceReport report)
    {
        initialValues.Clear();
        appliedModes.Clear();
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
        for (int i = 0; i < CurveTemperatures.Length; i++)
        {
            var input = new NumberBox
            {
                Header = $"{CurveTemperatures[i]} °C · %", Minimum = limits.MinPercent, Maximum = limits.MaxPercent,
                Value = Math.Clamp(defaults[i], limits.MinPercent, limits.MaxPercent),
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            Grid.SetColumn(input, i);
            CurveEditor.Children.Add(input);
        }
    }

    private void ShowCooling(object sender, SelectionChangedEventArgs args)
    {
        if (CurveEditor == null) return;
        FixedFan.Visibility = ShowWhen(CoolingMode.SelectedIndex == 1);
        CurveEditor.Visibility = ShowWhen(CoolingMode.SelectedIndex == 2);
        FanState.Text = appliedModes.GetValueOrDefault(CoolingChannel.SelectedIndex, "");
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
        var summary = mode switch
        {
            FanMode.Automatic => "驱动自动",
            FanMode.Manual => $"固定 {duty}%",
            _ => string.Join("  ·  ", curve.Select(p => $"{p.Celsius} °C / {p.DutyPercent}%"))
        };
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
            appliedModes[(int)channel] = FanState.Text = summary;
        }
        finally { writingRecords = false; }
    });

    private void ShowTuning(TuningRange[] ranges)
    {
        TuningPanel.Visibility = ShowWhen(ranges.Length > 0);
        TuningRows.Children.Clear();
        foreach (var range in ranges)
        {
            initialValues.TryAdd(range.Parameter, range.Current);
            var (title, unit) = range.Parameter switch
            {
                TuningParameter.CoreOffset => ("核心偏移 · P0", "MHz"),
                TuningParameter.MemoryOffset => ("显存偏移 · P0", "MHz"),
                TuningParameter.PowerLimit => ("功耗上限", "W"),
                _ => ("声学温度目标", "°C")
            };
            var scale = range.Parameter == TuningParameter.PowerLimit ? 1000 : 1;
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
                    try { ShowTuning(await Task.Run(current.Tuning)); }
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
