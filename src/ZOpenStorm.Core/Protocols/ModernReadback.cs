namespace ZOpenStorm.Core.Protocols;

/// <summary>A recorded transaction. Register is null for payload-only transfers.</summary>
public sealed class ModernTransfer(ModernDispatch branch, bool isRead, byte device, byte? register,
    ReadOnlySpan<byte> data)
{
    private readonly byte[] bytes = data.ToArray();
    public ModernDispatch Branch { get; } = branch;
    public bool IsRead { get; } = isRead;
    public byte Device { get; } = device;
    public byte? Register { get; } = register;
    public ReadOnlySpan<byte> Data => bytes;
}

// In the sample's 13-byte record order. Nulls distinguish unobserved fields from observed zeros.
// The 5A and type 4 paths use Field7/8/12 differently from ordinary effect records.
public sealed record ModernFields(byte Code, byte X, byte Y, byte Z, byte? Speed = null,
    byte? Mode = null, byte? Direction = null, byte? Field7 = null, byte? Field8 = null,
    byte? Red = null, byte? Green = null, byte? Blue = null, byte? Field12 = null);

public sealed record ModernReadback(int Pass, int Item, byte? Header, byte? Flag, ModernFields Fields);

public static partial class ModernProtocol
{
    // 00423240 / 00427930: decode one complete selection + response, including writes in read traces.
    public static ModernReadback DecodeRead(ModernDispatch branch, ReadOnlySpan<ModernTransfer> trace)
    {
        switch (branch.Read)
        {
            case ModernReadPath.Config94:
                Require(trace.Length == 1, "5A 配置响应数量不符。");
                var config = Data(branch, trace[0], true, 0x94, 0x5A, 32);
                if (config[0] == 'N')
                {
                    var version = Identify(branch.Sample, ModernVersionSource.Config94, config);
                    Require(version.IsRecognized && version.MainType == branch.MainType &&
                        version.SubType == branch.SubType &&
                        (branch.Origin == null || version.VersionHeaderHex == branch.Origin.VersionHeaderHex),
                        "5A 响应版本与当前分派冲突。");
                }
                byte code = config[11] == 5 ? (byte)4 : config[11];
                return new(0, 0, config[10], 1, new(code, config[12], config[13], config[14], Field7: config[17]));

            case ModernReadPath.SelectedA0:
                Require(trace.Length == 2, "A0 需要完整的选择与回读。");
                var select = Data(branch, trace[0], false, 0x92, null, 8);
                Require(select is [0xA0, 0xF0, 0, 0, 0, _, _, 0], "A0 选择帧不符。");
                var response = Data(branch, trace[1], true, 0x92, 0xA0, 32);
                return Selected(branch, select[5], select[6], response[0], response[14],
                    new(response[6], response[7], response[8], response[9], response[10], response[11],
                        response[12], response[13], response[15], response[16], response[17], response[18], response[19]));

            case ModernReadPath.Direct96:
                Require(trace.Length == 17, "96 需要两次选择和十五次单字节回读。");
                byte pass = Command(branch, trace[0], 0x96, 0x20);
                byte item = Command(branch, trace[1], 0x96, 0x21);
                return DecodeRegisters(branch, trace[2..], pass, item);

            case ModernReadPath.Type4At92:
                Require(trace.Length == 12 && Command(branch, trace[0], 0x92, 0x21) == 0xFF,
                    "类型 4 需要 21 FF 选择和十一次单字节回读。");
                return DecodeRegisters(branch, trace[1..], 0, 0);

            default:
                throw new InvalidDataException("缺少已核定的样本读取分支。");
        }
    }

    private static ModernReadback Selected(ModernDispatch branch, byte pass, byte item, byte header,
        byte flag, ModernFields fields)
    {
        Require(pass < branch.ReadPasses && item < branch.ReadItems, "读取轮次或索引越界。");
        return new(pass, item, pass == 0 ? header : null, pass == 0 ? flag : null, fields);
    }

    private static ModernReadback DecodeRegisters(ModernDispatch branch, ReadOnlySpan<ModernTransfer> reads,
        byte pass, byte item)
    {
        ReadOnlySpan<byte> order = [0x10, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28,
            0x2B, 0x29, 0x2A, 0x2E, 0x2C, 0x2D, 0x2F];
        bool type4 = branch.Read == ModernReadPath.Type4At92;
        byte device = type4 ? (byte)0x92 : (byte)0x96;
        Span<byte> values = stackalloc byte[0x30];
        for (int i = 0; i < reads.Length; i++)
            values[order[i]] = Data(branch, reads[i], true, device, order[i], 1)[0];
        var fields = RegisterFields(values, type4);
        if (type4)
        {
            // One physical read sequence copied to four internal records. Neither classifier identifies a card.
            byte first = values[0x23..0x26] switch
            {
                [255, 0, 0] => 0, [0, 255, 255] => 1, [255, 255, 0] => 2,
                [0, 255, 0] => 3, [255, 0, 255] => 4, [255, 255, 255] => 5, _ => 8
            };
            byte second = values[0x23..0x29] switch
            {
                [0, 0xC4, 255, 0xA7, 0, 255] => 0, [255, 255, 0, 0x1D, 255, 0] => 1,
                [255, 0, 0, 0x52, 255, 0xF2] => 2, [255, 255, 255, 255, 0x7F, 0] => 3, _ => 4
            };
            return new(0, 0, values[0x10], 1, fields with { Field7 = first, Field12 = second });
        }
        return Selected(branch, pass, item, values[0x10], values[0x2F], fields);
    }

    private static ModernFields RegisterFields(ReadOnlySpan<byte> values, bool type4) =>
        new(unchecked((byte)(values[0x22] - 1)), values[0x23], values[0x24], values[0x25],
            values[0x2A], values[0x29], values[0x2B], type4 ? null : values[0x2C],
            type4 ? null : values[0x2E], values[0x26], values[0x27], values[0x28], type4 ? null : values[0x2D]);

    private static byte Command(ModernDispatch branch, ModernTransfer transfer, byte device, byte command)
    {
        var bytes = Data(branch, transfer, false, device, null, 2);
        Require(bytes[0] == command, "双字节命令或顺序不符。");
        return bytes[1];
    }

    private static ReadOnlySpan<byte> Data(ModernDispatch branch, ModernTransfer transfer,
        bool read, byte device, byte? register, int length)
    {
        Require(transfer != null && transfer.Branch == branch && transfer.IsRead == read && transfer.Device == device &&
            transfer.Register == register && transfer.Data.Length == length, "会话、方向、设备、寄存器或长度不符。");
        return transfer!.Data;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
