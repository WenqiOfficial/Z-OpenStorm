namespace ZOpenStorm.Core;

public static class N515cWritePolicy
{
    // B1=1 resets the controller defaults. B14 changes the whole bank's rendering.
    // B15–29 are zero on this firmware. Do not replay unknown extensions.
    internal static bool SharedFieldsSafe(ZoneRecord record) =>
        record.Raw.AsSpan(2, 2) is "00" && record.Raw.AsSpan(28, 32).IndexOfAnyExcept('0') < 0;

    public static void ValidateZone(ZoneRecord record)
    {
        if (record.Key.Zone == 2 || !SharedFieldsSafe(record))
            throw new InvalidDataException("灯区或控制字段不在可写范围内。");
        var style = record.Style;
        style.Validate();
        if (style.Speed == 0 || record.AudioLevel > 100)
            throw new InvalidDataException("灯区速度或音频电平无法安全重放。");
    }

    public static byte[]? GateFrame(ZoneRecord live, bool enabled)
    {
        if (live.Key != new ZoneKey(0, 0)) throw new InvalidDataException("请重新读取灯区 0/0。");
        if (live.Power == enabled) return null;
        ValidateZone(live);
        // If another actor already switched B0, firmware consumes the rest as a
        // record write. Preserve the live B3, zone and bank fields in that case.
        return live.WithPower(enabled).Frame();
    }
}
