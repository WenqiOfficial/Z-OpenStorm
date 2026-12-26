namespace ZOpenStorm.Core.Protocols;

public sealed record ModernWriteRecord(int Slot, byte? Group, byte? Item, byte? Flag, ModernFields Fields);
public sealed record ModernWriteReport(IReadOnlyList<ModernWriteRecord> Records, ModernConfirmation Confirmation);

public static partial class ModernProtocol
{
    /// <summary>
    /// Validate a complete outbound capture. Multi-item loops require their recorded +19C enable bits.
    /// No sample here provides an effect ACK. Extra transfers (including a 10-byte reply) invalidate the trace.
    /// </summary>
    public static ModernWriteReport DecodeWrites(ModernDispatch branch, ReadOnlySpan<ModernTransfer> trace,
        int? activeMask = null)
    {
        int size = branch.Write switch
        {
            ModernWritePath.NoSend => 0,
            ModernWritePath.Config94 or ModernWritePath.Legacy30 => 1,
            ModernWritePath.Block96 => 2,
            ModernWritePath.Type4At92 => 12,
            ModernWritePath.Items96 => 17,
            _ => throw new InvalidDataException("缺少已核定的样本写入分支。")
        };
        Require(branch.WriteItems > 1 ? activeMask >= 0 && activeMask < 1 << branch.WriteItems : activeMask is null,
            "多项循环需要对应的启用位，单项路径不使用启用位。");
        List<ModernWriteRecord> records = [];
        for (int slot = 0; slot < branch.WriteItems; slot++)
        {
            if (activeMask is int mask && (mask & (1 << slot)) == 0) continue;
            int copies = branch.WriteItems == 5 && slot == 1 ? 2 : 1;
            for (int copy = 0; copy < copies; copy++)
            {
                Require(trace.Length >= size, "写入记录或提交不完整。");
                var record = DecodeItem(branch, trace[..size], slot);
                if (record.Item is byte item)
                    Require(branch.MatchesItem(item, slot, copy), "写入分支与项编号不符。");
                if (copy == 1)
                    Require(record with { Item = 1 } == records[^1], "追加项只能改变项编号。");
                records.Add(record);
                trace = trace[size..];
            }
        }
        Require(trace.IsEmpty, "写入分支存在额外事务或未知确认。");
        return new(records.AsReadOnly(), records.Count == 0 ? ModernConfirmation.NoSend : branch.Confirmation);
    }

    private static ModernWriteRecord DecodeItem(ModernDispatch branch, ReadOnlySpan<ModernTransfer> trace, int slot)
    {
        if (branch.Write == ModernWritePath.Config94)
        {
            var config = ConfigWrite(branch, trace[0]);
            Require(config[1] == 1, "5A 主配置参数不符。");
            return new(slot, null, null, null, new(config[2], config[3], config[4], config[5], Field7: config[8]));
        }
        if (branch.Write == ModernWritePath.Legacy30)
        {
            var b = Data(branch, trace[0], false, 0x92, 0xA0, 30);
            Require(b[..4] is [1, 0, 0, 0] && !b[20..].ContainsAnyExcept((byte)0) &&
                (b[14] != 0) == branch.Flags.Special, "30 字节写入布局或分支标志不符。");
            return new(slot, b[4], b[5], b[14], new(b[6], b[7], b[8], b[9], b[10], b[11],
                b[12], b[13], b[15], b[16], b[17], b[18], b[19]));
        }

        bool type4 = branch.Write == ModernWritePath.Type4At92;
        byte device = type4 ? (byte)0x92 : (byte)0x96;
        Require(Command(branch, trace[^1], device, 0x17) == 1, "缺少 17 01 提交。");
        Span<byte> values = stackalloc byte[0x30];
        if (branch.Write == ModernWritePath.Block96)
        {
            var block = Data(branch, trace[0], false, 0x96, null, 17);
            Require(block[0] == 0x20, "17 字节块起始子地址不符。");
            block[1..].CopyTo(values[0x20..]);
        }
        else if (type4)
        {
            // 0042B172..0042B296 (40), 00430504 (50): 18 00 comes AFTER the ten values.
            for (byte address = 0x22; address <= 0x2B; address++)
                values[address] = Command(branch, trace[address - 0x22], device, address);
            Require(Command(branch, trace[10], device, 0x18) == 0, "类型 4 的提交前命令不符。");
            return new(slot, null, null, null, RegisterFields(values, true));
        }
        else
        {
            ReadOnlySpan<byte> order = [0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27,
                0x28, 0x29, 0x2A, 0x2B, 0x2E, 0x2C, 0x2D, 0x2F];
            for (int i = 0; i < order.Length; i++)
                values[order[i]] = Command(branch, trace[i], device, order[i]);
        }
        Require((values[0x2F] != 0) == branch.Flags.Special, "96 数据命令与分支标志不符。");
        return new(slot, values[0x20], values[0x21], values[0x2F], RegisterFields(values, false));
    }

    private static ReadOnlySpan<byte> ConfigWrite(ModernDispatch branch, ModernTransfer transfer)
    {
        var config = Data(branch, transfer, false, 0x94, 0x5A, 32);
        Require(config[0] == 0 && config[2] <= 5 &&
            (config[2] != 4 || branch.Sample == FireStormSample.Rtx50 && branch.SubType == 12) &&
            config[6] == (config[2] is 1 or 2 ? 0x14 : 0x2D) && config[7] == 0x0A &&
            !config[9..].ContainsAnyExcept((byte)0), "5A 配置写入布局不符。");
        return config;
    }
}
