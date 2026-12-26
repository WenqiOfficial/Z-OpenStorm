namespace ZOpenStorm.Core;

internal sealed record ParameterChange(TuningRange Before, int Target);
internal sealed record ControlJournal(int Version, Guid Operation, string Device, string Driver,
    ParameterChange[] Parameters, int Attempted, FanSchedule[]? Previous, FanSchedule[]? Requested,
    ChangeJournal? Lighting);

public sealed partial class DeviceSession
{
    public FanSchedule[] CaptureCooling()
    {
        var fans = Fans ?? throw new NotSupportedException("当前设备无法设置风扇。");
        if (fans is not IFanStateSource source) return fans.Capture();
        var states = source.ReadStates();
        if (states.Length != fans.Limits.Count ||
            states.Any(s => s.Ownership is not (FanOwnership.LocalManual or FanOwnership.DriverAutomatic)))
            throw new InvalidOperationException("部分通道由外部控制或状态未知，无法确认完整散热方案。");
        return states.Select(s => s.Schedule).OfType<FanSchedule>().ToArray();
    }

    public ZoneRecord[] ApplyProfile(LightingProfile profile)
    {
        profile.Validate(Identity.Key);
        if (!profile.HasControls) return Change(profile.Target);
        return Mutate(() =>
        {
            EnsureReady();
            var ranges = profile.Tuning.Length == 0 ? [] : Tuning();
            var changes = profile.Tuning.Select(value =>
            {
                var before = ranges.SingleOrDefault(r => r.Parameter == value.Parameter)
                    ?? throw new InvalidOperationException("方案包含驱动未提供的参数。");
                return (before, value.Value);
            }).ToArray();
            return ExecuteControls(profile, changes);
        });
    }

    public void SetCooling(uint channel, IReadOnlyList<CurvePoint> points) => Mutate(() =>
    {
        var fans = Fans ?? throw new NotSupportedException("当前设备无法设置风扇。");
        if (channel >= fans.Limits.Count) throw new ArgumentOutOfRangeException(nameof(channel));
        if (Identity.Key != store.DeviceKey) throw new InvalidDataException("当前设备与会话存储不匹配。");
        if (points.Count == 0)
        {
            // Explicitly giving control back must remain possible during recovery.
            fans.RestoreAutomatic(channel);
            if (fans is IFanPolicyReader reader && !reader.IsAutomatic(channel))
                throw new IOException("风扇自动交还未确认。");
            return true;
        }
        ExecuteControls(null, [], new(channel, [.. points]));
        return true;
    });

    // Serialize plans without holding the lighting bus while entering the fan controller.
    private ZoneRecord[] ExecuteControls(LightingProfile? profile,
        IReadOnlyList<(TuningRange Before, int Target)> changes, FanSchedule? single = null)
    {
        EnsureReady();
        var operation = Guid.NewGuid();
        var lights = profile?.HasLighting == true ? Locked(() => Prepare(profile.Target, operation)) : null;
        var parameters = changes.Select(c => new ParameterChange(c.Before, c.Target)).ToArray();
        var fans = single == null && profile?.Cooling == null ? null :
            Fans ?? throw new NotSupportedException("当前设备无法设置风扇。");
        var previous = single == null ? (fans == null ? null : CaptureCooling()) : fans!.Capture();
        var requested = single == null ? profile?.Cooling :
            previous!.Where(s => s.Channel != single.Channel).Append(single).ToArray();
        var plan = new ControlJournal(1, operation, Identity.Key, Identity.Driver, parameters, 0,
            previous, requested, null);
        ValidatePlan(plan);
        Locked(() =>
        {
            CheckAccess(false);
            VerifyParameters(parameters, original: true);
            return true;
        });
        store.Save("controls", plan);
        try
        {
            if (fans != null) ApplyCooling(fans, previous!, requested!);
            var result = Locked(() =>
            {
                for (int i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    if (parameter.Before.Current == parameter.Target) continue;
                    CheckAccess(false);
                    plan = plan with { Attempted = i + 1 };
                    store.Save("controls", plan);
                    device.Tuning!.Apply(parameter.Before, parameter.Target);
                }
                VerifyParameters(parameters, original: false);
                if (lights == null) return Array.Empty<ZoneRecord>();
                CheckAccess(true);
                var live = ReadAll();
                if (!SameRecords(live, lights.Before.Records))
                    throw new IOException("方案应用期间灯光已变化，已停止写入。");
                if (SameRecords(live, lights.Desired.Records)) return live;
                var journal = lights with { Before = Capture(live) };
                plan = plan with { Lighting = journal };
                store.Save("controls", plan);
                return Commit(journal);
            });
            if (fans != null) VerifyCooling(fans, requested!, previous!);
            if (lights != null) Locked(() => { VerifyParameters(parameters, original: false); return true; });
            store.ClearControls();
            return result;
        }
        catch (Exception failure)
        {
            try { Rollback(plan); }
            catch (Exception recovery)
            {
                throw new IOException($"{failure.Message} 恢复未确认，自动操作已暂停。{recovery.Message}");
            }
            throw;
        }
    }

