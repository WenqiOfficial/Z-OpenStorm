using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class RecoveryTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ZOpenStorm.Tests", Guid.NewGuid().ToString("N"));
    private readonly Board board = new();
    private static readonly ZoneKey Logo = new(1, 0), Ring = new(1, 1);
    private static Dictionary<ZoneKey, ZoneStyle> Edits => new()
    {
        [Logo] = new("#654321", 70, 0, ColorIndex: 8),
        [Ring] = new("#123456", 55, 0, ColorIndex: 8)
    };
    private DeviceSession Open() => new(board, new(root, board.Identity));

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void InvalidIntendedReservedChangeBlocksUndoEvenWhenOriginalMatches()
    {
        var session = Open();
        session.Apply(Edits);
        board.Writes.Clear();
        var path = Path.Combine(session.Store.DirectoryPath, "change.json");
        var saved = JsonFile.Load<ChangeJournal>(path)!;
        var row = saved.Desired.Records[5];
        var bytes = Convert.FromHexString(row.Raw);
        bytes[11] = 1;
        saved.Desired.Records[5] = new(row.Key, Convert.ToHexString(bytes));
        JsonFile.Save(path, saved);
        Assert.ThrowsException<InvalidDataException>(() => Open().Undo());
        Assert.AreEqual(0, board.Writes.Count);
    }

    [TestMethod]
    public void OriginalRestoreNeverWritesReservedOrSharedChanges()
    {
        var session = Open();
        session.Apply(Edits);
        board.Writes.Clear();
        board.ExternalChange(new(1, 2), 11, 1);
        Assert.ThrowsException<InvalidDataException>(() => session.RestoreOriginal());
        Assert.AreEqual(0, board.Writes.Count);
    }

    [TestMethod]
    public void FailedCurrentItemCannotSilentlySurviveRollbackOrRestart()
    {
        var session = Open();
        board.Controls.FailMemoryAfterCommit = true;
        board.Controls.IgnoreRestore = true;
        var ranges = session.Tuning();
        Assert.ThrowsException<IOException>(() => session.Tune([(ranges[0], 10), (ranges[1], 20)]));
        CollectionAssert.AreEqual(new[] { 0, 20 }, session.Tuning().Select(t => t.Current).ToArray());
        var reopened = Open();
        Assert.IsTrue(reopened.RecoveryPending);
        Assert.ThrowsException<InvalidOperationException>(() => reopened.Tune(ranges[0], 15));
        Assert.IsFalse(reopened.TrySendEnvelope(45));
        board.Controls.IgnoreRestore = false;
        board.Controls.Memory = 31;
        Assert.ThrowsException<IOException>(() => reopened.RecoverControls());
        Assert.AreEqual(31, board.Controls.Memory);
        board.Controls.Memory = 20;
        reopened.RecoverControls();
        Assert.AreEqual(0, board.Controls.Memory);
        Assert.IsFalse(Open().RecoveryPending);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PartialLightingWriteRequiresExplicitUndoAfterReconnect(bool loseRead)
    {
        var session = Open();
        var baseline = session.ReadRecords();
        board.DisconnectAfterFirst = loseRead;
        board.RejectSecond = !loseRead;
        Assert.ThrowsException<IOException>(() => session.Apply(Edits));
        board.Offline = false;
        board.RejectSecond = board.DisconnectAfterFirst = false;
        var next = Open();
        Assert.IsTrue(next.RecoveryPending);
        Assert.AreEqual(1, next.ReadRecords().Zip(baseline).Count(p => !p.First.Matches(p.Second)));
        Assert.ThrowsException<InvalidOperationException>(() => next.Apply(Edits));
        CollectionAssert.AreEqual(baseline, next.Undo());
        Assert.IsFalse(next.RecoveryPending);
    }

    [TestMethod]
    public void PreReadAndConflictingWriterNeverReachControl()
    {
        var session = Open();
        board.Offline = true;
        Assert.ThrowsException<IOException>(() => session.Apply(Edits));
        Assert.IsFalse(session.CanUndo);
        board.Offline = false;
        board.Conflict = true;
        Assert.ThrowsException<InvalidOperationException>(() => session.Apply(Edits));
        Assert.ThrowsException<InvalidOperationException>(() => session.Power(false));
        Assert.ThrowsException<InvalidOperationException>(() => session.RequestBank(0));
        Assert.ThrowsException<InvalidOperationException>(() => session.TrySendEnvelope(15));
        Assert.ThrowsException<InvalidOperationException>(() => session.Tune(session.Tuning()[0], 10));
        Assert.IsNull(board.Envelope);
        Assert.IsNull(board.RequestedBank);
        Assert.AreEqual(0, board.Controls.Core);
        Assert.AreEqual(0, board.Writes.Count);
        Assert.IsTrue(board.ReadZone(Logo).Power);
    }

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(14)]
    [DataRow(18)]
    public void UnknownSharedOrExtensionFieldStopsWholeBatch(int index)
    {
        board.ExternalChange(Ring, index, 1);
        Assert.ThrowsException<InvalidDataException>(() => Open().Apply(Edits));
        Assert.AreEqual(0, board.Writes.Count);
    }

    [TestMethod]
    public void OnlyAnExactRegisteredCardMayOfferWindowsControls()
    {
        var id = board.Identity with { Demo = false };
        foreach (var mismatch in new[] { id with { PciId = 0 }, id with { SubsystemId = 1 },
            id with { Controller = "N515C-1000" }, id with { Slot = null }, id with { Bus = null } })
        {
            Assert.IsNull(BoardCatalog.Verified(mismatch));
        }
        var entry = BoardCatalog.Verified(id)!;
        Assert.IsTrue(entry.AllowCooling && entry.AllowTuning);
        Assert.AreEqual(2, entry.FanChannels);
    }

    [TestMethod]
    public void UndoSkipsExternalMatchForUnattemptedZoneAndRestoresTemporaryGateAfterDisconnect()
    {
        var session = Open();
        board.DisconnectAfterFirst = true;
        Assert.ThrowsException<IOException>(() => session.Apply(Edits));
        board.Offline = false;
        board.WriteZone(board.ReadZone(Ring).WithStyle(Edits[Ring]));
        board.SetPower(false);
        board.Writes.Clear();
        Assert.ThrowsException<IOException>(() => session.Undo());
        board.Offline = board.DisconnectAfterFirst = false;
        var recovered = Open().Undo();
        Assert.IsTrue(recovered.All(row => !row.Power));
        CollectionAssert.AreEqual(new[] { Logo }, board.Writes);
        Assert.AreEqual(Edits[Ring], board.ReadZone(Ring).Style);
    }

    [TestMethod]
    public void LossOfManualPolicyRequiresExplicitConfirmationOfDriverAutomatic()
    {
        board.Fans.SetDuty(0, 65);
        board.Controls.RejectMemoryBefore = true;
        var session = Open();
        Assert.ThrowsException<IOException>(() => session.ApplyProfile(Mixed() with { Cooling = [] }));
        Assert.IsFalse(board.Fans.Active);
        Assert.IsTrue(session.ControlRecoveryPending);
        Assert.ThrowsException<IOException>(() => Open().RecoverControls());
        Open().RecoverControls(keepDriverAutomatic: true);
        Assert.IsFalse(session.ControlRecoveryPending);
        Assert.IsFalse(board.Fans.Active);
    }

    [TestMethod]
    public void FollowStopsAfterAmbiguousSelectionAndAudioRecoversIndependently()
    {
        var follow = new FollowOutputs(Open());
        board.Split = true;
        StringAssert.Contains(follow.UpdateLoad(8), "暂停");
        board.Split = false;
        var reads = board.Reads;
        StringAssert.Contains(follow.UpdateLoad(8), "暂停");
        Assert.AreEqual(reads, board.Reads);
        Assert.IsNull(follow.Bank);
        Assert.IsTrue(follow.UpdateAudio(0.55));
        Assert.AreEqual((byte)55, board.Envelope);
        follow.ResetAudio();
        Assert.IsNull(follow.Level);
        Assert.IsTrue(follow.UpdateAudio(0.0));
        Assert.AreEqual((byte)0, board.Envelope);
        var restarted = new FollowOutputs(Open());
        restarted.UpdateLoad(8);
        Assert.AreEqual((byte)0, restarted.Bank);
        restarted.UpdateLoad(0);
        reads = board.Reads;
        restarted.UpdateLoad(2);
        Assert.AreEqual(reads, board.Reads);
        Assert.AreEqual((byte)1, restarted.Bank);
        restarted.UpdateLoad(null);
        Assert.IsNull(restarted.Bank);
    }

    [TestMethod]
    public void SplitBankCannotBeConfirmedByFirstRead()
    {
        board.Split = true;
        Assert.ThrowsException<IOException>(() => Open().RequestBank(0));
        Assert.IsNull(ZoneRecord.SelectedBank(Open().ReadRecords()));
    }

    [TestMethod]
    public void FirmwareReplayOfDuplicateGatePreservesEveryRecordAndEnvelope()
    {
        var device = new N515cFirmwareReplay();
        device.SendEnvelope(58);
        var baseline = ZoneKey.All.Select(device.ReadZone).ToArray();
        var frame = N515cWritePolicy.GateFrame(baseline[0], false)!;
        device.ReplayA0(frame);
        device.ReplayA0(frame);
        CollectionAssert.AreEqual(baseline.Select(r => r.WithPower(false)).ToArray(),
            ZoneKey.All.Select(device.ReadZone).ToArray());
        Assert.IsNull(N515cWritePolicy.GateFrame(device.ReadZone(new(0, 0)), false));
    }

    [TestMethod]
    public void CaptureDoesNotSilentlyDropUnknownZones()
    {
        board.ExternalChange(Logo, 6, 99);
        Assert.ThrowsException<InvalidDataException>(() =>
            LightingProfile.Capture("完整", board.Identity.Key, Open().ReadRecords()));
        Assert.AreEqual(0, board.Writes.Count);
    }

    private LightingProfile Mixed() => new(Guid.NewGuid(), "测试", board.Identity.Key, null,
        Edits.Select(edit => new ProfileZone(edit.Key, edit.Value)).ToArray())
    {
        Tuning = [new(TuningParameter.CoreOffset, 10), new(TuningParameter.MemoryOffset, 20)],
        Cooling = [new(0, [new(0, 55)])]
    };

    [TestMethod]
    public void MixedProfileFailureRestoresAllComponentsAndNeverReplaysPartialWrite()
    {
        board.RejectSecond = true;
        var session = Open();
        var baseline = session.ReadRecords();
        Assert.ThrowsException<IOException>(() => session.ApplyProfile(Mixed()));
        Assert.IsFalse(board.Fans.Active);
        Assert.IsTrue(session.Tuning().All(t => t.Current == 0));
        CollectionAssert.AreEqual(baseline, session.ReadRecords());
        Assert.IsFalse(session.RecoveryPending);
        CollectionAssert.AreEqual(new[] { Logo, Ring, Logo }, board.Writes);
    }

    [TestMethod]
    public void SuccessfulMixedProfileKeepsLampUndoLocal()
    {
        var session = Open();
        var baseline = session.ReadRecords();
        var plan = Mixed();
        var applied = session.ApplyProfile(plan);
        Assert.IsTrue(plan.Matches(applied, session.Tuning(), board.Fans.Capture()));
        CollectionAssert.AreEqual(baseline, session.Undo());
        Assert.IsTrue(board.Fans.Active);
        Assert.AreEqual(20, board.Controls.Memory);
    }

    private sealed class Fan : IFanControl, IFanPolicyReader
    {
        private FanSchedule? schedule;
        public FanLimits Limits => new(1, 0, 100);
        public bool Active => schedule != null;
        public string Status => "";
        public bool IsAutomatic(uint channel) => !Active;
        public FanSchedule[] Capture() => schedule == null ? [] : [schedule];
        public void SetCurve(uint channel, IReadOnlyList<CurvePoint> points) => schedule = new(channel, [.. points]);
        public void SetDuty(uint channel, int percent) => SetCurve(channel, [new(0, percent)]);
        public void RestoreAutomatic(uint channel) => schedule = null;
        public void ReleaseControl() => schedule = null;
        public void Dispose() => ReleaseControl();
    }

    private sealed class Parameters : ITuningControl
    {
        public bool FailMemoryAfterCommit, IgnoreRestore, RejectMemoryBefore, RejectMemoryRestore, LoseRead;
        public int Max = 100;
        public int Core, Memory;
        public TuningRange[] Read()
        {
            TuningRange core = new(TuningParameter.CoreOffset, -100, Max, Core);
            if (LoseRead && Memory != 0) { LoseRead = false; return [core]; }
            return [core, new(TuningParameter.MemoryOffset, -100, Max, Memory)];
        }
        public void Apply(TuningRange expected, int value)
        {
            if (!Read().Contains(expected)) throw new IOException("stale");
            if (expected.Parameter == TuningParameter.CoreOffset) { Core = value; return; }
            if (value != 0 && RejectMemoryBefore || value == 0 && RejectMemoryRestore)
                throw new IOException("denied");
            if (value == 0 && IgnoreRestore) return;
            Memory = value;
            if (value != 0 && FailMemoryAfterCommit) throw new IOException("lost readback");
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SecondItemRejectedOrReadMissedRevertsBoth(bool readMiss)
    {
        var session = Open();
        var values = session.Tuning();
        board.Controls.RejectMemoryBefore = !readMiss;
        board.Controls.LoseRead = readMiss;
        Assert.ThrowsException<IOException>(() => session.Tune([(values[0], 10), (values[1], 20)]));
        CollectionAssert.AreEqual(values, session.Tuning());
        Assert.IsFalse(session.RecoveryPending);
    }

    [TestMethod]
    public void RefusedRollbackSurvivesRestartAndDoesNotIgnoreChangedRange()
    {
        board.Controls.FailMemoryAfterCommit = board.Controls.RejectMemoryRestore = true;
        var session = Open();
        Assert.ThrowsException<IOException>(() => session.Tune(session.Tuning()[1], 20));
        Assert.IsTrue(Open().ControlRecoveryPending);
        board.Controls.RejectMemoryRestore = false;
        board.Controls.Max = 10;
        Assert.ThrowsException<IOException>(() => Open().RecoverControls());
        Assert.AreEqual(20, board.Controls.Memory);
        board.Controls.Max = 100;
        Open().RecoverControls();
        Assert.AreEqual(0, board.Controls.Memory);
        Assert.IsFalse(session.RecoveryPending);
    }

    [TestMethod]
    public void FailedJournalPersistenceAndCorruptionBlockEveryComponentBeforeWriting()
    {
        var session = Open();
        var path = Path.Combine(session.Store.DirectoryPath, "controls.json");
        Directory.CreateDirectory(path);
        Assert.ThrowsException<IOException>(() => session.ApplyProfile(Mixed()));
        Directory.Delete(path);
        File.WriteAllText(path, "{}");
        Assert.ThrowsException<InvalidDataException>(() => Open().RecoverControls());
        Assert.ThrowsException<InvalidOperationException>(() => Open().ApplyProfile(Mixed()));
        Assert.IsFalse(board.Fans.Active);
        Assert.AreEqual(0, board.Writes.Count);
        Assert.AreEqual(0, board.Controls.Core);
        Assert.AreEqual(0, board.Controls.Memory);
    }

    [TestMethod]
    public void MismatchedStoreAndStaleInputsNeverStartCooling()
    {
        var wrong = new DeviceSession(board, new(root, board.Identity with { Bus = 9 }));
        Assert.ThrowsException<InvalidDataException>(() => wrong.ApplyProfile(Mixed()));
        board.Controls.Max = 12;
        Assert.ThrowsException<InvalidDataException>(() => Open().ApplyProfile(Mixed()));
        Assert.IsFalse(board.Fans.Active);
        Assert.AreEqual(0, board.Writes.Count);
        Assert.AreEqual(0, board.Controls.Core);
    }

    [TestMethod]
    public void DisconnectedMixedProfileRestoresOnlyItsOwnLightingJournalOnReconnect()
    {
        var session = Open();
        var before = session.ReadRecords();
        board.DisconnectAfterFirst = true;
        Assert.ThrowsException<IOException>(() => session.ApplyProfile(Mixed()));
        Assert.IsTrue(Open().ControlRecoveryPending);
        Assert.IsFalse(board.Fans.Active);
        Assert.IsTrue(session.Tuning().All(x => x.Current == 0));
        board.Offline = board.DisconnectAfterFirst = false;
        Open().RecoverControls();
        CollectionAssert.AreEqual(before, session.ReadRecords());
        Assert.IsFalse(session.RecoveryPending);
        Assert.IsFalse(session.CanUndo);
    }

    private sealed class Board : ReplayDevice, IStormDevice
    {
        public Parameters Controls { get; } = new();
        public ITuningControl Tuning => Controls;
        public Fan Fans { get; } = new();
        public IFanControl FanControl => Fans;
        public bool Offline, DisconnectAfterFirst, RejectSecond, Split, Conflict;
        public int Reads;
        public void CheckWriteAccess(bool lighting, bool streaming = false)
        {
            if (Conflict) throw new InvalidOperationException("busy");
        }
        public override ZoneRecord ReadZone(ZoneKey key)
        {
            Reads++;
            if (Offline) throw new IOException("offline");
            var row = base.ReadZone(key);
            if (!Split || key == new ZoneKey(0, 0)) return row;
            return new(key, row.Raw[..4] + "01" + row.Raw[6..]);
        }
        public List<ZoneKey> Writes { get; } = [];
        public void ExternalChange(ZoneKey key, int offset, byte value)
        {
            var bytes = Convert.FromHexString(base.ReadZone(key).Raw);
            bytes[offset] = value;
            base.WriteZone(new(key, Convert.ToHexString(bytes)));
        }
        public override void WriteZone(ZoneRecord record)
        {
            Writes.Add(record.Key);
            if (RejectSecond && Writes.Count == 2) throw new IOException("rejected");
            base.WriteZone(record);
            if (DisconnectAfterFirst && Writes.Count == 1) Offline = true;
        }
    }
}
