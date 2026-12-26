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

internal enum HardwareFocus { None, Core, Cooling, Board }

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

    // Exactly ten float4s in the order of card.hlsl. The native constant buffer stays 160 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public Vector4 Pose, Viewport, Accent, Side, Ring, Rear, Telemetry, Phases, Rotors, Layers;
    }

    private readonly record struct Lamp(N515cRgb Color, int Flags, byte Speed)
    {
        private int Mode => Flags & 15;
        public bool Audio => Mode is 5 or 11;
        public bool Timed => (Flags & 16) != 0 || Mode != 0 && !Audio;
        public bool VisibleAt(float level) => Timed && (!Audio || level > 0);

        // Random and firmware palette colours change just once per turn.
        public bool Changed(float previous, float current) =>
            Mode is not (0 or 5 or 6 or 11) || (int)previous != (int)current;

        public static Lamp From(ZoneStyle? style)
        {
            // Historical IDs must not alias the palette/direction bits or preview as a known effect.
            if (style == null || style.Mode >= ZoneStyle.Effects.Count || style.Brightness is 0 or > 100)
                return default;
            // Low 4 bits are the effect. Palette and direction remain independent.
            int flags = style.Mode | (style.IsFullColor ? 16 : 0) | style.Direction << 5;
            // Every palette entry has S=240 and L=120. Send its adjusted red peak to the shader.
            var source = N515cRgb.Palette[0];
            if (!style.IsFullColor)
            {
                int rgb = int.Parse(style.Color.AsSpan(1), System.Globalization.NumberStyles.HexNumber);
                source = new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
            var color = source.WithBrightness(style.Brightness);
            return color == default ? default : new(color, flags, Math.Max((byte)1, style.Speed));
        }

        public Vector4 Sample(byte level)
        {
            // Full-colour Shine must use the selected palette entry after RGB quantization.
            var rgb = Mode == 5 && (Flags & 16) == 0 ? Color.Shine(level) : Color;
            return new(new Vector3(rgb.Red, rgb.Green, rgb.Blue) / 255f, Flags);
        }
    }

    private struct Animation
    {
        private LampClock side, rings, rear;
        private Vector3 velocity;
        public Vector3 Angles;
        public readonly Vector3 Phases => new(side.Phase, rings.Phase, rear.Phase);

        public void Advance(double seconds, Lamp strip, Lamp fans, Lamp back, Vector3 speeds)
        {
            if (strip.Timed) side.Advance(seconds, strip.Speed);
            if (fans.Timed) rings.Advance(seconds, fans.Speed);
            if (back.Timed) rear.Advance(seconds, back.Speed);

            // Integrate the visual response between RPM samples. Missing or stopped
            // channels must stop immediately, without inventing a telemetry reading.
            float dt = (float)seconds;
            const float response = MotionTiming.Feedback / 3000f;
            float decay = MathF.Exp(-dt / response);
            var delta = velocity - speeds;
            if (speeds.X == 0) delta.X = 0;
            if (speeds.Y == 0) delta.Y = 0;
            if (speeds.Z == 0) delta.Z = 0;
            velocity = speeds + decay * delta;
            Angles -= dt * speeds + response * (1 - decay) * delta;
            Angles = new(Angles.X % MathF.Tau, Angles.Y % MathF.Tau, Angles.Z % MathF.Tau);
        }
    }

    private nint handle;
    private CardBounds? bounds;
    private Frame frame;
    private SceneMove move;
    private Animation animation;
    private Lamp side, rings, rear;
    private Vector3 rotorSpeeds, sensors, accent;
    private long lastTick, nextFrame, transition;
    private bool playing, motion, suspended, dirty;
    private View? view;
    private HardwareFocus focus;
    private FollowService? follower;
    private byte audioLevel;
    private (int Width, int Height, float Scale) size;

    public void Attach(CardModel model)
    {
        Dispose();
        size = Size();
        Marshal.ThrowExceptionForHR(CreateScene(((IWinRTObject)panel).NativeObject.ThisPtr, model.Vertices,
            model.Count, size.Width, size.Height, size.Scale, out handle));
        bounds = model.Bounds;
        Invalidate();
    }

    private (int, int, float) Size()
    {
        float scale = Math.Min(2, Math.Max(1, panel.CompositionScaleX));
        return (Math.Max(1, (int)(panel.ActualWidth*scale)), Math.Max(1, (int)(panel.ActualHeight*scale)), scale);
    }

    public void Suspend(bool hidden)
    {
        if (suspended == hidden) return;
        suspended = hidden;
        if (hidden)
        {
            transition = 0;
            Stop();
        }
        else Invalidate();
    }

    private Shot Current(long now) => transition == 0 ? Shot.Rest(view ?? View.Home) :
        move.At((float)Stopwatch.GetElapsedTime(transition, now).TotalMilliseconds);

    public void SetView(View next, bool animate, bool red, HardwareFocus detail)
    {
        Vector3 tint = red ? new(1,.12f,.18f) : new(.14f,.76f,1);
        if (view == next && motion == animate && accent == tint && focus == detail) return;
        if (!animate || suspended || !view.HasValue) transition = 0;
        else if (view != next)
        {
            long now = Stopwatch.GetTimestamp();
            move = new(Current(now), view.Value, next);
            transition = now;
        }
        motion = animate;
        accent = tint;
        focus = detail;
        view = next;
        Invalidate();
    }

    public void SetLights(ZoneStyle? strip, ZoneStyle? fans, ZoneStyle? back, FollowService? follow, byte level)
    {
        var a = Lamp.From(strip);
        var b = Lamp.From(fans);
        var c = Lamp.From(back);
        if (a == side && b == rings && c == rear && follower == follow && audioLevel == level &&
            (!(a.Audio || b.Audio || c.Audio) || frame.Telemetry.X == Level)) return;
        // Account for the fraction of the frame at the old speed before accepting a new one.
        Tick(Stopwatch.GetTimestamp());
        (side, rings, rear) = (a, b, c);
        follower = follow;
        audioLevel = level;
        Invalidate();
    }

    private float Level => Math.Clamp((follower?.Level ?? audioLevel) / 100f, 0, 1);

    public void Sample(Telemetry reading)
    {
        // NVAPI returns sorted channels, with IDs that can start at 0 or 1.
        var fans = reading.Fans;
        float Speed(int index) => Math.Min(fans[index].Rpm, 5000) * .002f;
        Vector3 speeds = fans.Count switch
        {
            0 => Vector3.Zero,
            1 => new Vector3(Speed(0)),
            2 => new(Speed(0), Speed(1), Speed(0)),
            _ => new(Speed(0), Speed(1), Speed(2))
        };
        Vector3 values = new(Math.Clamp((reading.Performance?.CoreMhz ?? 0)/2100f, 0, 1),
            Math.Clamp(((reading.Celsius ?? 0)-45)/45f, 0, 1),
            Math.Clamp((float)(reading.Performance?.PowerWatts ?? 0)/300f, 0, 1));
        if (speeds == rotorSpeeds && values == sensors) return;
        bool redraw = motion || values != sensors;
        Tick(Stopwatch.GetTimestamp());
        rotorSpeeds = speeds;
        sensors = values;
        if (redraw) Invalidate();
    }

    public void Invalidate()
    {
        dirty = true;
        if (handle == 0 || suspended || playing) return;
        lastTick = Stopwatch.GetTimestamp();
        playing = true;
        CompositionTarget.Rendering += Render;
    }

    private void Tick(long now)
    {
        if (!motion || !playing) return;
        double seconds = Math.Min(Stopwatch.GetElapsedTime(lastTick, now).TotalSeconds, .075);
        lastTick = now;
        animation.Advance(seconds, side, rings, rear, rotorSpeeds);
    }

    private void Render(object? sender, object args)
    {
        if (!playing || bounds == null) return;
        long now = Stopwatch.GetTimestamp();
        if (!dirty && now < nextFrame) return;
        var shot = Current(now);
        bool moving = transition != 0 && shot != move.End;
        // Keep the deadline on a steady 60/30 Hz grid, including on high-refresh displays.
        long interval = Stopwatch.Frequency / (moving ? 60 : 30);
        nextFrame = dirty || now - nextFrame >= interval ? now + interval * 3 / 4 : nextFrame + interval;

        bool back = view == View.Rear;
        int rotors = back ? bounds.RearRotors : bounds.FrontRotors;
        int spinning = (rotorSpeeds.X > 0 ? 1 : 0) | (rotorSpeeds.Y > 0 ? 2 : 0) | (rotorSpeeds.Z > 0 ? 4 : 0);
        bool ringVisible = back ? bounds.RearRings : bounds.FrontRings;
        float level = Level;
        bool spin = motion && (rotors & spinning) != 0;
        bool sideLive = motion && bounds.Side && side.VisibleAt(level);
        bool ringsLive = motion && ringVisible && rings.VisibleAt(level);
        bool rearLive = motion && back && bounds.Rear && rear.VisibleAt(level);
        bool listen = motion && follower?.Level != null && (bounds.Side && side.Audio ||
            ringVisible && rings.Audio || back && bounds.Rear && rear.Audio);
        bool live = spin || sideLive || ringsLive || rearLive || listen;
        Tick(now);
        if (!dirty && transition == 0 && !spin && live && frame.Telemetry.X == level)
        {
            var phases = animation.Phases;
            if ((!sideLive || !side.Changed(frame.Phases.X, phases.X)) &&
                (!ringsLive || !rings.Changed(frame.Phases.Y, phases.Y)) &&
                (!rearLive || !rear.Changed(frame.Phases.Z, phases.Z))) return;
        }
        try
        {
            if (dirty)
            {
                if (panel.ActualWidth <= 0 || panel.ActualHeight <= 0) { Stop(); return; }
                var dimensions = Size();
                if (dimensions != size)
                {
                    size = dimensions;
                    Marshal.ThrowExceptionForHR(ResizeScene(handle, size.Width, size.Height, size.Scale));
                }
            }
            if (dirty || transition != 0)
                Project(ref frame, bounds, shot, (float)size.Width / size.Height, panel.ActualWidth >= 780);
            if (!moving) transition = 0;
            Illuminate(ref frame, animation, motion, level);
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

    private void Project(ref Frame values, CardBounds geometry, Shot shot, float aspect, bool wide)
    {
        values.Pose = shot.Pose;
        values.Layers = shot.Layers;
        values.Viewport = geometry.Frame(ref values.Pose, values.Layers, aspect, wide);
        values.Accent = new(accent, Math.Clamp(shot.Playhead / MotionTiming.Disassembly, 0, 1));
    }

    private void Illuminate(ref Frame values, Animation clocks, bool animate, float level)
    {
        byte envelope = (byte)MathF.Round(level * 100);
        values.Side = side.Sample(envelope);
        values.Ring = rings.Sample(envelope);
        values.Rear = rear.Sample(envelope);
        values.Telemetry = new(level, sensors.X, sensors.Y, sensors.Z);
        values.Phases = new(clocks.Phases, animate ? 1 : 0);
        values.Rotors = new(clocks.Angles, (float)focus);
    }

#if STORM_PREVIEW
    internal bool IsSuspended => suspended;

    [DllImport("StormScene", ExactSpelling = true)]
    private static extern int CaptureScene([In] Vertex[] vertices, int count, in Frame values,
        int width, int height, [Out] byte[] pixels, int bytes);

    public ImageSource Capture(CardModel model) =>
        Capture(model, Shot.Rest(view ?? View.Home), animation, motion);

    // Independent of wall time, UI motion preferences and previous captures.
    public ImageSource CaptureTransition(CardModel model, View from, View to, int elapsedMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elapsedMs);
        var shot = new SceneMove(Shot.Rest(from), from, to).At(elapsedMs);
        var clocks = new Animation();
        clocks.Advance(elapsedMs / 1000d, side, rings, rear, rotorSpeeds);
        return Capture(model, shot, clocks, true);
    }

    private ImageSource Capture(CardModel model, Shot shot, Animation clocks, bool animate)
    {
        int width = Math.Max(1, (int)panel.ActualWidth), height = Math.Max(1, (int)panel.ActualHeight);
        Frame capture = default;
        Project(ref capture, model.Bounds, shot, (float)width / height, panel.ActualWidth >= 780);
        Illuminate(ref capture, clocks, animate, Level);
        var pixels = new byte[checked(width * height * 4)];
        Marshal.ThrowExceptionForHR(CaptureScene(model.Vertices, model.Count, in capture,
            width, height, pixels, pixels.Length));
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(width, height);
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
        transition = 0;
        bounds = null;
        follower = null;
        view = null;
    }
}
