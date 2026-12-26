using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZOpenStorm.Core;

public readonly record struct ZoneKey
{
    [JsonConstructor]
    public ZoneKey(byte bank, byte zone)
    {
        if (bank > 1 || zone > 2) throw new ArgumentOutOfRangeException(nameof(zone), "灯区超出设备范围。");
        Bank = bank;
        Zone = zone;
    }
    public byte Bank { get; }
    public byte Zone { get; }
    public byte[] Selector() => [0xA0, 0xF0, 0, 0, 0, Bank, Zone, 0];
    public static IReadOnlyList<ZoneKey> All { get; } = Array.AsReadOnly(
        new ZoneKey[] { new(0, 0), new(0, 1), new(0, 2), new(1, 0), new(1, 1), new(1, 2) });
}

public static class LightPalette
{
    public const byte FullColor = 7;
    public const byte Custom = 8;

    // The N515C color selector (B13) puts magenta before green on the wire.
    public static IReadOnlyList<(byte Index, string Name, string Hex)> Presets { get; } =
        Array.AsReadOnly<(byte, string, string)>([
            (0, "红色", "#FF0000"), (1, "黄色", "#FFFF00"), (3, "绿色", "#00FF00"),
            (4, "青色", "#00FFFF"), (5, "蓝色", "#0000FF"), (2, "紫色", "#FF00FF"),
            (6, "白色", "#FFFFFF")
        ]);
}

public sealed record ZoneStyle(string Color, byte Brightness, byte Mode, byte Speed = 50, byte Direction = 0,
    byte ColorIndex = 0)
{
    public static IReadOnlyList<string> Effects { get; } = Array.AsReadOnly(new[]
    {
        "常亮", "呼吸", "流动", "频闪", "RB", "Shine", "随机", "循环", "彩虹", "跑马灯", "滴落", "Dance"
    });

    [JsonIgnore] public bool IsFullColor => ColorIndex == LightPalette.FullColor;
    [JsonIgnore] public byte SelectedColor
    {
        get
        {
            if (ColorIndex is LightPalette.FullColor or LightPalette.Custom) return ColorIndex;
            // Older profiles and hardware snapshots can carry B13 = 0 for any RGB value.
            foreach (var preset in LightPalette.Presets)
                if (string.Equals(preset.Hex, Color, StringComparison.OrdinalIgnoreCase)) return preset.Index;
            return LightPalette.Custom;
        }
    }

    public ZoneStyle SelectColor(byte index, string? custom = null)
    {
        var rgb = index switch
        {
            LightPalette.FullColor => "#000000",
            LightPalette.Custom => custom?.ToUpperInvariant() ?? throw new ArgumentNullException(nameof(custom)),
            < LightPalette.FullColor => LightPalette.Presets.Single(preset => preset.Index == index).Hex,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        return this with
        {
            Color = rgb, ColorIndex = index,
            Brightness = Brightness == 0 ? (byte)100 : Brightness
        };
    }

    public void Validate()
    {
        if (Color is not { Length: 7 } || Color[0] != '#' || !Color[1..].All(Uri.IsHexDigit))
            throw new FormatException("颜色格式为 #RRGGBB。");
        // N515C-1007 stores even mode 12, but cannot initialize its effect (0x2C).
        // Keep raw records readable and reject unsupported modes before darkening, too.
        if (Mode >= Effects.Count)
            throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "N515C-1007 不支持写入此灯效。");
        if (Brightness > 100 || Speed > 100 || Direction > 4 || ColorIndex > LightPalette.Custom)
            throw new ArgumentOutOfRangeException(nameof(Brightness), "灯光参数超出范围。");
    }
}

public sealed record ZoneRecord
{
    [JsonConstructor]
    public ZoneRecord(ZoneKey key, string raw)
    {
        var bytes = Convert.FromHexString(raw);
        if (bytes.Length != 32 || bytes[0] > 1 || bytes[4] != key.Bank || bytes[5] != key.Zone ||
            bytes.All(b => b == 0) || bytes.All(b => b == 0xff))
            throw new InvalidDataException($"灯光记录 {key.Bank}/{key.Zone} 无效。");
        Key = key;
        Raw = Convert.ToHexString(bytes);
        OutputBank = bytes[2];
        AudioLevel = bytes[3];
    }
    public ZoneKey Key { get; }
    public string Raw { get; }
    // N515C-1007 echoes the live A2/A3 registers in every A0 F0 response.
    [JsonIgnore] public byte OutputBank { get; }
    [JsonIgnore] public byte AudioLevel { get; }
    public static byte? SelectedBank(IReadOnlyList<ZoneRecord> records) =>
        records.Count == ZoneKey.All.Count && records[0].OutputBank <= 1 &&
        records.All(record => record.OutputBank == records[0].OutputBank) ? records[0].OutputBank : null;
    [JsonIgnore] public bool Power => Raw.StartsWith("01", StringComparison.Ordinal);
    [JsonIgnore] public ZoneStyle Style
    {
        get
        {
            var bytes = Convert.FromHexString(Raw);
            return new($"#{Convert.ToHexString(bytes.AsSpan(7, 3))}", bytes[11], bytes[6], bytes[10], bytes[12], bytes[13]);
        }
    }

