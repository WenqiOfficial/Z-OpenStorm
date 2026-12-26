using System.Text.Json.Serialization;
using ZOpenStorm.Core.Protocols;

namespace ZOpenStorm.Core.Tuning;

[JsonConverter(typeof(JsonStringEnumConverter<DualBiosMode>))]
public enum DualBiosMode { Unknown, Amplify, Quiet }

[JsonConverter(typeof(JsonStringEnumConverter<DualBiosPhase>))]
public enum DualBiosPhase { Observed, PendingRestart, AwaitingReadback, Verified, Mismatch }

public sealed class DualBiosEvidence
{
    private readonly DeviceIdentity? device;
    [JsonConverter(typeof(JsonStringEnumConverter<FireStormSample>))]
    public FireStormSample Sample { get; }
    public string? Source { get; }
    public bool? RequiresRestart => Source == null ? null : true;
    public bool CanSwitch => false;
    public bool CanFlash => false;

    internal DualBiosEvidence(FireStormSample sample, DeviceIdentity? device)
    {
        Sample = sample;
        this.device = device;
        string id = sample.ToString().ToUpperInvariant();
        Source = sample switch
        {
            FireStormSample.Early3 => "EARLY3/2/149-150.bin",
            FireStormSample.Rtx20 or FireStormSample.Rtx30 => $"{id}/2/158-159.bin",
            FireStormSample.Rtx40 or FireStormSample.Rtx50 => $"{id}/app/Resources/DB_Amplify.png, DB_Quiet.png",
            _ => null
        };
    }

    // Modes and boot identifiers come from the caller's offline observations.
    public DualBiosState Observe(Guid bootId, DualBiosMode current)
    {
        if (Source == null || device is not { Bus: not null, Slot: not null } ||
            (device.PciId & 0xffff) != 0x10DE || (device.PciId >> 16) is 0 or 0xffff || device.SubsystemId == 0)
            throw new InvalidDataException("缺少双 BIOS 样本证据或完整设备标识。");
        if (bootId == Guid.Empty || !Enum.IsDefined(current))
            throw new InvalidDataException("启动标识或双 BIOS 模式无效。");
        return new(this, device, bootId, current, null, DualBiosPhase.Observed);
    }
}

public sealed class DualBiosState
{
    public DualBiosEvidence Evidence { get; }
    public DeviceIdentity Device { get; }
    public Guid InitialBootId { get; }
    public Guid? RecheckedBootId { get; }
    public DualBiosMode Current { get; }
    public DualBiosMode? Requested { get; }
    public DualBiosPhase Phase { get; }

    internal DualBiosState(DualBiosEvidence evidence, DeviceIdentity device, Guid bootId, DualBiosMode current,
        DualBiosMode? requested, DualBiosPhase phase, Guid? recheckedBootId = null)
    {
        Evidence = evidence;
        Device = device;
        InitialBootId = bootId;
        RecheckedBootId = recheckedBootId;
        Current = current;
        Requested = requested;
        Phase = phase;
    }

    public DualBiosState RecordRequest(DualBiosMode requested)
    {
        if (Phase != DualBiosPhase.Observed || Current == DualBiosMode.Unknown ||
            requested is not (DualBiosMode.Amplify or DualBiosMode.Quiet) || requested == Current)
            throw new InvalidDataException("需要已知的当前模式和不同的请求模式，不能覆盖待复核请求。");
        return new(Evidence, Device, InitialBootId, Current, requested, DualBiosPhase.PendingRestart);
    }

    public DualBiosState Recheck(DeviceIdentity device, Guid bootId, DualBiosMode observed)
    {
        // The BIOS revision can legitimately change on restart. Keep the board and slot binding.
        if (device == null || DeviceLock.BusKey(device) != DeviceLock.BusKey(Device) || device.Controller != Device.Controller)
            throw new InvalidDataException("重启后复核的设备与原设备不一致。");
        if (Phase is not (DualBiosPhase.PendingRestart or DualBiosPhase.AwaitingReadback)
            || bootId == Guid.Empty || !Enum.IsDefined(observed))
            throw new InvalidDataException("没有待复核的双 BIOS 请求，或复核数据无效。");
        if (bootId == InitialBootId) return this;
        var phase = observed == DualBiosMode.Unknown ? DualBiosPhase.AwaitingReadback :
            observed == Requested ? DualBiosPhase.Verified : DualBiosPhase.Mismatch;
        return new(Evidence, device, InitialBootId, observed, Requested, phase, bootId);
    }
}
