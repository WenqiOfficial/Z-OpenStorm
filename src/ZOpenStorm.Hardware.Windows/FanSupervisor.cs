using System.Runtime.CompilerServices;
using ZOpenStorm.Core;

[assembly: InternalsVisibleTo("ZOpenStorm.Tests")]

namespace ZOpenStorm.Hardware.Windows;

internal interface IFanDriver
{
    void RunLocked(Action action);
    bool FireStormRunning();
    uint ReadTemperature();
    uint ReadPolicy(uint channel);
    uint? ReadTarget(uint channel);
    void Set(uint channel, int duty);
    void Restore(uint channel);
}

internal sealed class FanSupervisor : IFanControl, IFanStateSource
{
    // A failed write may have taken effect. Only the previous and attempted targets
    // are attributable to us until the first conclusive read.
    private sealed class Claim(CurvePoint[] curve, int target, int? previous)
    {
        public CurvePoint[] Curve = curve;
        public int Target = target;
        public int? Previous = previous;
        public string? Recovery;
    }

    private readonly record struct Reading(FanPolicy Policy, int? Target, string Error);
    private readonly IFanDriver driver;
    private readonly TimeProvider clock;
    private readonly ITimer timer;
    private readonly object gate = new();
    private readonly Dictionary<uint, Claim> claims = [];
    private readonly Dictionary<uint, string> alerts = [];
    private volatile string status = "";
    private bool disposed, armed;

    public FanLimits Limits { get; }
    public bool Active { get { lock (gate) return claims.Count != 0; } }
    public string Status => status;

    public FanSupervisor(IFanDriver driver, FanLimits limits, TimeProvider? clock = null)
    {
        this.driver = driver;
        Limits = limits;
        this.clock = clock ?? TimeProvider.System;
        timer = this.clock.CreateTimer(Tick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void Locked(Action action)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            bool entered = false;
            try
            {
                driver.RunLocked(() => { entered = true; action(); });
            }
            catch (Exception ex) when (!entered)
            {
                // Do not wait for another mutex timeout or try to release outside the lock.
                RequestRelease($"无法取得风扇锁 · {ex.Message}");
                throw;
            }
            finally
            {
                status = string.Join(" · ", alerts.OrderBy(a => a.Key).Select(a => $"风扇 {a.Key + 1} {a.Value}"));
                // Reads and repeated edits must never push back a scheduled safety check.
                if (!armed && claims.Count > 0)
                    armed = timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
            }
        }
    }

    private Reading Read(uint channel)
    {
        FanPolicy policy = FanPolicy.Unknown;
        int? target = null;
        string error = "";
        try
        {
            var raw = driver.ReadPolicy(channel);
            policy = raw switch { 0 => FanPolicy.Automatic, 1 => FanPolicy.Manual, _ => FanPolicy.Unknown };
            if (policy == FanPolicy.Unknown) error = $"未知策略 {raw}。";
        }
        catch (Exception ex) { error = $"策略读取失败 · {ex.Message}"; }
        try
        {
            var value = driver.ReadTarget(channel);
            if (value is <= 100) target = (int)value.Value;
            else error += value == null ? "驱动目标无法验证。" : $"驱动目标无效（{value}%）。";
        }
        catch (Exception ex) { error += $"驱动目标读取失败 · {ex.Message}"; }
        return new(policy, target, error);
    }

    private void Pending(uint channel, string reason)
    {
        var claim = claims[channel];
        claim.Recovery ??= reason;
        alerts[channel] = $"自动交还待确认 · {reason}";
    }

    private void RequestRelease(string reason)
    {
        foreach (uint channel in claims.Keys) Pending(channel, reason);
    }

    // External control changes invalidate the claim, including its cached duty.
    // An uncertain read suspends writes but must not abandon responsibility for recovery.
    private Claim? Reconcile(uint channel, Reading reading)
    {
        if (!claims.TryGetValue(channel, out var claim)) return null;
        if (reading.Policy == FanPolicy.Automatic)
        {
            claims.Remove(channel);
            if (claim.Recovery == "") alerts.Remove(channel);
            else alerts[channel] = claim.Recovery == null ? "已由外部切回自动，已停止调速。" :
                $"已确认驱动自动 · {claim.Recovery}";
            return null;
        }
        if (reading.Policy == FanPolicy.Unknown || reading.Target == null)
        {
            Pending(channel, reading.Error);
            return claim;
        }
        if (reading.Target != claim.Target && reading.Target != claim.Previous)
        {
            claims.Remove(channel);
            alerts[channel] = $"驱动目标从 {claim.Target}% 变为 {reading.Target}%，已停止调速，未覆盖外部设置。";
            return null;
        }
        claim.Target = reading.Target.Value;
        claim.Previous = null;
        return claim;
    }

