using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

// Long I²C transactions must not delay temperature checks or emergency release.
internal sealed class FanLock(DeviceIdentity id)
{
    private readonly string key = "fans-" + DeviceLock.BusKey(id);

    public void Run(Action action) =>
        DeviceLock.Run(key, () => { action(); return true; }, timeoutMs: 250);
}

internal sealed unsafe partial class Nvml
{
    private sealed class FanController : IFanDriver
    {
        private readonly delegate* unmanaged[Cdecl]<nint, uint, int> restore;
        private readonly delegate* unmanaged[Cdecl]<nint, uint, uint, int> set;
        private readonly delegate* unmanaged[Cdecl]<nint, uint, uint*, int> policy, temperature, target;
        private readonly nint device;
        private readonly FanLock fanLock;

        private FanController(Nvml api, nint device, DeviceIdentity id)
        {
            this.device = device;
            fanLock = new(id);
            restore = (delegate* unmanaged[Cdecl]<nint, uint, int>)api.Export("SetDefaultFanSpeed_v2");
            set = (delegate* unmanaged[Cdecl]<nint, uint, uint, int>)api.Export("SetFanSpeed_v2");
            policy = (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)api.Export("GetFanControlPolicy_v2");
            temperature = (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)api.Export("GetTemperature");
            // NVML Device Queries: nvmlDeviceGetTargetFanSpeed(device, unsigned int fan, unsigned int *targetSpeed).
            // GetFanSpeed_v2 and NVAPI sensor duty/RPM cannot verify this target.
            target = (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)api.Export("GetTargetFanSpeed");
        }

        public static IFanControl? TryCreate(Nvml api, nint device, DeviceIdentity id)
        {
            var count = (delegate* unmanaged[Cdecl]<nint, uint*, int>)api.Export("GetNumFans");
            var range = (delegate* unmanaged[Cdecl]<nint, uint*, uint*, int>)api.Export("GetMinMaxFanSpeed");
            uint fans = 0, min = 0, max = 0;
            if (count == null || range == null || count(device, &fans) != 0 || fans is 0 or > 32 ||
                range(device, &min, &max) != 0 || min >= max || max > 100) return null;
            var driver = new FanController(api, device, id);
            if (driver.restore == null || driver.set == null || driver.policy == null || driver.temperature == null)
                return null;
            // Query support can differ per fan. Probe again on every read and before taking control.
            return new FanSupervisor(driver, new((int)fans, (int)min, (int)max));
        }

        public void RunLocked(Action action) => fanLock.Run(action);

        public bool FireStormRunning() => DeviceCatalog.FireStormRunning();

        private static void CheckRead(int result)
        {
            if (result != 0) throw new IOException($"NVIDIA 驱动查询失败（NVML {result}）。");
        }

        public uint ReadTemperature()
        {
            uint value = 0;
            CheckRead(temperature(device, 0, &value));
            return value;
        }

        public uint ReadPolicy(uint channel)
        {
            uint value = uint.MaxValue;
            CheckRead(policy(device, channel, &value));
            return value;
        }

        public uint? ReadTarget(uint channel)
        {
            if (target == null) return null;
            uint value = uint.MaxValue;
            CheckRead(target(device, channel, &value));
            return value;
        }

        public void Set(uint channel, int duty) => Check(set(device, channel, (uint)duty));
        public void Restore(uint channel) => Check(restore(device, channel));
    }
}
