namespace ZOpenStorm.Core;

/// <summary>One initialized N515C-1007 work area. Colours are before and after the palette helper.</summary>
public readonly record struct N515cWork(ZoneKey Key, byte Effect, int Interval, byte Direction, bool Fallback,
    N515cRgb InitialColor, N515cRgb Color, byte NextPaletteIndex);

/// <summary>
/// Offline N515C-1007 A0/A2/A3 replay. Starts from the captured six records.
/// Models RAM and ordinary effect dispatch, without flash, bus timing or physical LED mapping.
/// </summary>
public sealed class N515cFirmwareReplay : IStormDevice
{
    // 0x32C8 copies twelve pairs from 0x5F9C. Units are firmware counts.
    private static readonly (int Center, int Fast)[] DefaultTimings =
    [
        (10000, 2000), (150, 5), (150, 20), (500, 100), (260, 80), (20, 1),
        (10, 1), (500, 50), (500, 50), (500, 50), (40, 10), (20, 1)
    ];

    private readonly ReplayDevice fixture = new();
    private readonly byte[] ram = new byte[60];
    private readonly N515cWork[] work = new N515cWork[3];
    private readonly (int Center, int Fast)[] timings;
    public DeviceIdentity Identity => fixture.Identity;
    public string LockKey => fixture.LockKey;
    public Telemetry Sample() => fixture.Sample();

    public N515cFirmwareReplay(IReadOnlyList<(int Center, int Fast)>? speedTable = null)
    {
        timings = (speedTable ?? DefaultTimings).ToArray();
        if (timings.Length != DefaultTimings.Length)
            throw new ArgumentException("N515C-1007 速度表应有 12 项。", nameof(speedTable));
        foreach (var key in ZoneKey.All)
        {
            var bytes = Convert.FromHexString(fixture.ReadZone(key).Raw);
            bytes.AsSpan(0, 4).CopyTo(ram);
            Store(key, bytes);
        }
        Initialize();
    }

    // Each 25-byte bank has one shared B14 followed by three eight-byte records.
    private static int BankOffset(byte bank) => 8 + 25 * bank;
    private Span<byte> Slot(ZoneKey key) => ram.AsSpan(BankOffset(key.Bank) + 1 + key.Zone * 8, 8);
    public byte StoredEffect(ZoneKey key) => Slot(key)[0];

    private void Store(ZoneKey key, ReadOnlySpan<byte> frame)
    {
        var slot = Slot(key);
        frame[6..14].CopyTo(slot);
        slot[0] = unchecked((byte)(slot[0] + 0x20));
        if (slot[4] == 0) slot[4] = 1;
        ram[BankOffset(key.Bank)] = frame[14];
    }

    // 0x3644 returns the stored ID minus 0x20, even after a rendering fallback.
    public ZoneRecord ReadZone(ZoneKey key)
    {
        var bytes = new byte[32];
        ram.AsSpan(0, 4).CopyTo(bytes);
        bytes[4] = key.Bank;
        bytes[5] = key.Zone;
        Slot(key).CopyTo(bytes.AsSpan(6));
        bytes[6] = unchecked((byte)(bytes[6] - 0x20));
        bytes[14] = ram[BankOffset(key.Bank)];
        return new(key, Convert.ToHexString(bytes));
    }

    public void WriteZone(ZoneRecord record)
    {
        N515cWritePolicy.ValidateZone(record);
        ReplayA0(record.Frame());
    }

    public void SetPower(bool enabled)
    {
        if (N515cWritePolicy.GateFrame(ReadZone(new(0, 0)), enabled) is { } frame)
            ReplayA0(frame);
    }

    /// <summary>Accepts raw historical frames, including ones the product must never send.</summary>
    public void ReplayA0(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != 30 || frame[0] > 1) throw new InvalidDataException("无效的 N515C-1007 A0 帧。");
        // 0x478C compares B0 first. Repeating a zero-filled gate request writes 0/0!
        if (frame[0] != ram[0])
            ram[0] = frame[0];
        else
        {
            bool addressed = frame[4] < 2 && frame[5] < 3;
            // Outside the model's HSL domain, reject before changing RAM, including inactive banks.
            if (addressed && frame[1] != 1 && frame[11] > 100)
                throw new InvalidDataException("回放仅支持 0–100% 的灯区亮度。");
            ram[1] = frame[1];
            ram[3] = frame[3]; // B2 is ignored, even when B4 selects the other bank.
            if (addressed)
                Store(new(frame[4], frame[5]), frame);
        }
        if (ram[1] == 1)
        {
            // 0x32C8 restores the entire default block at 0x5F48 and the speed table.
            Convert.FromHexString("0100000020000000" +
                "01280000FF32640005280000FF32640005280000FF32640005" +
                "0128FF00003264000028FF00003264000028FF0000326400000000").CopyTo(ram, 0);
            DefaultTimings.CopyTo(timings, 0);
        }
        Initialize();
    }

    public void RequestBank(byte bank)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bank, (byte)1);
        ram[2] = bank;
        Initialize();
    }

    public void SendEnvelope(byte level)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, (byte)100);
        ram[3] = level;
    }

    public N515cWork ReadWork(byte zone)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(zone, (byte)2);
        return work[zone];
    }

    // Only Shine scales the working colour by A3. Dance varies length instead.
    public N515cRgb EnvelopeColor(byte zone)
    {
        var current = ReadWork(zone);
        return current.Effect == 0x25 ? current.Color.Shine(ram[3]) : current.Color;
    }

    // Ordinary 0x3D94 dispatch only. 0x24 skips the periodic 0/1 update.
    public bool Scheduled(ZoneKey key) => ram[0] == 1 && ram[2] == key.Bank &&
        (ram[BankOffset(key.Bank)] != 0 ? key.Zone == 2 : key.Zone < 2 && work[key.Zone].Effect != 0x24);

    // 0x3240 / 0x3338 reinitialize all three work areas on A0 or A2, never on A3.
    private void Initialize()
    {
        for (byte zone = 0; zone < work.Length; zone++)
        {
            var key = new ZoneKey(ram[2], zone);
            var slot = Slot(key);
            byte effect = slot[0];
            var (center, fast) = effect is >= 0x20 and <= 0x2B ? timings[effect - 0x20] : default;
            // 0x4040 checks ordering and uses signed, truncating interpolation around 50.
            bool fallback = fast >= center;
            int interval = fallback ? 100 : center + (center - fast) * (50 - slot[4]) / 50;
            var color = fallback ? new N515cRgb(255, 0, 0) :
                new N515cRgb(slot[1], slot[2], slot[3]).WithBrightness(slot[5]);
            work[zone] = new(key, fallback ? (byte)0x23 : effect, interval, slot[6], fallback, color, color, 0);
            AdvancePalette(zone);
        }
    }

    // One call to 0x25A4, including the call after a failed effect initialization.
    public void AdvancePalette(byte zone)
    {
        var current = ReadWork(zone);
        var slot = Slot(current.Key);
        if (slot[7] != LightPalette.FullColor) return;
        var palette = N515cRgb.Palette;
        work[zone] = current with
        {
            Color = palette[current.NextPaletteIndex].WithBrightness(slot[5]),
            NextPaletteIndex = (byte)((current.NextPaletteIndex + 1) % palette.Count)
        };
    }
}
