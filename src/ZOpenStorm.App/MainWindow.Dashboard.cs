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
    private readonly SortedDictionary<uint, TextBlock> homeFanRows = [];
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
        bool twoColumns = HomeCards.ActualWidth >= 640;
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
            HomeCards.Children.Add(panel);
        }
        EmptyHomeButton.Visibility = ShowWhen(preferences.Modules.Length == 0);
    }

    private void LayoutLighting(object sender, SizeChangedEventArgs args)
    {
        if (LightEditor != null) ArrangePair(LightingLayout, ZonePanel, LightEditor, 640, 216);
    }

    private void LayoutProfiles(object sender, SizeChangedEventArgs args)
    {
        if (ProfileEditorPanel != null) ArrangePair(ProfileLayout, ProfileListPanel, ProfileEditorPanel, 640, 232);
    }

    private static void ArrangePair(Grid grid, Border leading, Border trailing, double threshold, double leadWidth)
    {
        bool split = grid.ActualWidth >= threshold;
        if (grid.ColumnDefinitions.Count == (split ? 2 : 1)) return;
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (split)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leadWidth) });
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

    private void OpenPerformance(object sender, RoutedEventArgs args) => Navigation.SelectedItem = PerformanceNav;
    private void OpenFans(object sender, RoutedEventArgs args)
    {
        Navigation.SelectedItem = PerformanceNav;
        DispatcherQueue.TryEnqueue(() => FanHeading.StartBringIntoView());
    }
    private void OpenLighting(object sender, RoutedEventArgs args) => Navigation.SelectedItem = LightingNav;
    private void OpenProfiles(object sender, RoutedEventArgs args) => Navigation.SelectedItem = ProfilesNav;
    private void OpenDevice(object sender, RoutedEventArgs args)
    {
        Navigation.SelectedItem = Navigation.SettingsItem;
        DeviceSettings.IsExpanded = true;
        DispatcherQueue.TryEnqueue(() => DeviceSettings.StartBringIntoView());
    }

    private void DisplayPerformance(Telemetry reading)
    {
        var metrics = reading.Performance;
        HomeLoad.Text = metrics?.GpuPercent is { } percent ? $"{percent}%" : "—";
        HomeFanEmpty.Visibility = ShowWhen(homeFanRows.Count == 0);
        HomeGpu.Text = session?.Identity.Name ?? "—";
        HomeDeviceDetail.Text = session == null ? "—" :
            $"显存  {Memory(metrics?.MemoryTotalBytes)}\n驱动  {session.Identity.Driver}\nGPU 温度  {Temperature.Text}";
        PerformanceValues.Text = string.Join('\n',
            $"GPU 占用率    {HomeLoad.Text}",
            $"显存    {Memory(metrics?.MemoryUsedBytes)} / {Memory(metrics?.MemoryTotalBytes)}",
            $"核心频率    {Metric(metrics?.CoreMhz, " MHz")}",
            $"显存频率    {Metric(metrics?.MemoryMhz, " MHz")}",
            $"功耗    {Metric(metrics?.PowerWatts, " W")}",
            $"P-State    {(reading.PState is int pstate ? $"P{pstate}" : "—")}");
        if (history.Count == 0 || history[^1].Time < reading.Time)
            history.Add(reading);
        history.RemoveAll(item => DateTimeOffset.UtcNow - item.Time > TimeSpan.FromMinutes(5));
        DrawCharts();
    }

    private static string Memory(ulong? bytes) => bytes is { } value ? $"{value / 1073741824d:0.0} GiB" : "—";
    private static string Metric<T>(T? value, string unit) where T : struct, IFormattable =>
        value is T number ? number.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + unit : "—";

    private void ResizeChart(object sender, SizeChangedEventArgs args) => DrawCharts();
    private void ChangeChart(object sender, SelectionChangedEventArgs args) => DrawCharts();

    private void DrawCharts()
    {
        if (HomeChartRange == null || PerformanceRange == null) return;
        if (background) return;
        if (ReferenceEquals(Navigation.SelectedItem, HomeNav) && HomeCards.Children.Contains(UtilizationCard)) DrawChart(HomeChart, HomeChartRange, 0);
        if (!ReferenceEquals(Navigation.SelectedItem, PerformanceNav)) return;
        DrawChart(PerformanceChart, PerformanceRange, Math.Max(0, ChartMetric.SelectedIndex));
    }

    private void DrawChart(Canvas canvas, TextBlock label, int metric)
    {
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 2 || height < 2) return;
        var now = DateTimeOffset.UtcNow;
        var span = HistorySeconds;
        double? Value(Telemetry point) => metric switch
        {
            1 => point.Celsius,
            2 => point.Performance?.PowerWatts,
            _ => point.Performance?.GpuPercent
        };
        string unit = metric switch { 1 => " °C", 2 => " W", _ => "%" };
        var samples = history.Where(point => (now - point.Time).TotalSeconds <= span).ToArray();
        var values = samples.Select(Value).OfType<double>().ToArray();
        var max = metric == 2 ? Math.Max(100, Math.Ceiling(values.DefaultIfEmpty(0).Max() / 50) * 50) : 100;
        if (canvas.Children.Count == 0)
        {
            for (int row = 0; row < 4; row++)
                canvas.Children.Add(new Line { Stroke = label.Foreground, StrokeThickness = 1, Opacity = .12 });
        }
        for (int row = 0; row < 4; row++)
        {
            var line = (Line)canvas.Children[row];
            line.X2 = width;
            line.Y1 = line.Y2 = 1 + (height - 2)*row/3;
        }
        int series = 4, next = 0;
        Polyline? segment = null;
        DateTimeOffset? previous = null;
        void EndSegment()
        {
            if (segment == null) return;
            while (segment.Points.Count > next) segment.Points.RemoveAt(segment.Points.Count - 1);
            segment = null;
        }
        foreach (var point in samples)
        {
            if (Value(point) is not double value) { EndSegment(); continue; }
            if (point.Time - previous > timer.Interval.Add(TimeSpan.FromSeconds(1.5))) EndSegment();
            if (segment == null)
            {
                if (series == canvas.Children.Count)
                    canvas.Children.Add(new Polyline { Stroke = accessibility.HighContrast ? label.Foreground : Accent,
                        StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
                segment = (Polyline)canvas.Children[series++];
                next = 0;
            }
            var x = width * Math.Clamp(1 - (now - point.Time).TotalSeconds / span, 0, 1);
            var y = 2 + (height - 4) * (1 - Math.Clamp(value / max, 0, 1));
            if (next == segment.Points.Count) segment.Points.Add(new Point(x, y));
            else segment.Points[next] = new Point(x, y);
            next++;
            previous = point.Time;
        }
        EndSegment();
        while (canvas.Children.Count > series) canvas.Children.RemoveAt(canvas.Children.Count - 1);
        label.Text = values.Length == 0 ? $"最近 {span} 秒 · —" :
            $"最近 {span} 秒 · {values.Min():0.#}{unit} – {values.Max():0.#}{unit}";
    }
}
