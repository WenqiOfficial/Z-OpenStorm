using System.Buffers.Binary;

namespace ZOpenStorm.Core.Protocols;

public readonly record struct LegacyGtxCommand(byte Opcode, byte First = 0, byte Second = 0, byte Level = 0);
public readonly record struct LegacyRgb(byte R, byte G, byte B);
public sealed record LegacyTlv(byte Command, byte Status, byte[] Payload);
public sealed record LegacySlot(byte RawType, byte Type, LegacyRgb Color);
public sealed record LegacyDescriptor(ushort A, ushort B, ushort C, byte? Layout, IReadOnlyList<LegacySlot> Slots);
public sealed record LegacyTlvProbe(int? Status, bool HeaderMatched, LegacyTlv? Descriptor);

public sealed partial class LegacyRoute
{
    // GTX10 433EF0 / 433950 / 433F80. Level is the unshifted field, not a percentage.
    public LegacyFrame EncodeGtx(LegacyGtxCommand command)
    {
        Require(Family == LegacyFamily.Gtx4, "当前路径不支持 GTX10 旧帧。");
        var (op, first, second, level) = command;
        byte last = op switch
        {
            0xf0 when level <= 7 => (byte)(level << 5),
            0xf1 or 0xf2 when level == 0 => 7,
            0xf7 when level == 0 => 0,
            0xf3 or 0xf8 when first == 0 && second == 0 && level == 0 => 0,
            _ => throw new InvalidDataException("GTX10 命令或字段不符。")
        };
        return new(this, 0x90, 0, [op, first, second, last]);
    }

    public LegacyGtxCommand DecodeGtx(LegacyFrame frame)
    {
        var b = Check(frame, 0x90, 0, 4);
        var command = new LegacyGtxCommand(b[0], b[1], b[2], b[0] == 0xf0 ? (byte)(b[3] >> 5) : (byte)0);
        Require(EncodeGtx(command).Data.SequenceEqual(b), "GTX10 尾字节无效。");
        return command;
    }

    // Protocol 59. The same 01 request has four consumers. 19B fast is a header test only.
    public int DescriptorLength => Family != LegacyFamily.Tlv ? 0 : Sample switch
    {
        FireStormSample.Gtx10 => 413,
        FireStormSample.Early3 => Context.Layout switch { 3 => 413, 4 => 151, _ => 0 },
        _ => Context.Path == LegacyPath.LocalDescriptor ? 413 : 411
    };

    private int ProbeLength => Family == LegacyFamily.Tlv
        ? Context.Path == LegacyPath.LanDescriptor ? 12
        : Sample == FireStormSample.Early3 && Context.Layout == 3 ? 14 : 0
        : 0;

    private static ReadOnlySpan<byte> Prefix => [0xff, 0xaa, 0, 0, 0x31, 0x2e, 0x30, 0];

