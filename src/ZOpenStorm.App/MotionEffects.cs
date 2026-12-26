using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace ZOpenStorm.App;

internal static class MotionEffects
{
    internal static void FadeIn(UIElement target, float from = .5f, int duration = MotionTiming.Feedback)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, 1);
        animation.Duration = TimeSpan.FromMilliseconds(duration);
        visual.StartAnimation("Opacity", animation);
    }

    internal static void Settle(UIElement target, Vector3 offset, int duration)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, offset);
        animation.InsertKeyFrame(1, Vector3.Zero, visual.Compositor.CreateCubicBezierEasingFunction(new(.24f,.12f), new(.18f,1)));
        animation.Duration = TimeSpan.FromMilliseconds(duration);
        visual.StartAnimation("Translation", animation);
    }
}
