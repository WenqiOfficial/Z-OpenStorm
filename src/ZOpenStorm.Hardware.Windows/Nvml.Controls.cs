using System.Runtime.InteropServices;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

internal sealed unsafe partial class Nvml
{
    private readonly nint library;
    private nint Export(string name) => NativeLibrary.TryGetExport(library, "nvmlDevice" + name, out var p) ? p : 0;

    public static Controls? Probe(DeviceIdentity id)
    {
        var device = Bind(id);
        return device == 0 ? null : new Controls(Instance.Value!, device, id);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClockOffset
    {
        public uint Version;
        public int Domain, PState, Value, Minimum, Maximum;
    }

    internal sealed class Controls : ITuningControl
    {
        private readonly nint device;
        private readonly delegate* unmanaged[Cdecl]<nint, ClockOffset*, int> getClock, setClock;
        private readonly delegate* unmanaged[Cdecl]<nint, uint*, uint*, int> powerLimits;
        private readonly delegate* unmanaged[Cdecl]<nint, uint*, int> getPower;
        private readonly delegate* unmanaged[Cdecl]<nint, uint, int> setPower;
        private readonly delegate* unmanaged[Cdecl]<nint, int, int*, int> getTemperature, setTemperature;
        public IFanControl? Fans { get; }

        internal Controls(Nvml api, nint device, DeviceIdentity identity)
        {
            this.device = device;
            getClock = (delegate* unmanaged[Cdecl]<nint, ClockOffset*, int>)api.Export("GetClockOffsets");
            setClock = (delegate* unmanaged[Cdecl]<nint, ClockOffset*, int>)api.Export("SetClockOffsets");
            powerLimits = (delegate* unmanaged[Cdecl]<nint, uint*, uint*, int>)api.Export("GetPowerManagementLimitConstraints");
            getPower = (delegate* unmanaged[Cdecl]<nint, uint*, int>)api.Export("GetPowerManagementLimit");
            setPower = (delegate* unmanaged[Cdecl]<nint, uint, int>)api.Export("SetPowerManagementLimit");
            getTemperature = (delegate* unmanaged[Cdecl]<nint, int, int*, int>)api.Export("GetTemperatureThreshold");
            setTemperature = (delegate* unmanaged[Cdecl]<nint, int, int*, int>)api.Export("SetTemperatureThreshold");
            Fans = FanController.TryCreate(api, device, identity);
        }

        private static ClockOffset Request(TuningParameter parameter) => new()
        {
            Version = (1u << 24) | (uint)sizeof(ClockOffset),
            Domain = parameter == TuningParameter.CoreOffset ? 0 : 2, PState = 0
        };

        public TuningRange[] Read()
        {
            var ranges = new List<TuningRange>();
            if (getClock != null && setClock != null)
            {
                foreach (var parameter in new[] { TuningParameter.CoreOffset, TuningParameter.MemoryOffset })
                {
                    var info = Request(parameter);
                    if (getClock(device, &info) == 0 && info.Minimum < info.Maximum &&
                        info.Minimum <= info.Value && info.Value <= info.Maximum)
                        ranges.Add(new(parameter, info.Minimum, info.Maximum, info.Value));
                }
            }
            uint min = 0, max = 0, current = 0;
            if (powerLimits != null && getPower != null && setPower != null &&
                powerLimits(device, &min, &max) == 0 && getPower(device, &current) == 0 &&
                min > 0 && min < max && max <= int.MaxValue && current >= min && current <= max)
                ranges.Add(new(TuningParameter.PowerLimit, (int)min, (int)max, (int)current));
            int low = 0, high = 0, temperature = 0;
            if (getTemperature != null && setTemperature != null && getTemperature(device, 4, &low) == 0 &&
                getTemperature(device, 5, &temperature) == 0 && getTemperature(device, 6, &high) == 0 &&
                low < high && temperature >= low && temperature <= high)
                ranges.Add(new(TuningParameter.AcousticThreshold, low, high, temperature));
            return ranges.ToArray();
        }

        public void Apply(TuningRange expected, int value)
        {
            if (DeviceCatalog.FireStormRunning()) throw new InvalidOperationException("请先退出 FireStorm。");
            if (!Read().Contains(expected)) throw new InvalidOperationException("驱动参数已变化，请重新检测。");
            if (value < expected.Minimum || value > expected.Maximum) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == expected.Current) return;
            Set(expected.Parameter, value);
            if (Read().Contains(expected with { Current = value })) return;
            // DeviceSession owns rollback, including the item whose write may have committed.
            throw new IOException("参数写入后回读不符。");
        }

        private void Set(TuningParameter parameter, int value)
        {
            var info = Request(parameter);
            info.Value = value;
            int status = parameter switch
            {
                TuningParameter.PowerLimit => setPower(device, (uint)value),
                TuningParameter.AcousticThreshold => setTemperature(device, 5, &value),
                _ => setClock(device, &info)
            };
            Check(status);
        }
    }

    private static void Check(int result)
    {
        if (result == 4) throw new UnauthorizedAccessException("NVIDIA 驱动拒绝写入，请检查管理员权限。");
        if (result != 0) throw new IOException($"NVIDIA 驱动操作失败（NVML {result}）。");
    }
}
