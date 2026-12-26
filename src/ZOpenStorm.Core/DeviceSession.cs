namespace ZOpenStorm.Core;

public sealed partial class DeviceSession(IStormDevice device, LocalStore store)
{
    private Telemetry? latest;
    public DeviceIdentity Identity => device.Identity;
    public IFanControl? Fans => device.FanControl;
    public TuningRange[] Tuning() => Locked(() => device.Tuning?.Read() ?? []);
    public void Tune(TuningRange expected, int value) => Tune([(expected, value)]);
    public void Tune(IReadOnlyList<(TuningRange Before, int Target)> changes) =>
        Mutate(() => ExecuteControls(null, changes));
    public LocalStore Store => store;
    private T Locked<T>(Func<T> action) => DeviceLock.Run(device.LockKey, action);
    public Telemetry Sample() => Locked(() => latest = device.Sample());
    public Telemetry SampleRecent() => Locked(() =>
        latest != null && DateTimeOffset.UtcNow - latest.Time < TimeSpan.FromMilliseconds(500)
        ? latest : latest = device.Sample());
    public ZoneRecord[] ReadRecords() => Locked(ReadAll);
    public bool CanUndo => store.Exists("change");
    public bool HasBackup => store.Exists("original");
    public bool ControlRecoveryPending => store.Exists("controls");
    public bool RecoveryPending => ControlRecoveryPending || store.Load<ChangeJournal>("change") is { Complete: false };

    private void RequireLighting()
    {
        if (!Identity.HasLighting) throw new NotSupportedException("此控制器尚无匹配的灯光档案。");
    }
    private ZoneRecord[] ReadAll()
    {
        RequireLighting();
        var records = ZoneKey.All.Select(device.ReadZone).ToArray();
        if (!records.Select(r => r.Key).SequenceEqual(ZoneKey.All))
            throw new IOException("灯区选择与回读不一致。");
        if (records.Any(r => r.Power != records[0].Power)) throw new IOException("整卡开关回读不一致。");
        return records;
    }
    private Snapshot Capture(ZoneRecord[] records) => new(1, Identity.Key, DateTimeOffset.UtcNow, records);
    private ZoneRecord[] Validate(Snapshot snapshot)
    {
        if (snapshot is not { Version: 1, Records.Length: 6 } || snapshot.Device != Identity.Key ||
            snapshot.Records.Any(r => r == null) ||
            !snapshot.Records.Select(r => r.Key).SequenceEqual(ZoneKey.All) ||
            snapshot.Records.Any(r => r.Power != snapshot.Records[0].Power))
            throw new InvalidDataException("恢复记录与当前设备不匹配。");
        return snapshot.Records;
    }

    // Record writes also carry global fields. Check the entire plan before opening the gate,
    // including plans coming from disk that have never passed through WithStyle.
    private static void ValidateWriteSet(ZoneRecord[] current, ZoneRecord[] desired)
    {
        for (var i = 0; i < current.Length; i++)
        {
            var source = current[i];
            var target = desired[i];
            if (source.Key != ZoneKey.All[i] || target.Key != source.Key ||
                !N515cWritePolicy.SharedFieldsSafe(source) || !N515cWritePolicy.SharedFieldsSafe(target))
                throw new InvalidDataException("灯区或共享字段与当前控制器不匹配，未执行写入。");
            if (source.WithPower(target.Power).Matches(target)) continue;
            N515cWritePolicy.ValidateZone(source);
            N515cWritePolicy.ValidateZone(target);
        }
        if (current[0].Power != desired[0].Power || !current[0].Power)
            N515cWritePolicy.ValidateZone(current[0]);
    }

    public ZoneRecord[] Apply(IReadOnlyDictionary<ZoneKey, ZoneStyle> edits) => Change(current =>
    {
        if (!current[0].Power) throw new InvalidOperationException("请先打开整卡灯光，再应用草稿。");
        return current.Select(r => edits.TryGetValue(r.Key, out var style) ? r.WithStyle(style) : r).ToArray();
    });
    public ZoneRecord[] Power(bool enabled) => Change(current => current.Select(r => r.WithPower(enabled)).ToArray());
    private T Mutate<T>(Func<T> action) =>
        DeviceLock.Run("operation-" + device.LockKey, action);

