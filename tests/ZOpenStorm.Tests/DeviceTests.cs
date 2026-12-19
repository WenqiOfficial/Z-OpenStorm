using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class DeviceTests
{
    private readonly ReplayDevice device = new();
    private readonly string root = Path.Combine(Path.GetTempPath(), "ZOpenStorm.Tests", Guid.NewGuid().ToString("N"));
    private static readonly ZoneKey Logo = new(1, 0), Ring = new(1, 1);
    private static readonly ZoneStyle Warm = new("#FFE4BD", 80, 0), Blue = new("#1155FF", 60, 5);
    private DeviceSession Session(IStormDevice? card = null)
    {
        card ??= device;
        return new(card, new(root, card.Identity));
    }

    [TestMethod]
    public void RealFixtureHasTwoIndependentBanksOfThree()
    {
        var records = Session().ReadRecords();
        CollectionAssert.AreEqual(ZoneKey.All.ToArray(), records.Select(r => r.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "#0000FF", "#00FF00", "#010101", "#FF0000", "#00FF00", "#010101" },
            records.Select(r => r.Style.Color).ToArray());
        Assert.IsTrue(records.All(r => r.Raw.Length == 64));
        Assert.IsFalse(Directory.Exists(root));
    }
    [TestMethod]
    public void SelectorAndFrameMatchReferenceBytes()
    {
        CollectionAssert.AreEqual(Convert.FromHexString("A0F0000000010100"), Ring.Selector());
        var frame = device.ReadZone(Logo).WithStyle(Warm).Frame();
        CollectionAssert.AreEqual(Convert.FromHexString("01000000010000FFE4BD3250000000000000000000000000000000000000"), frame);
    }
    [TestMethod]
    public void ColorSelectionKeepsCustomAndFullColorDistinctAcrossReadback()
    {
        var session = Session();
        var before = session.ReadRecords();
        var dim = device.ReadZone(Ring).Style;
        Assert.AreEqual((byte)3, dim.SelectedColor);
        Assert.AreEqual((byte)0, dim.ColorIndex);
        var custom = dim.SelectColor(LightPalette.Custom, "#00ff00");
        Assert.AreEqual((byte)100, custom.Brightness);
        Assert.AreEqual((byte)8, custom.SelectedColor);
        Assert.AreEqual(dim.Mode, custom.Mode);
        Assert.AreEqual((byte)3, device.ReadZone(Ring).WithStyle(custom.SelectColor(3)).Frame()[13]);
        var full = (Warm with { Mode = 1 }).SelectColor(LightPalette.FullColor);
        var frame = device.ReadZone(Logo).WithStyle(full).Frame();
        CollectionAssert.AreEqual(new byte[] { 1, 0, 0, 0, 50, 80, 0, 7 }, frame[6..14]);
        session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = full, [Ring] = custom });
        Assert.AreEqual(full, device.ReadZone(Logo).Style);
        Assert.AreEqual(custom, device.ReadZone(Ring).Style);
        session.Store.SavePreset("全彩", full);
        Assert.AreEqual(full, session.Store.Presets().Single().Style);
        CollectionAssert.AreEqual(before, session.Undo());
    }
    [TestMethod]
    public void ReadbackIgnoresLiveOutputAndReadOnlyTrailer()
    {
        var original = device.ReadZone(Logo);
        var data = Convert.FromHexString(original.Raw);
        data[2] = 0xA5; data[3] = 0x42; data[30] = 0xD3; data[31] = 0x41;
        Assert.IsTrue(original.Matches(new(Logo, Convert.ToHexString(data))));
        data[19] = 0xFF;
        Assert.IsFalse(original.Matches(new(Logo, Convert.ToHexString(data))));
        Assert.ThrowsException<InvalidDataException>(() => new ZoneRecord(Ring, original.Raw));
    }
    [TestMethod]
    public void OnlyExactBoardAndControllerEnableLighting()
    {
        Assert.IsTrue(device.Identity.HasLighting);
        Assert.IsFalse((device.Identity with { Controller = "N515C-1000" }).HasLighting);
        Assert.IsFalse((device.Identity with { SubsystemId = 0x251319db }).HasLighting);
        Assert.IsFalse((device.Identity with { Bus = null }).HasLighting);
    }
    [TestMethod]
    public void ApplyAndUndoSurviveSessionRestart()
    {
        var first = Session();
        var before = first.ReadRecords();
        first.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm, [Ring] = Blue });
        var reopened = Session();
        Assert.IsTrue(reopened.CanUndo);
        CollectionAssert.AreEqual(before, reopened.Undo());
        Assert.IsFalse(first.CanUndo);
        Assert.IsTrue(first.HasBackup);
    }
    [TestMethod]
    public void ZeroBrightnessOnlyDarkensTheRequestedZone()
    {
        var first = Session();
        first.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm, [Ring] = Blue with { Brightness = 0 } });
        Assert.AreEqual(Warm, device.ReadZone(Logo).Style);
        Assert.AreEqual(new ZoneStyle("#010101", 0, 0), device.ReadZone(Ring).Style);
        Assert.IsTrue(first.ReadRecords().All(r => r.Power));
    }
    [TestMethod]
    public void PowerAndRestorePreserveAllSixRecords()
    {
        var session = Session();
        var baseline = session.ReadRecords();
        var changed = session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm });
        Assert.IsTrue(session.Power(false).All(r => !r.Power));
        Assert.ThrowsException<InvalidOperationException>(() => session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Ring] = Blue }));
        CollectionAssert.AreEqual(changed, session.Undo());
        CollectionAssert.AreEqual(baseline, session.RestoreOriginal());
    }
    [TestMethod]
    public void ProfileChangesMultipleZonesAndPowerInOneUndo()
    {
        var session = Session();
        var before = session.ReadRecords();
        var profile = new LightingProfile(Guid.NewGuid(), "暮色", session.Identity.Key, false,
            [new(Logo, Warm), new(Ring, Blue)]);
        var changed = session.ApplyProfile(profile);
        Assert.IsTrue(profile.Matches(changed));
        Assert.IsFalse(changed[0].Power);
        Assert.AreEqual(Warm, device.ReadZone(Logo).Style);
        Assert.AreEqual(Blue, device.ReadZone(Ring).Style);
        foreach (var record in before.Where(record => record.Key.Zone == 2))
            Assert.AreEqual(record.WithPower(false), device.ReadZone(record.Key));
        CollectionAssert.AreEqual(before, session.Undo());
    }
    [TestMethod]
    public void CapturedProfileIsPortableBetweenSessionsForTheSameDevice()
    {
        var session = Session();
        var baseline = session.ReadRecords();
        var profile = LightingProfile.Capture("基准", device.Identity.Key, baseline);
        var library = new ProfileLibrary(1, [profile], [], profile.Id, null, false);
        session.Store.SaveProfiles(device.Identity.Key, library);
        var reopened = Session();
        var loaded = reopened.Store.ReadProfiles(device.Identity.Key).Profiles.Single();
        Assert.AreEqual(4, loaded.Zones.Length);
        Assert.IsTrue(loaded.Matches(baseline));
        Assert.ThrowsException<InvalidDataException>(() => reopened.ApplyProfile(loaded with { Device = "other-device" }));
        Assert.IsFalse(reopened.CanUndo);
        CollectionAssert.AreEqual(baseline, reopened.ApplyProfile(loaded));
        Assert.IsFalse(reopened.CanUndo);
    }
    [TestMethod]
    public void AutomaticProfileHonorsOrderDisabledRulesFallbackAndManualHold()
    {
        var baseline = Session().ReadRecords();
        var standard = LightingProfile.Capture("默认", device.Identity.Key, baseline);
        var high = standard with { Id = Guid.NewGuid(), Name = "高优先级" };
        var low = standard with { Id = Guid.NewGuid(), Name = "低优先级" };
        string highPath = Path.GetFullPath("Game.exe"), lowPath = Path.GetFullPath("Player.exe");
        var library = new ProfileLibrary(1, [standard, high, low],
            [new(highPath, high.Id, true), new(lowPath, low.Id, true)], standard.Id, null, true);
        library.Validate(device.Identity.Key);
        Assert.AreEqual(high.Id, library.AutomaticTarget(_ => true));
        Assert.AreEqual(low.Id, library.AutomaticTarget(path => path == lowPath));
        Assert.AreEqual(standard.Id, library.AutomaticTarget(_ => false));
        Assert.AreEqual(low.Id, (library with { Rules = [new(highPath, high.Id, false), library.Rules[1]] }).AutomaticTarget(_ => true));
        Assert.IsNull((library with { ManualId = standard.Id }).AutomaticTarget(_ => true));
    }
    [TestMethod]
    public void InterruptedSecondWriteCanBeRecoveredByAnotherSession()
    {
        var broken = new InterruptDevice();
        var first = Session(broken);
        var before = first.ReadRecords();
        Assert.ThrowsException<IOException>(() => first.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm, [Ring] = Blue }));
        Assert.AreEqual(Warm, broken.ReadZone(Logo).Style);
        Assert.AreEqual(Blue, broken.ReadZone(Ring).Style);
        Assert.ThrowsException<InvalidOperationException>(() => first.Power(false));
        CollectionAssert.AreEqual(before, Session(broken).Undo());
    }
    [TestMethod]
    public void ConflictingExternalChangeOffersExplicitSnapshotRecovery()
    {
        var session = Session();
        var before = session.ReadRecords();
        session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm });
        device.WriteZone(device.ReadZone(Logo).WithStyle(Blue));
        Assert.ThrowsException<IOException>(() => session.Undo());
        CollectionAssert.AreEqual(before, session.RestoreOriginal());
    }
    [TestMethod]
    public void UndoKeepsUnrelatedEditsAndAnExternalGateChange()
    {
        var session = Session();
        var original = device.ReadZone(Logo);
        session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm });
        device.WriteZone(device.ReadZone(Ring).WithStyle(Blue));
        device.SetPower(false);
        var restored = session.Undo();
        Assert.IsTrue(restored.All(r => !r.Power));
        Assert.AreEqual(original.Style, device.ReadZone(Logo).Style);
        Assert.AreEqual(Blue, device.ReadZone(Ring).Style);
    }
    [TestMethod]
    public void InvalidDraftNeverWritesOrCreatesBackup()
    {
        var session = Session();
        Assert.ThrowsException<FormatException>(() => session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm with { Color = "red" } }));
        Assert.ThrowsException<InvalidOperationException>(() => session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [new(1, 2)] = Warm }));
        Assert.IsFalse(session.HasBackup);
    }
    [TestMethod]
    public void RestoreRejectsSnapshotWithDifferentIdentity()
    {
        var session = Session();
        var records = session.ReadRecords();
        Directory.CreateDirectory(session.Store.DirectoryPath);
        File.WriteAllText(Path.Combine(session.Store.DirectoryPath, "original.json"),
            JsonSerializer.Serialize(new Snapshot(1, "different-card", DateTimeOffset.UtcNow, records)));
        Assert.ThrowsException<InvalidDataException>(() => session.RestoreOriginal());
    }
    [TestMethod]
    public void DifferentSessionsSerializeWholeTransactions()
    {
        var first = Session(); var second = Session();
        Parallel.Invoke(() => first.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Logo] = Warm }),
            () => second.Apply(new Dictionary<ZoneKey, ZoneStyle> { [Ring] = Blue }));
        Assert.AreEqual(Warm, device.ReadZone(Logo).Style);
        Assert.AreEqual(Blue, device.ReadZone(Ring).Style);
        CollectionAssert.AreEqual(new ReplayDevice().ReadZone(Logo).Frame(), first.RestoreOriginal()[3].Frame());
    }
    [TestMethod]
    public void NamedPresetsReplaceByNameAndReload()
    {
        var store = Session().Store;
        store.SavePreset("Desk", Warm);
        store.SavePreset("desk", Blue);
        Assert.AreEqual(new Preset("desk", Blue), Session().Store.Presets().Single());
    }
    [TestMethod]
    public void MissingReorderedAndZeroRpmAreDistinct()
    {
        var sample = device.Sample();
        Assert.AreEqual(615u, sample.Fan(1)!.Rpm);
        Assert.AreEqual(0u, sample.Fan(2)!.Rpm);
        Assert.IsNull((sample with { Fans = [sample.Fan(2)!] }).Fan(1));
        Assert.AreEqual(615u, (sample with { Fans = sample.Fans.Reverse().ToArray() }).Fan(1)!.Rpm);
        Assert.IsTrue(sample.IsStale(sample.Time.AddSeconds(5)));
        Assert.IsFalse(sample.IsStale(sample.Time.AddSeconds(1)));
        Assert.IsNull(((IStormDevice)device).FanControl);
    }
    [TestMethod]
    public async Task BusyDeviceDropsAudioThenAcceptsTheLatestValue()
    {
        var session = Session();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = Task.Run(() => DeviceLock.Run(device.LockKey, () => { entered.Set(); return release.Wait(3000); }));
        try
        {
            Assert.IsTrue(entered.Wait(3000));
            Assert.IsFalse(session.TrySendEnvelope(27));
            Assert.IsNull(device.Envelope);
        }
        finally { release.Set(); await owner; }
        Assert.IsTrue(session.TrySendEnvelope(44));
        Assert.AreEqual((byte)44, device.Envelope);
    }
    [TestMethod]
    public void TransientOutputDoesNotEditRecordsOrProduceUndo()
    {
        var session = Session();
        var before = session.ReadRecords();
        Assert.AreEqual((byte)1, ZoneRecord.SelectedBank(before));
        session.RequestBank(DeviceSession.OutputBank(8));
        Assert.AreEqual((byte)0, device.RequestedBank);
        foreach (int p in Enumerable.Range(0, 16).Where(p => p != 8)) Assert.AreEqual((byte)1, DeviceSession.OutputBank(p));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => DeviceSession.OutputBank(16));
        Assert.IsTrue(session.TrySendEnvelope(83));
        Assert.AreEqual((byte)83, device.Envelope);
        Assert.IsFalse(session.CanUndo);
        var after = session.ReadRecords();
        Assert.AreEqual((byte)0, ZoneRecord.SelectedBank(after));
        Assert.IsTrue(after.All(record => record.AudioLevel == 83));
        Assert.IsTrue(before.Zip(after).All(pair => pair.First.Matches(pair.Second)));
        after[0] = before[0];
        Assert.IsNull(ZoneRecord.SelectedBank(after));
    }
    [DataTestMethod]
    [DataRow(double.NaN, 0)]
    [DataRow(0.01d, 0)]
    [DataRow(0.019d, 1)]
    [DataRow(0.349d, 34)]
    [DataRow(1.5d, 100)]
    public void AudioUsesFireStormThresholdAndTruncation(double input, int expected) =>
        Assert.AreEqual((byte)expected, DeviceSession.Envelope(input));

    [TestMethod]
    public void DriverAbiMatchesX64Reference()
    {
        Assert.AreEqual((64, 68, 1704), DeviceCatalog.Abi);
        Assert.AreEqual((nint)0x10, Marshal.OffsetOf<I2cInfo>(nameof(I2cInfo.Register)));
        Assert.AreEqual((nint)0x20, Marshal.OffsetOf<I2cInfo>(nameof(I2cInfo.Data)));
        Assert.AreEqual((nint)0x38, Marshal.OffsetOf<I2cInfo>(nameof(I2cInfo.PortSet)));
    }
    private sealed class InterruptDevice : ReplayDevice
    {
        private int writes;
        public override void WriteZone(ZoneRecord record)
        {
            base.WriteZone(record);
            if (++writes == 2) throw new IOException("模拟写入成功后连接中断。");
        }
    }
}
