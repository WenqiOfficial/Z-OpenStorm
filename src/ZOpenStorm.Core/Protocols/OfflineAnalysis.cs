using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZOpenStorm.Core.Protocols;

// Capture data is descriptive. There is deliberately no transport, device handle or write API.
public sealed record CapturedTransfer(bool IsRead, byte Device, byte? Register, string Data)
{
    internal byte[] Bytes()
    {
        if (Data is not { Length: > 0 and <= 1024 } || Data.Length % 2 != 0)
            throw new InvalidDataException("记录必须包含完整的十六进制字节。");
        return Convert.FromHexString(Data);
    }
}

public sealed record LegacyFields(LegacyPath Path = LegacyPath.Default, int? Layout = null,
    int? Mode188 = null, int? Subtype190 = null, int? C0 = null, int? C4 = null);

public sealed record ProtocolCapture(string FileVersion, CapturedTransfer? VersionRead = null,
    CapturedTransfer? Tail = null, LegacyFields? Legacy = null, ModernFlags? Modern = null,
    CapturedTransfer[]? Trace = null, int? ActiveMask = null, ModernChannel? Auxiliary = null);

public sealed record CaptureAnalysis(FireStormSample Sample, object Route, object? Decoded)
{
    public bool CanWrite => false;
}

public static class OfflineAnalysis
{
    public static IReadOnlyList<string> Versions => ReferenceBinaries.Versions;

    public static FireStormSample Sample(string version)
    {
        var sample = ReferenceBinaries.Find(version);
        return sample != FireStormSample.Unknown ? sample : throw new InvalidDataException("未知 FireStorm 文件版本。");
    }

    // Do not interpret missing transfer direction, register or flags as observed zeroes.
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters =
        {
            new JsonStringEnumConverter<LegacyPath>(allowIntegerValues: false),
            new JsonStringEnumConverter<ModernChannel>(allowIntegerValues: false)
        }
    };

    public static CaptureAnalysis Inspect(string json)
    {
        if (json.Length > 131072) throw new InvalidDataException("单组记录过长。");
        var capture = JsonSerializer.Deserialize<ProtocolCapture>(json, Options)
            ?? throw new InvalidDataException("缺少记录。");
        var sample = Sample(capture.FileVersion);
        var trace = capture.Trace ?? [];
        if (trace.Length > 128 || trace.Any(x => x == null) || capture.VersionRead is { IsRead: false })
            throw new InvalidDataException("采集事务或版本读取方向无效。");
        if (sample is FireStormSample.Rtx40 or FireStormSample.Rtx50)
            return Modern(sample, capture, trace);
        if (capture.Modern != null || capture.ActiveMask != null || capture.Auxiliary != null)
            throw new InvalidDataException("旧版样本不接受 40/50 标志。");
        var fields = capture.Legacy ?? new();
        LegacyController? controller = null;
        if (capture.VersionRead is { } version)
        {
            if (capture.Tail is { } tail && (!tail.IsRead || tail.Device != version.Device))
                throw new InvalidDataException("版本尾段来源不符。");
            controller = LegacyProtocols.ParseVersion(sample, version.Device, version.Register, version.Bytes(),
                capture.Tail?.Register, capture.Tail?.Bytes() ?? []);
        }
        else if (capture.Tail != null) throw new InvalidDataException("版本尾段缺少头部。");

        var route = LegacyProtocols.Dispatch(new(sample, fields.Path, controller, fields.Layout, fields.Mode188,
            fields.Subtype190, fields.C0, fields.C4));
        return new(sample, route, trace.Length == 0 ? null : DecodeLegacy(route, trace));
    }

    private static CaptureAnalysis Modern(FireStormSample sample, ProtocolCapture capture, CapturedTransfer[] trace)
    {
        if (capture.Legacy != null || capture.Tail != null || capture.VersionRead is not { } read)
            throw new InvalidDataException("40/50 样本需要独立的控制器版本应答。");
        var identity = ModernProtocol.Identify(sample, read.Device, read.Register, read.Bytes());
        var branch = ModernProtocol.Dispatch(identity, capture.Modern ?? default);
        object? decoded = null;
        if (trace.Length > 0)
        {
            var data = trace.Select(t => new ModernTransfer(branch, t.IsRead, t.Device, t.Register, t.Bytes())).ToArray();
            if (capture.Auxiliary is { } channel)
            {
                if (capture.ActiveMask.HasValue) throw new InvalidDataException("辅助通道不接受写入掩码。");
                decoded = new { Channel = channel, Value = ModernProtocol.DecodeAuxiliary(branch, channel, data) };
            }
            else if (trace.Any(t => t.IsRead))
            {
                if (capture.ActiveMask.HasValue) throw new InvalidDataException("读取记录不接受写入掩码。");
                decoded = ModernProtocol.DecodeRead(branch, data);
            }
            else decoded = ModernProtocol.DecodeWrites(branch, data, capture.ActiveMask);
        }
        else if (capture.ActiveMask != null || capture.Auxiliary != null)
            throw new InvalidDataException("掩码或辅助通道缺少对应记录。");
        return new(sample, new { Identity = identity, Branch = branch }, decoded);
    }

    private static object DecodeLegacy(LegacyRoute route, CapturedTransfer[] trace)
    {
        var frames = trace.Select(t => new LegacyFrame(route, t.Device, t.Register, t.Bytes())).ToArray();
        var first = frames[0];
        if (route.Family == LegacyFamily.Tlv && trace.Length is 2 or 4 &&
            trace.Select((step, i) => step.IsRead == (i % 2 == 1)).All(ok => ok))
            return route.DecodeTlvProbe(frames);
        if (trace is [{ IsRead: false }, { IsRead: true }])
            return first.Data.Length == 1 ? route.DecodeStatus(first, frames[1]) : route.DecodeSelected(first, frames[1]);
        if (trace.Length % 3 == 0 && trace.Select((step, i) => step.IsRead == (i % 3 == 2)).All(ok => ok))
            return new { Attempts = trace.Length / 3, Acknowledged = route.VerifyAttempts(frames) };
        if (trace is [{ IsRead: true }])
            return route.Family switch
            {
                LegacyFamily.EarlyConfiguration => route.DecodeEarlyConfiguration(first),
                LegacyFamily.Turing8 => route.DecodeTuringRead(first),
                LegacyFamily.Tlv => route.DecodeDescriptor(first),
                _ => throw new InvalidDataException("缺少选择记录或不支持单独回读。")
            };
        if (trace.Any(t => t.IsRead)) throw new InvalidDataException("读取顺序与路径不符。");
        if (route.Family == LegacyFamily.Spectra2) return route.DecodeSpectra2(frames);
        if (trace.Length != 1) throw new InvalidDataException("请每次提供一个完整事务。");
        if (first.Device == 0x92 && first.Register is 0xa2 or 0xa3 && first.Data.Length == 1)
        {
            var auxiliary = route.EncodeAuxiliary(first.Register.Value, first.Data[0]);
            return new { auxiliary.Register, Value = first.Data[0] };
        }
        return route.Family switch
        {
            LegacyFamily.Gtx4 => route.DecodeGtx(first),
            LegacyFamily.Tlv => route.DecodeTlvCommand(first),
            LegacyFamily.EarlyRaw8 or LegacyFamily.EarlyChecksum8 or LegacyFamily.EarlyWheel8
                or LegacyFamily.Turing8 => route.DecodeColor8(first),
            _ => new { Region = route.DecodeRegion(first, out var sequence), Sequence = sequence }
        };
    }
}
