using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

internal sealed unsafe partial class Nvml
{
    private sealed class FanController : IFanControl
    {
        private readonly delegate* unmanaged[Cdecl]<nint, uint, int> restore;
        private readonly delegate* unmanaged[Cdecl]<nint, uint, uint, int> set;
        private readonly delegate* unmanaged[Cdecl]<nint, uint, uint*, int> policy, temperature;
        private readonly nint device;
        private readonly string key;
        private readonly object gate = new();
        private readonly Dictionary<uint, CurvePoint[]> schedules = [];
        private readonly Dictionary<uint, int> last = [];
        private readonly Timer timer;
        private volatile string status = "";
        private bool disposed;
        private bool recovering;
        public bool Active { get { lock (gate) return schedules.Count > 0; } }
        public string Status => status;
        public FanLimits Limits { get; }

        private FanController(Nvml api, nint device, DeviceIdentity id, FanLimits limits)
        {
            this.device = device;
            key = DeviceLock.BusKey(id);
            Limits = limits;
            restore = (delegate* unmanaged[Cdecl]<nint, uint, int>)api.Export("SetDefaultFanSpeed_v2");
            set = (delegate* unmanaged[Cdecl]<nint, uint, uint, int>)api.Export("SetFanSpeed_v2");
            policy = (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)api.Export("GetFanControlPolicy_v2");
            temperature = (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)api.Export("GetTemperature");
            timer = new Timer(Tick);
        }

        public static FanController? TryCreate(Nvml api, nint device, DeviceIdentity id)
        {
            var count = (delegate* unmanaged[Cdecl]<nint, uint*, int>)api.Export("GetNumFans");
            var range = (delegate* unmanaged[Cdecl]<nint, uint*, uint*, int>)api.Export("GetMinMaxFanSpeed");
            uint fans = 0, min = 0, max = 0;
            if (count == null || range == null || count(device, &fans) != 0 || fans is 0 or > 32 ||
                range(device, &min, &max) != 0 || min >= max || max > 100) return null;
            var control = new FanController(api, device, id, new((int)fans, (int)min, (int)max));
            if (control.restore == null || control.set == null || control.policy == null || control.temperature == null)
                return null;
            uint value = 0;
            for (uint i = 0; i < fans; i++)
                if (control.policy(device, i, &value) != 0) return null;
            return control.temperature(device, 0, &value) == 0 ? control : null;
        }

        public void SetDuty(uint channel, int percent) => SetCurve(channel, [new(0, percent)]);

        public FanSchedule[] Capture()
        {
            lock (gate)
            {
                if (recovering) throw new InvalidOperationException("正在恢复自动散热。");
                return schedules.OrderBy(item => item.Key)
                    .Select(item => new FanSchedule(item.Key, [.. item.Value])).ToArray();
            }
        }

        public void SetCurve(uint channel, IReadOnlyList<CurvePoint> points)
        {
            if (channel >= Limits.Count || points.Count == 0) throw new ArgumentOutOfRangeException(nameof(channel));
            var curve = points.ToArray();
            for (int i = 0; i < curve.Length; i++)
            {
                var point = curve[i];
                if (point.Celsius is < 0 or > 100 || point.DutyPercent < Limits.MinPercent ||
                    point.DutyPercent > Limits.MaxPercent || (i > 0 && (point.Celsius <= curve[i-1].Celsius ||
                    point.DutyPercent < curve[i-1].DutyPercent)))
                    throw new ArgumentException("温度应递增，转速应保持或升高。");
            }
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (recovering) throw new InvalidOperationException("正在恢复自动散热。");
                DeviceLock.Run(key, () =>
                {
                    if (DeviceCatalog.FireStormRunning()) throw new InvalidOperationException("请先退出 FireStorm。");
                    var temp = ReadTemperature();
                    if (temp >= 85) throw new InvalidOperationException("GPU 温度过高，保留自动散热。");
                    uint current = 0;
                    Check(policy(device, channel, &current));
                    if (current != 0 && !schedules.ContainsKey(channel))
                        throw new InvalidOperationException("该风扇已由其他程序控制。");
                    schedules[channel] = curve;
                    try { Update(channel, curve, temp); }
                    catch
                    {
                        recovering = true;
                        timer.Change(1000, Timeout.Infinite);
                        RestoreAll();
                        recovering = schedules.Count > 0;
                        throw;
                    }
                    status = "";
                    return true;
                });
                timer.Change(1000, Timeout.Infinite);
            }
        }

        private int ReadTemperature()
        {
            uint value = 0;
            Check(temperature(device, 0, &value));
            if (value is 0 or > 125) throw new IOException("GPU 温度无效。");
            return (int)value;
        }

        private void Update(uint channel, CurvePoint[] points, int temp)
        {
            int duty = points[^1].DutyPercent;
            if (temp <= points[0].Celsius) duty = points[0].DutyPercent;
            else for (int i = 1; i < points.Length; i++)
            {
                var left = points[i-1];
                var right = points[i];
                if (temp > right.Celsius) continue;
                var ratio = (temp-left.Celsius)/(double)(right.Celsius-left.Celsius);
                duty = (int)Math.Ceiling(double.Lerp(left.DutyPercent, right.DutyPercent, ratio));
                break;
            }
            if (temp >= 80) duty = Limits.MaxPercent;
            if (last.GetValueOrDefault(channel, -1) == duty) return;
            Check(set(device, channel, (uint)duty));
            uint mode = 0;
            Check(policy(device, channel, &mode));
            if (mode != 1) throw new IOException("驱动未确认手动风扇策略。");
            last[channel] = duty;
        }

        private void Tick(object? state)
        {
            lock (gate)
            {
                if (disposed || schedules.Count == 0) return;
                if (recovering)
                {
                    RestoreAll();
                    recovering = schedules.Count > 0;
                    if (recovering) timer.Change(1000, Timeout.Infinite);
                    return;
                }
                try
                {
                    DeviceLock.Run(key, () =>
                    {
                        var temp = ReadTemperature();
                        if (temp >= 85 || DeviceCatalog.FireStormRunning())
                            throw new InvalidOperationException("温度过高或 FireStorm 已启动。");
                        foreach (var (channel, curve) in schedules) Update(channel, curve, temp);
                        return true;
                    });
                }
                catch (Exception ex)
                {
                    status = ex.Message;
                    RestoreAll();
                    recovering = schedules.Count > 0;
                }
                if (schedules.Count > 0) timer.Change(1000, Timeout.Infinite);
            }
        }

        private void Restore(uint channel)
        {
            Check(restore(device, channel));
            uint mode = 0;
            Check(policy(device, channel, &mode));
            if (mode != 0) throw new IOException("驱动未确认恢复自动散热。");
            last.Remove(channel);
            schedules.Remove(channel);
            if (schedules.Count == 0) recovering = false;
        }

        private void RestoreAll()
        {
            foreach (uint channel in schedules.Keys.ToArray())
            {
                try { RestoreAutomatic(channel); }
                catch (Exception ex) { status = ex.Message; }
            }
        }

        public void RestoreAutomatic(uint channel)
        {
            lock (gate)
            {
                if (channel >= Limits.Count) throw new ArgumentOutOfRangeException(nameof(channel));
                DeviceLock.Run(key, () => { Restore(channel); return true; });
            }
        }

        public void ReleaseControl()
        {
            lock (gate)
            {
                RestoreAll();
                if (schedules.Count > 0)
                {
                    recovering = true;
                    timer.Change(1000, Timeout.Infinite);
                    throw new IOException(status);
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                ReleaseControl();
                timer.Dispose();
                disposed = true;
            }
        }
    }
}
