namespace ZOpenStorm.Core;

public sealed class DeviceSession(IStormDevice device, LocalStore store)
{
    private Telemetry? latest;
    public DeviceIdentity Identity => device.Identity;
    public IFanControl? Fans => device.FanControl;
    public TuningRange[] Tuning() => Locked(() => device.Tuning?.Read() ?? []);
    public void Tune(TuningRange expected, int value) => Tune([(expected, value)]);
    public void Tune(IReadOnlyList<(TuningRange Before, int Target)> changes) =>
        ApplyParameters(null, changes);
    public LocalStore Store => store;
    private T Locked<T>(Func<T> action) => DeviceLock.Run(device.LockKey, action);
    public Telemetry Sample() => Locked(() => latest = device.Sample());
    public Telemetry SampleRecent() => Locked(() =>
        latest != null && DateTimeOffset.UtcNow - latest.Time < TimeSpan.FromMilliseconds(500)
        ? latest : latest = device.Sample());
    public ZoneRecord[] ReadRecords() => Locked(ReadAll);
    public bool CanUndo => store.Exists("change");
    public bool HasBackup => store.Exists("original");
    public bool RecoveryPending => store.Load<ChangeJournal>("change") is { Complete: false };

    private void RequireLighting()
    {
        if (!Identity.HasLighting) throw new NotSupportedException("此控制器尚无匹配的灯光档案。");
    }
    private ZoneRecord[] ReadAll()
    {
        RequireLighting();
        var records = ZoneKey.All.Select(device.ReadZone).ToArray();
        if (records.Any(r => r.Power != records[0].Power)) throw new IOException("整卡开关回读不一致。");
        return records;
    }
    private Snapshot Capture(ZoneRecord[] records) => new(1, Identity.Key, DateTimeOffset.UtcNow, records);
    private ZoneRecord[] Validate(Snapshot snapshot)
    {
        if (snapshot.Version != 1 || snapshot.Device != Identity.Key || snapshot.Records is not { Length: 6 } ||
            !snapshot.Records.Select(r => r.Key).SequenceEqual(ZoneKey.All) ||
            snapshot.Records.Any(r => r.Power != snapshot.Records[0].Power))
            throw new InvalidDataException("恢复记录与当前设备不匹配。");
        return snapshot.Records;
    }

    public ZoneRecord[] Apply(IReadOnlyDictionary<ZoneKey, ZoneStyle> edits) => Change(current =>
    {
        if (!current[0].Power) throw new InvalidOperationException("请先打开整卡灯光，再应用草稿。");
        return current.Select(r => edits.TryGetValue(r.Key, out var style) ? r.WithStyle(style) : r).ToArray();
    });
    public ZoneRecord[] Power(bool enabled) => Change(current => current.Select(r => r.WithPower(enabled)).ToArray());
    public ZoneRecord[] ApplyProfile(LightingProfile profile)
    {
        profile.Validate(Identity.Key);
        if (profile.HasLighting)
        {
            RequireLighting();
            if (RecoveryPending) throw new InvalidOperationException("上次操作中断，请先撤销。");
        }
        if (!profile.HasControls) return Change(profile.Target);

        var ranges = profile.Tuning.Length == 0 ? [] : Tuning();
        var changes = new List<(TuningRange Before, int Target)>();
        foreach (var value in profile.Tuning)
        {
            var range = ranges.SingleOrDefault(item => item.Parameter == value.Parameter);
            if (range == null || value.Value < range.Minimum || value.Value > range.Maximum)
                throw new InvalidOperationException("方案与当前驱动的调节范围不匹配。");
            if (range.Current != value.Value) changes.Add((range, value.Value));
        }

        // The fan timer takes its own lock before the device mutex. Keep that order during a switch.
        if (profile.Cooling == null) return ApplyParameters(profile, changes);
        var fans = Fans ?? throw new NotSupportedException("当前设备无法设置风扇。");
        foreach (var schedule in profile.Cooling) schedule.Validate(fans.Limits);
        var previous = fans.Capture();
        try
        {
            SetCooling(fans, previous, profile.Cooling);
            return ApplyParameters(profile, changes);
        }
        catch (Exception failure)
        {
            try { SetCooling(fans, fans.Capture(), previous); }
            catch (Exception ex)
            {
                fans.ReleaseControl();
                throw new IOException($"{failure.Message} 原散热策略恢复失败，已恢复自动控制 · {ex.Message}");
            }
            throw;
        }
    }

    private ZoneRecord[] ApplyParameters(LightingProfile? profile, IReadOnlyList<(TuningRange Before, int Target)> changes) => Locked(() =>
    {
        var tuning = device.Tuning;
        if (changes.Count > 0 && tuning == null) throw new NotSupportedException();
        if (changes.Count > 1)
        {
            var ranges = tuning!.Read();
            foreach (var (before, target) in changes)
                if (!ranges.Contains(before) || target < before.Minimum || target > before.Maximum)
                    throw new InvalidOperationException("性能参数已变化，请重新检测。");
        }
        int applied = 0;
        try
        {
            foreach (var change in changes)
            {
                tuning!.Apply(change.Before, change.Target);
                applied++;
            }
            return profile?.HasLighting == true ? Change(profile.Target) : Array.Empty<ZoneRecord>();
        }
        catch (Exception failure)
        {
            var errors = new List<string>();
            for (int i = applied - 1; i >= 0; i--)
            {
                var (before, target) = changes[i];
                try { tuning!.Apply(before with { Current = target }, before.Current); }
                catch (Exception ex) { errors.Add(ex.Message); }
            }
            if (errors.Count != 0) throw new IOException($"{failure.Message} 部分参数恢复失败 · {string.Join(" · ", errors)}");
            throw;
        }
    });

