using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ZOpenStorm.Core;

namespace ZOpenStorm.App;

public sealed partial class LightColorPicker : UserControl
{
    private readonly List<(byte Index, Button Button, FontIcon Check)> presets = [];
    internal event Action<byte>? Selected;

    public LightColorPicker()
    {
        InitializeComponent();
        foreach (var preset in LightPalette.Presets)
        {
            var check = new FontIcon
            {
                Glyph = "\uE73E", FontSize = 13, Visibility = Visibility.Collapsed,
                Foreground = new SolidColorBrush(preset.Index == 5 ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black)
            };
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(16),
                HorizontalAlignment = HorizontalAlignment.Center,
                Content = new Border
                {
                    Width = 23, Height = 23, CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(ParseRgb(preset.Hex)!.Value),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(55, 85, 85, 85)),
                    BorderThickness = new Thickness(1), Child = check
                }
            };
            button.Click += (_, _) => Selected?.Invoke(preset.Index);
            AutomationProperties.SetName(button, preset.Name);
            ToolTipService.SetToolTip(button, $"{preset.Name}  {preset.Hex}");
            Grid.SetColumn(button, Presets.ColumnDefinitions.Count);
            Presets.ColumnDefinitions.Add(new ColumnDefinition());
            Presets.Children.Add(button);
            presets.Add((preset.Index, button, check));
        }
    }

    private void LayoutColors(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 420;
        Grid.SetColumnSpan(Presets, compact ? 2 : 1);
        Grid.SetColumn(Options, compact ? 0 : 1);
        Grid.SetColumnSpan(Options, compact ? 2 : 1);
        Grid.SetRow(Options, compact ? 1 : 0);
        Options.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    private void ChooseFullColor(object sender, RoutedEventArgs args) => Selected?.Invoke(LightPalette.FullColor);
    private void ChooseCustom(object sender, RoutedEventArgs args) => Selected?.Invoke(LightPalette.Custom);

    internal static Color? ParseRgb(string text)
    {
        var hex = text.StartsWith('#') ? text[1..] : text;
        if (hex.Length != 6 || !hex.All(Uri.IsHexDigit)) return null;
        var bytes = Convert.FromHexString(hex);
        return Color.FromArgb(255, bytes[0], bytes[1], bytes[2]);
    }

    internal static Brush Swatch(ZoneStyle style) => style.IsFullColor
        ? (Brush)Application.Current.Resources["FullColorBrush"]
        : new SolidColorBrush(ParseRgb(style.Color)!.Value);

    internal void ShowSelection(ZoneStyle style, bool animate)
    {
        byte selected = style.SelectedColor;
        int from = Grid.GetColumn(SelectionRing);
        int to = presets.FindIndex(item => item.Index == selected);
        bool slide = animate && SelectionRing.Visibility == Visibility.Visible &&
            to >= 0 && from != to && Presets.ActualWidth > 0 && presets[to].Button.FocusState != FocusState.Keyboard;
        SelectionRing.Visibility = to >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (to >= 0) Grid.SetColumn(SelectionRing, to);
        if (slide)
        {
            float delta = (float)((from - to) * Presets.ActualWidth / presets.Count);
            MotionEffects.Settle(SelectionRing, new(delta, 0, 0), MotionTiming.Feedback);
        }
        foreach (var (index, button, check) in presets)
        {
            bool active = index == selected;
            check.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetItemStatus(button, active ? "已选中" : "");
        }
        bool custom = selected == LightPalette.Custom;
        CustomIcon.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        CustomColor.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom) CustomColor.Background = Swatch(style);
        MarkOption(Custom, custom);
        MarkOption(FullColor, style.IsFullColor);
    }

    private static void MarkOption(Button button, bool selected)
    {
        if (selected) button.BorderBrush = (Brush)Application.Current.Resources["StormAccent"];
        else button.ClearValue(BorderBrushProperty);
        AutomationProperties.SetItemStatus(button, selected ? "已选中" : "");
    }
}
