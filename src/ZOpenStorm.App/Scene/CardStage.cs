using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App.Scene;

internal enum View { Home, Side, Rings, Rear, Performance, Profiles, Settings }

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
        public Vector4 Pose, Viewport, Accent, Side, Ring, Telemetry, Output, Effects, Rear, Extra;
    }
    private nint handle;
    private Frame frame;
    private Vector4 startPose, targetPose;
    private float startSplit, targetSplit, phase, load;
    private Vector3 rotorSpeeds;
    private long lastFrame, transition;
    private bool playing, motion, suspended, dirty;
    private View? view;
    private FollowService? follower;
    private byte audioLevel;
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
                View.Side => new(1.18f, .14f, -.08f, 12.1f),
                View.Rings => new(.13f, -.15f, -.04f, 11.9f),
                View.Rear or View.Settings => new(2.72f, -.28f, -.085f, 11.2f),
                View.Performance => new(.42f, 1.10f, -.06f, 8.45f),
                View.Profiles => new(.72f, -.46f, -.14f, 10.1f),
                _ => new(.46f, .44f, .095f, 11.25f)
            };
            if (view == null) transition = 0;
            view = next;
        }
        Invalidate();
    }

    public void SetLights(ZoneStyle? side, ZoneStyle? rings, ZoneStyle? rear, FollowService? follow, byte level)
    {
        static Vector4 Color(ZoneStyle? style)
        {
            if (style == null || style.Brightness == 0) return default;
            // Bit 4 selects the N515C palette independently of the low four effect bits.
            if (style.IsFullColor) return new(new Vector3(style.Brightness / 100f), style.Mode | 0x10);
            var rgb = Convert.FromHexString(style.Color[1..]);
            return new(new Vector3(rgb[0], rgb[1], rgb[2]) * (style.Brightness / 25500f), style.Mode);
        }
        frame.Side = Color(side);
        frame.Ring = Color(rings);
        frame.Rear = Color(rear);
        frame.Effects = new(side?.Speed ?? 0, side?.Direction ?? 0, rings?.Speed ?? 0, rings?.Direction ?? 0);
        frame.Extra.X = rear?.Speed ?? 0;
        frame.Extra.Y = rear?.Direction ?? 0;
        follower = follow;
        audioLevel = level;
        Invalidate();
    }

    public void Sample(Telemetry reading)
    {
        // NVAPI returns sorted channels, with IDs that can start at 0 or 1.
        var fans = reading.Fans;
        float Speed(int index) => Math.Min(fans[index].Rpm, 5000) * .002f;
        rotorSpeeds = fans.Count switch
        {
            0 => Vector3.Zero,
            1 => new Vector3(Speed(0)),
            2 => new(Speed(0), Speed(1), Speed(0)),
            _ => new(Speed(0), Speed(1), Speed(2))
        };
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
        bool rearView = view is View.Rear or View.Settings;
        bool live = motion && (frame.Side.W > 0 || (rearView ? frame.Rear.W > 0 :
            rotorSpeeds != Vector3.Zero || frame.Ring.W > 0));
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

            PrepareFrame(moving ? elapsed/.58f : 1, live ? dt : 0);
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

    private void PrepareFrame(float progress, float dt)
    {
        float ease = progress * progress * (3 - 2 * progress);
        frame.Pose = cameraPose = Vector4.Lerp(startPose, targetPose, ease);
        float aspect = (float)size.Width / size.Height;
        frame.Viewport = new(aspect, float.Lerp(startSplit, targetSplit, ease), panel.ActualWidth < 780 ? 0 : .36f, load);
        if (dt > 0)
        {
            phase = (phase + dt) % 3600;
            frame.Telemetry.X = (frame.Telemetry.X - dt*rotorSpeeds.X) % MathF.Tau;
            frame.Telemetry.Y = (frame.Telemetry.Y - dt*rotorSpeeds.Y) % MathF.Tau;
            frame.Extra.Z = (frame.Extra.Z - dt*rotorSpeeds.Z) % MathF.Tau;
        }
        if (motion && view == View.Home) frame.Pose.Y += .033f*MathF.Sin(phase*.49f);
        frame.Pose.W *= Math.Min(1, aspect * (frame.Viewport.Z == 0 ? .51f : .30f));
        float level = Math.Clamp((follower?.Level ?? audioLevel) / 100f, 0, 1);
        frame.Output = new(level, motion ? 1 : 0, phase, view == View.Settings ? .72f : 1);
    }

#if STORM_PREVIEW
    [DllImport("StormScene", ExactSpelling = true)]
    private static extern int CaptureScene([In] Vertex[] vertices, int count, in Frame values,
        int width, int height, [Out] byte[] pixels, int bytes);

    public ImageSource Capture(CardModel model)
    {
        size = ((int)panel.ActualWidth, (int)panel.ActualHeight, 1);
        PrepareFrame(1, 0);
        var pixels = new byte[checked(size.Width * size.Height * 4)];
        Marshal.ThrowExceptionForHR(CaptureScene(model.Vertices, model.Count, in frame,
            size.Width, size.Height, pixels, pixels.Length));
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(size.Width, size.Height);
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(pixels);
        bitmap.Invalidate();
        return bitmap;
    }
#endif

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