    public ZoneRecord WithStyle(ZoneStyle style)
    {
        style.Validate();
        if (Key.Zone == 2) throw new InvalidOperationException("此位置没有已验证的灯区。");
        var bytes = Convert.FromHexString(Raw);
        bytes[6] = style.Brightness == 0 ? (byte)0 : style.Mode;
        (style.Brightness == 0 ? new byte[] { 1, 1, 1 } : Convert.FromHexString(style.Color[1..])).CopyTo(bytes, 7);
        bytes[10] = Math.Max((byte)1, style.Speed); // Firmware stores speed 0 as 1.
        bytes[11] = style.Brightness;
        bytes[12] = style.Direction;
        bytes[13] = style.Brightness == 0 ? (byte)0 : style.ColorIndex;
        return new(Key, Convert.ToHexString(bytes));
    }

    public ZoneRecord WithPower(bool on) => new(Key, (on ? "01" : "00") + Raw[2..]);
    internal ZoneRecord WithOutput(byte bank, byte level) => OutputBank == bank && AudioLevel == level
        ? this : new(Key, $"{Raw[..4]}{bank:X2}{level:X2}{Raw[8..]}");
    public byte[] Frame()
    {
        var frame = Convert.FromHexString(Raw[..60]);
        frame[2] = 0; // The controller supplies its own profile selector on readback.
        return frame;
    }
    // Compare bytes 0–1 and 4–29, excluding live output and the read-only trailer.
    public bool Matches(ZoneRecord other) => Key == other.Key &&
        Raw.AsSpan(0, 4).SequenceEqual(other.Raw.AsSpan(0, 4)) &&
        Raw.AsSpan(8, 52).SequenceEqual(other.Raw.AsSpan(8, 52));
}

public class ReplayDevice : IStormDevice
{
    private readonly Dictionary<ZoneKey, ZoneRecord> records;
    public string LockKey { get; } = $"demo-{Guid.NewGuid():N}";
    public DeviceIdentity Identity { get; } = new("RTX 2080 Ti · 演示", 0x1E0710DE, 0x251319DA,
        5, 0, "90.02.17.40.1C", "617.42", "N515C-1007", true);
    public ReplayDevice()
    {
        using var stream = typeof(ReplayDevice).Assembly.GetManifestResourceStream("ZOpenStorm.Baseline")!;
        using var snapshot = JsonDocument.Parse(stream);
        records = snapshot.RootElement.GetProperty("records").EnumerateArray().Select(row =>
            new ZoneRecord(new(row.GetProperty("bank").GetByte(), row.GetProperty("zone").GetByte()),
                row.GetProperty("raw").GetString()!)).ToDictionary(r => r.Key);
    }
    public virtual Telemetry Sample() => new(DateTimeOffset.UtcNow, 60, [new(1, 615, 24), new(2, 0, 0)], 0)
    {
        Performance = new((uint)(28 + 13 * Math.Sin(Environment.TickCount64 / 3100d)),
            1_480_000_000, 11UL * 1024 * 1024 * 1024, 1815, 7000, 80.3)
    };
    public virtual ZoneRecord ReadZone(ZoneKey key)
    {
        var record = records[key];
        return record.WithOutput(RequestedBank ?? record.OutputBank, Envelope ?? record.AudioLevel);
    }
    public virtual void WriteZone(ZoneRecord record) => records[record.Key] = record;
    public virtual void SetPower(bool enabled)
    {
        foreach (var key in ZoneKey.All) records[key] = records[key].WithPower(enabled);
    }
    public byte? RequestedBank { get; private set; }
    public byte? Envelope { get; private set; }
    public void RequestBank(byte bank) => RequestedBank = bank <= 1 ? bank : throw new ArgumentOutOfRangeException(nameof(bank));
    public void SendEnvelope(byte level) => Envelope = level <= 100 ? level : throw new ArgumentOutOfRangeException(nameof(level));
}
