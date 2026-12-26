using System.Globalization;
using System.Text.Json.Serialization;
using ZOpenStorm.Core.Protocols;

namespace ZOpenStorm.Core.Tuning;

[JsonConverter(typeof(JsonStringEnumConverter<ScannerFormat>))]
public enum ScannerFormat { Scanner, Scanner30 }

[JsonConverter(typeof(JsonStringEnumConverter<ScannerPointUnits>))]
public enum ScannerPointUnits { Unknown, MicrovoltsKilohertz }

public sealed class ScannerLayout
{
    public ScannerFormat Format { get; }
    public string Source { get; }
    public string SuccessStatus => Format == ScannerFormat.Scanner ? "Success" : "Scanner complete Success!";
    public int PointCount => Format == ScannerFormat.Scanner ? 128 : 132;
    public bool HasTail => Format == ScannerFormat.Scanner30;
    // Only Scanner_AFA45CBB:79-85 names both units. The two Scanner30 writers use %d:%d
    // without labels. Sharing a reader does not establish the meaning of the first field.
    public ScannerPointUnits PointUnits => Format == ScannerFormat.Scanner
        ? ScannerPointUnits.MicrovoltsKilohertz : ScannerPointUnits.Unknown;
    public bool CanRun => false;

    // COMPONENTS.csv lines 7, 9, 13. Use the consumer's exact 0x80/0x84 branches
    // (RTX20:56473-56489, RTX50:26575-26591), even though Scanner emits a variable count.
    internal ScannerLayout(FireStormSample sample, ScannerFormat format)
    {
        Format = format;
        Source = format == ScannerFormat.Scanner ? "Scanner_AFA45CBB" :
            sample == FireStormSample.Early3 ? "Scanner30_84DCEA8F" : "Scanner30_FDD0FF9C";
    }
}

public readonly record struct ScannerPoint(int RawFirst, int RawSecond);
public readonly record struct ScannerTail(int RawFirst, int RawSecond);
public readonly record struct VoltageFrequencyPoint(int Microvolts, int Kilohertz);

public sealed class ScannerResult
{
    [JsonConverter(typeof(JsonStringEnumConverter<FireStormSample>))]
    public FireStormSample Sample { get; }
    public ScannerFormat Format { get; }
    public string Source { get; }
    public string Status { get; }
    public ScannerPointUnits PointUnits { get; }
    public string? DeviceKey { get; }
    public IReadOnlyList<ScannerPoint> Points { get; }
    public ScannerTail? Tail { get; }
    public bool CanWrite => false;

    internal ScannerResult(FireStormSample sample, ScannerLayout layout, string? deviceKey,
        ScannerPoint[] points, ScannerTail? tail)
    {
        Sample = sample;
        Format = layout.Format;
        Source = layout.Source;
        Status = layout.SuccessStatus;
        PointUnits = layout.PointUnits;
        DeviceKey = deviceKey;
        Points = Array.AsReadOnly(points);
        Tail = tail;
    }

    // Data.txt has no device identifier. Only an explicit binding from the caller can match.
    public bool Matches(FireStormSample sample, DeviceIdentity device) =>
        Sample == sample && DeviceKey != null && device is { Bus: not null, Slot: not null } && device.Key == DeviceKey;

    public IReadOnlyList<VoltageFrequencyPoint> ImportCurve(FireStormSample sample, DeviceIdentity device)
    {
        if (!Matches(sample, device)) throw new InvalidDataException("扫描结果未绑定此样本和设备。");
        if (PointUnits != ScannerPointUnits.MicrovoltsKilohertz)
            throw new InvalidDataException("扫描点单位未确认，只能查看原始点对。");
        return Array.AsReadOnly(Points.Select(p => new VoltageFrequencyPoint(p.RawFirst, p.RawSecond)).ToArray());
    }
}

public static class ScannerParser
{
    // Longest valid input fits 134 rows of two signed Int32s plus separators and CR CR LF.
    public const int MaxTextLength = 4096;

    public static ScannerResult Parse(FireStormSample sample, string text, DeviceIdentity? device = null)
    {
        if (!SpecialTuningCatalog.HasScanners(sample))
            throw new InvalidDataException("此样本未确认有扫描组件。");
        if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength)
            throw new InvalidDataException("扫描文件为空或超过大小限制。");

        // Both launchers use sprintf with CR LF and fwrite to a CRT text stream.
        // Preserve empty lines. A missing final line ending can hide a truncated numeric tail.
        var rows = text.Split(["\r\r\n", "\r\n", "\n"], StringSplitOptions.None);
        var layout = ReadStatus(sample, rows[0]);
        int expected = 1 + layout.PointCount + (layout.HasTail ? 1 : 0);
        if (rows.Length <= expected || rows[^1].Length != 0)
            throw new InvalidDataException($"扫描文件截断，需要 {expected} 个完整行。");
        if (rows.Length != expected + 1)
            throw new InvalidDataException($"扫描文件有多余行，{layout.Format} 只接受 {expected} 行。");

        var points = new ScannerPoint[layout.PointCount];
        for (int i = 0; i < points.Length; i++)
        {
            var (first, second) = ReadPair(rows[i + 1], i + 2);
            // Offline plausibility checks for explicitly labelled V/F data only.
            // For unlabelled Scanner30 pairs the only known bounds are the writer's signed %d.
            if (layout.PointUnits == ScannerPointUnits.MicrovoltsKilohertz)
            {
                if (first is < VoltageCapability.MinMillivolts * 1000 or > VoltageCapability.MaxMillivolts * 1000
                    || second is < 10_000 or > 10_000_000)
                    throw new InvalidDataException($"第 {i + 2} 行超出 µV/kHz 离线校验范围。");
                if (i > 0 && first <= points[i - 1].RawFirst)
                    throw new InvalidDataException($"第 {i + 2} 行的电压重复或倒序。");
            }
            points[i] = new(first, second);
        }

        // Index 0x84 is stored separately (RTX20:56275-56298, RTX50:26479-26502).
        // Both fields are signed %d. Neither their units nor their semantics are established.
        ScannerTail? tail = null;
        if (layout.HasTail)
        {
            var (first, second) = ReadPair(rows[expected - 1], expected);
            tail = new(first, second);
        }
        return new(sample, layout, device?.Key, points, tail);
    }

    private static ScannerLayout ReadStatus(FireStormSample sample, string status)
    {
        const string errorPrefix = "Nvidia Scanner Error ";
        if (sample != FireStormSample.Early3 && status.StartsWith(errorPrefix, StringComparison.Ordinal)
            && TryInteger(status.AsSpan(errorPrefix.Length), out int error))
            throw new InvalidDataException($"Scanner30_FDD0FF9C 返回错误码 {error}。");
        return status switch
        {
            "Success" => new(sample, ScannerFormat.Scanner),
            "Scanner complete Success!" => new(sample, ScannerFormat.Scanner30),
            "Cancelled" or "Point Not Operable" or "Other Failure" or "Scanner complete False!" =>
                throw new InvalidDataException($"扫描未成功（{status}）。"),
            _ => throw new InvalidDataException("扫描状态无效。")
        };
    }

    private static (int First, int Second) ReadPair(string row, int line)
    {
        var fields = row.AsSpan();
        int colon = fields.IndexOf(':');
        if (colon <= 0 || !TryInteger(fields[..colon], out int first) || !TryInteger(fields[(colon + 1)..], out int second))
            throw new InvalidDataException($"第 {line} 行应为冒号分隔的两个十进制整数。");
        return (first, second);
    }

    private static bool TryInteger(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
        && text.SequenceEqual(value.ToString(CultureInfo.InvariantCulture));
}
