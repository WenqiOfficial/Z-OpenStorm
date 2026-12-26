using System.Security.Cryptography;
using System.Text;

namespace ZOpenStorm.Core;

public sealed record DeviceIdentity(string Name, uint PciId, uint SubsystemId, uint? Bus,
    uint? Slot, string Bios, string Driver, string Controller, bool Demo = false)
{
    public bool IsBaselineBoard => BoardCatalog.Resolve(this) == BoardCatalog.SupremePlus;
    public bool HasLighting => BoardCatalog.Resolve(this)?.Matches(this) == true;
    public string Pci => $"{PciId & 0xffff:X4}:{PciId >> 16:X4} / {SubsystemId & 0xffff:X4}:{SubsystemId >> 16:X4}";
    public string BusLabel => Bus is { } bus && Slot is { } slot ? $"{bus:X2}:{slot:X2}" : "—";
    public string Key => $"{(Demo ? "demo" : "gpu")}-{PciId:X8}-{SubsystemId:X8}-{Bus}-{Slot}-{Bios}-{Controller}";
}

public sealed record LightLayout(byte? Side, byte? Fans, byte? Rear);

public sealed record BoardDefinition(string Controller, int FanChannels, LightLayout Lights)
{
    public bool AllowCooling { get; init; }
    public bool AllowTuning { get; init; }
    public bool Matches(DeviceIdentity device) =>
        device.Controller == Controller && device.Bus.HasValue && device.Slot.HasValue;
}

public static class BoardCatalog
{
    public static readonly BoardDefinition SupremePlus = new("N515C-1007", 2,
        new(Side: 0, Fans: 1, Rear: null)) { AllowCooling = true, AllowTuning = true };

    public static BoardDefinition? Verified(DeviceIdentity device) =>
        Resolve(device) is { } board && board.Matches(device) ? board : null;
    public static BoardDefinition? Resolve(DeviceIdentity device) => (device.PciId, device.SubsystemId) switch
    {
        (0x1E0710DE, 0x251319DA) => SupremePlus,
        _ => null
    };
}

public sealed record FanReading(uint Channel, uint Rpm, uint? DutyPercent);
public sealed record PerformanceReading(uint? GpuPercent, ulong? MemoryUsedBytes, ulong? MemoryTotalBytes,
    uint? CoreMhz, uint? MemoryMhz, double? PowerWatts);
public sealed record Telemetry(DateTimeOffset Time, int? Celsius, IReadOnlyList<FanReading> Fans, int? PState)
{
    public PerformanceReading? Performance { get; init; }
    public static Telemetry Unavailable => new(DateTimeOffset.UtcNow, null, [], null);
    public bool IsStale(DateTimeOffset now) => now - Time > TimeSpan.FromSeconds(4);
    public FanReading? Fan(uint id) => Fans.FirstOrDefault(f => f.Channel == id);
}

public enum FanMode { Automatic, Manual, Curve }
public sealed record CurvePoint(int Celsius, int DutyPercent);
public sealed record FanLimits(int Count, int MinPercent, int MaxPercent);
public sealed record FanSchedule(uint Channel, CurvePoint[] Points)
{
    public static IReadOnlyList<int> Temperatures { get; } = Array.AsReadOnly(new[] { 35, 50, 65, 80 });

    public void Validate(FanLimits limits)
    {
        if (Channel >= limits.Count || Points is not { Length: 1 or 4 })
            throw new InvalidDataException("风扇通道或曲线长度无效。");
        for (int i = 0; i < Points.Length; i++)
        {
            var point = Points[i];
            if (point == null || point.Celsius != (Points.Length == 1 ? 0 : Temperatures[i]) ||
                point.DutyPercent < limits.MinPercent || point.DutyPercent > limits.MaxPercent ||
                (i > 0 && point.DutyPercent < Points[i - 1].DutyPercent))
                throw new InvalidDataException("请检查曲线温度和占空比，转速应保持或升高。");
        }
    }
}
public interface IFanControl : IDisposable
{
    FanLimits Limits { get; }
    bool Active { get; }
    string Status { get; }
    FanSchedule[] Capture();
    void ReleaseControl();
    void RestoreAutomatic(uint channel);
    void SetDuty(uint channel, int percent);
    void SetCurve(uint channel, IReadOnlyList<CurvePoint> points);
}

public enum TuningParameter { CoreOffset, MemoryOffset, PowerLimit, AcousticThreshold }
public sealed record TuningRange(TuningParameter Parameter, int Minimum, int Maximum, int Current);
public interface ITuningControl
{
    TuningRange[] Read();
    void Apply(TuningRange expected, int value);
}

public interface IStormDevice
{
    DeviceIdentity Identity { get; }
    string LockKey => DeviceLock.BusKey(Identity);
    IFanControl? FanControl => null;
    ITuningControl? Tuning => null;
    void CheckWriteAccess(bool lighting, bool streaming = false)
    {
        if (!Identity.Demo) throw new NotSupportedException("该设备没有写入适配器。");
    }
    Telemetry Sample();
    ZoneRecord ReadZone(ZoneKey key);
    void WriteZone(ZoneRecord record);
    void SetPower(bool enabled);
    void RequestBank(byte bank);
    void SendEnvelope(byte level);
}

public static class DeviceLock
{
    // The selector and the following read must stay together even across CLI and desktop processes.
    public static T Run<T>(string key, Func<T> action, int timeoutMs = 5000)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        using var mutex = new Mutex(false, $"ZOpenStorm-{hash}");
        try
        {
            if (!mutex.WaitOne(timeoutMs)) throw new TimeoutException("设备正忙，请重试。");
        }
        catch (AbandonedMutexException) { /* The next owner always rereads the board. */ }
        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    public static string BusKey(DeviceIdentity id) => $"{id.Demo}-{id.PciId:X8}-{id.SubsystemId:X8}-{id.Bus}-{id.Slot}";
}
