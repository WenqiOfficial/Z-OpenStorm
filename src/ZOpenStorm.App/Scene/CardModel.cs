using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ZOpenStorm.Core;

namespace ZOpenStorm.App.Scene;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector3 Color, Vector4 Part, Vector2 Surface);

// The first four indices select components of Shot.Layers and the vertex shader's layers.
internal enum Layer { Shroud, Cooler, Board, Backplate, Fixed }

internal sealed record CardModel(string Board, Vertex[] Vertices, int Count)
{
    public const string Universal = "universal";
    public CardBounds Bounds { get; } = new(Vertices.AsSpan(0, Count));
    public bool Supports(string board) => Board == Universal || Board == board;

    public static string BoardKey(DeviceIdentity id) =>
        $"{id.PciId & 65535:X4}-{id.PciId >> 16:X4}-{id.SubsystemId & 65535:X4}-{id.SubsystemId >> 16:X4}";

    public static CardModel Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 28 or > 16777216) throw Invalid();
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x46546C67 || reader.ReadInt32() != 2 || reader.ReadInt32() != stream.Length)
            throw Invalid();
        byte[] Chunk(uint expected)
        {
            int length = reader.ReadInt32();
            if (reader.ReadUInt32() != expected || length < 0 || length > stream.Length - stream.Position) throw Invalid();
            return reader.ReadBytes(length);
        }

        using var json = JsonDocument.Parse(Chunk(0x4E4F534A));
        var data = Chunk(0x004E4942);
        var root = json.RootElement;
        var asset = root.GetProperty("asset");
        if (asset.GetProperty("version").GetString() != "2.0" || root.GetProperty("buffers").GetArrayLength() != 1 ||
            root.GetProperty("buffers")[0].TryGetProperty("uri", out _)) throw Invalid();
        var mapping = asset.GetProperty("extras").GetProperty("openStorm");
        var board = mapping.GetProperty("board").GetString();
        if (mapping.GetProperty("version").GetInt32() != 1 || board == null ||
            (board != Universal && !System.Text.RegularExpressions.Regex.IsMatch(board, @"\A[0-9A-F]{4}(-[0-9A-F]{4}){3}\z")))
            throw Invalid();
        var nodes = root.GetProperty("nodes");
        var meshes = root.GetProperty("meshes");
        if (nodes.GetArrayLength() > 128 || meshes.GetArrayLength() > 128) throw Invalid();
        var draws = new List<(int Node, JsonElement Primitive, Vector3 Origin, Vector4 Part, int Count,
            (int Offset, int Count, int Stride) Positions, (int Offset, int Count, int Stride) Indices)>();
        int total = 0;
        for (int index = 0; index < nodes.GetArrayLength(); index++)
        {
            var node = nodes[index];
            if (node.TryGetProperty("children", out _) || node.TryGetProperty("rotation", out _) ||
                node.TryGetProperty("matrix", out _) || node.TryGetProperty("scale", out _)) throw Invalid();
            var origin = node.TryGetProperty("translation", out var move) ? Vector(move) : Vector3.Zero;
            var name = node.GetProperty("name").GetString() ?? "";
            var part = Part(name, origin);
            var mesh = meshes[node.GetProperty("mesh").GetInt32()];
            foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
            {
                if (draws.Count >= 512 || Number(primitive, "mode", 4) != 4) throw Invalid();
                var positions = Accessor(root, data, primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32(), true);
                var indices = primitive.TryGetProperty("indices", out var accessor)
                    ? Accessor(root, data, accessor.GetInt32(), false) : default;
                int count = indices.Stride == 0 ? positions.Count : indices.Count;
                if (count % 3 != 0 || (total += count) > 600000) throw Invalid();
                draws.Add((index, primitive, origin, part, count, positions, indices));
            }
        }
        var vertices = GC.AllocateUninitializedArray<Vertex>(total);
        int cursor = 0, nodeStart = 0, currentNode = -1;
        foreach (var (node, primitive, origin, part, count, positions, indices) in draws)
        {
            if (node != currentNode)
            {
                MapNode(vertices.AsSpan(nodeStart, cursor - nodeStart));
                currentNode = node;
                nodeStart = cursor;
            }
            var color = new Vector3(.3f);
            var surface = new Vector2(.5f, .45f);
            if (primitive.TryGetProperty("material", out var material))
            {
                var definition = root.GetProperty("materials")[material.GetInt32()];
                var pbr = definition.TryGetProperty("pbrMetallicRoughness", out var properties) ? properties : definition;
                surface = new(pbr.TryGetProperty("metallicFactor", out var metal) ? metal.GetSingle() : 1,
                    pbr.TryGetProperty("roughnessFactor", out var rough) ? rough.GetSingle() : 1);
                if (!(surface.X is >= 0 and <= 1 && surface.Y is >= 0 and <= 1)) throw Invalid();
                var linear = pbr.TryGetProperty("baseColorFactor", out var factor) ? Vector(factor) : Vector3.One;
                if (!(linear.X is >= 0 and <= 1 && linear.Y is >= 0 and <= 1 && linear.Z is >= 0 and <= 1)) throw Invalid();
                color = new(MathF.Pow(linear.X, 1/2.2f), MathF.Pow(linear.Y, 1/2.2f), MathF.Pow(linear.Z, 1/2.2f));
            }

            Vector3 At(int index)
            {
                int address = indices.Offset + index * indices.Stride;
                int vertex = indices.Stride switch
                {
                    2 => BitConverter.ToUInt16(data, address),
                    4 => BitConverter.ToInt32(data, address),
                    _ => index
                };
                if ((uint)vertex >= positions.Count) throw Invalid();
                var result = origin + MemoryMarshal.Read<Vector3>(data.AsSpan(positions.Offset + positions.Stride * vertex));
                if (!(result.LengthSquared() <= .25f)) throw Invalid();
                return result;
            }
            for (int i = 0; i < count; i += 3)
            {
                Vector3 a = At(i), b = At(i+1), c = At(i+2);
                var cross = Vector3.Cross(b-a, c-a);
                if (cross.LengthSquared() < 1e-22f) continue;
                var normal = Vector3.Normalize(cross);
                vertices[cursor++] = new(a, normal, color, part, surface);
                vertices[cursor++] = new(b, normal, color, part, surface);
                vertices[cursor++] = new(c, normal, color, part, surface);
            }
        }
        if (cursor == 0) throw Invalid();
        MapNode(vertices.AsSpan(nodeStart, cursor - nodeStart));
        return new(board, vertices, cursor);
    }

    // Material splits share the same light path across the entire node.
    private static void MapNode(Span<Vertex> vertices)
    {
        if (vertices.IsEmpty || vertices[0].Part.W is not (3 or 4 or 7 or 8)) return;
        Vector3 min = vertices[0].Position, max = min;
        foreach (ref readonly var vertex in vertices)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }
        Vector4 part = vertices[0].Part;
        var centre = (min + max) * .5f;
        if (part.W != 4)
        {
            part.X = min.X;
            part.Y = 1 / Math.Max(.0001f, max.X - min.X);
        }
        else
        {
            part.X = centre.X;
            part.Y = centre.Y;
        }
        foreach (ref var vertex in vertices) vertex = vertex with { Part = part };
    }

    private static Vector4 Part(string name, Vector3 origin)
    {
        var tokens = name.Split('.');
        var (layer, role) = tokens[0] switch
        {
            "backplate" => (Layer.Backplate, 0),
            "rear" => (Layer.Backplate, 8),
            "pcb" => (Layer.Board, 0),
            "die" => (Layer.Board, 5),
            "cooler" => (Layer.Cooler, 6),
            "shroud" => (Layer.Shroud, 0),
            "bezel" => (Layer.Shroud, 7),
            "side" or "logo" => (Layer.Shroud, 3),
            "ring" => (origin.Z < 0 ? Layer.Backplate : Layer.Shroud, 4),
            "rotor" => (origin.Z < 0 ? Layer.Backplate : Layer.Shroud, tokens.ElementAtOrDefault(1) switch
            {
                "2" => 2,
                "3" => 9,
                _ => 1
            }),
            _ => (Layer.Fixed, 0)
        };
        return new(origin.X, origin.Y, (int)layer, role);
    }

    private static InvalidDataException Invalid() => new("模型格式或几何数据无效。");
    private static Vector3 Vector(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
    private static int Number(JsonElement item, string key, int fallback = 0) =>
        item.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;

    private static (int Offset, int Count, int Stride) Accessor(JsonElement root, byte[] data, int index, bool position)
    {
        var accessor = root.GetProperty("accessors")[index];
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        int component = Number(accessor, "componentType");
        int size = position ? 12 : component == 5123 ? 2 : 4;
        int stride = Number(view, "byteStride", size);
        int offset = Number(view, "byteOffset"), start = Number(accessor, "byteOffset");
        int count = Number(accessor, "count"), length = Number(view, "byteLength");
        if (Number(view, "buffer") != 0 || accessor.TryGetProperty("sparse", out _) ||
            accessor.GetProperty("type").GetString() != (position ? "VEC3" : "SCALAR") ||
            (position ? component != 5126 : component is not (5123 or 5125)) ||
            stride < size || stride > 252 || (!position && stride != size) ||
            offset < 0 || start < 0 || count < 1 || (long)offset + length > data.Length ||
            start + (count - 1L)*stride + size > length) throw Invalid();
        return (offset + start, count, stride);
    }
}
