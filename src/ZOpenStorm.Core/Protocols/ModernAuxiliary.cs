namespace ZOpenStorm.Core.Protocols;

public enum ModernChannel { InitF1, Brightness, Switch, State, Enable, PState, Command18, Status18 }

public static partial class ModernProtocol
{
    /// <summary>Compare a recorded P-state event with its expected wire value, never with a lighting effect.</summary>
    public static ModernConfirmation CheckPState(ModernDispatch branch, int previous, int current,
        ReadOnlySpan<ModernTransfer> trace)
    {
        Require(branch.MainType.HasValue && previous >= 0 && current >= 0, "缺少已知分支或有效的 P-State。");
        if (!branch.TracksPState || previous == current)
        {
            Require(trace.IsEmpty, "此分支或相同 P-State 不应有开关事务。");
            return ModernConfirmation.NoSend;
        }
        byte value = DecodeAuxiliary(branch, ModernChannel.PState, trace);
        Require(value == (current == 8 ? 0 : 1), "P-State 与开关值不符。");
        return ModernConfirmation.Unconfirmed;
    }

    /// <summary>
    /// Decode the raw value of a separately identified auxiliary capture. A matching switch byte
    /// is not evidence of a visible effect or of the N515C output selector semantics.
    /// </summary>
    public static byte DecodeAuxiliary(ModernDispatch branch, ModernChannel channel, ReadOnlySpan<ModernTransfer> trace)
    {
        Require(branch.MainType.HasValue && !trace.IsEmpty, "没有可分析的控制器分支或辅助记录。");
        var first = trace[0];
        if (channel == ModernChannel.State && branch.Probe96 == false)
        {
            Require(branch.Sample == FireStormSample.Rtx40 && trace.Length == 2 &&
                Data(branch, first, false, 0x92, null, 1)[0] == 0xB8, "状态读取需要 B8 选择。");
            return Binary(Data(branch, trace[1], true, 0x92, null, 1)[0]);
        }
        Require(trace.Length == 1, "辅助记录数量不符。");

        // P-state helpers 0042B5A0 / 00430950. 16 is a payload command, A2 is a register.
        if (channel == ModernChannel.PState && branch.TracksPState && branch.Flags.Write96 is bool use96)
            return Binary(use96 ? Command(branch, first, 0x96, 0x16) : Data(branch, first, false, 0x92, 0xA2, 1)[0]);

        if (channel == ModernChannel.State && branch.Probe96 == true)
            return Binary(Data(branch, first, true, 0x96, 0x12, 1)[0]);

        if (branch.Sample == FireStormSample.Rtx50)
        {
            if (channel == ModernChannel.Status18 && branch.ReadsStatus18)
                return Data(branch, first, true, 0x96, 0x18, 1)[0];
            if (channel == ModernChannel.Command18)
            {
                byte value = Command(branch, first, 0x96, 0x18);
                Require(value is 1 or 2, "50 的 18 命令参数不符。");
                return value;
            }
            throw new InvalidDataException("该辅助路径缺少 50 样本依据。");
        }

        // RTX40 uses three distinct flags here: +88BC, +1A4 and +1BC.
        switch (channel)
        {
            case ModernChannel.InitF1:
                return Command(branch, first, 0x92, 0xF1);
            case ModernChannel.Switch when branch.Probe96 is bool direct:
                return Binary(direct ? Command(branch, first, 0x96, 0x12) : Command(branch, first, 0x92, 0xB7));
            case ModernChannel.Brightness when branch.MainType == 4:
                return Command(branch, first, 0x92, 0x13);
            case ModernChannel.Brightness when branch.Flags.Write96 is bool direct:
                return direct ? Command(branch, first, 0x96, 0x13) : Data(branch, first, false, 0x92, 0xA3, 1)[0];
            case ModernChannel.Enable when branch.MainType == 4:
                return Binary(Command(branch, first, 0x92, 0x10));
            case ModernChannel.Enable when branch.MainType is 7 or 9:
                return Binary(ConfigWrite(branch, first)[1]);
            case ModernChannel.Enable when branch.Flags.Read96 == true:
                return Binary(Command(branch, first, 0x96, 0x10));
            case ModernChannel.Enable when branch.Flags.Read96 == false:
                // 004240E7 stores the toggle at ESP+0C. 00424139 passes that same base after two pushes.
                var toggle = Data(branch, first, false, 0x92, 0xA0, 30);
                Require(!toggle[1..].ContainsAnyExcept((byte)0), "A0 使能记录保留区非零。");
                return Binary(toggle[0]);
            default:
                throw new InvalidDataException("辅助通道未知或缺少传输标志。");
        }
    }

    private static byte Binary(byte value) => value <= 1 ? value : throw new InvalidDataException("无效的开关状态。");
}
