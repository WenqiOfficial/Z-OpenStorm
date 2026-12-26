namespace ZOpenStorm.Core.Protocols;

public readonly record struct LegacyColor(byte Mode, LegacyRgb Rgb);
public readonly record struct LegacyConfiguration(LegacyColor Color, byte Flag, byte? Field4 = null);

public sealed partial class LegacyRoute
{
    // EARLY3 435150 consumes B4 on the 94 path and B12 on the 92 path.
    // The 10-byte fallback compares B9 with numeric 05 in the decompiled branch.
    public LegacyConfiguration DecodeEarlyConfiguration(LegacyFrame response)
    {
        Require(Family == LegacyFamily.EarlyConfiguration, "需要 EARLY3 布局 5 配置路径。");
        if (response.Device == 0x94)
        {
            var b = Check(response, 0x94, 0, 10);
            Require(b[0] != 0xff && b[8] == 'N' && b[9] == 5, "无效的 94 配置响应。");
            return new(new(b[0], new(b[1], b[2], b[3])), b[4]);
        }
        var data = Check(response, 0x92, 0xa0, 32);
        Require(data[0] != 0xff && (data[20..25].SequenceEqual("N600C"u8) ||
            data[20..25].SequenceEqual("N617C"u8) || data[28] == 1), "无效的 92 配置响应。");
        return new(new(data[0], new(data[1], data[2], data[3])), data[12]);
    }

    // 43B080 -> 43A0D0 in the Turing samples. This is a separate read, not an ACK.
    public LegacyConfiguration DecodeTuringRead(LegacyFrame response)
    {
        Require(Family == LegacyFamily.Turing8, "需要 Turing 独立配置读取。");
        var b = Check(response, 0x92, 0xa0, 32);
        Require(b[0] != 0xff, "Turing 返回无配置标志。");
        return new(new(b[0], new(b[1], b[2], b[3])), b[12], b[4]);
    }

    public LegacyFrame[] EncodeSpectra2(LegacyRgb rgb)
    {
        Require(Family == LegacyFamily.Spectra2, "需要 +188=2 的三步分支。");
        return [new(this, 0x94, 0x60, [1]), new(this, 0x94, 0x6c, [rgb.R, rgb.G, rgb.B, 0x64]),
            new(this, 0x94, 8, [1])];
    }

    public LegacyRgb DecodeSpectra2(IReadOnlyList<LegacyFrame> steps)
    {
        Require(Family == LegacyFamily.Spectra2 && steps.Count == 3, "Spectra2 需要三个独立事务。");
        Require(Check(steps[0], 0x94, 0x60, 1)[0] == 1 && Check(steps[2], 0x94, 8, 1)[0] == 1,
            "Spectra2 选择或提交值错误。");
        var data = Check(steps[1], 0x94, 0x6c, 4);
        Require(data[3] == 0x64, "Spectra2 固定字节错误。");
        return new(data[0], data[1], data[2]);
    }

    private byte ColorDevice => Family switch
    {
        LegacyFamily.EarlyRaw8 or LegacyFamily.EarlyChecksum8 or LegacyFamily.Turing8 => 0x92,
        LegacyFamily.EarlyWheel8 => 0x94,
        _ => throw new InvalidDataException("当前分支没有 8B 颜色帧。")
    };

    public LegacyFrame EncodeInitialization8(byte argument)
    {
        byte command = Family switch
        {
            LegacyFamily.Turing8 => 0xfc,
            LegacyFamily.EarlyWheel8 when argument == 0 => 0xfd,
            LegacyFamily.EarlyRaw8 or LegacyFamily.EarlyChecksum8 when argument == 0 => 0xfa,
            _ => throw new InvalidDataException("未知的初始化分支或参数。")
        };
        return Eight([0xa0, command, argument, 0, 0, 0, 0, 0]);
    }

    public byte DecodeInitialization8(LegacyFrame frame)
    {
        var b = Check(frame, ColorDevice, null, 8);
        Require(EncodeInitialization8(b[2]).Data.SequenceEqual(b), "8B 初始化帧损坏。");
        return b[2];
    }

    public LegacyFrame EncodeColor8(LegacyColor value)
    {
        var (mode, rgb) = value;
        if (Family == LegacyFamily.EarlyWheel8)
        {
            Require(mode <= 4, "色轮模式超出 F0–F4。");
            var (h, s, l) = Wheel(rgb);
            return Eight([0xa0, (byte)(0xf0 + mode), rgb.R, rgb.G, rgb.B, h, s, l]);
        }
        byte b6 = Family == LegacyFamily.Turing8 ? (byte)0 : (byte)0x64;
        return Eight([0xa0, 0, mode, rgb.R, rgb.G, rgb.B, b6, 4]);
    }

    public LegacyColor DecodeColor8(LegacyFrame frame)
    {
        var b = Check(frame, ColorDevice, null, 8);
        LegacyColor color = Family == LegacyFamily.EarlyWheel8
            ? new(unchecked((byte)(b[1] - 0xf0)), new(b[2], b[3], b[4]))
            : new(b[2], new(b[3], b[4], b[5]));
        Require(EncodeColor8(color).Data.SequenceEqual(b), "8B 路径、校验或色轮字段不符。");
        return color;
    }

    private LegacyFrame Eight(Span<byte> b)
    {
        if (Family == LegacyFamily.EarlyChecksum8) b[7] = unchecked((byte)Checksum(b[..7]));
        return new(this, ColorDevice, null, b);
    }

    private static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        int sum = 0xa0;
        foreach (byte b in bytes) sum += b;
        return (ushort)sum;
    }

    // schemas/elves_hsl_color.md. Keep the sample's constant blue sector and 240 for red.
    private static (byte H, byte S, byte L) Wheel(LegacyRgb rgb)
    {
        int max = Math.Max(rgb.R, Math.Max(rgb.G, rgb.B));
        int min = Math.Min(rgb.R, Math.Min(rgb.G, rgb.B));
        int sum = max + min, delta = max - min;
        byte l = (byte)((120 * sum + 127) / 255);
        if (delta == 0) return (160, 0, l);
        int denominator = l > 120 ? 510 - sum : sum;
        byte s = (byte)((240 * delta + denominator / 2) / denominator);
        int Phase(int channel) => (delta / 2 + 40 * (max - channel)) / delta;
        int hue = max == rgb.R ? Phase(rgb.B) - Phase(rgb.G)
            : max == rgb.G ? 80 + Phase(rgb.R) - Phase(rgb.B) : 160;
        return ((byte)(hue <= 0 ? hue + 240 : hue), s, l);
    }
}