    private void ValidatePlan(ControlJournal plan)
    {
        if (plan.Version != 1 || plan.Operation == Guid.Empty || plan.Device != Identity.Key ||
            plan.Driver != Identity.Driver || plan.Parameters == null || plan.Attempted < 0 ||
            plan.Attempted > plan.Parameters.Length ||
            plan.Parameters.Any(p => p?.Before == null || !Enum.IsDefined(p.Before.Parameter) ||
                p.Before.Minimum >= p.Before.Maximum || p.Target < p.Before.Minimum || p.Target > p.Before.Maximum ||
                p.Before.Current < p.Before.Minimum || p.Before.Current > p.Before.Maximum) ||
            plan.Parameters.DistinctBy(p => p.Before.Parameter).Count() != plan.Parameters.Length ||
            (plan.Previous == null) != (plan.Requested == null))
            throw new InvalidDataException("控制记录的版本、设备、驱动或参数无效。");
        if (plan.Lighting is { } lighting)
        {
            if (lighting.Operation != plan.Operation || lighting.Complete)
                throw new InvalidDataException("控制记录与灯光事务不一致。");
            ValidateWriteSet(Validate(lighting.Before), Validate(lighting.Desired));
        }
        if (plan.Previous == null) return;
        var limits = Fans?.Limits ?? throw new NotSupportedException("当前设备无法核实风扇策略。");
        foreach (var schedules in new[] { plan.Previous, plan.Requested! })
        {
            if (schedules.Any(s => s == null) || schedules.DistinctBy(s => s.Channel).Count() != schedules.Length)
                throw new InvalidDataException("风扇通道无效。");
            foreach (var schedule in schedules) schedule.Validate(limits);
        }
    }

    private void VerifyParameters(ParameterChange[] changes, bool original)
    {
        if (changes.Length == 0) return;
        var ranges = device.Tuning?.Read() ?? [];
        foreach (var change in changes)
        {
            var expected = original ? change.Before : change.Before with { Current = change.Target };
            if (!ranges.Contains(expected))
                throw new IOException($"{expected.Parameter} 的值或调节范围未确认。");
        }
    }

    private static void ApplyCooling(IFanControl fans, FanSchedule[] active, FanSchedule[] target)
    {
        foreach (var schedule in target)
        {
            var existing = active.FirstOrDefault(item => item.Channel == schedule.Channel);
            if (existing == null || !existing.Points.SequenceEqual(schedule.Points))
                fans.SetCurve(schedule.Channel, schedule.Points);
        }
        foreach (var previous in active)
            if (!target.Any(item => item.Channel == previous.Channel)) fans.RestoreAutomatic(previous.Channel);
        VerifyCooling(fans, target, active);
    }

    private static void VerifyCooling(IFanControl fans, FanSchedule[] target, FanSchedule[] previous)
    {
        var live = fans.Capture();
        if (live.Length != target.Length || target.Any(s =>
            !live.Any(r => r.Channel == s.Channel && r.Points.SequenceEqual(s.Points))))
            throw new IOException("散热计划与回读不符。");
        if (fans is not IFanPolicyReader reader) return;
        foreach (var channel in previous.Concat(target).Select(s => s.Channel).Distinct())
            if (reader.IsAutomatic(channel) == target.Any(s => s.Channel == channel))
                throw new IOException($"风扇 {channel + 1} 策略与请求不符。");
    }

    public void RecoverControls(bool keepDriverAutomatic = false) => Mutate(() =>
    {
        store.CheckJournalPaths();
        var plan = store.Load<ControlJournal>("controls") ?? throw new InvalidOperationException("没有待恢复的控制操作。");
        ValidatePlan(plan);
        Rollback(plan, keepDriverAutomatic);
        return true;
    });