    private FanChannelState Inspect(uint channel)
    {
        var reading = Read(channel);
        var claim = Reconcile(channel, reading);
        FanOwnership ownership = claim != null
            ? claim.Recovery == null ? FanOwnership.LocalManual : FanOwnership.RecoveryPending
            : reading.Policy switch
            {
                FanPolicy.Automatic => FanOwnership.DriverAutomatic,
                FanPolicy.Manual => FanOwnership.ExternalManual,
                _ => FanOwnership.Unknown
            };
        var schedule = ownership == FanOwnership.LocalManual ? new FanSchedule(channel, [.. claim!.Curve]) : null;
        return new(channel, ownership, reading.Policy, reading.Target, clock.GetUtcNow(), schedule, reading.Error);
    }

    public FanChannelState[] ReadStates()
    {
        var states = new FanChannelState[Limits.Count];
        Locked(() =>
        {
            for (uint i = 0; i < states.Length; i++) states[i] = Inspect(i);
        });
        return states;
    }

    public bool IsAutomatic(uint channel)
    {
        ValidateChannel(channel);
        FanChannelState state = null!;
        Locked(() => state = Inspect(channel));
        return state.Policy switch
        {
            FanPolicy.Automatic => true,
            FanPolicy.Manual => false,
            _ => throw new IOException(state.Detail)
        };
    }

    public FanSchedule[] Capture()
    {
        var states = ReadStates();
        if (states.Any(s => s.Ownership == FanOwnership.RecoveryPending))
            throw new InvalidOperationException(Status);
        return states.Select(s => s.Schedule).OfType<FanSchedule>().ToArray();
    }

    private void ValidateChannel(uint channel)
    {
        if (channel >= Limits.Count) throw new ArgumentOutOfRangeException(nameof(channel));
    }

    private int SafeTemperature()
    {
        uint value = driver.ReadTemperature();
        if (value is 0 or > 125) throw new IOException("GPU 温度无效。");
        if (value >= 85) throw new InvalidOperationException($"GPU 温度过高（{value} °C）。");
        return (int)value;
    }

    private int Duty(CurvePoint[] points, int temperature)
    {
        if (temperature >= 80) return Limits.MaxPercent;
        if (temperature <= points[0].Celsius) return points[0].DutyPercent;
        for (int i = 1; i < points.Length; i++)
        {
            var left = points[i - 1];
            var right = points[i];
            if (temperature > right.Celsius) continue;
            int span = right.Celsius - left.Celsius;
            int rise = (right.DutyPercent - left.DutyPercent) * (temperature - left.Celsius);
            return left.DutyPercent + (rise + span - 1) / span;
        }
        return points[^1].DutyPercent;
    }

    public void SetDuty(uint channel, int percent) => SetCurve(channel, [new(0, percent)]);

    public void RestoreOwnedCurve(FanSchedule expected, FanSchedule original)
    {
        if (original.Channel != expected.Channel) throw new InvalidDataException("风扇恢复通道不一致。");
        ChangeCurve(original.Channel, original.Points, expected);
    }

    public void SetCurve(uint channel, IReadOnlyList<CurvePoint> points) => ChangeCurve(channel, points, null);

    private void ChangeCurve(uint channel, IReadOnlyList<CurvePoint> points, FanSchedule? expected)
    {
        ValidateChannel(channel);
        var curve = points.ToArray();
        if (curve.Length == 0) throw new ArgumentException("曲线不能为空。", nameof(points));
        for (int i = 0; i < curve.Length; i++)
        {
            var point = curve[i];
            if (point == null || point.Celsius is < 0 or > 100 || point.DutyPercent < Limits.MinPercent ||
                point.DutyPercent > Limits.MaxPercent || (i > 0 && (point.Celsius <= curve[i - 1].Celsius ||
                point.DutyPercent < curve[i - 1].DutyPercent)))
                throw new ArgumentException("温度应递增，转速应保持或升高且在驱动范围内。", nameof(points));
        }

        Locked(() =>
        {
            int temperature;
            try { temperature = SafeTemperature(); }
            catch (Exception ex)
            {
                RestoreAll(ex.Message);
                throw;
            }
            var state = Inspect(channel);
            if (expected != null)
            {
                if (state.Ownership == FanOwnership.DriverAutomatic) return;
                if (state.Schedule == null || !state.Schedule.Points.SequenceEqual(expected.Points))
                    throw new IOException("风扇策略已变化，停止恢复原曲线。");
            }
            if (state.Ownership == FanOwnership.ExternalManual)
                throw new InvalidOperationException("该风扇已由其他程序控制。");
            if (state.Ownership == FanOwnership.RecoveryPending)
                throw new InvalidOperationException(alerts[channel]);
            if (!state.CanSet) throw new IOException(state.Detail);
            string? error = Apply(channel, curve, temperature);
            if (error != null) throw new IOException(error);
        });
    }

