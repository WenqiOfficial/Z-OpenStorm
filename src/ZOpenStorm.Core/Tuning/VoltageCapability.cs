using System.Text.Json.Serialization;
using ZOpenStorm.Core.Protocols;

namespace ZOpenStorm.Core.Tuning;

[JsonConverter(typeof(JsonStringEnumConverter<VoltageKind>))]
public enum VoltageKind { Measured, Limit, Target }

[JsonConverter(typeof(JsonStringEnumConverter<VoltageUnit>))]
public enum VoltageUnit { Unknown, Millivolts, Percent }

public sealed class VoltageCapability
{
    // Offline sanity limits catch mV/µV and percent mix-ups. No writable range is known.
    internal const int MinMillivolts = 100, MaxMillivolts = 2_000;

    [JsonConverter(typeof(JsonStringEnumConverter<FireStormSample>))]
    public FireStormSample Sample { get; }
    public string? DeviceKey { get; }
    public VoltageKind Kind { get; }
    public VoltageUnit Unit { get; }
    public string? Source { get; }
    public int? OfflineMinimum { get; }
    public int? OfflineMaximum { get; }
    public bool CanWrite => false;

    internal VoltageCapability(FireStormSample sample, VoltageKind kind, string? deviceKey)
    {
        Sample = sample;
        DeviceKey = deviceKey;
        Kind = kind;
        string id = sample.ToString().ToUpperInvariant();
        (Unit, Source) = (sample, kind) switch
        {
            (FireStormSample.Gtx10, VoltageKind.Measured) =>
                (VoltageUnit.Millivolts, "GTX10/all_functions.c:47885-47902,48149-48161 (Core Voltage mV)"),
            (FireStormSample.Gtx10, VoltageKind.Limit) =>
                (VoltageUnit.Unknown, "GTX10/2/131.bin (GPU MAX VOLT)"),
            (FireStormSample.Early3 or FireStormSample.Rtx20 or FireStormSample.Rtx30, VoltageKind.Measured) =>
                (VoltageUnit.Millivolts, $"{id}/app/Resources/Mon_Volt.png"),
            (FireStormSample.Early3, VoltageKind.Limit) =>
                (VoltageUnit.Percent, "EARLY3/2/131.bin (GPU 电压 [%])"),
            (FireStormSample.Rtx20 or FireStormSample.Rtx30, VoltageKind.Limit) =>
                (VoltageUnit.Percent, $"{id}/2/131.bin (GPU MAX VOLT [%])"),
            (FireStormSample.Rtx40 or FireStormSample.Rtx50, VoltageKind.Measured) =>
                (VoltageUnit.Millivolts, $"{id}/PNG/336.bin (GPU VOLTAGE mV)"),
            (FireStormSample.Rtx40 or FireStormSample.Rtx50, VoltageKind.Target) =>
                (VoltageUnit.Millivolts, $"{id}/PNG/331.bin (CORE [mV])"),
            _ => (VoltageUnit.Unknown, null)
        };
        if (Unit == VoltageUnit.Percent) (OfflineMinimum, OfflineMaximum) = (0, 100);
        if (Unit == VoltageUnit.Millivolts) (OfflineMinimum, OfflineMaximum) = (MinMillivolts, MaxMillivolts);
    }

    // Only accept explicitly labelled observations. The profile key "OverVolt" carries no unit.
    public VoltageObservation Import(int value, VoltageUnit unit)
    {
        if (unit != Unit || Unit == VoltageUnit.Unknown || OfflineMinimum == null || OfflineMaximum == null)
            throw new InvalidDataException("电压单位未知或与样本中的量不符。");
        if (value < OfflineMinimum || value > OfflineMaximum)
            throw new InvalidDataException("电压值超出离线校验范围。");
        return new(this, value);
    }
}

public sealed class VoltageObservation
{
    public VoltageCapability Capability { get; }
    public int Value { get; }

    internal VoltageObservation(VoltageCapability capability, int value) => (Capability, Value) = (capability, value);
}
