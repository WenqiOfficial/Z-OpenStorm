using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<FrameworkElement, double> scrollPositions = [];
    private FrameworkElement? activePage;
    private FrameworkElement? destination;
    private long lastNavigation;

    private void OpenSection(object item, FrameworkElement target)
    {
        destination = target;
        if (ReferenceEquals(Navigation.SelectedItem, item))
        {
            PositionPage(activePage!);
            UpdateScene();
            DrawCharts();
        }
        else Navigation.SelectedItem = item;
    }

    private void PositionPage(FrameworkElement page)
    {
        var target = destination;
        destination = null;
        double offset = target != null ? 0 : scrollPositions.GetValueOrDefault(page);
        if (syncing) return;
        if (target != null && target != SceneLayout)
        {
            PageGrid.UpdateLayout();
            if (target.Visibility == Visibility.Visible)
            {
                double top = target.TransformToVisual(PageGrid).TransformPoint(default).Y;
                // Leave the shared scene in view whenever the requested controls already fit.
                if (top + target.ActualHeight > PageScroll.ViewportHeight)
                    offset = Math.Max(0, top - PageGrid.Padding.Top);
            }
        }
        else if (offset > 0) PageGrid.UpdateLayout();
        PageScroll.ChangeView(null, offset, null, true);
    }

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (LightingPage == null) return;
        var item = args.SelectedItem as NavigationViewItem;
        FrameworkElement page = args.IsSettingsSelected ? DevicePage : item == LightingNav ? LightingPage :
            item == PerformanceNav ? FansPage : item == ProfilesNav ? ProfilesPage : HomePage;
        if (activePage == page) return;
        var previous = activePage;
        bool keyboard = PageGrid.XamlRoot is { } root &&
            FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard };
        bool animate = !syncing && previous != null && Motion && !keyboard && !background &&
            Stopwatch.GetElapsedTime(lastNavigation).TotalMilliseconds >= MotionTiming.Page;
        lastNavigation = Stopwatch.GetTimestamp();
        if (previous != null)
        {
            scrollPositions[previous] = PageScroll.VerticalOffset;
            ExitPage(previous, animate && PageScroll.VerticalOffset < 1);
            previous.Visibility = Visibility.Collapsed;
        }
        activePage = page;
        TitleText.Text = args.IsSettingsSelected ? "设置" : item?.Content as string ?? "主页";
        page.Visibility = Visibility.Visible;
        EditLayoutButton.Visibility = ShowWhen(page == HomePage);
        if (page == HomePage && !syncing) SelectActiveBank();
        ArrangeScene();
        PositionPage(page);
        if (syncing) return;
        if (page == ProfilesPage || page == DevicePage) UpdateProfileState();
        EnterPage(page, animate);
        if (animate && page == FansPage) MotionEffects.FadeIn(PerformanceGraph);
        UpdateScene();
        DrawCharts();
    }

    private static void ExitPage(FrameworkElement page, bool animate)
    {
        if (!animate)
        {
            ElementCompositionPreview.SetImplicitHideAnimation(page, null);
            return;
        }
        // The compositor holds only the outgoing visual. It leaves layout and hit testing immediately.
        var fade = ElementCompositionPreview.GetElementVisual(page).Compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(1, 0);
        fade.Duration = TimeSpan.FromMilliseconds(MotionTiming.Feedback - MotionTiming.Stagger);
        ElementCompositionPreview.SetImplicitHideAnimation(page, fade);
    }

    private static void EnterPage(FrameworkElement page, bool animate)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(page, true);
        var visual = ElementCompositionPreview.GetElementVisual(page);
        visual.StopAnimation("Translation");
        visual.StopAnimation("Opacity");
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
        visual.Opacity = 1;
        if (!animate) return;
        MotionEffects.FadeIn(page, .25f, MotionTiming.Page - MotionTiming.Stagger);
        MotionEffects.Settle(page, new Vector3(0, 6, 0), MotionTiming.Page);
    }
}