    public LegacyFrame EncodeTlv(byte command, ReadOnlySpan<byte> payload)
    {
        CheckCommand(command, payload);
        var data = new byte[13 + payload.Length];
        Prefix.CopyTo(data);
        data[8] = command;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(9), (ushort)payload.Length);
        payload.CopyTo(data.AsSpan(11));
        data[^2] = 0xff;
        data[^1] = 0x55;
        return new(this, 0x90, 0, data);
    }

    private void CheckCommand(byte command, ReadOnlySpan<byte> p)
    {
        Require(Family == LegacyFamily.Tlv, "该分支不使用 TLV。");
        bool valid = command switch
        {
            1 => DescriptorLength != 0 && p is [0x10],
            0x0d => ProbeLength != 0 && p is [0x10],
            0x0c => Sample is FireStormSample.Gtx10 or FireStormSample.Early3 && p.Length == 1,
            _ when Sample != FireStormSample.Early3 => false,
            0x0b or 5 => p.Length == 2,
            6 => p.Length == 4,
            4 => p is [_, _, _, _, 1],
            3 => p is [_, _, 1],
            7 => p is [_, 0xff, 1],
            9 => p.Length == 3,
            8 => p.Length is 6 or 8,
            0x0a => p is [_, 0],
            _ => false
        };
        Require(valid, "样本、命令、长度或固定字段不符。");
    }

    private LegacyTlv Envelope(LegacyFrame frame, int length)
    {
        var b = Check(frame, 0x90, 0, length);
        Require(length is >= 13 and <= 0x217 + 13 && b[..3].SequenceEqual(Prefix[..3]) &&
            b[4..8].SequenceEqual(Prefix[4..]) && b[^2] == 0xff && b[^1] == 0x55 &&
            BinaryPrimitives.ReadUInt16BigEndian(b[9..]) == length - 13, "TLV 包头、版本、长度或尾标不符。");
        return new(b[8], b[3], b[11..^2].ToArray());
    }

    public LegacyTlv DecodeTlvCommand(LegacyFrame frame)
    {
        var result = Envelope(frame, frame.Data.Length);
        Require(result.Status == 0, "TLV 请求的 B3 必须为零。");
        CheckCommand(result.Command, result.Payload);
        return result;
    }

    public int DecodeProbeStatus(LegacyFrame response)
    {
        Require(ProbeLength != 0, "当前路径没有 0D 状态读取。");
        var data = Check(response, 0x90, 0, ProbeLength);
        Require(data[0] == 0xff && data[1] == 0xaa, "0D 状态帧头无效。");
        // These call sites only inspect FF AA and B11. A 12B status is never a full TLV.
        return (ProbeLength, data[11]) switch
        {
            (14, 8) => 0, (14, 12) => 1, (14, 0) => 2,
            (12, 12) => 0, (12, 0) => 1,
            _ => throw new InvalidDataException("未识别的 0D 状态，不能沿用前次状态。")
        };
    }

    public bool MatchesFastHeader(LegacyFrame response)
    {
        Require(Family == LegacyFamily.Tlv && Context.Path == LegacyPath.FastClassifier, "不是快速分类路径。");
        return Check(response, 0x90, 0, 411)[..3].SequenceEqual(Prefix[..3]);
    }

    public LegacyTlv DecodeDescriptor(LegacyFrame response)
    {
        Require(DescriptorLength != 0 && Context.Path != LegacyPath.FastClassifier, "当前路径不解析描述符。");
        var envelope = Envelope(response, DescriptorLength);
        Require(envelope.Command == 1, "非 01 描述符。");
        return envelope;
    }

    // One captured descriptor exchange. The LAN and layout 3 paths include their own
    // 0D pair, while the fast classifier consumes only the 01 header.
    public LegacyTlvProbe DecodeTlvProbe(ReadOnlySpan<LegacyFrame> trace)
    {
        Require(DescriptorLength != 0 && trace.Length == (ProbeLength == 0 ? 2 : 4),
            "描述符采集序列缺项或多项。");
        int? status = null;
        if (ProbeLength != 0)
        {
            Require(DecodeTlvCommand(trace[0]).Command == 0x0d, "缺少前置 0D 请求。");
            status = DecodeProbeStatus(trace[1]);
        }
        Require(DecodeTlvCommand(trace[^2]).Command == 1, "缺少 01 请求。");
        return Context.Path == LegacyPath.FastClassifier
            ? new(null, MatchesFastHeader(trace[^1]), null)
            : new(status, true, DecodeDescriptor(trace[^1]));
    }

    // schemas/tlv_capability_descriptor.md & tlv_19d_led_init.md. No padding to 400B
    // on LAN, and no initialization writes on an all-zero gate.
    public LegacyDescriptor DecodeRtxSlots(LegacyFrame response, byte selector)
    {
        Require(Context.Path is LegacyPath.LocalDescriptor or LegacyPath.LanDescriptor && selector <= 1,
            "样本、消费者或描述符选择器错误。");
        var p = DecodeDescriptor(response).Payload;
        bool local = Context.Path == LegacyPath.LocalDescriptor;
        ushort Word(int offset) => BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(offset));
        var gate = (Word(0x44), Word(0x4f), Word(0x5a));
        Require(gate is (0x78, 0x387, 0x400) or (0x3ff, 0, 0x400) or (1, 0, 0) ||
            local && gate is (0xff, 0x300, 0x400), "当前描述符的三元组未通过校验。");

        int first = selector == 0 ? 0x0f : 0;
        int[] colors = [first, local ? 0 : first, 0x32, first + 0xc0, 0xc0, 0xf2];
        int[] types = [0x3c, 0x47, 0x52, 0xfc, 0x107, 0x112];
        var slots = new LegacySlot[6];
        for (int i = 0; i < slots.Length; i++)
        {
            int t = types[i], rgb = colors[i];
            byte type = p[t] switch
            {
                1 => p[t + 1] == 3 ? (byte)3 : (byte)1,
                2 or 3 => 3, 4 => 2, 6 => 4, _ => 0
            };
            slots[i] = new(p[t], type, new(p[rgb], p[rgb + 1], p[rgb + 2]));
        }
        return new(gate.Item1, gate.Item2, gate.Item3, local ? p[0x180] : null, slots);
    }
}
