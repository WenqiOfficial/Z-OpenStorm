using System.Buffers.Binary;

namespace ZOpenStorm.Core.Protocols;

// Pass and zone are indices in a sample's loops. Adapter index is never part of the selector.
public readonly record struct LegacyIndex(byte Pass, byte Zone);
public sealed record LegacySelectedRecord(LegacyIndex Index, byte Field0, byte Field14, byte[] Record)
{
    public bool UsesAudio => Record[0] is 5 or 11;
}

// Toggle is the object field before inversion. Unknown19 has no assigned hardware meaning.
public sealed record LegacyRegion(bool Enabled, LegacyIndex Index, LegacyColor Color,
    byte Speed, byte Brightness, byte Direction, byte Preset, byte Circuit,
    bool Toggle = false, LegacyRgb Secondary = default, byte Unknown19 = 0);

public sealed partial class LegacyRoute
{
    private int? Type => Context.Controller?.Subtype ?? Context.Subtype190;
    private bool IsN515C1007 => Context.Controller is { Device: 0x92, Version: "N515C-1007" };
    private bool HasSequence => Family == LegacyFamily.Sequenced30;
    private bool InvertToggle => Family == LegacyFamily.EarlyExtended30 ||
        Family == LegacyFamily.Plain30 && Type is 3 or 4 or 5 or 7 or 8;

    public LegacyFrame EncodeSelector(LegacyIndex index)
    {
        Require(index.Pass <= 1 && index.Zone < ReadCount, "所选记录超出读取循环。");
        return new(this, 0x92, null, [0xa0, 0xf0, 0, 0, 0, index.Pass, index.Zone, 0]);
    }

    public LegacySelectedRecord DecodeSelected(LegacyFrame selector, LegacyFrame response)
    {
        var s = Check(selector, 0x92, null, 8);
        LegacyIndex index = new(s[5], s[6]);
        Require(EncodeSelector(index).Data.SequenceEqual(s), "不是有效的 A0 F0 选择帧。");
        var b = Check(response, 0x92, 0xa0, 32);
        Require(b.ContainsAnyExcept((byte)0xff) && b.ContainsAnyExcept((byte)0), "空白配置响应。");
        if (IsN515C1007)
            Require(b[0] <= 1 && b[4] == index.Pass && b[5] == index.Zone, "N515C 记录与选择不符。");

        // 4381C0 takes 8 bytes. 43FD00 / 43DB50 append 5 more, skipping B14.
        // RTX20/30 don't check B5, so do not claim this is a verified zone echo.
        byte[] record = new byte[RecordSize];
        b[6..14].CopyTo(record);
        if (record.Length == 13) b[15..20].CopyTo(record.AsSpan(8));
        return new(index, b[0], b[14], record);
    }

    public LegacyFrame EncodeStatusSelector(byte command)
    {
        Require(ReadCount > 0 && (command == 0xb0 ||
            command == 0xb8 && Context.Controller?.InitializesB8 == true), "当前路径没有该状态读取。");
        return new(this, 0x92, null, [command]);
    }

    public byte DecodeStatus(LegacyFrame selector, LegacyFrame response)
    {
        byte command = Check(selector, 0x92, null, 1)[0];
        _ = EncodeStatusSelector(command);
        byte raw = Check(response, 0x92, null, 1)[0];
        Require(raw <= 1, "未知状态值。");
        return command == 0xb0 ? (byte)(1 - raw) : raw;
    }

    public LegacyFrame EncodeAuxiliary(byte register, byte value)
    {
        Require((Family is LegacyFamily.Plain30 or LegacyFamily.Sequenced30 || IsN515C1007) &&
            (register == 0xa2 && value <= 1 || register == 0xa3 && (!IsN515C1007 || value <= 100)),
            "不支持的辅助寄存器或数值。");
        return new(this, 0x92, register, [value]);
    }

    public LegacyFrame EncodeEarlyPower(bool enabled, bool separateRegister = false)
    {
        Require(Family is LegacyFamily.EarlyUi30 or LegacyFamily.EarlyExtended30, "不是 EARLY3 基础路径。");
        byte[] data = new byte[separateRegister ? 1 : 30];
        data[0] = enabled ? (byte)1 : (byte)0;
        return new(this, 0x92, separateRegister ? (byte)0xb0 : (byte)0xa0, data);
    }

    public LegacyFrame EncodeEarlyPrewrite(LegacyIndex index, byte field1B0)
    {
        Require(Family == LegacyFamily.EarlyUi30 && index.Pass == 0 && index.Zone < RegionCount &&
            (Type == 4 || index.Zone == 4), "该分支没有 B5 前置帧。");
        return new(this, 0x92, null, [0xb5, 0, field1B0]);
    }

    public string RegionProtocolId(byte pass)
    {
        Require(RegionCount != 0 && pass <= 1, "当前分支没有该区域帧。");
        if (Sample == FireStormSample.Early3) return ProtocolId;
        return pass == 0 ? "spectra3_0x92a0_30b" : "spectra4_0x92a0_30b";
    }

