using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App.Scene;

internal enum View { Home, Logo, Rings, Performance, Profiles, Settings }

internal sealed class CardStage(SwapChainPanel panel, Action<string> failed) : IDisposable
{
    [DllImport("StormScene", ExactSpelling = true)]
    private static extern int CreateScene(nint panel, [In] Vertex[] vertices, int count, int width, int height, float scale, out nint scene);
    [DllImport("StormScene", ExactSpelling = true)]
    private static extern int ResizeScene(nint scene, int width, int height, float scale);
    [DllImport("StormScene", ExactSpelling = true)]
    private static extern int DrawScene(nint scene, in Frame values);
    [DllImport("StormScene", ExactSpelling = true)]
    private static extern void ReleaseScene(nint scene);

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public Vector4 Pose, Viewport, Accent, Logo, Ring, Telemetry, Output, Effects;
    }
    private nint handle;
    private Frame frame;
    private Vector4 startPose, targetPose;
    private float startSplit, targetSplit, phase, speed1, speed2, load;
    private long lastFrame, transition;
    private bool playing, motion, suspended, dirty;
    private View? view;
    private FollowService? follower;
    private (int Width, int Height, float Scale) size;

    public void Attach(CardModel model)
    {
        Dispose();
        size = Size();
        Marshal.ThrowExceptionForHR(CreateScene(((IWinRTObject)panel).NativeObject.ThisPtr, model.Vertices,
            model.Count, size.Width, size.Height, size.Scale, out handle));
        Invalidate();
    }

    private (int, int, float) Size()
    {
        float scale = Math.Min(2, Math.Max(1, panel.CompositionScaleX));
        return (Math.Max(1, (int)(panel.ActualWidth*scale)), Math.Max(1, (int)(panel.ActualHeight*scale)), scale);
    }

    public void Suspend(bool hidden)
    {
        suspended = hidden;
        if (hidden) Stop();
        else Invalidate();
    }

    public void SetView(View next, bool animate, bool red)
    {
        motion = animate;
        frame.Accent = red ? new(1,.12f,.18f,1) : new(.14f,.76f,1,1);
        if (next != view)
        {
            startPose = cameraPose;
            startSplit = frame.Viewport.Y;
            transition = Stopwatch.GetTimestamp();
            targetSplit = next == View.Performance ? 1 : 0;
            targetPose = next switch
            {
                View.Logo => new(1.33f, .14f, -.08f, 12.1f),
                View.Rings => new(2.66f, -.31f, -.085f, 11.2f),
                View.Performance => new(.49f, 1.05f, -.08f, 7.15f),
                View.Profiles => new(.72f, -.46f, -.14f, 10.1f),
                View.Settings => new(.51f, .46f, .08f, 8.6f),
                _ => new(.46f, .44f, .095f, 11.25f)
            };
            if (view == null) transition = 0;
            view = next;
        }
        Invalidate();
    }

    public void SetLights(ZoneStyle? logo, ZoneStyle? rings, FollowService? follow)
    {
        static Vector4 Color(ZoneStyle? style)
        {
            if (style == null) return default;
            var rgb = Convert.FromHexString(style.Color[1..]);
            return new(new Vector3(rgb[0], rgb[1], rgb[2]) * (style.Brightness / 25500f), style.Mode);
        }
        frame.Logo = Color(logo);
        frame.Ring = Color(rings);
        frame.Effects = new(logo?.Speed ?? 0, logo?.Direction ?? 0, rings?.Speed ?? 0, rings?.Direction ?? 0);
        follower = follow;
        Invalidate();
    }

    public void Sample(Telemetry reading)
    {
        // Slow the visual rotation to avoid aliasing eleven blades at desktop refresh rates.
        speed1 = Math.Min(reading.Fan(1)?.Rpm ?? 0, 5000) * .002f;
        speed2 = Math.Min(reading.Fan(2)?.Rpm ?? 0, 5000) * .002f;
        load = Math.Clamp((reading.Performance?.CoreMhz ?? 0)/2100f, 0, 1);
        frame.Telemetry.Z = Math.Clamp(((reading.Celsius ?? 0)-45)/45f, 0, 1);
        frame.Telemetry.W = Math.Clamp((float)(reading.Performance?.PowerWatts ?? 0)/300f, 0, 1);
        Invalidate();
    }

    public void Invalidate()
    {
        dirty = true;
        if (handle == 0 || suspended || playing) return;
        lastFrame = Stopwatch.GetTimestamp();
        playing = true;
        CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, object args)
    {
        long now = Stopwatch.GetTimestamp();
        float dt = (float)Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds;
        float elapsed = transition == 0 ? 1 : (float)Stopwatch.GetElapsedTime(transition, now).TotalSeconds;
        bool moving = motion && elapsed < .58f;
        bool live = motion && view != View.Settings && (speed1 > 0 || speed2 > 0 || frame.Logo.W > 0 || frame.Ring.W > 0);
        if (!dirty && dt < (moving ? .014f : .031f)) return;
        dt = Math.Min(dt, .075f);
        lastFrame = now;
        try
        {
            var dimensions = Size();
            if (dimensions != size)
            {
                size = dimensions;
                Marshal.ThrowExceptionForHR(ResizeScene(handle, size.Width, size.Height, size.Scale));
            }

            float t = moving ? elapsed/.58f : 1;
            float ease = t*t*(3-2*t);
            frame.Pose = cameraPose = Vector4.Lerp(startPose, targetPose, ease);
            float aspect = (float)size.Width / size.Height;
            frame.Viewport = new(aspect, float.Lerp(startSplit, targetSplit, ease), panel.ActualWidth < 780 ? 0 : .36f, load);
            if (live)
            {
                phase = (phase + dt) % 3600;
                frame.Telemetry.X = (frame.Telemetry.X - dt*speed1) % MathF.Tau;
                frame.Telemetry.Y = (frame.Telemetry.Y - dt*speed2) % MathF.Tau;
            }
            if (motion && view == View.Home) frame.Pose.Y += .033f*MathF.Sin(phase*.49f);
            frame.Pose.W *= Math.Min(1, aspect * (frame.Viewport.Z == 0 ? .51f : .30f));
            float level = follower?.Level is byte envelope ? envelope / 100f : motion ? .67f+.33f*MathF.Cos(phase*3) : 1;
            frame.Output = new(level, motion ? 1 : 0, phase, view == View.Settings ? .72f : 1);
            int result = DrawScene(handle, in frame);
            Marshal.ThrowExceptionForHR(result);
            dirty = result != 0;
            if (!dirty && !moving && !live) Stop();
        }
        catch (Exception ex)
        {
            Dispose();
            failed(ex.Message);
        }
    }

    private Vector4 cameraPose;

    private void Stop()
    {
        if (playing) CompositionTarget.Rendering -= Render;
        playing = false;
    }

    public void Dispose()
    {
        Stop();
        if (handle != 0) ReleaseScene(handle);
        handle = 0;
    }
}
