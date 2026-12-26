using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using ZOpenStorm.Core;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private FanSchedule[] currentCooling = [];
    private FanChannelState[] coolingStates = [];
    private string coolingReadError = "";
    private bool readingCooling;
    private FanLimits? coolingLimits;
    private readonly Dictionary<int, CoolingDraft> coolingDrafts = [];
    private bool loadingCooling;
    private bool HasCoolingDraft => coolingDrafts.Count != 0 || EditingCurve;
    private bool EditingCurve => curveDrag != null ||
        (PendingNumberEdit() is { } editing && curveNodes.Any(node => node.Editor == editing));
    private static IReadOnlyList<int> CurveTemperatures => FanSchedule.Temperatures;

    // Empty points mean this application has not taken control of the channel.
    private CurvePoint[] AppliedCooling(int channel) =>
        currentCooling.FirstOrDefault(schedule => schedule.Channel == channel)?.Points ?? [];

    private FanChannelState? CoolingState(int channel) =>
        coolingStates.FirstOrDefault(state => state.Channel == channel);

    private bool CoolingKnown(int channel) => CoolingState(channel) switch
    {
        { Ownership: FanOwnership.DriverAutomatic } => AppliedCooling(channel).Length == 0,
        { Ownership: FanOwnership.LocalManual, Schedule: { } plan } => plan.Points.SequenceEqual(AppliedCooling(channel)),
        _ => false
    };

    private bool CoolingConfirmed(int channel, CoolingDraft draft) =>
        (session?.Fans == null || CoolingKnown(channel)) && draft.Matches(AppliedCooling(channel));

    private string CurrentCoolingText(int channel)
    {
        var state = CoolingState(channel);
        var target = state?.TargetPercent is int value ? $" · 驱动目标 {value}%" : "";
        return state?.Ownership switch
        {
            FanOwnership.DriverAutomatic when CoolingKnown(channel) => "驱动自动" + target,
            FanOwnership.ExternalManual => "外部手动" + target,
            FanOwnership.LocalManual when CoolingKnown(channel) => CoolingSummary(AppliedCooling(channel)) + target,
            FanOwnership.RecoveryPending => "自动交还待确认" + target,
            _ => "策略未知"
        };
    }

    private void SetCoolingStates(FanChannelState[] states, string error = "")
    {
        coolingReadError = error;
        coolingStates = states;
        currentCooling = states.Select(state => state.Schedule).OfType<FanSchedule>().ToArray();
    }

    private async void ReadCoolingStates(object? sender, object args)
    {
        if (closed || background || busy || readingCooling || session is not { Fans: IFanStateSource source } current)
            return;
        var baseline = currentCooling;
        var previous = coolingStates;
        readingCooling = true;
        FanChannelState[] states;
        string error = "";
        try { states = await Task.Run(source.ReadStates); }
        catch (Exception ex) { states = []; error = ex.Message; }
        finally { readingCooling = false; }
        // A profile switch or manual edit can finish while a poll is outstanding.
        if (closed || busy || current != session || baseline != currentCooling || previous != coolingStates) return;

        bool changed = error != coolingReadError || states.Length != coolingStates.Length || states.Any(state =>
            CoolingState((int)state.Channel) is not { } old || state.Ownership != old.Ownership ||
            state.CanSet != old.CanSet || state.Detail != old.Detail ||
            !(state.Schedule?.Points ?? []).SequenceEqual(old.Schedule?.Points ?? []) ||
            !(state.Schedule?.Points ?? []).SequenceEqual(AppliedCooling((int)state.Channel)));
        if (changed)
        {
            SetCoolingStates(states, error);
            if (!EditingCurve) DisplayCooling();
            else UpdateCoolingActions();
            UpdateProfileState();
        }
        else coolingStates = states;
        CurrentCoolingLabel.Text = $"当前  {CurrentCoolingText(CoolingChannel.SelectedIndex)}";
    }

    private sealed record CoolingDraft(FanMode Mode, int Duty, double[] Curve)
    {
        public string Summary => Mode switch
        {
            FanMode.Automatic => "驱动自动",
            FanMode.Manual => $"固定 {Duty}%",
            _ => $"曲线 {string.Join("/", Curve)}%"
        };

        public bool Matches(CurvePoint[] points) => Mode switch
        {
            FanMode.Automatic => points.Length == 0,
            FanMode.Manual => points.Length == 1 && points[0].DutyPercent == Duty,
            _ => points.Length == Curve.Length && points.Select(point => (double)point.DutyPercent).SequenceEqual(Curve)
        };

        public int InvalidPoint(FanLimits limits)
        {
            if (Mode == FanMode.Curve)
                for (int i = 0; i < Curve.Length; i++)
                    if (!double.IsFinite(Curve[i]) || Curve[i] < limits.MinPercent || Curve[i] > limits.MaxPercent ||
                        (i > 0 && Curve[i] < Curve[i - 1])) return i;
            return -1;
        }

        public CurvePoint[] Points() => Mode switch
        {
            FanMode.Automatic => [],
            FanMode.Manual => [new(0, Duty)],
            _ => Curve.Select((value, index) => new CurvePoint(CurveTemperatures[index], checked((int)value))).ToArray()
        };
    }

    private void ConfigureCooling(FanLimits? limits)
    {
        EndCurveDrag();
        timer.Tick -= ReadCoolingStates;
        coolingLimits = limits;
        SetCoolingStates([]);
        coolingDrafts.Clear();
        PendingChannels.Text = "";
        CoolingPanel.Visibility = ShowWhen(limits != null);
        if (limits == null) return;
        if (session?.Fans is IFanStateSource) timer.Tick += ReadCoolingStates;
        loadingCooling = true;
        try
        {
            CoolingChannel.ItemsSource = Enumerable.Range(1, limits.Count).Select(i => $"NVML 风扇 {i}").ToArray();
            CoolingChannel.SelectedIndex = 0;
            FanDuty.Minimum = limits.MinPercent;
            FanDuty.Maximum = limits.MaxPercent;
            FanDuty.IsEnabled = limits.MaxPercent > limits.MinPercent;
            if (curveNodes.Count == 0) CreateCurveEditor();
            foreach (var node in curveNodes)
            {
                node.Editor.Minimum = limits.MinPercent;
                node.Editor.Maximum = limits.MaxPercent;
                node.IsEnabled = node.Editor.IsEnabled = FanDuty.IsEnabled;
            }
        }
        finally { loadingCooling = false; }
        DisplayCooling();
    }

    private static string CoolingText(CurvePoint[] points) => points.Length switch
    {
        0 => "驱动自动",
        1 => $"固定 {points[0].DutyPercent}%",
        _ => string.Join("  ·  ", points.Select(p => $"{p.Celsius} °C / {p.DutyPercent}%"))
    };

    private static string CoolingSummary(CurvePoint[] points) => points.Length <= 1 ? CoolingText(points) :
        $"曲线 {string.Join("/", points.Select(point => point.DutyPercent))}%";

    private void DiscardCoolingDrafts()
    {
        EndCurveDrag();
        coolingDrafts.Clear();
        PendingChannels.Text = "";
        if (CoolingPanel.Visibility == Visibility.Visible) DisplayCooling();
    }

    private void CancelCooling(object sender, RoutedEventArgs args)
    {
        coolingDrafts.Remove(CoolingChannel.SelectedIndex);
        DisplayCooling();
    }

    private void DisplayCooling()
    {
        int channel = CoolingChannel.SelectedIndex;
        if (loadingCooling || coolingLimits is not { } limits || channel < 0 || channel >= limits.Count) return;
        EndCurveDrag();
        // A reload updates the baseline for every channel, including those currently off screen.
        foreach (var (id, edit) in coolingDrafts.ToArray())
            if (CoolingConfirmed(id, edit)) coolingDrafts.Remove(id);
        var applied = AppliedCooling(channel);
        var draft = coolingDrafts.GetValueOrDefault(channel);
        var mode = draft?.Mode ?? applied.Length switch { 0 => FanMode.Automatic, 1 => FanMode.Manual, _ => FanMode.Curve };
        loadingCooling = true;
        try
        {
            bool unconfirmed = session?.Fans != null && !CoolingKnown(channel);
            CoolingMode.PlaceholderText = "策略待确认";
            CoolingMode.SelectedIndex = unconfirmed && draft == null ? -1 : (int)mode;
            FanDuty.Value = draft?.Duty ?? (applied.Length == 1 ? applied[0].DutyPercent :
                Math.Clamp(65, limits.MinPercent, limits.MaxPercent));
            DutyValue.Text = $"{FanDuty.Value:0}%";
            ReadOnlySpan<int> defaults = [35, 45, 70, 100];
            foreach (var node in curveNodes)
            {
                node.LastValue = applied.Length == curveNodes.Count ? applied[node.Index].DutyPercent :
                    Math.Clamp(defaults[node.Index], limits.MinPercent, limits.MaxPercent);
                node.Editor.Value = draft?.Curve[node.Index] ?? node.LastValue;
            }
            CurrentCoolingLabel.Text = $"当前  {CurrentCoolingText(channel)}";
            var others = coolingDrafts.Keys.Where(index => index != channel).Order().Select(index => index + 1).ToArray();
            PendingChannels.Text = others.Length == 0 ? "" : $"其他待应用 · 风扇 {string.Join("、", others)}";
            ApplyFanButton.Content = $"应用风扇 {channel + 1}";
        }
        finally { loadingCooling = false; }
        UpdateCoolingActions();
    }

    private void ShowCooling(object sender, SelectionChangedEventArgs args)
    {
        if (loadingCooling || coolingLimits == null) return;
        if (ReferenceEquals(sender, CoolingChannel)) DisplayCooling();
        else
        {
            EndCurveDrag();
            UpdateCoolingActions();
        }
    }

    private void DutyChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (loadingCooling || coolingLimits == null) return;
        DutyValue.Text = $"{args.NewValue:0}%";
        UpdateCoolingActions();
    }

    private void UpdateCoolingActions()
    {
        int channel = CoolingChannel.SelectedIndex;
        if (loadingCooling || coolingLimits is not { } limits || channel < 0) return;
        var state = CoolingState(channel);
        bool editable = session?.Fans == null || (CoolingKnown(channel) && state?.CanSet == true);
        CoolingMode.IsEnabled = editable;
        FanDuty.IsEnabled = editable && limits.MinPercent < limits.MaxPercent;
        foreach (var node in curveNodes) node.IsEnabled = node.Editor.IsEnabled = FanDuty.IsEnabled;
        FanState.Text = session?.Fans?.Status is { Length: > 0 } error ? error :
            coolingReadError.Length > 0 ? coolingReadError :
            state?.Detail is { Length: > 0 } detail ? detail :
            state?.Ownership == FanOwnership.ExternalManual ? "该通道由其他程序控制。" :
            CoolingMode.SelectedIndex <= 0 ? "" : "80 °C 请求上限 · 85 °C 请求自动";
        if (CoolingMode.SelectedIndex < 0)
        {
            FixedFan.Visibility = CurvePanel.Visibility = Visibility.Collapsed;
            PendingCoolingLabel.Text = "";
            CancelFanButton.IsEnabled = ApplyFanButton.IsEnabled = false;
            return;
        }
        var draft = new CoolingDraft((FanMode)CoolingMode.SelectedIndex, (int)Math.Round(FanDuty.Value),
            curveNodes.Select(node => node.Editor.Value).ToArray());
        int invalid = draft.InvalidPoint(limits);
        bool dirty = !CoolingConfirmed(channel, draft);
        if (dirty) coolingDrafts[channel] = draft;
        else coolingDrafts.Remove(channel);
        FixedFan.Visibility = ShowWhen(draft.Mode == FanMode.Manual);
        CurvePanel.Visibility = ShowWhen(draft.Mode == FanMode.Curve);
        PendingCoolingLabel.Text = !dirty ? "" : invalid >= 0 ? "   →   待修正" : $"   →   待应用  {draft.Summary}";
        CancelFanButton.IsEnabled = dirty;
        ApplyFanButton.IsEnabled = editable && dirty && invalid < 0;
        if (draft.Mode != FanMode.Curve) return;
        CurveWarning.Visibility = ShowWhen(invalid >= 0);
        CurveHint.Visibility = ShowWhen(invalid < 0);
        if (invalid >= 0)
            CurveWarning.Text = !double.IsFinite(draft.Curve[invalid]) || invalid == 0 ?
                $"请填写 {CurveTemperatures[invalid]} °C 的占空比（{limits.MinPercent}–{limits.MaxPercent}%）" :
                $"{CurveTemperatures[invalid]} °C 的占空比不能低于 {draft.Curve[invalid - 1]:0}%";
        DrawCoolingCurve();
    }

    private async void ApplyCooling(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        int index = CoolingChannel.SelectedIndex;
        if (session is not { Fans: { } fans } currentSession || fans is not IFanStateSource source ||
            !CoolingKnown(index) || CoolingState(index)?.CanSet != true || curveDrag != null ||
            !coolingDrafts.TryGetValue(index, out var draft) ||
            draft.InvalidPoint(fans.Limits) >= 0 || CoolingConfirmed(index, draft)) return;
        uint channel = (uint)index;
        var points = draft.Points();
        if (draft.Mode != FanMode.Automatic)
        {
            new FanSchedule(channel, points).Validate(fans.Limits);
            if (!await Confirm($"接管风扇 {channel + 1}？",
                $"{CoolingText(points)}\n80 °C 起请求驱动上限，85 °C 或正常退出时请求交还驱动自动控制。", "应用")) return;
        }
        if (closed || session != currentSession || !coolingDrafts.TryGetValue(index, out var pending) || !pending.Matches(points)) return;
        writingRecords = true;
        try
        {
            Status.Text = "";
            Exception? failure = null;
            try { await Task.Run(() => currentSession.SetCooling(channel, points)); }
            catch (Exception ex) { failure = ex; }
            // A failed write can release other active channels as a safety measure.
            try { SetCoolingStates(await Task.Run(source.ReadStates)); }
            catch (Exception readError)
            {
                var prefix = failure == null ? "" : $"{failure.Message} · ";
                SetCoolingStates([], readError.Message);
                DisplayCooling();
                UpdateProfileState();
                throw new IOException($"{prefix}无法确认散热策略，已保留编辑值 · {readError.Message}");
            }
            DisplayCooling();
            UpdateProfileState();
            if (failure != null) throw new IOException(failure.Message);
            if (!CoolingConfirmed(index, draft)) throw new IOException("散热策略未确认，已保留修改。");
            Status.Text = $"风扇 {channel + 1} 已应用 · {CoolingSummary(points)}";
        }
        finally { writingRecords = false; }
    });

    private const int NodeRadius = 16;
    private readonly List<CurveNode> curveNodes = [];
    private Polyline? coolingLine;
    private sealed record CurveDrag(CurveNode Node, Pointer Pointer, double StartY, double StartValue, double Original);
    private CurveDrag? curveDrag;

    private sealed partial class CurveNode : ContentControl
    {
        public int Index { get; }
        public double LastValue { get; set; }
        public NumberBox Editor { get; }
        public Line Guide { get; } = new() { StrokeThickness = 1, Opacity = .25, IsHitTestVisible = false };
        public Ellipse Dot { get; } = new() { Width = 12, Height = 12 };
        public Ellipse Halo { get; } = new() { Width = 26, Height = 26, Opacity = 0 };

        public CurveNode(int index)
        {
            Index = index;
            IsTabStop = UseSystemFocusVisuals = true;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
            ManipulationMode = ManipulationModes.None;
            Content = new Grid
            {
                Width = NodeRadius * 2, Height = NodeRadius * 2,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Children = { Halo, Dot }
            };
            Editor = new NumberBox
            {
                Header = $"{CurveTemperatures[index]} °C", SmallChange = 1, LargeChange = 5,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            AutomationProperties.SetName(Editor, $"{CurveTemperatures[index]} °C 占空比，百分比");
            AutomationProperties.SetHelpText(this, "上下键调节占空比，左右键切换节点");
        }
    }

    private void CreateCurveEditor()
    {
        coolingLine = new Polyline { Stroke = Accent, StrokeThickness = 2, IsHitTestVisible = false };
        CurveChart.Children.Add(coolingLine);
        CurveChart.Unloaded += (_, _) => EndCurveDrag();
        for (int i = 0; i < CurveTemperatures.Count; i++)
        {
            var node = new CurveNode(i);
            curveNodes.Add(node);
            Grid.SetColumn(node.Editor, i);
            CurveEditor.Children.Add(node.Editor);
            CurveChart.Children.Add(node.Guide);
            CurveChart.Children.Add(node);
            node.Editor.ValueChanged += (_, _) =>
            {
                if (loadingCooling) return;
                var value = node.Editor.Value;
                if (double.IsFinite(value) && value != Math.Round(value)) node.Editor.Value = Math.Round(value);
                UpdateCoolingActions();
            };
            node.PointerEntered += (_, _) =>
            {
                if (Motion) node.Halo.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(MotionTiming.Feedback) };
                else node.Halo.OpacityTransition = null;
                node.Halo.Opacity = curveDrag?.Node == node ? .4 : .2;
            };
            node.PointerExited += (_, _) => { if (curveDrag?.Node != node) node.Halo.Opacity = 0; };
            node.PointerPressed += BeginCurveDrag;
            node.PointerMoved += MoveCurveDrag;
            node.PointerReleased += (_, args) =>
            {
                if (curveDrag?.Pointer.PointerId != args.Pointer.PointerId) return;
                MoveCurveDrag(node, args);
                EndCurveDrag();
            };
            node.PointerCanceled += (_, args) =>
            {
                if (curveDrag?.Pointer.PointerId == args.Pointer.PointerId) EndCurveDrag(revert: true);
            };
            node.PointerCaptureLost += (_, args) =>
            {
                if (curveDrag?.Pointer.PointerId == args.Pointer.PointerId) EndCurveDrag(captureLost: true);
            };
            node.KeyDown += CurveKeyDown;
        }
    }

    private void ResizeCoolingChart(object sender, SizeChangedEventArgs args)
    {
        foreach (var node in curveNodes)
            node.Editor.SpinButtonPlacementMode = args.NewSize.Width < 344 ?
                NumberBoxSpinButtonPlacementMode.Hidden : NumberBoxSpinButtonPlacementMode.Compact;
        DrawCoolingCurve();
    }

    private void DrawCoolingCurve()
    {
        if (loadingCooling || coolingLine == null || coolingLimits is not { } limits ||
            CoolingMode.SelectedIndex != (int)FanMode.Curve) return;
        double width = CurveChart.ActualWidth;
        double height = CurveChart.ActualHeight - 2 * NodeRadius;
        if (width <= 0 || height <= 0) return;
        double gap = CurveEditor.ColumnSpacing;
        int span = limits.MaxPercent - limits.MinPercent;
        coolingLine.Points.Clear();
        foreach (var node in curveNodes)
        {
            double value = node.Editor.Value;
            bool invalid = !double.IsFinite(value) || (node.Index > 0 && value < curveNodes[node.Index - 1].Editor.Value);
            if (double.IsFinite(value)) node.LastValue = value;
            // Keep the last visible anchor while a numeric field is empty.
            double x = (node.Index + .5) * (width + gap) / curveNodes.Count - gap / 2;
            double y = NodeRadius + height * (span > 0 ? (limits.MaxPercent - node.LastValue) / span : .5);
            node.Dot.Fill = node.Halo.Fill = node.Guide.Stroke = invalid ? CurveWarning.Foreground : Accent;
            node.Guide.X1 = node.Guide.X2 = x;
            node.Guide.Y1 = y;
            node.Guide.Y2 = CurveChart.ActualHeight;
            Canvas.SetLeft(node, x - NodeRadius);
            Canvas.SetTop(node, y - NodeRadius);
            coolingLine.Points.Add(new Point(x, y));
            var label = invalid ? "请修正占空比" : $"占空比 {value:0}%";
            AutomationProperties.SetName(node, $"{CurveTemperatures[node.Index]} °C，{label}");
        }
        CurveHint.Text = span == 0 ? $"可用占空比固定为 {limits.MinPercent}%" : curveDrag is { Node: var active } ?
            $"{CurveTemperatures[active.Index]} °C  ·  {active.LastValue:0}%" :
            $"上下拖动节点  ·  占空比 {limits.MinPercent}–{limits.MaxPercent}%";
    }

    private void BeginCurveDrag(object sender, PointerRoutedEventArgs args)
    {
        if (busy || curveDrag != null || sender is not CurveNode node || !node.IsEnabled) return;
        var point = args.GetCurrentPoint(CurveChart);
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        node.Focus(FocusState.Pointer);
        if (!node.CapturePointer(args.Pointer)) return;
        curveDrag = new(node, args.Pointer, point.Position.Y, node.LastValue, node.Editor.Value);
        node.Halo.Opacity = .4;
        args.Handled = true;
        DrawCoolingCurve();
    }

    private void MoveCurveDrag(object sender, PointerRoutedEventArgs args)
    {
        if (curveDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId || coolingLimits is not { } limits) return;
        double height = CurveChart.ActualHeight - 2 * NodeRadius;
        if (height <= 0) return;
        double delta = drag.StartY - args.GetCurrentPoint(CurveChart).Position.Y;
        SetCurvePoint(drag.Node, drag.StartValue + delta * (limits.MaxPercent - limits.MinPercent) / height);
        args.Handled = true;
    }

    private void EndCurveDrag(bool revert = false, bool captureLost = false)
    {
        if (curveDrag is not { } drag) return;
        curveDrag = null;
        if (!captureLost) drag.Node.ReleasePointerCapture(drag.Pointer);
        drag.Node.Halo.Opacity = 0;
        if (revert)
        {
            drag.Node.LastValue = drag.StartValue;
            drag.Node.Editor.Value = drag.Original;
        }
        DrawCoolingCurve();
    }

    private void SetCurvePoint(CurveNode node, double value)
    {
        if (coolingLimits is not { } limits || limits.MinPercent >= limits.MaxPercent) return;
        int i = node.Index;
        double min = i == 0 ? limits.MinPercent : curveNodes[i - 1].Editor.Value;
        double max = i + 1 == curveNodes.Count ? limits.MaxPercent : curveNodes[i + 1].Editor.Value;
        if (!double.IsFinite(min)) min = limits.MinPercent;
        if (!double.IsFinite(max)) max = limits.MaxPercent;
        if (min > max) return;
        var next = Math.Clamp(Math.Round(value), min, max);
        if (next != node.Editor.Value) node.Editor.Value = next;
    }

    private void CurveKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (busy || sender is not CurveNode node) return;
        switch (args.Key)
        {
            case VirtualKey.Escape when curveDrag != null: EndCurveDrag(revert: true); break;
            case VirtualKey.Up: SetCurvePoint(node, node.LastValue + 1); break;
            case VirtualKey.Down: SetCurvePoint(node, node.LastValue - 1); break;
            case VirtualKey.PageUp: SetCurvePoint(node, node.LastValue + 5); break;
            case VirtualKey.PageDown: SetCurvePoint(node, node.LastValue - 5); break;
            case VirtualKey.Home: SetCurvePoint(node, node.Editor.Minimum); break;
            case VirtualKey.End: SetCurvePoint(node, node.Editor.Maximum); break;
            case VirtualKey.Left when node.Index > 0: curveNodes[node.Index - 1].Focus(FocusState.Keyboard); break;
            case VirtualKey.Right when node.Index + 1 < curveNodes.Count: curveNodes[node.Index + 1].Focus(FocusState.Keyboard); break;
            default: return;
        }
        args.Handled = true;
    }
}