    // 443B90 and 443F00 use B4=0/1 independently of +190. Only +190=2
    // calls 444420 and increments the previous counter (once per attempt).
    public LegacyFrame EncodeRegion(LegacyRegion region, uint? previousSequence = null)
    {
        var index = region.Index;
        Require(index.Pass <= 1 && index.Zone < RegionCount && HasSequence == previousSequence.HasValue,
            "区域、分支或序号上下文不符。");
        if (Family == LegacyFamily.EarlyUi30)
        {
            Require(!region.Toggle && region.Secondary == default && region.Unknown19 == 0,
                "早期 UI 帧没有扩展字段。");
            if (Type == 3 && index.Pass == 0) Require(index.Zone == 1, "该子型的待机分支固定为 1。");
        }
        if (IsN515C1007)
            Require(index.Zone < 2 && region.Color.Mode <= 11 && region.Speed <= 100 &&
                region.Brightness <= 100 && region.Direction <= 4 && region.Preset <= 8,
                "N515C-1007 保留区或不支持的样式。");

        var (r, g, b) = region.Color.Rgb;
        var second = region.Secondary;
        byte[] data =
        [
            region.Enabled ? (byte)1 : (byte)0, 0, 0, 0, index.Pass, index.Zone, region.Color.Mode, r, g, b,
            region.Speed, region.Brightness, region.Direction, region.Preset, region.Circuit,
            region.Toggle ^ InvertToggle ? (byte)1 : (byte)0, second.R, second.G, second.B, region.Unknown19,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        ];
        if (previousSequence is uint previous)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(24), unchecked(previous + 1));
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(28), Checksum(data.AsSpan(0, 28)));
        }
        return new(this, 0x92, 0xa0, data);
    }

    public LegacyRegion DecodeRegion(LegacyFrame frame, out uint? sequence)
    {
        var b = Check(frame, 0x92, 0xa0, 30);
        var region = new LegacyRegion(b[0] == 1, new(b[4], b[5]), new(b[6], new(b[7], b[8], b[9])),
            b[10], b[11], b[12], b[13], b[14], (b[15] == 1) ^ InvertToggle,
            new(b[16], b[17], b[18]), b[19]);
        uint? current = HasSequence ? BinaryPrimitives.ReadUInt32BigEndian(b[24..]) : null;
        var expected = EncodeRegion(region, unchecked(current - 1u));
        Require(expected.Data.SequenceEqual(b), "区域帧的固定字段、保留区或校验不符。");
        sequence = current;
        return region;
    }

    // Payload-only A4 is visible before the 10B response (EARLY3 435B00,
    // RTX20/30 443B90 & 443F00). It is not a register. No retries are sent.
    public LegacyFrame EncodeSubmit()
    {
        Require(Family == LegacyFamily.EarlyChecksum8 || HasSequence, "该路径没有独立确认。");
        return new(this, 0x92, null, [0xa4]);
    }

    // Validates exactly one captured attempt. False means a negative or stale ACK.
    // A successful ACK cannot establish visual state or grant hardware access.
    public bool VerifyAcknowledgement(LegacyFrame request, LegacyFrame submit, LegacyFrame response)
    {
        Require(Check(submit, 0x92, null, 1).SequenceEqual(EncodeSubmit().Data), "缺少独立的 A4 提交。");
        var ack = Check(response, 0x92, 0xa0, 10);
        if (HasSequence)
        {
            _ = DecodeRegion(request, out var sequence);
            return ack[5] == 1 && BinaryPrimitives.ReadUInt32BigEndian(ack[1..]) == sequence;
        }
        var data = Check(request, 0x92, null, 8);
        if (data[1] == 0xfa) _ = DecodeInitialization8(request);
        else _ = DecodeColor8(request);
        // Protocol 97 says B1, but 4359AA/435BED take the buffer address AFTER
        // pushing length. 44A47A pops 0x14. Thus (0x19 - (0x18 - 4)) and
        // (0x21 - (0x20 - 4)) both test B5, matching local_b vs local_10.
        return ack[5] == 1;
    }

    // Each failed attempt in the sample repeats the entire request, not just the read.
    // Validate recorded retries only, with no assumption about the first counter value.
    public bool VerifyAttempts(ReadOnlySpan<LegacyFrame> trace)
    {
        Require(trace.Length is >= 3 and <= 15 && trace.Length % 3 == 0, "确认序列必须为 1–5 组三步事务。");
        for (int i = 0; i < trace.Length; i += 3)
        {
            bool accepted = VerifyAcknowledgement(trace[i], trace[i + 1], trace[i + 2]);
            if (i > 0)
            {
                var previous = trace[i - 3].Data;
                var current = trace[i].Data;
                bool same = HasSequence
                    ? current[..24].SequenceEqual(previous[..24]) &&
                        BinaryPrimitives.ReadUInt32BigEndian(current[24..]) ==
                        unchecked(BinaryPrimitives.ReadUInt32BigEndian(previous[24..]) + 1)
                    : current.SequenceEqual(previous);
                Require(same, "重试时请求内容变化或序号未递增。");
            }
            if (accepted)
            {
                Require(i + 3 == trace.Length, "确认成功后出现多余的重发。");
                return true;
            }
        }
        return false;
    }
}
