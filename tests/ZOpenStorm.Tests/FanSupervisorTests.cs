using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class FanSupervisorTests
{
    private static CurvePoint[] Curve => [new(35, 35), new(50, 45), new(65, 70), new(80, 100)];
    private readonly Driver driver = new();

    [TestMethod]
    public void F1F2CurveRoundsUpAndChecksBothReadbacksEvenAtUnchangedLimit()
    {
        using var fans = driver.Open();
        var points = Curve;
        fans.SetCurve(0, points);
        Assert.AreEqual(54u, driver.Target[0]);
        CollectionAssert.AreEqual(new[] { "P0", "T0", "S0=54", "P0", "T0" }, driver.Log);
        points[2] = new(65, 99);
        fans.Capture()[0].Points[2] = new(65, 98);
        Assert.AreEqual(70, fans.Capture()[0].Points[2].DutyPercent);
        driver.Temperature = 80;
        driver.Advance();
        Assert.AreEqual(100u, driver.Target[0]);
        driver.Log.Clear();
        driver.Advance();
        CollectionAssert.AreEqual(new[] { "P0", "T0" }, driver.Log);
        Assert.AreEqual(2, driver.Writes.Count);
        var state = fans.ReadStates()[0];
        Assert.AreEqual(FanOwnership.LocalManual, state.Ownership);
        Assert.AreEqual(100, state.TargetPercent);
        Assert.AreEqual(driver.GetUtcNow(), state.ObservedAt);
    }

    [TestMethod]
    public void CurveAndFixedDutyRespectDriverBoundsAndThermalOverride()
    {
        using var fans = driver.Open(maximum: 83);
        Assert.ThrowsException<ArgumentException>(() => fans.SetDuty(0, 24));
        Assert.ThrowsException<ArgumentException>(() => fans.SetCurve(0, Curve));
        Assert.ThrowsException<ArgumentException>(() => fans.SetCurve(0, [new(30, 40), new(60, 39)]));
        Assert.ThrowsException<ArgumentException>(() => fans.SetCurve(0, [new(30, 40), new(30, 41)]));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => fans.SetDuty(2, 60));
        Assert.AreEqual(0, driver.Log.Count);
        fans.SetDuty(0, 25);
        driver.Temperature = 80;
        driver.Advance();
        driver.Temperature = 79;
        driver.Advance();
        CollectionAssert.AreEqual(new[] { "S0=25", "S0=83", "S0=25" }, driver.Writes);
    }

    [TestMethod]
    public void RecoveryRechecksOwnershipInsideTheFanLock()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 60);
        var expected = fans.Capture().Single();
        var original = new FanSchedule(0, [new(0, 55)]);
        driver.Policy[0] = 0;
        fans.RestoreOwnedCurve(expected, original);
        Assert.IsFalse(fans.Active);
        CollectionAssert.AreEqual(new[] { "S0=60" }, driver.Writes);
    }

    [TestMethod]
    public void F3ExternalTargetCancelsEvenAtFullDutyWithoutSettingOrRestoringOverIt()
    {
        using var fans = driver.Open();
        driver.Temperature = 80;
        fans.SetCurve(0, Curve);
        driver.Target[0] = 40;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        Assert.IsFalse(driver.Armed);
        StringAssert.Contains(fans.Status, "40%");
        var state = fans.ReadStates()[0];
        Assert.AreEqual(FanOwnership.ExternalManual, state.Ownership);
        Assert.AreEqual(40, state.TargetPercent);
        Assert.IsNull(state.Schedule);
        Assert.ThrowsException<InvalidOperationException>(() => fans.SetDuty(0, 100));
        Assert.ThrowsException<InvalidOperationException>(() => fans.RestoreAutomatic(0));
        fans.ReleaseControl();
        CollectionAssert.AreEqual(new[] { "S0=100" }, driver.Writes);
    }

    [TestMethod]
    public void F4HighTemperatureReleasesAllEvenOnDirectEdit()
    {
        using var fans = driver.Open();
        fans.SetDuty(1, 65);
        fans.SetDuty(0, 60);
        driver.Temperature = 85;
        Assert.ThrowsException<InvalidOperationException>(() => fans.SetDuty(0, 70));
        Assert.IsFalse(fans.Active);
        CollectionAssert.AreEquivalent(new[] { "S1=65", "S0=60", "R0", "R1" }, driver.Writes);
        Assert.IsTrue(fans.ReadStates().All(state => state.Ownership == FanOwnership.DriverAutomatic));
        StringAssert.Contains(fans.Status, "85");
    }

    [TestMethod]
    public void F5F6ExternalAutomaticInvalidatesCacheAndExplicitRetakeReallyWrites()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 60);
        driver.Policy[0] = 0; // Same target, different policy.
        driver.Advance();
        Assert.IsFalse(fans.Active);
        Assert.AreEqual(0, fans.Capture().Length);
        StringAssert.Contains(fans.Status, "自动");
        CollectionAssert.AreEqual(new[] { "S0=60" }, driver.Writes);
        driver.Log.Clear();
        fans.SetDuty(0, 60);
        CollectionAssert.AreEqual(new[] { "P0", "T0", "S0=60", "P0", "T0" }, driver.Log);
        Assert.AreEqual(1u, driver.Policy[0]);
        Assert.AreEqual("", fans.Status);
    }

    [TestMethod]
    public void F7F8InvalidTemperatureAndRejectedRestoreSuspendAllCurveWritesUntilConfirmed()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 60);
        driver.Temperature = 0;
        driver.Refuse = true;
        driver.Advance();
        Assert.IsTrue(fans.Active);
        Assert.AreEqual(FanOwnership.RecoveryPending, fans.ReadStates()[0].Ownership);
        StringAssert.Contains(fans.Status, "拒绝");
        Assert.ThrowsException<InvalidOperationException>(() => fans.Capture());
        driver.Temperature = 80;
        Assert.ThrowsException<InvalidOperationException>(() => fans.SetDuty(0, 65));
        driver.Refuse = false;
        driver.IgnoreRestore = true;
        driver.Advance();
        Assert.IsTrue(fans.Active, "NVML success without policy change cannot clear recovery.");
        driver.IgnoreRestore = false;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        Assert.IsTrue(fans.IsAutomatic(0));
        Assert.IsFalse(driver.Armed);
        CollectionAssert.AreEqual(new[] { "S0=60", "R0", "R0", "R0" }, driver.Writes);
    }

    [TestMethod]
    public void F9FireStormStopsWritesAndRestoresOnlyUnchangedChannels()
    {
        using var fans = driver.Open();
        fans.SetDuty(1, 65);
        fans.SetDuty(0, 60);
        driver.Target[1] = 77;
        driver.Conflict = true;
        driver.Advance();
        Assert.ThrowsException<InvalidOperationException>(() => fans.SetDuty(0, 55));
        Assert.IsFalse(fans.Active);
        Assert.AreEqual(77u, driver.Target[1]);
        Assert.IsTrue(fans.IsAutomatic(0));
        CollectionAssert.AreEqual(new[] { "S1=65", "S0=60", "R0" }, driver.Writes);
        StringAssert.Contains(fans.Status, "FireStorm");
    }

    [TestMethod]
    public void FireStormStartingBetweenChannelsStopsTheSecondWriteInTheSameRound()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 60);
        fans.SetDuty(1, 55);
        driver.AfterSet = () => driver.Conflict = true;
        driver.Temperature = 80;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        Assert.AreEqual(1, driver.Writes.Count(entry => entry.EndsWith("=100", StringComparison.Ordinal)));
        Assert.IsTrue(fans.IsAutomatic(0));
        Assert.IsTrue(fans.IsAutomatic(1));
    }

    [TestMethod]
    public void F10F11EmptyLocalCaptureIsNotProofOfAutomaticPolicyAfterRestart()
    {
        driver.Policy[1] = 1;
        driver.Target[1] = 65;
        using var fans = driver.Open();
        IFanPolicyReader reader = fans;
        Assert.AreEqual(0, fans.Capture().Length);
        var states = fans.ReadStates();
        Assert.AreEqual(FanOwnership.DriverAutomatic, states[0].Ownership);
        Assert.AreEqual(FanOwnership.ExternalManual, states[1].Ownership);
        Assert.IsFalse(states[1].CanSet);
        Assert.IsFalse(reader.IsAutomatic(1));
        Assert.ThrowsException<InvalidOperationException>(() => fans.SetDuty(1, 60));
        Assert.ThrowsException<InvalidOperationException>(() => fans.RestoreAutomatic(1));
        driver.Policy[1] = 7;
        Assert.ThrowsException<IOException>(() => reader.IsAutomatic(1));
        Assert.AreEqual(FanOwnership.Unknown, fans.ReadStates()[1].Ownership);
        driver.Policy[1] = 0;
        Assert.IsTrue(reader.IsAutomatic(1));
        Assert.AreEqual(0, driver.Writes.Count);
    }

    [TestMethod]
    public void SessionManualAndAutomaticEditsRequireVerifiedReadbackAcrossRestart()
    {
        using var fans = driver.Open();
        var board = new TestBoard(fans);
        var root = Directory.CreateTempSubdirectory("ZOpenStorm.FanTests-");
        try
        {
            var session = new DeviceSession(board, new(root.FullName, board.Identity));
            session.SetCooling(0, [new(0, 60)]);
            Assert.AreEqual(60, session.CaptureCooling().Single().Points[0].DutyPercent);
            session.SetCooling(0, []);
            Assert.IsTrue(fans.IsAutomatic(0));
            Assert.IsFalse(session.ControlRecoveryPending);

            // The request reached the driver, but another controller changed the target.
            driver.AfterSet = () => driver.Target[0] = 65;
            Assert.ThrowsException<IOException>(() => session.SetCooling(0, [new(0, 60)]));
            Assert.IsTrue(session.ControlRecoveryPending);
            CollectionAssert.AreEqual(new[] { "S0=60", "R0", "S0=60" }, driver.Writes);

            var restarted = new Driver();
            restarted.Policy[0] = driver.Policy[0];
            restarted.Target[0] = driver.Target[0];
            using var fresh = restarted.Open();
            var reopened = new DeviceSession(new TestBoard(fresh), new(root.FullName, board.Identity));
            Assert.AreEqual(0, fresh.Capture().Length);
            Assert.ThrowsException<InvalidOperationException>(() => reopened.CaptureCooling());
            Assert.ThrowsException<IOException>(() => reopened.RecoverControls());
            Assert.IsTrue(reopened.ControlRecoveryPending);
            restarted.Policy[0] = 0;
            reopened.RecoverControls();
            Assert.IsFalse(reopened.ControlRecoveryPending);
            Assert.AreEqual(0, restarted.Writes.Count);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class TestBoard(IFanControl fans) : IStormDevice
    {
        public DeviceIdentity Identity { get; } = new("fan-test", 1, 2, 3, 4, "", "", "", Demo: true);
        public IFanControl FanControl => fans;
        public Telemetry Sample() => throw new NotSupportedException();
        public ZoneRecord ReadZone(ZoneKey key) => throw new NotSupportedException();
        public void WriteZone(ZoneRecord record) => throw new NotSupportedException();
        public void SetPower(bool enabled) => throw new NotSupportedException();
        public void RequestBank(byte bank) => throw new NotSupportedException();
        public void SendEnvelope(byte level) => throw new NotSupportedException();
    }

    [TestMethod]
    public void NoTargetExportBadValueAndPolicyReadFailureNeverAuthorizeControl()
    {
        using var fans = driver.Open();
        driver.Target[0] = null;
        driver.Target[1] = 101;
        foreach (var state in fans.ReadStates())
        {
            Assert.IsFalse(state.CanSet);
            Assert.IsNull(state.TargetPercent);
            StringAssert.Contains(state.Detail, "目标");
            Assert.IsTrue(fans.IsAutomatic(state.Channel), "Policy and target have independent validity.");
            Assert.ThrowsException<IOException>(() => fans.SetDuty(state.Channel, 65));
        }
        driver.Target[0] = 44;
        driver.BrokenPolicy = true;
        var unknown = fans.ReadStates()[0];
        Assert.AreEqual(44, unknown.TargetPercent, "A policy failure must not skip the target query.");
        Assert.AreEqual(FanOwnership.Unknown, unknown.Ownership);
        Assert.ThrowsException<IOException>(() => fans.IsAutomatic(0));
        Assert.ThrowsException<IOException>(() => fans.SetDuty(0, 60));
        Assert.AreEqual(0, driver.Writes.Count);
    }

    [TestMethod]
    public void DualChannelsFollowIndicesAndLossOnOneDoesNotHideTheOther()
    {
        using var fans = driver.Open();
        fans.SetCurve(1, Curve);
        fans.SetDuty(0, 65);
        driver.Target[1] = 72;
        driver.Temperature = 80;
        driver.Advance();
        var active = fans.Capture().Single();
        Assert.AreEqual(0u, active.Channel);
        Assert.AreEqual(65, active.Points[0].DutyPercent);
        Assert.AreEqual(72u, driver.Target[1]);
        Assert.AreEqual(100u, driver.Target[0]);
        fans.ReleaseControl();
        CollectionAssert.AreEqual(new[] { "S1=54", "S0=65", "S0=100", "R0" }, driver.Writes);
    }

    [TestMethod]
    public void LockTimeoutLeavesNoUnlockedWriteAndRetryRechecksOwnership()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 65);
        fans.SetDuty(1, 55);
        driver.Blocked = true;
        driver.Log.Clear();
        driver.Advance();
        Assert.IsTrue(fans.Active);
        Assert.IsTrue(driver.Armed);
        StringAssert.Contains(fans.Status, "超时");
        Assert.ThrowsException<TimeoutException>(() => fans.ReleaseControl());
        Assert.AreEqual(0, driver.Log.Count);
        driver.Blocked = false;
        driver.Target[1] = 70;
        driver.Temperature = 80;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        CollectionAssert.AreEqual(new[] { "S0=65", "S1=55", "R0" }, driver.Writes);
    }

    [TestMethod]
    public void FanMutexIsPerCardAndIndependentOfLongLightingTransactions()
    {
        var id = new DeviceIdentity("test", 1, 2, (uint)Random.Shared.Next(), 0, "", "", "", Demo: true);
        static Exception? TryOnAnotherThread(DeviceIdentity card)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { new FanLock(card).Run(() => { }); }
                catch (Exception ex) { failure = ex; }
            });
            thread.Start();
            Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(5)));
            return failure;
        }

        var bus = DeviceLock.BusKey(id);
        Assert.IsNull(DeviceLock.Run(bus, () => TryOnAnotherThread(id)));
        DeviceLock.Run("fans-" + bus, () =>
        {
            Assert.IsInstanceOfType<TimeoutException>(TryOnAnotherThread(id));
            Assert.IsNull(TryOnAnotherThread(id with { Slot = 1 }));
            return true;
        });
    }

    [TestMethod]
    public void MissingTargetSuspendsControlThenReleasesOnlyIfOwnershipStillMatches()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 60);
        driver.BrokenTarget = true;
        driver.Advance();
        driver.Advance();
        Assert.AreEqual(FanOwnership.RecoveryPending, fans.ReadStates()[0].Ownership);
        Assert.AreEqual(1, driver.Writes.Count);
        driver.BrokenTarget = false;
        driver.Advance();
        CollectionAssert.AreEqual(new[] { "S0=60", "R0" }, driver.Writes);
        Assert.IsFalse(fans.Active);
    }

    [TestMethod]
    public void RecoveryDoesNotOverwriteANewExternalTargetAfterAnEarlierRefusal()
    {
        using var fans = driver.Open();
        fans.SetDuty(1, 65);
        driver.Refuse = true;
        Assert.ThrowsException<IOException>(() => fans.RestoreAutomatic(1));
        driver.Refuse = false;
        driver.Target[1] = 40;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        Assert.AreEqual(FanOwnership.ExternalManual, fans.ReadStates()[1].Ownership);
        CollectionAssert.AreEqual(new[] { "S1=65", "R1" }, driver.Writes);
    }

    [TestMethod]
    public void RestoreWithLostReplyWaitsForReadbackWithoutRepeatingACommittedWrite()
    {
        using var fans = driver.Open();
        fans.SetDuty(0, 60);
        driver.AfterRestore = () => driver.BrokenPolicy = true;
        Assert.ThrowsException<IOException>(() => fans.RestoreAutomatic(0));
        Assert.IsTrue(fans.Active);
        driver.BrokenPolicy = false;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        CollectionAssert.AreEqual(new[] { "S0=60", "R0" }, driver.Writes);
    }

    [TestMethod]
    public void SuccessWithWrongTargetOrPolicyCannotBeReportedAsApplied()
    {
        using var fans = driver.Open();
        driver.AfterSet = () => driver.Target[0] = 48;
        Assert.ThrowsException<IOException>(() => fans.SetDuty(0, 60));
        Assert.IsFalse(fans.Active);
        Assert.AreEqual(48u, driver.Target[0]);
        driver.AfterSet = () => driver.Policy[1] = 0;
        Assert.ThrowsException<IOException>(() => fans.SetDuty(1, 60));
        Assert.AreEqual(0, fans.Capture().Length);
        CollectionAssert.AreEqual(new[] { "S0=60", "S1=60" }, driver.Writes);
    }

    [TestMethod]
    public void SetMayHaveCommittedBeforeFailureAndDisposeMustKeepRetryAlive()
    {
        var fans = driver.Open();
        driver.AfterSet = () => throw new IOException("写后断线");
        driver.Refuse = true;
        Assert.ThrowsException<IOException>(() => fans.SetDuty(0, 60));
        Assert.ThrowsException<IOException>(() => fans.Dispose());
        Assert.IsTrue(driver.Armed);
        driver.Refuse = false;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        fans.Dispose();
        fans.Dispose();
        Assert.ThrowsException<ObjectDisposedException>(() => fans.RestoreAutomatic(0));
        CollectionAssert.AreEqual(new[] { "S0=60", "R0", "R0", "R0" }, driver.Writes);
    }

    [DataTestMethod]
    [DataRow(85)]
    [DataRow(126)]
    [DataRow(-1)]
    public void SensorGuardRunsBeforeAnyCurveUpdate(int temperature)
    {
        using var fans = driver.Open();
        fans.SetCurve(0, Curve);
        driver.Temperature = temperature;
        driver.Advance();
        Assert.IsFalse(fans.Active);
        Assert.IsTrue(fans.IsAutomatic(0));
        CollectionAssert.AreEqual(new[] { "S0=54", "R0" }, driver.Writes);
    }

    // Manually advance the production one-shot timer. No NVML library or process scan.
    private sealed class Driver : TimeProvider, ITimer, IFanDriver
    {
        public readonly uint[] Policy = [0, 0];
        public readonly uint?[] Target = [0, 0];
        public readonly List<string> Log = [], Writes = [];
        public int Temperature = 55;
        public bool Armed, Blocked, Conflict, BrokenPolicy, BrokenTarget, Refuse, IgnoreRestore;
        public Action? AfterSet, AfterRestore;
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        private TimerCallback? tick;
        private bool locked;

        public FanSupervisor Open(int maximum = 100) => new(this, new(2, 25, maximum), this);
        public override DateTimeOffset GetUtcNow() => now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            tick = callback;
            Change(dueTime, period);
            return this;
        }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Assert.AreEqual(Timeout.InfiniteTimeSpan, period);
            Armed = dueTime != Timeout.InfiniteTimeSpan;
            return true;
        }
        public void Advance()
        {
            Assert.IsTrue(Armed, "The safety timer was not scheduled.");
            Armed = false;
            now = now.AddSeconds(1);
            tick!(null);
        }
        public void Dispose() => Armed = false;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }

        public void RunLocked(Action action)
        {
            if (Blocked) throw new TimeoutException("锁超时");
            Assert.IsFalse(locked);
            locked = true;
            try { action(); }
            finally { locked = false; }
        }
        public bool FireStormRunning() => Conflict;
        public uint ReadTemperature() => Temperature < 0 ? throw new IOException("传感器断线") : (uint)Temperature;
        public uint ReadPolicy(uint channel)
        {
            Assert.IsTrue(locked);
            Log.Add($"P{channel}");
            return BrokenPolicy ? throw new IOException("策略断线") : Policy[channel];
        }
        public uint? ReadTarget(uint channel)
        {
            Assert.IsTrue(locked);
            Log.Add($"T{channel}");
            return BrokenTarget ? throw new IOException("目标断线") : Target[channel];
        }
        public void Set(uint channel, int duty)
        {
            Assert.IsTrue(locked);
            Log.Add($"S{channel}={duty}");
            Writes.Add(Log[^1]);
            Policy[channel] = 1;
            Target[channel] = (uint)duty;
            AfterSet?.Invoke();
        }
        public void Restore(uint channel)
        {
            Assert.IsTrue(locked);
            Log.Add($"R{channel}");
            Writes.Add(Log[^1]);
            if (Refuse) throw new UnauthorizedAccessException("拒绝交还");
            if (!IgnoreRestore) Policy[channel] = 0;
            AfterRestore?.Invoke();
        }
    }
}