    private static void SetCooling(IFanControl fans, FanSchedule[] active, FanSchedule[] target)
    {
        foreach (var schedule in target)
        {
            var existing = active.FirstOrDefault(item => item.Channel == schedule.Channel);
            if (existing == null || !existing.Points.SequenceEqual(schedule.Points))
                fans.SetCurve(schedule.Channel, schedule.Points);
        }
        foreach (var previous in active)
            if (!target.Any(item => item.Channel == previous.Channel)) fans.RestoreAutomatic(previous.Channel);
    }
    public ZoneRecord[] RestoreOriginal() => Change(_ => Validate(store.Load<Snapshot>("original")
        ?? throw new InvalidOperationException("尚无本卡原始快照。")), restore: true);

    private ZoneRecord[] Change(Func<ZoneRecord[], ZoneRecord[]> edit, bool restore = false) => Locked(() =>
    {
        if (!restore && store.Load<ChangeJournal>("change") is { Complete: false })
            throw new InvalidOperationException("上次操作中断，请先撤销。");
        var current = ReadAll();
        var desired = edit(current);
        if (current.Zip(desired).All(pair => pair.First.Matches(pair.Second)))
        {
            if (restore && store.Load<ChangeJournal>("change") is { Complete: false }) store.ClearJournal();
            return current;
        }
        var before = Capture(current);
        if (!HasBackup) store.Save("original", before);
        var journal = new ChangeJournal(before, Capture(desired), false);
        store.Save("change", journal);
        var result = WriteChanges(current, desired);
        store.Save("change", journal with { Complete = true });
        return result;
    });

    public ZoneRecord[] Undo() => Locked(() =>
    {
        var journal = store.Load<ChangeJournal>("change") ?? throw new InvalidOperationException("没有可撤销的修改。");
        var before = Validate(journal.Before);
        var intended = Validate(journal.Desired);
        var current = ReadAll();
        var restoreGate = before[0].Power != intended[0].Power || (!journal.Complete && !before[0].Power);
        var finalGate = restoreGate ? before[0].Power : current[0].Power;
        var target = current.Select(r => r.WithPower(finalGate)).ToArray();
        for (var i = 0; i < target.Length; i++)
        {
            if (before[i].WithPower(intended[i].Power).Matches(intended[i])) continue;
            if (!current[i].WithPower(before[i].Power).Matches(before[i]) &&
                !current[i].WithPower(intended[i].Power).Matches(intended[i]))
                throw new IOException($"灯区 {current[i].Key.Bank}/{current[i].Key.Zone} 已被其他操作修改，可恢复初始灯光。");
            target[i] = before[i].WithPower(finalGate);
        }
        store.Save("change", journal with { Complete = false });
        var result = WriteChanges(current, target);
        store.ClearJournal();
        return result;
    });

    private ZoneRecord[] WriteChanges(ZoneRecord[] current, ZoneRecord[] desired)
    {
        var writeZones = desired.Where((r, i) => !r.Matches(current[i].WithPower(r.Power))).ToArray();
        bool gate = current[0].Power, finalGate = desired[0].Power;
        if (!gate && (writeZones.Length > 0 || finalGate)) { device.SetPower(true); gate = true; }
        foreach (var record in writeZones)
        {
            // A0 writes also set A3. Undo and restore must not replay a historical audio sample.
            var frame = record.WithPower(true).WithOutput(current[^1].OutputBank, current[^1].AudioLevel);
            device.WriteZone(frame);
            if (!frame.Matches(device.ReadZone(frame.Key))) throw new IOException($"灯区 {frame.Key.Bank}/{frame.Key.Zone} 回读不符，可撤销。");
        }
        if (gate != finalGate) device.SetPower(finalGate);
        var actual = ReadAll();
        if (!actual.Zip(desired).All(p => p.First.Matches(p.Second))) throw new IOException("灯光回读不符，可撤销。");
        return actual;
    }
    public void RequestBank(byte bank) => Locked(() =>
    {
        RequireLighting();
        if (bank > 1) throw new ArgumentOutOfRangeException(nameof(bank));
        device.RequestBank(bank);
        var actual = device.ReadZone(new(0, 0)).OutputBank;
        if (actual != bank) throw new IOException($"灯光输出切换未确认（请求 {bank}，回读 {actual}）。");
        return true;
    });
    public bool TrySendEnvelope(byte level)
    {
        RequireLighting();
        if (level > 100) throw new ArgumentOutOfRangeException(nameof(level));
        try { return DeviceLock.Run(device.LockKey, () => { device.SendEnvelope(level); return true; }, 0); }
        catch (TimeoutException) { return false; }
    }
    public static byte OutputBank(int pstate) => pstate is >= 0 and <= 15
        ? (byte)(pstate == 8 ? 0 : 1) : throw new ArgumentOutOfRangeException(nameof(pstate));
    public static byte Envelope(double peak) => !double.IsFinite(peak) || peak <= 0.01
        ? (byte)0 : (byte)Math.Clamp(Math.Truncate(peak * 100), 0, 100);
}
