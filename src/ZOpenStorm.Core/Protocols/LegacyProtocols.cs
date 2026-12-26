using System.Text;

namespace ZOpenStorm.Core.Protocols;

public enum LegacyPath { Default, LocalDescriptor, FastClassifier, LanDescriptor, TuringApi, EarlyExtended }

public enum LegacyFamily
{
    Gtx4, Tlv, EarlyConfiguration, EarlyRaw8, EarlyChecksum8, EarlyWheel8,
    EarlyUi30, EarlyExtended30, Spectra2, Turing8, Plain30, Sequenced30
}

// All inputs belong to one capture. Layout is +93AC on GTX10 or +7568 on EARLY3.
// Mode188 and Subtype190 are independent fields, including on GPU/UI changes.
public sealed record LegacyContext(FireStormSample Sample, LegacyPath Path = LegacyPath.Default,
    LegacyController? Controller = null, int? Layout = null, int? Mode188 = null, int? Subtype190 = null,
    int? C0 = null, int? C4 = null);

public sealed class LegacyController
{
    internal LegacyController(FireStormSample sample, byte device, string version,
        int? main, int? subtype, int? variant)
    {
        Sample = sample;
        Device = device;
        Version = version;
        MainType = main;
        Subtype = subtype;
        Variant = variant;
    }

    public FireStormSample Sample { get; }
    public byte Device { get; }
    public byte? FirstRegister => Device == 0x92 ? (byte)0xa0 : null;
    public byte? TailRegister => Device == 0x90 ? (byte)0xa0 : null;
    public string Version { get; }
    public string Model => Version[..5];
    public int? MainType { get; } // EARLY3 layout or RTX +B12C (not +188)
    public int? Subtype { get; }  // +756C or +B13C
    public int? Variant { get; }  // +7580 or +B148
    public int? Layout => Sample == FireStormSample.Early3 ? MainType : null;
    public int? Field7574 => Layout == 6 && Model == "N507C" ? 2 : null;
    public int? Field7584 => Layout == 6 && Model == "N666C" ? 1 : null;

    // E45 §4 attributes three calls to N612E. The two 41F980/41F990 bodies instead
    // show ShowWindow(...,5) and a B8 helper for types 5/7/8. No zone count follows.
    public bool InitializesB8 => MainType == 4 && Subtype is 5 or 7 or 8;
    public bool InitializationEvidenceConflicts => Sample == FireStormSample.Rtx30 && Model == "N612E";
}

public static class LegacyProtocols
{
    public static FireStormSample SampleForVersion(string? fileVersion)
    {
        var sample = ReferenceBinaries.Find(fileVersion);
        return sample is FireStormSample.Gtx10 or FireStormSample.Early3 or FireStormSample.Rtx20 or
            FireStormSample.Rtx30 ? sample : FireStormSample.Unknown;
    }

    // EARLY3 41DD04, RTX20 41FE90 and RTX30 41FEA0 push regAddrSize=0
    // for the 4B head despite passing an A0 argument. Only the 28B tail uses A0.
    public static LegacyController ParseVersion(FireStormSample sample, byte device, byte? firstRegister,
        ReadOnlySpan<byte> first, byte? tailRegister = null, ReadOnlySpan<byte> tail = default)
    {
        var controller = ParseVersion(sample, device, first, tail);
        if (controller.FirstRegister != firstRegister || controller.TailRegister != tailRegister)
            throw new InvalidDataException("控制器版本读取的寄存器来源不符。");
        return controller;
    }

