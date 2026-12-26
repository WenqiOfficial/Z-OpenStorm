using System.Numerics;

namespace ZOpenStorm.App.Scene;

internal enum View { Home, Side, Rings, Rear, Performance, Profiles, Settings }

// Time is in milliseconds. The renderer and the offline sampler use the same trajectory.
internal readonly record struct Shot(Vector4 Pose, Vector4 Velocity, float Playhead, float Rate)
{
    public static Shot Rest(View view) => new(view switch
    {
        View.Side => new(1.18f, .14f, -.08f, 14.6f),
        View.Rings => new(.13f, -.15f, -.04f, 13.3f),
        View.Rear => new(2.72f, -.28f, -.085f, 12.4f),
        View.Performance => new(.42f, 1.10f, -.06f, 9.5f),
        View.Profiles => new(.72f, -.46f, -.14f, 11.6f),
        View.Settings => new(.52f, .30f, .04f, 11.4f),
        _ => new(.46f, .44f, .095f, 12.1f)
    }, default, view == View.Performance ? MotionTiming.Disassembly : 0, 0);

    // Metres in GLB layer order. Keep the exterior ahead of the inner layer on each
    // side of the board. Rewinding this one timeline also reverses the assembly order.
    public Vector4 Layers => new(.064f * Layer(1), .024f * Layer(2), -.031f * Layer(4), -.064f * Layer(3));

    private float Layer(int order)
    {
        const float span = MotionTiming.Disassembly - 4 * MotionTiming.Stagger;
        float t = Math.Clamp((Playhead - order * MotionTiming.Stagger) / span, 0, 1);
        return t * t * (3 - 2 * t);
    }
}

internal readonly struct SceneMove
{
    private readonly Shot start;
    private readonly float duration;
    public Shot End { get; }

    public SceneMove(Shot current, View previous, View destination)
    {
        start = current;
        End = Shot.Rest(destination);
        static bool Lamp(View view) => view is View.Side or View.Rings or View.Rear;
        int pace = Lamp(previous) && Lamp(destination) ? MotionTiming.Zone : MotionTiming.Camera;
        var distance = End.Pose - start.Pose;
        distance.W *= .25f; // Four scale units have about the travel of a one-radian turn.
        duration = Math.Clamp(pace * MathF.Sqrt(distance.Length()), MotionTiming.Feedback, MotionTiming.Camera);
    }

    public Shot At(float ms)
    {
        if (ms <= 0) return start;
        Vector4 pose = End.Pose, velocity = default;
        if (ms < duration)
        {
            float t = ms / duration;
            // Smoothstep plus the incoming Hermite tangent. Decay that tangent early
            // so a reversal keeps its initial speed without a long overshoot.
            float carry = Math.Max(0, 1 - ms / MotionTiming.Feedback);
            pose = Vector4.Lerp(start.Pose, End.Pose, t*t*(3-2*t)) + start.Velocity * (ms*carry*carry);
            velocity = (End.Pose - start.Pose) * (6*t*(1-t)/duration) +
                       start.Velocity * (carry*(3*carry-2));
        }

        float cursor = End.Playhead, rate = 0;
        if (start.Playhead != End.Playhead || start.Rate != 0)
        {
            // Integrate a short change of direction, including mid-reversal retargets.
            float direction = End.Playhead == 0 ? -1 : 1;
            float initial = start.Playhead is 0 or MotionTiming.Disassembly && start.Rate == 0 ? direction : start.Rate;
            float turn = Math.Min(ms, MotionTiming.Stagger);
            float progress = turn / MotionTiming.Stagger;
            float position = start.Playhead + direction * ms + (initial - direction) * turn * (1 - .5f*progress);
            if (direction * (position - End.Playhead) < 0)
            {
                cursor = position;
                rate = float.Lerp(initial, direction, progress);
            }
        }
        return new(pose, velocity, cursor, rate);
    }
}

internal struct LampClock
{
    // A common period of the 7-colour palette, alternating direction, cycle (.35)
    // and pseudo-random (.618) hues. Keep accumulated turns precise over long sessions.
    private double turns;
    public readonly float Phase => (float)turns;

    public void Advance(double seconds, byte speed) =>
        turns = (turns + seconds * (.15 + speed * .012)) % 3500;
}