    private void Rollback(ControlJournal plan, bool keepDriverAutomatic = false)
    {
        var errors = new List<string>();
        void Attempt(string label, Action action)
        {
            try { action(); }
            catch (Exception error) { errors.Add($"{label} · {error.Message}"); }
        }

        if (plan.Device != Identity.Key || plan.Device != store.DeviceKey || plan.Driver != Identity.Driver)
            throw new InvalidDataException("设备或驱动已变化，禁止重放控制记录。");
        if (plan.Previous != null)
            Attempt("散热", () => RestoreCooling(plan.Previous, plan.Requested!, keepDriverAutomatic));

        Locked(() =>
        {
            foreach (var change in plan.Parameters.Take(plan.Attempted).Reverse())
            {
                if (change.Target == change.Before.Current) continue;
                Attempt(change.Before.Parameter.ToString(), () =>
                {
                    var tuning = device.Tuning ?? throw new NotSupportedException("驱动调节接口不可用。");
                    var live = tuning.Read().Single(r => r.Parameter == change.Before.Parameter);
                    if (live == change.Before) return;
                    if (live != change.Before with { Current = change.Target })
                        throw new IOException("外部值或范围已变化，未覆盖。");
                    CheckAccess(false);
                    tuning.Apply(live, change.Before.Current);
                });
            }
            Attempt("性能终态", () => VerifyParameters(plan.Parameters.Take(plan.Attempted).ToArray(), original: true));
            if (plan.Lighting is { } lighting)
                Attempt("灯光", () =>
                {
                    if (store.Load<ChangeJournal>("change") is { } journal && journal.Operation == plan.Operation)
                    {
                        if (!SameRecords(Validate(journal.Before), lighting.Before.Records) ||
                            !SameRecords(Validate(journal.Desired), lighting.Desired.Records))
                            throw new InvalidDataException("灯光恢复记录与本次操作不一致。");
                        UndoLighting(journal);
                    }
                    else if (!SameRecords(ReadAll(), lighting.Before.Records))
                        throw new IOException("未找到匹配的灯光日志，当前状态无法确认。");
                });
            return true;
        });
        if (errors.Count > 0) throw new IOException(string.Join(" · ", errors));
        store.ClearControls();
    }

    private void RestoreCooling(FanSchedule[] previous, FanSchedule[] requested, bool keepDriverAutomatic)
    {
        var fans = Fans ?? throw new NotSupportedException("散热接口不可用。");
        var live = fans.Capture();
        foreach (var channel in previous.Concat(requested).Select(s => s.Channel).Distinct())
        {
            var before = previous.SingleOrDefault(s => s.Channel == channel);
            var target = requested.SingleOrDefault(s => s.Channel == channel);
            var current = live.SingleOrDefault(s => s.Channel == channel);
            // A watchdog or a restart may have returned this channel to the driver.
            // Never re-engage manual control just to replay an old curve.
            if (current == null)
            {
                if (fans is IFanPolicyReader reader && !reader.IsAutomatic(channel))
                    throw new IOException($"风扇 {channel + 1} 的控制权未知，未接管。");
                continue;
            }
            if (before != null && current.Points.SequenceEqual(before.Points)) continue;
            if (target == null || !current.Points.SequenceEqual(target.Points))
                throw new IOException($"风扇 {channel + 1} 的策略已由其他操作修改。");
            if (before == null) fans.RestoreAutomatic(channel);
            else
            {
                Locked(() => { CheckAccess(false); return true; });
                if (fans is not IFanStateSource owner)
                    throw new IOException("无法复核控制权，未重新接管风扇。");
                owner.RestoreOwnedCurve(target, before);
            }
        }
        var restored = fans.Capture();
        foreach (var schedule in restored)
            if (!previous.Any(s => s.Channel == schedule.Channel && s.Points.SequenceEqual(schedule.Points)))
                throw new IOException($"风扇 {schedule.Channel + 1} 的散热策略未恢复。");
        VerifyCooling(fans, restored, requested.Concat(previous).ToArray());
        if (restored.Length != previous.Length && !keepDriverAutomatic)
            throw new IOException("风扇已交还驱动，未恢复原手动曲线。请核对并确认保留自动模式。");
    }
}