    // Byte-only captures. Never fill in a name from PCI or a firmware filename.
    public static LegacyController ParseVersion(FireStormSample sample, byte device,
        ReadOnlySpan<byte> first, ReadOnlySpan<byte> tail = default)
    {
        if (sample is not (FireStormSample.Early3 or FireStormSample.Rtx20 or FireStormSample.Rtx30) ||
            !((device == 0x92 && first.Length == 32 && tail.IsEmpty) ||
              (device == 0x90 && first.Length == 4 && tail.Length == 28)))
            throw new InvalidDataException("版本来源或分段长度不符。");

        Span<byte> raw = stackalloc byte[32];
        first.CopyTo(raw);
        tail.CopyTo(raw[first.Length..]);
        int end = raw.IndexOf((byte)0);
        if (end is not (5 or 10) || (end == 10 && (raw[5] != '-' ||
            raw[6..10].ContainsAnyExceptInRange((byte)'0', (byte)'9'))))
            throw new InvalidDataException("控制器版本格式不符。");
        string version = Encoding.ASCII.GetString(raw[..end]);
        string id = version[..5];

        // Evidence 45 and the two version probe bodies. A split fallback can recognize
        // the string without executing the first probe's subtype assignments.
        (int main, int subtype, int? variant) fields = sample == FireStormSample.Early3
            ? id switch
            {
                "N507C" => (6, 0, null), "N515C" => (6, 1, null), "N615C" => (6, 3, null),
                "N618C" or "N666C" => (6, 4, null), "N617E" => (7, 5, null),
                "N612A" => (7, 6, 0), "N653A" => (7, 6, 2), "N666E" => (7, 7, null),
                _ => throw new InvalidDataException("EARLY3 控制器未识别。")
            }
            : id switch
            {
                "N507E" => (4, 0, null), "N513E" => (4, 1, null),
                "N612E" => (4, 2, 0), "N653E" => (4, 2, 1),
                "N612A" => (4, 3, 0), "N653A" => (4, 3, 2),
                "N617E" => (4, 4, null), "N618E" => (4, 5, null), "N618W" => (4, 6, null),
                "N618A" => (4, 7, null), "N666E" => (4, 8, null),
                _ => throw new InvalidDataException("RTX20/30 控制器未识别。")
            };
        return device == 0x92
            ? new(sample, device, version, fields.main, fields.subtype, fields.variant)
            : new(sample, device, version, null, null, null);
    }

    // GTX10 420B50 checks IAP first. A header hit (2) is not a validated descriptor.
    public static int ClassifyGtx10(ReadOnlySpan<byte> iap, ReadOnlySpan<byte> descriptor = default)
    {
        if (iap.Length != 10) throw new InvalidDataException("GTX10 初始响应必须为 10 字节。");
        if (iap[0] is 1 or 2)
        {
            if (!descriptor.IsEmpty) throw new InvalidDataException("GTX10 初始命中后不应有描述符。");
            return 1;
        }
        if (descriptor.Length != 413) throw new InvalidDataException("GTX10 缺少完整描述符读取。");
        return descriptor is [0xff, 0xaa, 0, ..] ? 2 : 0;
    }

    public static LegacyRoute Dispatch(LegacyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var c = context.Controller;
        if (c != null && (c.Sample != context.Sample || c.Subtype == null ||
            (context.Layout != null && c.Layout != context.Layout) ||
            (context.Subtype190 != null && c.Subtype != context.Subtype190)))
            throw new InvalidDataException("版本来源、样本、布局或子型不一致。");

        return context.Sample switch
        {
            FireStormSample.Gtx10 when c == null && context is { Path: LegacyPath.Default,
                Mode188: null, Subtype190: null, C0: null, C4: null, Layout: 1 or 2 } =>
                new(context, context.Layout == 1 ? LegacyFamily.Gtx4 : LegacyFamily.Tlv),
            FireStormSample.Early3 => Early(context),
            FireStormSample.Rtx20 or FireStormSample.Rtx30 when context is { Layout: null, C0: null, C4: null } =>
                Rtx(context),
            _ => throw new InvalidDataException("不支持的样本或旧代分派条件。")
        };
    }

    private static LegacyRoute Early(LegacyContext context)
    {
        int? layout = context.Controller?.Layout ?? context.Layout;
        if (context.Path == LegacyPath.EarlyExtended && layout is 5 or 6 or 7 &&
            context is { Mode188: 0 or 1, C0: null, C4: null, Subtype190: 5 or 6 or 7 })
            return new(context, LegacyFamily.EarlyExtended30, Count7(context.Subtype190), 0);

        if (context is not { Path: LegacyPath.Default, Mode188: null, Subtype190: null })
            throw new InvalidDataException("EARLY3 调用路径或字段错误。");
        if (layout == 5)
        {
            var family = (context.C0, context.C4) switch
            {
                (null, null) => LegacyFamily.EarlyConfiguration,
                (0, null or >= 0 and <= 255) => LegacyFamily.EarlyWheel8,
                (1, 2) => LegacyFamily.EarlyChecksum8,
                (1, >= 0 and <= 255) => LegacyFamily.EarlyRaw8,
                _ => throw new InvalidDataException("布局 5 缺少有效配置或传输标志。")
            };
            return new(context, family);
        }
        if (context.C0 != null || context.C4 != null)
            throw new InvalidDataException("早期 8B 标志不能用于该布局。");
        if (layout is 2 or 3 or 4) return new(context, LegacyFamily.Tlv);
        int? type = context.Controller?.Subtype;
        if (layout == 7) return new(context, LegacyFamily.EarlyExtended30, Count7(type), Count7(type));
        int count = (layout, type) switch
        {
            (6, 0 or 4) => 6, (6, 1) => 3, (6, 3) => 2,
            _ => throw new InvalidDataException("缺少已确认的 EARLY3 布局与子型。")
        };
        return new(context, LegacyFamily.EarlyUi30, count, count);
    }