    private void CheckAccess(bool lighting, bool streaming = false)
    {
        if (Identity.Key != store.DeviceKey)
            throw new InvalidDataException("当前设备与会话存储不匹配。");
        if (lighting) RequireLighting();
        device.CheckWriteAccess(lighting, streaming);
    }

    private void EnsureReady()
    {
        store.CheckJournalPaths();
        if (ControlRecoveryPending) throw new InvalidOperationException("请先恢复上次未完成的控制操作。");
        if (store.Load<ChangeJournal>("change") is not { } journal) return;
        ValidateJournal(journal);
        if (!journal.Complete) throw new InvalidOperationException("上次灯光操作中断，请先撤销。");
    }

    private void ValidateJournal(ChangeJournal journal)
    {
        var before = Validate(journal.Before);
        var desired = Validate(journal.Desired);
        ValidateWriteSet(before, desired);
        if (journal.Operation == Guid.Empty && journal.Attempted == null) return; // Legacy snapshots.
        var order = desired.Where((r, i) => !r.Matches(before[i].WithPower(r.Power))).Select(r => r.Key).ToArray();
        if (journal.Operation == Guid.Empty || journal.Attempted == null ||
            !journal.Attempted.SequenceEqual(order.Take(journal.Attempted.Length)) ||
            journal.Complete && (journal.Attempted.Length != order.Length || journal.UndoPower != null))
            throw new InvalidDataException("灯区尝试记录与写入顺序不一致。");
    }

    public ZoneRecord[] RestoreOriginal() => Change(_ => Validate(store.Load<Snapshot>("original")
        ?? throw new InvalidOperationException("尚无本卡原始快照。")));

    private ZoneRecord[] Change(Func<ZoneRecord[], ZoneRecord[]> edit) => Mutate(() => Locked(() =>
    {
        EnsureReady();
        return Commit(Prepare(edit, Guid.NewGuid()));
    }));

    private ChangeJournal Prepare(Func<ZoneRecord[], ZoneRecord[]> edit, Guid operation)
    {
        CheckAccess(true);
        var current = ReadAll();
        var desired = edit(current);
        ValidateWriteSet(current, desired);
        if (HasBackup) Validate(store.Load<Snapshot>("original")!);
        return new(Capture(current), Capture(desired), false) { Operation = operation };
    }

    private ZoneRecord[] Commit(ChangeJournal journal)
    {
        var current = journal.Before.Records;
        var desired = journal.Desired.Records;
        if (SameRecords(current, desired)) return current;
        if (!HasBackup) store.Save("original", journal.Before);
        journal = journal with { Attempted = [] };
        store.Save("change", journal);
        var result = WriteChanges(current, desired, key =>
        {
            journal = journal with { Attempted = [.. journal.Attempted!, key] };
            store.Save("change", journal);
        });
        store.Save("change", journal with { Complete = true });
        return result;
    }

    private static bool SameRecords(ZoneRecord[] a, ZoneRecord[] b) =>
        a.Length == b.Length && a.Zip(b).All(pair => pair.First.Matches(pair.Second));

    public ZoneRecord[] Undo() => Mutate(() => Locked(() =>
    {
        store.CheckJournalPaths();
        if (ControlRecoveryPending) throw new InvalidOperationException("请先恢复上次未完成的控制操作。");
        return UndoLighting(store.Load<ChangeJournal>("change") ?? throw new InvalidOperationException("没有可撤销的修改。"));
    }));

