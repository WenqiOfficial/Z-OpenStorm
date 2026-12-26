using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<TuningParameter, int> initialValues = [];
    private TuningRange[] currentTuning = [];

    private void ConfigurePerformance(DeviceReport report)
    {
        initialValues.Clear();
        ConfigureCooling(report.FanLimits);
        ShowTuning(report.Tuning);
    }

    private static (string Title, string Unit, int Scale) TuningLabel(TuningParameter parameter) => parameter switch
    {
        TuningParameter.CoreOffset => ("核心偏移 · P0", "MHz", 1),
        TuningParameter.MemoryOffset => ("显存偏移 · P0", "MHz", 1),
        TuningParameter.PowerLimit => ("功耗上限", "W", 1000),
        _ => ("声学温度目标", "°C", 1)
    };

    private readonly Dictionary<TuningParameter, NumberBox> tuningInputs = [];

    // NumberBox commits on Enter or focus loss. Automatic rules must also respect a number mid-edit.
    private NumberBox? PendingNumberEdit()
    {
        if (FansPage?.Visibility != Visibility.Visible || FansPage.XamlRoot is not { } root ||
            FocusManager.GetFocusedElement(root) is not TextBox text) return null;
        for (var parent = VisualTreeHelper.GetParent(text); parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is NumberBox box) return box.Text != text.Text ? box : null;
        return null;
    }

    private bool HasTuningDraft => tuningInputs.Values.Any(input => !double.IsFinite(input.Value)) ||
        currentTuning.Any(range => ProposedValue(range) != range.Current) ||
        (PendingNumberEdit() is { } editing && tuningInputs.ContainsValue(editing));

    private int ProposedValue(TuningRange range) =>
        checked((int)Math.Round(tuningInputs[range.Parameter].Value * TuningLabel(range.Parameter).Scale));

    private void LayoutPerformance(object sender, SizeChangedEventArgs args) => ArrangePerformance();

    private void ArrangePerformance()
    {
        bool tuning = TuningPanel.Visibility == Visibility.Visible;
        bool fans = fanRows.Count > 0 || CoolingPanel.Visibility == Visibility.Visible;
        ThermalPanel.Visibility = ShowWhen(fans);
        bool split = tuning && fans && FansPage.ActualWidth >= 846;
        JumpToFans.Visibility = ShowWhen(tuning && fans && !split);
        ArrangePair(FansPage, TuningPanel, ThermalPanel, split, new GridLength(1.1, GridUnitType.Star));
        Grid.SetRow(ThermalPanel, !split && tuning ? 1 : 0);
    }

    private void ShowTuning(TuningRange[] ranges, bool preserveDrafts = false)
    {
        // Keep only intentional changes. Unedited rows must follow any external driver changes.
        var pending = new Dictionary<TuningParameter, double>();
        if (preserveDrafts)
        {
            foreach (var before in currentTuning)
            {
                var input = tuningInputs[before.Parameter].Value;
                int? target = double.IsFinite(input) ? ProposedValue(before) : null;
                if (target == before.Current) continue;
                var next = ranges.FirstOrDefault(item => item.Parameter == before.Parameter);
                if (next == null || target < next.Minimum || target > next.Maximum)
                    throw new InvalidOperationException("驱动可用参数或范围已变化，请重新检测。");
                pending.Add(before.Parameter, input);
            }
        }
        currentTuning = ranges;
        TuningPanel.Visibility = ShowWhen(ranges.Length > 0);
        TuningRows.Children.Clear();
        tuningInputs.Clear();
        foreach (var range in ranges)
        {
            initialValues.TryAdd(range.Parameter, range.Current);
            var (title, unit, scale) = TuningLabel(range.Parameter);
            var editor = new NumberBox
            {
                Minimum = range.Minimum/(double)scale, Maximum = range.Maximum/(double)scale,
                Value = pending.GetValueOrDefault(range.Parameter, range.Current/(double)scale), Width = 112,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            var slider = new Slider
            {
                Minimum = editor.Minimum, Maximum = editor.Maximum,
                Value = double.IsFinite(editor.Value) ? editor.Value : range.Current/(double)scale,
                Foreground = Accent, StepFrequency = 1, SmallChange = 1,
                LargeChange = range.Parameter == TuningParameter.AcousticThreshold ? 1 : 10
            };
            tuningInputs.Add(range.Parameter, editor);
            AutomationProperties.SetName(editor, $"{title}，{unit}");
            AutomationProperties.SetName(slider, $"{title}，{unit}");
            bool sync = false;
            editor.ValueChanged += (_, _) =>
            {
                if (sync) return;
                if (double.IsFinite(editor.Value))
                {
                    double target = ProposedValue(range) / (double)scale;
                    sync = true;
                    if (editor.Value != target) editor.Value = target;
                    slider.Value = target;
                    sync = false;
                }
                UpdateTuningActions();
            };
            slider.ValueChanged += (_, _) =>
            {
                if (!sync) editor.Value = slider.Value;
            };
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var name = new TextBlock { Text = $"{title}  /  {unit}", TextWrapping = TextWrapping.Wrap };
            var actual = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            void UpdateLabel()
            {
                var value = range.Current/(double)scale;
                bool changed = !double.IsFinite(editor.Value) || editor.Value != value;
                actual.Text = !double.IsFinite(editor.Value) ? $"当前  {value:0.###} → —" :
                    changed ? $"当前  {value:0.###} → {editor.Value:0.###}" : $"当前  {value:0.###}";
                actual.Opacity = changed ? 1 : .7;
                if (changed) actual.Foreground = Accent;
                else actual.ClearValue(TextBlock.ForegroundProperty);
            }
            UpdateLabel();
            editor.ValueChanged += (_, _) => UpdateLabel();
            Grid.SetColumn(actual, 1);
            var header = new Grid { ColumnSpacing = 8, Children = { name, actual } };
            header.ColumnDefinitions.Add(new());
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(slider);
            Grid.SetColumn(editor, 1);
            row.Children.Add(editor);
            TuningRows.Children.Add(new StackPanel { Spacing = 3, Children = { header, row } });
            ToolTipService.SetToolTip(name, $"{editor.Minimum} – {editor.Maximum} {unit}");
        }
        UpdateTuningActions();
        ArrangePerformance();
    }

    private void UpdateTuningActions()
    {
        bool valid = tuningInputs.Values.All(input => double.IsFinite(input.Value));
        int changes = valid ? currentTuning.Count(range => ProposedValue(range) != range.Current) : 0;
        PendingTuning.Text = !valid ? "请输入有效数值" : changes > 0 ? $"{changes} 项待应用" : "";
        ApplyTuningButton.IsEnabled = changes > 0;
        CancelTuningButton.IsEnabled = !valid || changes > 0;
        InitialTuningButton.IsEnabled = currentTuning.All(range => initialValues[range.Parameter] >= range.Minimum &&
            initialValues[range.Parameter] <= range.Maximum) && currentTuning.Any(range =>
            !double.IsFinite(tuningInputs[range.Parameter].Value) || ProposedValue(range) != initialValues[range.Parameter]);
    }

    private void InitialTuning(object sender, RoutedEventArgs args)
    {
        foreach (var range in currentTuning)
            tuningInputs[range.Parameter].Value = initialValues[range.Parameter] / (double)TuningLabel(range.Parameter).Scale;
    }

    private void CancelTuning(object sender, RoutedEventArgs args)
    {
        foreach (var range in currentTuning)
            tuningInputs[range.Parameter].Value = range.Current / (double)TuningLabel(range.Parameter).Scale;
    }

    private async void ApplyTuning(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (session is not { } current || !ApplyTuningButton.IsEnabled || !HasTuningDraft ||
            tuningInputs.Values.Any(input => !double.IsFinite(input.Value))) return;
        var changes = currentTuning.Select(range => (Before: range, Target: ProposedValue(range)))
            .Where(change => change.Target != change.Before.Current).ToArray();
        if (changes.Length == 0) return;
        var details = changes.Select(change =>
        {
            var (title, unit, scale) = TuningLabel(change.Before.Parameter);
            return $"{title}    {change.Before.Current / (double)scale} → {change.Target / (double)scale} {unit}";
        });
        if (!await Confirm("应用性能调整？", string.Join('\n', details), "应用") || closed || session != current) return;
        writingRecords = true;
        try
        {
            Status.Text = "";
            Exception? failure = null;
            try { await Task.Run(() => current.Tune(changes)); }
            catch (Exception ex) { failure = ex; }
            try
            {
                var observed = await Task.Run(current.Tuning);
                if (closed || session != current) return;
                ShowTuning(observed, preserveDrafts: true);
            }
            catch (Exception readError)
            {
                var prefix = failure == null ? "" : $"{failure.Message} · ";
                PendingTuning.Text = "回读未确认";
                throw new IOException($"{prefix}性能参数回读未确认，已保留编辑值 · {readError.Message}");
            }
            UpdateProfileState();
            if (failure != null) throw new IOException(failure.Message);
            if (HasTuningDraft) throw new IOException("部分调整与回读不符，未生效的修改已保留。");
            Status.Text = $"已应用 {changes.Length} 项性能调整";
        }
        finally { writingRecords = false; }
    });
}
