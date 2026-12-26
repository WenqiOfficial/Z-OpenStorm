using System.Diagnostics;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

public sealed record Discovery(IReadOnlyList<IStormDevice> Devices, IReadOnlyList<string> Issues);

public static class DeviceCatalog
{
    public static (int I2c, int Thermal, int Fans) Abi => NvApi.Layout;
    public static Discovery Scan(bool demo)
    {
        if (demo) return new([new ReplayDevice()], []);
        List<IStormDevice> devices = [];
        List<string> issues = [];
        try
        {
            var api = NvApi.Instance;
            foreach (var handle in api.Handles())
            {
                try
                {
                    var id = api.Describe(handle);
                    var card = new WindowsDevice(api, handle, id);
                    if (BoardCatalog.Resolve(id) != null && api.HasI2c && id.Bus.HasValue && id.Slot.HasValue)
                    {
                        try { DeviceLock.Run(DeviceLock.BusKey(id), card.IdentifyController); }
                        catch (Exception ex) { issues.Add($"{id.Name} · {ex.Message}"); }
                    }
                    devices.Add(card);
                }
                catch (Exception ex) { issues.Add(ex.Message); }
            }
        }
        catch (Exception ex) { issues.Add(ex.GetBaseException().Message); }
        return new(devices, issues);
    }

    public static bool FireStormRunning()
    {
        var processes = Process.GetProcessesByName("FireStorm");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    public static Guid? AutomaticTarget(ProfileLibrary profiles)
    {
        var names = profiles.Rules.Where(rule => rule.Enabled)
            .Select(rule => Path.GetFileNameWithoutExtension(rule.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return profiles.AutomaticTarget(_ => false);
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = Process.GetProcesses();
        try
        {
            foreach (var process in candidates)
            {
                try
                {
                    if (names.Contains(process.ProcessName) && process.MainModule?.FileName is { } path) running.Add(path);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            return profiles.AutomaticTarget(running.Contains);
        }
        finally { foreach (var process in candidates) process.Dispose(); }
    }
}

internal sealed class WindowsDevice(NvApi api, nint handle, DeviceIdentity id) : IStormDevice
{
    private readonly Lazy<nint> performanceDevice = new(() => Nvml.Bind(id));
    private readonly Lazy<Nvml.Controls?> controls = new(() => Nvml.Probe(id));
    public ITuningControl? Tuning => BoardCatalog.Verified(Identity)?.AllowTuning == true ? controls.Value : null;
    public IFanControl? FanControl => BoardCatalog.Verified(Identity) is { AllowCooling: true } board &&
        controls.Value?.Fans is { } fans && fans.Limits.Count == board.FanChannels ? fans : null;
    public DeviceIdentity Identity { get; private set; } = id;
    private ILightingController? lighting;
    private long lastEnvelope;
    private ILightingController Lighting => lighting ?? throw new NotSupportedException("缺少匹配的灯控器。");

    internal string IdentifyController()
    {
        ILightingController candidate = BoardCatalog.Resolve(Identity)?.Controller switch
        {
            "N515C-1007" => new N515cLighting(api, handle),
            _ => throw new NotSupportedException("此板卡未登记灯控协议。")
        };
        Identity = Identity with { Controller = candidate.Identify() };
        if (Identity.HasLighting) lighting = candidate;
        return Identity.Controller;
    }

    public Telemetry Sample() => api.Sample(handle) with { Performance = Nvml.Sample(performanceDevice.Value) };
    public void CheckWriteAccess(bool lighting, bool streaming = false)
    {
        if (DeviceCatalog.FireStormRunning())
            throw new InvalidOperationException("FireStorm 正在运行，暂停控制操作。");
        if (BoardCatalog.Verified(Identity) == null) throw new NotSupportedException("设备未登记。");
        var live = api.Describe(handle);
        // Check the GPU on every request. Re-identify the controller on first use,
        // after an error or an idle gap, without a 100 ms I²C selector per audio sample.
        var verifyController = !streaming || lastEnvelope == 0 || Environment.TickCount64 - lastEnvelope >= 1000;
        if (live.Bus == null || live.Slot == null || live.Driver != Identity.Driver ||
            (live with { Controller = Identity.Controller }).Key != Identity.Key ||
            (lighting && verifyController && Lighting.Identify() != Identity.Controller))
        {
            lastEnvelope = 0;
            throw new IOException("设备、驱动或控制器已变化，请重新检测。");
        }
    }
    public ZoneRecord ReadZone(ZoneKey key) => Lighting.ReadZone(key);
    public void WriteZone(ZoneRecord record) => Lighting.WriteZone(record);
    public void SetPower(bool enabled) => Lighting.SetPower(enabled);
    public void RequestBank(byte bank) => Lighting.RequestBank(bank);
    public void SendEnvelope(byte level)
    {
        lastEnvelope = 0;
        Lighting.SendEnvelope(level);
        lastEnvelope = Environment.TickCount64;
    }
}