    private ZoneRecord[] UndoLighting(ChangeJournal journal)
    {
        CheckAccess(true);
        ValidateJournal(journal);
        var before = journal.Before.Records;
        var intended = journal.Desired.Records;
        var current = ReadAll();
        var restoreGate = before[0].Power != intended[0].Power || (!journal.Complete && !before[0].Power);
        var finalGate = journal.UndoPower ?? (restoreGate ? before[0].Power : current[0].Power);
        var target = current.Select(r => r.WithPower(finalGate)).ToArray();
        for (var i = 0; i < target.Length; i++)
        {
            if (journal.Attempted != null && !journal.Attempted.Contains(before[i].Key)) continue;
            if (before[i].WithPower(intended[i].Power).Matches(intended[i])) continue;
            if (!current[i].WithPower(before[i].Power).Matches(before[i]) &&
                !current[i].WithPower(intended[i].Power).Matches(intended[i]))
                throw new IOException($"灯区 {current[i].Key.Bank}/{current[i].Key.Zone} 已被其他操作修改，可恢复初始灯光。");
            target[i] = before[i].WithPower(finalGate);
        }
        ValidateWriteSet(current, target);
        store.Save("change", journal with { Complete = false, UndoPower = finalGate });
        var result = WriteChanges(current, target);
        store.ClearJournal();
        return result;
    }

    private ZoneRecord[] WriteChanges(ZoneRecord[] current, ZoneRecord[] desired, Action<ZoneKey>? markAttempt = null)
    {
        var writeZones = desired.Where((r, i) => !r.Matches(current[i].WithPower(r.Power))).ToArray();
        bool gate = current[0].Power, finalGate = desired[0].Power;
        if (!gate && (writeZones.Length > 0 || finalGate)) { ChangeGate(false); gate = true; }
        foreach (var record in writeZones)
        {
            // A0 writes also set A3. Undo and restore must not replay a historical audio sample.
            CheckAccess(true);
            var live = device.ReadZone(record.Key);
            if (!live.Matches(current.Single(r => r.Key == record.Key).WithPower(true)))
                throw new IOException("灯区在提交前已变化，已停止写入。");
            var frame = record.WithPower(true).WithOutput(live.OutputBank, live.AudioLevel);
            markAttempt?.Invoke(record.Key);
            device.WriteZone(frame);
            if (!frame.Matches(device.ReadZone(frame.Key))) throw new IOException($"灯区 {frame.Key.Bank}/{frame.Key.Zone} 回读不符，可撤销。");
        }
        if (gate != finalGate) ChangeGate(gate);
        var actual = ReadAll();
        if (!SameRecords(actual, desired)) throw new IOException("灯光回读不符，可撤销。");
        return actual;
    }
    private void ChangeGate(bool expected)
    {
        CheckAccess(true);
        if (device.ReadZone(new(0, 0)).Power != expected)
            throw new IOException("整卡开关已由其他操作修改。");
        device.SetPower(!expected);
        if (device.ReadZone(new(0, 0)).Power == expected)
            throw new IOException("整卡开关回读未确认，已停止写入。");
    }

    public void RequestBank(byte bank) => Mutate(() => Locked(() =>
    {
        if (bank > 1) throw new ArgumentOutOfRangeException(nameof(bank));
        EnsureReady();
        CheckAccess(true);
        var selected = ZoneRecord.SelectedBank(ReadAll()) ?? throw new IOException("当前输出组不一致，未发送切换请求。");
        if (selected == bank) return true;
        device.RequestBank(bank);
        if (ZoneRecord.SelectedBank(ReadAll()) != bank)
            throw new IOException("灯光输出切换未确认，六条记录未一致指向所选组。");
        return true;
    }));

    public bool TrySendEnvelope(byte level)
    {
        RequireLighting();
        if (level > 100) throw new ArgumentOutOfRangeException(nameof(level));
        try
        {
            return DeviceLock.Run("operation-" + device.LockKey, () => DeviceLock.Run(device.LockKey, () =>
            {
                if (RecoveryPending) return false;
                CheckAccess(true, streaming: true);
                device.SendEnvelope(level);
                return true;
            }, 0), 0);
        }
        catch (TimeoutException) { return false; }
    }
    public static byte OutputBank(int pstate) => pstate is >= 0 and <= 15
        ? (byte)(pstate == 8 ? 0 : 1) : throw new ArgumentOutOfRangeException(nameof(pstate));
    public static byte Envelope(double peak) => !double.IsFinite(peak) || peak <= 0.01
        ? (byte)0 : (byte)Math.Clamp(Math.Truncate(peak * 100), 0, 100);
}
