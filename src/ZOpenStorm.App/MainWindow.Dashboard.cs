using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using ZOpenStorm.Core;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private const string UsageModule = "GPU 占用率";
    private const string FanModule = "风扇转速";
    private const string DeviceModule = "显卡详情";
    private const string LightModule = "灯效调整";
    private static readonly string[] DefaultModules = [UsageModule, FanModule, DeviceModule, LightModule];
    private readonly List<Telemetry> history = [];
    private readonly UISettings uiSettings = new();
    private readonly AccessibilitySettings accessibility = new();
    private bool? homeTwoColumns;
    private Border[] HomePanels => [UtilizationCard, FanCard, DeviceCard, LightingCard];
    private int HistorySeconds => preferences.History switch { 1 => 120, 2 => 300, _ => 60 };

    private void LayoutHome(object sender, SizeChangedEventArgs args) => ArrangeHome();

    private void ArrangeHome(bool force = false)
    {
        if (LightingCard == null || EmptyHomeButton == null) return;
        bool twoColumns = HomeCards.ActualWidth >= 572;
        if (!force && homeTwoColumns == twoColumns) return;
        homeTwoColumns = twoColumns;
        int columns = twoColumns ? 2 : 1;
        HomeCards.ColumnDefinitions.Clear();
        HomeCards.RowDefinitions.Clear();
        for (int index = 0; index < columns; index++)
            HomeCards.ColumnDefinitions.Add(new ColumnDefinition());
        int rows = (preferences.Modules.Length + columns - 1) / columns;
        for (int index = 0; index < rows; index++)
            HomeCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var panels = HomePanels;
        // Child order drives keyboard focus as well as visual order.
        HomeCards.Children.Clear();
        for (int index = 0; index < preferences.Modules.Length; index++)
        {
            var panel = panels[Array.IndexOf(DefaultModules, preferences.Modules[index])];
            Grid.SetRow(panel, index / columns);
            Grid.SetColumn(panel, index % columns);
            Grid.SetColumnSpan(panel, index + 1 == preferences.Modules.Length && index % columns == 0 ? columns : 1);
            HomeCards.Children.Add(panel);
        }
        EmptyHomeButton.Visibility = ShowWhen(preferences.Modules.Length == 0);
    }

    private void LayoutLighting(object sender, SizeChangedEventArgs args)
    {
        if (LightEditor == null) return;
        bool split = args.NewSize.Width >= 574;
        ArrangePair(LightingLayout, ZonePanel, LightEditor, split, new GridLength(198));
        bool horizontal = !split && args.NewSize.Width >= 390;
        Grid.SetColumn(LightZones, horizontal ? 1 : 0);
        Grid.SetRow(LightZones, horizontal ? 0 : 1);
        LightTargets.ColumnSpacing = horizontal ? 16 : 0;
        LightTargets.ColumnDefinitions[1].Width = horizontal ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    }

    private void LayoutLightValues(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 411;
        Grid.SetRow(LightLevel, compact ? 1 : 0);
        Grid.SetColumn(LightLevel, compact ? 0 : 2);
        Grid.SetColumnSpan(LightLevel, compact ? 3 : 1);
    }

    private void LayoutProfiles(object sender, SizeChangedEventArgs args)
    {
        if (ProfileEditorPanel != null) ArrangePair(ProfileLayout, ProfileListPanel, ProfileEditorPanel, args.NewSize.Width >= 640, new GridLength(232));
    }

    private static void ArrangePair(Grid grid, Border leading, Border trailing, bool split, GridLength leadWidth)
    {
        if (grid.ColumnDefinitions.Count == (split ? 2 : 1)) return;
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (split)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = leadWidth });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        Grid.SetColumn(leading, 0);
        Grid.SetRow(trailing, split ? 0 : 1);
        Grid.SetColumn(trailing, split ? 1 : 0);
    }

    private async void EditLayout(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var modules = new ObservableCollection<string>(preferences.Modules);
        var installed = new ListView
        {
            ItemsSource = modules, CanReorderItems = true, CanDragItems = true, AllowDrop = true,
            MaxHeight = 204, MinHeight = 72
        };
        AutomationProperties.SetName(installed, "已显示模块");
        var options = new ComboBox { PlaceholderText = "可添加的模块" };
        AutomationProperties.SetName(options, "可添加的模块");
        var add = new Button { Content = "添加" };
        var remove = new Button { Content = "移除" };
        var up = new Button { Content = "上移" };
        var down = new Button { Content = "下移" };
        void RefreshActions()
        {
            add.IsEnabled = options.SelectedIndex >= 0;
            remove.IsEnabled = installed.SelectedIndex >= 0;
            up.IsEnabled = installed.SelectedIndex > 0;
            down.IsEnabled = installed.SelectedIndex >= 0 && installed.SelectedIndex + 1 < modules.Count;
        }
        void RefreshOptions()
        {
            options.ItemsSource = DefaultModules.Except(modules).ToArray();
            options.SelectedIndex = options.Items.Count > 0 ? 0 : -1;
            options.IsEnabled = options.Items.Count > 0;
            RefreshActions();
        }
        void Move(int offset)
        {
            var index = installed.SelectedIndex;
            if (index < 0 || index + offset < 0 || index + offset >= modules.Count) return;
            modules.Move(index, index + offset);
            installed.SelectedIndex = index + offset;
            RefreshActions();
        }
        installed.SelectionChanged += (_, _) => RefreshActions();
        options.SelectionChanged += (_, _) => RefreshActions();
        modules.CollectionChanged += (_, _) => RefreshOptions();
        add.Click += (_, _) =>
        {
            if (options.SelectedItem is not string module) return;
            modules.Add(module);
            installed.SelectedItem = module;
        };
        remove.Click += (_, _) =>
        {
            if (installed.SelectedItem is string module) modules.Remove(module);
        };
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        RefreshOptions();
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = "编辑主页模块", PrimaryButtonText = "完成", CloseButtonText = "取消",
            Content = new StackPanel { Spacing = 10, Children =
            {
                installed,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { up, down, remove } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { options, add } }
            } }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        SavePreferences(preferences with { Modules = modules.ToArray() });
        ArrangeHome(force: true);
    });

    private void OpenPerformance(object sender, RoutedEventArgs args)
    {
        selectedMetric = 0;
        OpenSection(PerformanceNav, ReferenceEquals(sender, TuneShortcut) && currentTuning.Length > 0 ? TuningPanel : SceneLayout);
    }
    private void OpenFans(object sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, JumpToFans)) selectedMetric = 1;
        OpenSection(PerformanceNav, ThermalPanel);
    }
    private void OpenLighting(object sender, RoutedEventArgs args) => OpenSection(LightingNav, LightEditor);
    private void OpenProfiles(object sender, RoutedEventArgs args) =>
        OpenSection(ProfilesNav, ReferenceEquals(sender, ManageRulesButton) ? RulesPanel : ProfileLayout);
    private void OpenDevice(object sender, RoutedEventArgs args)
    {
        DeviceSettings.IsExpanded = true;
        OpenSection(Navigation.SettingsItem, DeviceSettings);
    }

    private sealed record Instrument(string Label, string Unit, Func<Telemetry, double?> Read,
        Button Button, TextBlock Value, Canvas Graph);

    private Instrument[] instruments = [];
    private int selectedMetric;

    private void CreateInstruments()
    {
        Instrument Add(string label, string unit, Func<Telemetry, double?> read, string id)
        {
            var caption = new TextBlock { Text = label, Style = (Style)Application.Current.Resources["InstrumentLabel"] };
            var value = new TextBlock { Text = "—", Style = (Style)Application.Current.Resources["InstrumentReading"] };
            AutomationProperties.SetAutomationId(value, id);
            var graph = new Canvas { Height = 14, Width = 88, IsHitTestVisible = false };
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["InstrumentButton"],
                Content = new StackPanel { Spacing = 2, Children = { caption, value, graph } }
            };
            ToolTipService.SetToolTip(button, $"查看{label}趋势");
            button.Click += (_, _) =>
            {
                selectedMetric = Instruments.Children.IndexOf(button);
                OpenSection(PerformanceNav, SceneLayout);
            };
            Instruments.Children.Add(button);
            return new(label, unit, read, button, value, graph);
        }

        instruments =
        [
            Add("GPU 占用率", "%", point => point.Performance?.GpuPercent, "HomeLoad"),
            Add("GPU 温度", " °C", point => point.Celsius, "Temperature"),
            Add("功耗", " W", point => point.Performance?.PowerWatts, "PowerReading"),
            Add("核心频率", " MHz", point => point.Performance?.CoreMhz, "CoreReading"),
            Add("显存频率", " MHz", point => point.Performance?.MemoryMhz, "MemoryClockReading"),
            Add("显存占用", " GiB", point => point.Performance?.MemoryUsedBytes / 1073741824d, "MemoryReading")
        ];
    }

    private void LayoutInstruments(object sender, SizeChangedEventArgs args)
    {
        bool detailed = args.NewSize.Width >= 756;
        int columns = args.NewSize.Width >= 552 ? 6 : args.NewSize.Width >= 378 ? 3 : 2;
        if (Instruments.ColumnDefinitions.Count == columns && instruments.Length > 0 &&
            instruments[0].Graph.Visibility == ShowWhen(detailed)) return;
        Instruments.ColumnDefinitions.Clear();
        Instruments.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) Instruments.ColumnDefinitions.Add(new());
        for (int i = 0; i < instruments.Length; i++)
        {
            if (i % columns == 0) Instruments.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var item = instruments[i];
            Grid.SetColumn(item.Button, i % columns);
            Grid.SetRow(item.Button, i / columns);
            item.Graph.Visibility = ShowWhen(detailed);
            item.Value.FontSize = detailed ? 18 : 15;
        }
        DrawCharts();
    }

    private void DisplayPerformance(Telemetry reading)
    {
        foreach (var metric in instruments)
        {
            metric.Value.Text = Metric(metric.Read(reading), metric.Unit);
            AutomationProperties.SetName(metric.Button, $"{metric.Label} {metric.Value.Text}");
        }
        var metrics = reading.Performance;
        HomeFanEmpty.Visibility = ShowWhen(fanRows.Count == 0);
        HomeGpu.Text = $"显存   {Memory(metrics?.MemoryUsedBytes)} / {Memory(metrics?.MemoryTotalBytes)}";
        MemoryMeter.Visibility = ShowWhen(metrics?.MemoryUsedBytes != null && metrics.MemoryTotalBytes > 0);
        if (metrics is { MemoryUsedBytes: { } used, MemoryTotalBytes: > 0 })
            MemoryMeter.Value = Math.Min(100, 100d * used / metrics.MemoryTotalBytes.Value);
        var state = reading.PState is int pstate ? $"P{pstate}" : "—";
        HomeDeviceDetail.Text = session == null ? "—" :
            $"驱动   {session.Identity.Driver}     ·     性能状态   {state}\nPCI   {session.Identity.Pci}";
        if (history.Count == 0 || history[^1].Time < reading.Time)
            history.Add(reading);
        history.RemoveAll(item => DateTimeOffset.UtcNow - item.Time > TimeSpan.FromMinutes(5));
        DrawCharts();
    }

    private static string Memory(ulong? bytes) => bytes is { } value ? $"{value / 1073741824d:0.0} GiB" : "—";
    private static string Metric(double? value, string unit) => value is double number ? $"{number:0.#}{unit}" : "—";

    private void ResizeChart(object sender, SizeChangedEventArgs args) => DrawCharts();

    private void DrawCharts()
    {
        if (background || instruments.Length == 0 || PerformanceRange == null || session == null) return;
        var now = DateTimeOffset.UtcNow;
        var span = HistorySeconds;
        int first = history.FindIndex(point => (now - point.Time).TotalSeconds <= span);
        bool performance = ReferenceEquals(Navigation.SelectedItem, PerformanceNav);
        for (int i = 0; i < instruments.Length; i++)
        {
            var metric = instruments[i];
            bool selected = performance && selectedMetric == i;
            if (selected != ReferenceEquals(metric.Value.Foreground, Accent))
            {
                if (selected) metric.Value.Foreground = Accent;
                else metric.Value.ClearValue(TextBlock.ForegroundProperty);
                AutomationProperties.SetItemStatus(metric.Button, selected ? "正在查看趋势" : "");
            }
            if (InstrumentBar.Visibility == Visibility.Visible && metric.Graph.Visibility == Visibility.Visible)
                DrawChart(metric.Graph, metric, first, now);
            if (selected)
            {
                PerformanceValues.Text = $"{metric.Label}    {metric.Value.Text}";
                DrawChart(PerformanceChart, metric, first, now, PerformanceRange);
            }
        }
        if (ReferenceEquals(Navigation.SelectedItem, HomeNav) && HomeCards.Children.Contains(UtilizationCard))
            DrawChart(HomeChart, instruments[0], first, now, HomeChartRange);
    }

    private void DrawChart(Canvas canvas, Instrument metric, int first, DateTimeOffset now, TextBlock? label = null)
    {
        double width = canvas.ActualWidth, height = canvas.ActualHeight;
        if (width < 2 || height < 2) return;
        int gridLines = label == null ? 0 : 4;
        if (label != null && canvas.Children.Count == 0)
            for (int i = 0; i < gridLines; i++)
                canvas.Children.Add(new Line { Stroke = label.Foreground, StrokeThickness = 1, Opacity = .14 });
        for (int row = 0; row < gridLines; row++)
        {
            var line = (Line)canvas.Children[row];
            line.X2 = width;
            line.Y1 = line.Y2 = 1 + (height - 2)*row/3;
        }

        double min = double.PositiveInfinity, max = 0;
        int start = first < 0 ? history.Count : first;
        for (int i = start; i < history.Count; i++)
        {
            if (metric.Read(history[i]) is not double value) continue;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        double ceiling = metric.Unit switch
        {
            "%" => 100,
            " °C" => Math.Max(100, max),
            " W" => Math.Max(50, Math.Ceiling(max / 50) * 50),
            " MHz" => Math.Max(500, Math.Ceiling(max / 500) * 500),
            _ => Math.Max(1, Math.Ceiling(max))
        };
        int series = gridLines, next = 0;
        Polyline? segment = null;
        DateTimeOffset? previous = null;
        void EndSegment()
        {
            if (segment == null) return;
            while (segment.Points.Count > next) segment.Points.RemoveAt(segment.Points.Count - 1);
            segment = null;
        }
        int span = HistorySeconds;
        var gap = timer.Interval.Add(TimeSpan.FromSeconds(1.5));
        for (int i = start; i < history.Count; i++)
        {
            var point = history[i];
            if (metric.Read(point) is not double value) { EndSegment(); continue; }
            if (point.Time - previous > gap) EndSegment();
            if (segment == null)
            {
                if (series == canvas.Children.Count)
                    canvas.Children.Add(new Polyline { Stroke = Accent, StrokeThickness = label == null ? 1.5 : 2,
                        StrokeLineJoin = PenLineJoin.Round });
                segment = (Polyline)canvas.Children[series++];
                next = 0;
            }
            var x = width * Math.Clamp(1 - (now - point.Time).TotalSeconds / span, 0, 1);
            var y = 2 + (height - 4) * (1 - Math.Clamp(value / ceiling, 0, 1));
            if (next == segment.Points.Count) segment.Points.Add(new Point(x, y));
            else segment.Points[next] = new Point(x, y);
            next++;
            previous = point.Time;
        }
        EndSegment();
        while (canvas.Children.Count > series) canvas.Children.RemoveAt(canvas.Children.Count - 1);
        if (label != null)
            label.Text = double.IsInfinity(min) ? $"最近 {span} 秒 · —" :
                $"最近 {span} 秒   ·   {min:0.#} – {max:0.#}{metric.Unit}";
    }
}
