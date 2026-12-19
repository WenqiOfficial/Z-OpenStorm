using System.Diagnostics;
using System.Text;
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
    public ITuningControl? Tuning => controls.Value;
    public IFanControl? FanControl => controls.Value?.Fans;
    public DeviceIdentity Identity { get; private set; } = id;
    internal string IdentifyController()
    {
        var raw = ReadSelected([0xa0, 0xf1, 0, 0, 0, 0, 0, 0], 100);
        var end = Array.IndexOf(raw, (byte)0);
        var text = Encoding.ASCII.GetString(raw, 0, end >= 0 ? end : raw.Length);
        Identity = Identity with { Controller = text.All(c => c is >= ' ' and <= '~') ? text : "" };
        return Identity.Controller;
    }
    private void RequireProfile()
    {
        if (!Identity.HasLighting) throw new NotSupportedException("缺少匹配的板卡或控制器身份。");
    }
    public Telemetry Sample() => api.Sample(handle) with { Performance = Nvml.Sample(performanceDevice.Value) };
    public ZoneRecord ReadZone(ZoneKey key)
    {
        RequireProfile();
        return new(key, Convert.ToHexString(ReadSelected(key.Selector(), 50)));
    }
    private byte[] ReadSelected(byte[] selector, int settleMs)
    {
        // A transient NACK can affect either half. Repeat the whole read selection under the device mutex.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                api.Transfer(handle, false, null, selector);
                Thread.Sleep(settleMs);
                var bytes = new byte[32];
                api.Transfer(handle, true, 0xA0, bytes);
                return bytes;
            }
            catch (NvApiException ex) when (ex.Status == -1 && attempt < 3) { Thread.Sleep(150 * attempt); }
        }
    }
    public void WriteZone(ZoneRecord record)
    {
        RequireProfile();
        api.Transfer(handle, false, 0xa0, record.Frame());
    }
    public void SetPower(bool enabled)
    {
        RequireProfile();
        var frame = new byte[30];
        frame[0] = enabled ? (byte)1 : (byte)0;
        api.Transfer(handle, false, 0xa0, frame);
    }
    public void RequestBank(byte bank)
    {
        RequireProfile();
        if (bank > 1) throw new ArgumentOutOfRangeException(nameof(bank));
        api.Transfer(handle, false, 0xa2, [bank]);
    }
    public void SendEnvelope(byte level)
    {
        RequireProfile();
        if (level > 100) throw new ArgumentOutOfRangeException(nameof(level));
        api.Transfer(handle, false, 0xa3, [level], 3);
    }
}