    // Only called after reconciling both policy and target under this device lock.
    private string? Apply(uint channel, CurvePoint[] curve, int temperature)
    {
        // A competing controller can start between two fans in the same round.
        // Check even for a cache hit, which still leaves us responsible for cooling.
        try
        {
            if (driver.FireStormRunning()) throw new InvalidOperationException("请先退出 FireStorm。");
        }
        catch (Exception ex)
        {
            RestoreAll(ex.Message);
            throw;
        }

        int duty = Duty(curve, temperature);
        var previous = claims.GetValueOrDefault(channel);
        if (previous?.Target == duty)
        {
            previous.Curve = curve;
            return null;
        }

        var claim = claims[channel] = new(curve, duty, previous?.Target);
        string? error = null;
        try { driver.Set(channel, duty); }
        catch (Exception ex) { error = ex.Message; }
        var after = Read(channel);
        if (error == null && after.Policy == FanPolicy.Manual && after.Target == duty)
        {
            claim.Previous = null;
            alerts.Remove(channel);
            return null;
        }

        error ??= after.Error.Length > 0 ? after.Error : $"驱动未确认手动策略和 {duty}% 目标。";
        Pending(channel, error);
        if (Reconcile(channel, after) != null) Restore(channel);
        return alerts[channel];
    }

    // Always re-read before a release, including retries. A new external manual
    // target must never be overwritten, even during shutdown or overtemperature.
    private bool Restore(uint channel)
    {
        var before = Read(channel);
        var claim = Reconcile(channel, before);
        if (before.Policy == FanPolicy.Automatic) return true;
        if (claim == null || before.Policy != FanPolicy.Manual || before.Target == null) return false;

        string? failure = null;
        try { driver.Restore(channel); }
        catch (Exception ex) { failure = ex.Message; }
        var after = Read(channel);
        Reconcile(channel, after);
        if (after.Policy == FanPolicy.Automatic)
        {
            if (failure != null) alerts[channel] = $"已确认驱动自动 · 交还调用报错 · {failure}";
            return true;
        }
        if (claims.ContainsKey(channel))
            Pending(channel, failure ?? (after.Error.Length > 0 ? after.Error : "驱动仍为手动策略。"));
        return false;
    }

    private void RestoreAll(string reason)
    {
        RequestRelease(reason);
        var failures = new List<string>();
        foreach (uint channel in claims.Keys.ToArray())
            if (!Restore(channel)) failures.Add($"风扇 {channel + 1} {alerts[channel]}");
        if (failures.Count > 0) throw new IOException(string.Join(" · ", failures));
    }

    public void RestoreAutomatic(uint channel)
    {
        ValidateChannel(channel);
        Locked(() =>
        {
            if (!claims.ContainsKey(channel))
            {
                if (Inspect(channel).Policy != FanPolicy.Automatic)
                    throw new InvalidOperationException("无法确认风扇归本程序控制，未覆盖外部策略。");
                return;
            }
            Pending(channel, "");
            if (!Restore(channel)) throw new IOException(alerts[channel]);
        });
    }

    private void Tick(object? state)
    {
        lock (gate)
        {
            armed = false;
            if (disposed || claims.Count == 0) return;
            try
            {
                Locked(() =>
                {
                    int temperature = 0;
                    if (claims.Values.Any(claim => claim.Recovery == null))
                    {
                        try { temperature = SafeTemperature(); }
                        catch (Exception ex) { RequestRelease(ex.Message); }
                    }
                    foreach (uint channel in claims.Keys.ToArray())
                    {
                        if (claims[channel].Recovery != null) Restore(channel);
                        else if (Reconcile(channel, Read(channel)) is { Recovery: null } claim)
                            Apply(channel, claim.Curve, temperature);
                    }
                });
            }
            catch (Exception ex)
            {
                // Locked already armed the next check. Never resume a curve after a failed round.
                if (claims.Values.Any(claim => claim.Recovery == null))
                {
                    RequestRelease(ex.Message);
                    status = $"自动交还待确认 · {ex.Message}";
                }
                else if (status.Length == 0) status = ex.Message;
            }
        }
    }

    public void ReleaseControl()
    {
        lock (gate)
        {
            if (claims.Count > 0) Locked(() => RestoreAll(""));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            ReleaseControl();
            timer.Dispose();
            disposed = true;
        }
    }
}