    private static int Count7(int? type) => type switch
    {
        5 => 4, 6 => 3, 7 => 7,
        _ => throw new InvalidDataException("未识别的扩展记录子型。")
    };

    private static LegacyRoute Rtx(LegacyContext context)
    {
        int? type = context.Controller?.Subtype ?? context.Subtype190;
        if (context.Path != LegacyPath.Default)
        {
            if (context.Mode188 != null || type != null)
                throw new InvalidDataException("辅助调用与主分派标志冲突。");
            return context.Path switch
            {
                LegacyPath.TuringApi => new(context, LegacyFamily.Turing8),
                LegacyPath.LocalDescriptor or LegacyPath.FastClassifier or LegacyPath.LanDescriptor =>
                    new(context, LegacyFamily.Tlv),
                _ => throw new InvalidDataException("RTX20/30 未知调用路径。")
            };
        }
        if (context.Mode188 == 2 && type is null or >= 0 and <= 8)
            return new(context, LegacyFamily.Spectra2);
        if (context.Mode188 is not (0 or 1)) throw new InvalidDataException("缺少有效的 +188。");
        int count = type switch
        {
            0 => 6, 1 or 2 or 3 => 3, 4 => 4, 5 or 7 or 8 => 7, 6 => 5,
            _ => throw new InvalidDataException("缺少有效的 +190。")
        };
        return new(context, type == 2 ? LegacyFamily.Sequenced30 : LegacyFamily.Plain30,
            count, type == 0 ? 5 : count);
    }
}

// This is a capture value. Null register means payload-only. No transport or native handles.
// A fresh dispatch owns a new capture scope even if the two samples have identical bytes.
public sealed class LegacyFrame(LegacyRoute route, byte device, byte? register, ReadOnlySpan<byte> data)
{
    private readonly byte[] bytes = data.ToArray();
    public LegacyRoute Route { get; } = route;
    public byte Device { get; } = device;
    public byte? Register { get; } = register;
    public ReadOnlySpan<byte> Data => bytes;
}

public sealed partial class LegacyRoute
{
    internal LegacyRoute(LegacyContext context, LegacyFamily family, int regionCount = 0, int readCount = 0)
    {
        Context = context;
        Family = family;
        RegionCount = regionCount;
        ReadCount = readCount;
    }

    public LegacyContext Context { get; }
    public FireStormSample Sample => Context.Sample;
    public LegacyFamily Family { get; }
    public bool CanWrite => false;
    public int RegionCount { get; }
    public int ReadCount { get; }
    public int RecordSize => ReadCount == 0 ? 0 : Family == LegacyFamily.EarlyUi30 ? 8 : 13;
    public string ProtocolId => Family switch
    {
        LegacyFamily.Gtx4 => "legacy_0x90",
        LegacyFamily.Tlv => "tlv_0x90",
        LegacyFamily.EarlyConfiguration => "elves_controller_probe",
        LegacyFamily.EarlyRaw8 => "elves_0x92a0_raw_8b",
        LegacyFamily.EarlyChecksum8 => "elves_0x92a0_checksum_8b",
        LegacyFamily.EarlyWheel8 => "elves_0x94a0_8b",
        LegacyFamily.EarlyUi30 => "elves_early30b_0x92a0",
        LegacyFamily.EarlyExtended30 => "elves_layout567_30b",
        LegacyFamily.Spectra2 => "spectra2_0x94",
        LegacyFamily.Turing8 => "turing_0x92a0_8b",
        // The route alone cannot distinguish the two builders. RegionProtocolId resolves B4.
        LegacyFamily.Plain30 or LegacyFamily.Sequenced30 => "spectra3_0x92a0_30b|spectra4_0x92a0_30b",
        _ => throw new InvalidDataException("未知协议。")
    };

    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    private ReadOnlySpan<byte> Check(LegacyFrame frame, byte device, byte? register, int length)
    {
        Require(frame != null && frame.Route == this && frame.Device == device &&
            frame.Register == register && frame.Data.Length == length, "会话、设备、寄存器或帧长度不符。");
        return frame!.Data;
    }
}
