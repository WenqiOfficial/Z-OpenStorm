using System.Security.Cryptography;
using System.Text;

namespace ZOpenStorm.Core;

public sealed record DeviceIdentity(string Name, uint PciId, uint SubsystemId, uint? Bus,
    uint? Slot, string Bios, string Driver, string Controller, bool Demo = false)
{
    public bool IsBaselineBoard => PciId == 0x1E0710DE && SubsystemId == 0x251319DA;
    public bool HasLighting => IsBaselineBoard && Controller == "N515C-1007" && Bus.HasValue && Slot.HasValue;
    public string Pci => $"{PciId & 0xffff:X4}:{PciId >> 16:X4} / {SubsystemId & 0xffff:X4}:{SubsystemId >> 16:X4}";
    public string BusLabel => Bus is { } bus && Slot is { } slot ? $"{bus:X2}:{slot:X2}" : "—";
    public string Key => $"{(Demo ? "demo" : "gpu")}-{PciId:X8}-{SubsystemId:X8}-{Bus}-{Slot}-{Bios}-{Controller}";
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

// FireStorm Auto / Manual / Advanced. A backend advertises these modes only after board validation.
public enum FanMode { Automatic, Manual, Curve }
public sealed record CurvePoint(int Celsius, int DutyPercent);
public interface IFanControl
{
    IReadOnlySet<FanMode> SupportedModes { get; }
    void RestoreAutomatic(uint channel);
    void SetDuty(uint channel, int percent);
    void SetCurve(uint channel, IReadOnlyList<CurvePoint> points);
}

public interface IStormDevice
{
    DeviceIdentity Identity { get; }
    string LockKey => DeviceLock.BusKey(Identity);
    IFanControl? FanControl => null;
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
