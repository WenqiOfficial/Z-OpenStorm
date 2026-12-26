namespace ZOpenStorm.Core.Protocols;

// Protocol 62. This is a separate EARLY3 object; discovery of layout 2 still leads
// to the I2C TLV engine. Only report framing and the observed command shapes are known.
public static class LegacyHid
{
    public static bool MatchesDiscovery(FireStormSample sample, ushort vendor, ushort product) =>
        sample == FireStormSample.Early3 && vendor == 0x2047 && product == 0x0310;

    // The capture supplies the output report width. Padding isn't part of the chunk.
    public static byte[][] EncodeOutputReports(FireStormSample sample, int c4, int width, ReadOnlySpan<byte> payload)
    {
        if (sample != FireStormSample.Early3 || c4 == 0 || payload.Length is 0 or > 125 ||
            width < Math.Min(61, payload.Length) + 3 || width > ushort.MaxValue)
            throw new InvalidDataException("HID 传输标志、报告宽度或载荷长度无效。");
        var reports = new byte[(payload.Length + 60) / 61][];
        for (int i = 0; i < reports.Length; i++)
        {
            int size = Math.Min(61, payload.Length);
            var report = new byte[width];
            report[0] = 0x3f;
            report[1] = (byte)size;
            report[2] = payload.Length > size ? (byte)1 : (byte)0;
            payload[..size].CopyTo(report.AsSpan(3));
            reports[i] = report;
            payload = payload[size..];
        }
        return reports;
    }

    public static byte[] DecodeOutputReports(FireStormSample sample, int c4, IReadOnlyList<byte[]> reports)
    {
        if (sample != FireStormSample.Early3 || c4 == 0 || reports.Count is 0 or > 3)
            throw new InvalidDataException("HID 样本、通道或报告数量错误。");
        Span<byte> result = stackalloc byte[125];
        int total = 0;
        for (int i = 0; i < reports.Count; i++)
        {
            var b = reports[i];
            bool more = i < reports.Count - 1;
            if (b is not { Length: >= 4 and <= ushort.MaxValue } || b.Length != reports[0].Length ||
                b[0] != 0x3f || b[1] is 0 or > 61 || b[1] > b.Length - 3 ||
                b[2] != (more ? 1 : 0) || (more && b[1] != 61) || b[1] + total > result.Length)
                throw new InvalidDataException("HID 输出分块长度或续帧标志不符。");
            b.AsSpan(3, b[1]).CopyTo(result[total..]);
            total += b[1];
        }
        return result[..total].ToArray();
    }

    public static byte DecodeCommand(FireStormSample sample, int c4, byte[] report)
    {
        var data = DecodeOutputReports(sample, c4, [report]);
        if (data.Length != 7 || data[0] is not (0xf3 or 0xf4 or 0xf5) ||
            (data[0] == 0xf5 && data.AsSpan(1).ContainsAnyExcept((byte)0)))
            throw new InvalidDataException("HID 命令形态未识别。");
        return data[0];
    }
}
