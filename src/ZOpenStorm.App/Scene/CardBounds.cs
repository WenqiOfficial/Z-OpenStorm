using System.Numerics;

namespace ZOpenStorm.App.Scene;

// Computed on the loader thread. Only these bounds, not a second CPU copy of the
// GLB mesh, need to stay alive after the immutable vertex buffer is uploaded.
internal sealed class CardBounds
{
    private readonly (Vector3 Point, int Layer)[] corners;
    public bool Side { get; }
    public bool Rear { get; }
    public bool FrontRings { get; }
    public bool RearRings { get; }
    public int FrontRotors { get; }
    public int RearRotors { get; }

    public CardBounds(ReadOnlySpan<Vertex> vertices)
    {
        const int count = (int)Layer.Fixed + 1;
        Span<Vector3> min = stackalloc Vector3[count], max = stackalloc Vector3[count];
        min.Fill(new(float.PositiveInfinity));
        max.Fill(new(float.NegativeInfinity));
        foreach (ref readonly var vertex in vertices)
        {
            int layer = (int)vertex.Part.Z;
            bool back = layer == (int)Layer.Backplate;
            Vector3 centre = vertex.Position, radius = default;
            switch (vertex.Part.W)
            {
                case 3 or 7: Side = true; break;
                case 8: Rear = true; break;
                case 4:
                    if (back) RearRings = true;
                    else FrontRings = true;
                    break;
                case 1 or 2 or 9:
                    int channel = vertex.Part.W == 9 ? 4 : (int)vertex.Part.W;
                    if (back) RearRotors |= channel;
                    else FrontRotors |= channel;
                    // Enclose every rotor angle, so spinning blades cannot pump the zoom.
                    centre = new(vertex.Part.X, vertex.Part.Y, centre.Z);
                    float r = Vector3.Distance(centre, vertex.Position);
                    radius = new(r, r, 0);
                    break;
            }
            min[layer] = Vector3.Min(min[layer], centre - radius);
            max[layer] = Vector3.Max(max[layer], centre + radius);
        }
        var points = new List<(Vector3, int)>(count * 8);
        for (int i = 0; i < count; i++)
        {
            if (min[i].X > max[i].X) continue;
            for (int corner = 0; corner < 8; corner++)
                points.Add((new((corner & 1) == 0 ? min[i].X : max[i].X,
                                (corner & 2) == 0 ? min[i].Y : max[i].Y,
                                (corner & 4) == 0 ? min[i].Z : max[i].Z), i));
        }
        corners = points.ToArray();
    }

    public Vector4 Frame(ref Vector4 pose, Vector4 layers, float aspect, bool wide)
    {
        // Same rotation order, explode axis and perspective divide as card.hlsl.
        var rotation = Matrix4x4.CreateRotationX(pose.X) * Matrix4x4.CreateRotationY(pose.Y) *
                       Matrix4x4.CreateRotationZ(pose.Z);
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var (point, layer) in corners)
        {
            float separation = layer == (int)Layer.Fixed ? 0 : layers[layer];
            var p = Vector3.Transform(point + new Vector3(0, 0, separation), rotation);
            var projected = new Vector2(p.X + separation * .96f, p.Y) / (1 - p.Z * .78f);
            min = Vector2.Min(min, projected);
            max = Vector2.Max(max, projected);
        }

        // The wide layout reserves its left column for the caption or trend graph.
        float left = wide ? .38f : 0;
        Vector2 span = max - min, centre = (min + max) * .5f;
        pose.W = Math.Min(pose.W, Math.Min(1.84f * (1 - left) * aspect / span.X, 1.82f / span.Y));
        return new(aspect, -centre.Y * pose.W, left - centre.X * pose.W / aspect, left);
    }
}
