using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;
using ZOpenStorm.Core.Protocols;
using ZOpenStorm.Core.Tuning;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class SpecialTuningTests
{
    private static readonly DeviceIdentity Board = new("A", 0x1E0710DE, 0x251319DA, 1, 0, "V1", "driver", "N515C-1007");

    private static VoltageCapability Voltage(FireStormSample sample, VoltageKind kind) =>
        SpecialTuningCatalog.Describe(sample, Board).Voltages.Single(item => item.Kind == kind);

    [TestMethod]
    public void OfflineEvidenceDoesNotEnableAnActionOrInferSampleFromPci()
    {
        foreach (var sample in Enum.GetValues<FireStormSample>())
        {
            var info = SpecialTuningCatalog.Describe(sample, Board);
            Assert.AreEqual(3, info.Voltages.Select(v => v.Kind).Distinct().Count());
            Assert.IsTrue(info.Voltages.All(v => v.Sample == sample && v.DeviceKey == Board.Key && !v.CanWrite));
            Assert.IsFalse(info.CanWrite || info.CanEditCurve || info.OneClick.CanRun);
            Assert.IsFalse(info.DualBios.CanSwitch || info.DualBios.CanFlash);
            Assert.IsFalse(info.NvLink.CanConfigure || info.NvLink.CanReadBandwidth || info.NvLink.CanWriteLighting);
            Assert.IsFalse(info.Scanners.Any(s => s.CanRun) || info.Extensions.Any(e => e.CanWrite));
            bool modern = sample is not (FireStormSample.Unknown or FireStormSample.Gtx10);
            Assert.AreEqual(modern ? 2 : 0, info.Scanners.Count);
            Assert.AreEqual(modern, info.DualBios.RequiresRestart == true);
        }
        var unknown = SpecialTuningCatalog.Describe(FireStormSample.Unknown, Board);
        Assert.IsTrue(unknown.Voltages.All(v => v.Source == null && v.Unit == VoltageUnit.Unknown));
        Assert.IsNull(unknown.OneClick.MatchesDevice);
        Assert.IsNull(unknown.DualBios.RequiresRestart);
        Assert.IsNull(unknown.NvLink.DetectionSource);
        Assert.AreEqual(0, unknown.Extensions.Count);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => SpecialTuningCatalog.Describe((FireStormSample)99));
    }

    [TestMethod]
    public void MeasuredVoltageIsNotMaxVoltOrATargetAndInvalidReadbackIsNotZeroMillivolts()
    {
        var measured = Voltage(FireStormSample.Gtx10, VoltageKind.Measured);
        Assert.AreEqual(950, measured.Import(950, VoltageUnit.Millivolts).Value);
        StringAssert.Contains(measured.Source, "Core Voltage mV");
        Assert.ThrowsException<InvalidDataException>(() => measured.Import(0, VoltageUnit.Millivolts));
        Assert.ThrowsException<InvalidDataException>(() => measured.Import(75, VoltageUnit.Percent));
        var maxVolt = Voltage(FireStormSample.Gtx10, VoltageKind.Limit);
        Assert.IsNull(maxVolt.OfflineMaximum);
        Assert.AreEqual(VoltageUnit.Unknown, maxVolt.Unit);
        StringAssert.Contains(maxVolt.Source, "2/131.bin (GPU MAX VOLT)");
        foreach (var unit in Enum.GetValues<VoltageUnit>())
            Assert.ThrowsException<InvalidDataException>(() => maxVolt.Import(50, unit));
        Assert.ThrowsException<InvalidDataException>(() =>
            Voltage(FireStormSample.Gtx10, VoltageKind.Target).Import(950, VoltageUnit.Millivolts));
    }

    [TestMethod]
    [DataRow(FireStormSample.Early3)]
    [DataRow(FireStormSample.Rtx20)]
    [DataRow(FireStormSample.Rtx30)]
    public void PercentLimitIsBoundedAndRequiresAnExplicitUnit(FireStormSample sample)
    {
        var limit = Voltage(sample, VoltageKind.Limit);
        StringAssert.Contains(limit.Source, "2/131.bin");
        Assert.AreEqual(0, limit.Import(0, VoltageUnit.Percent).Value);
        Assert.AreEqual(100, limit.Import(100, VoltageUnit.Percent).Value);
        Assert.ThrowsException<InvalidDataException>(() => limit.Import(-1, VoltageUnit.Percent));
        Assert.ThrowsException<InvalidDataException>(() => limit.Import(101, VoltageUnit.Percent));
        Assert.ThrowsException<InvalidDataException>(() => limit.Import(100, VoltageUnit.Millivolts));
        Assert.ThrowsException<InvalidDataException>(() => limit.Import(100, VoltageUnit.Unknown));
        Assert.ThrowsException<InvalidDataException>(() => limit.Import(100, (VoltageUnit)42));
        var measured = Voltage(sample, VoltageKind.Measured);
        StringAssert.Contains(measured.Source, "Mon_Volt.png");
        Assert.AreEqual(950, measured.Import(950, VoltageUnit.Millivolts).Value);
        Assert.ThrowsException<InvalidDataException>(() => measured.Import(80, VoltageUnit.Percent));
    }

    [TestMethod]
    [DataRow(FireStormSample.Rtx40)]
    [DataRow(FireStormSample.Rtx50)]
    public void ModernCoreLabelDoesNotGiveOverVoltKeyAUnit(FireStormSample sample)
    {
        var target = Voltage(sample, VoltageKind.Target);
        StringAssert.Contains(target.Source, "PNG/331.bin");
        var observation = target.Import(975, VoltageUnit.Millivolts);
        Assert.AreEqual(975, observation.Value);
        Assert.AreSame(target, observation.Capability);
        var measured = Voltage(sample, VoltageKind.Measured).Import(975, VoltageUnit.Millivolts);
        StringAssert.Contains(measured.Capability.Source, "PNG/336.bin");
        Assert.AreNotEqual(measured.Capability.Kind, observation.Capability.Kind);
        Assert.ThrowsException<InvalidDataException>(() => target.Import(975, VoltageUnit.Unknown));
        Assert.ThrowsException<InvalidDataException>(() => target.Import(100, VoltageUnit.Percent));
        foreach (int value in new[] { -1, 0, 99, 2001, 975000 })
            Assert.ThrowsException<InvalidDataException>(() => target.Import(value, VoltageUnit.Millivolts));
        Assert.ThrowsException<InvalidDataException>(() => Voltage(sample, VoltageKind.Limit).Import(50, VoltageUnit.Percent));
    }

    [TestMethod]
    public void OneClickIsSpecificToSampleAndNvidiaDeviceId()
    {
        static bool? Match(FireStormSample sample, uint pciId) =>
            SpecialTuningCatalog.Describe(sample, Board with { PciId = pciId }).OneClick.MatchesDevice;

        Assert.AreEqual(true, Match(FireStormSample.Gtx10, 0x1B8210DE));
        Assert.AreEqual(false, Match(FireStormSample.Gtx10, 0x1B0610DE));
        foreach (uint pciId in new uint[] { 0x1E0410DE, 0x1E8210DE, 0x1F0210DE })
        {
            Assert.AreEqual(true, Match(FireStormSample.Early3, pciId));
            Assert.AreEqual(false, Match(FireStormSample.Gtx10, pciId));
        }
        Assert.AreEqual(false, Match(FireStormSample.Early3, Board.PciId));
        Assert.AreEqual(false, Match(FireStormSample.Early3, 0x1E041002));
        Assert.IsNull(Match(FireStormSample.Rtx20, 0x1E0410DE));
        Assert.IsNull(SpecialTuningCatalog.Describe(FireStormSample.Early3).OneClick.MatchesDevice);
    }

    [TestMethod]
    public void DualBiosRequiresNewBootAndSameBoardReadbackAndDoesNotInferFromBiosString()
    {
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var bios = SpecialTuningCatalog.Describe(FireStormSample.Early3, Board).DualBios;
        var original = bios.Observe(before, DualBiosMode.Quiet);
        var pending = original.RecordRequest(DualBiosMode.Amplify);
        Assert.AreEqual(DualBiosPhase.Observed, original.Phase);
        Assert.AreEqual(DualBiosPhase.PendingRestart, pending.Phase);
        Assert.AreEqual(DualBiosMode.Quiet, pending.Current);
        Assert.AreEqual(DualBiosMode.Amplify, pending.Requested);
        Assert.AreSame(pending, pending.Recheck(Board, before, DualBiosMode.Amplify));
        var changed = Board with { Bios = "V2", Driver = "new driver" };
        var missing = pending.Recheck(changed, after, DualBiosMode.Unknown);
        Assert.AreEqual(DualBiosPhase.AwaitingReadback, missing.Phase);
        Assert.AreEqual(DualBiosMode.Unknown, missing.Current);
        var verified = missing.Recheck(changed, after, DualBiosMode.Amplify);
        Assert.AreEqual(DualBiosPhase.Verified, verified.Phase);
        Assert.AreEqual(DualBiosMode.Amplify, verified.Current);
        Assert.AreEqual(before, verified.InitialBootId);
        Assert.AreEqual(after, verified.RecheckedBootId);
        Assert.AreEqual(DualBiosPhase.Mismatch, pending.Recheck(changed, after, DualBiosMode.Quiet).Phase);
        Assert.ThrowsException<InvalidDataException>(() => verified.Recheck(changed, after, DualBiosMode.Quiet));
    }

    [TestMethod]
    public void DualBiosRejectsUnknownModesMissingIdentityAndCrossBoardReadback()
    {
        var boot = Guid.NewGuid();
        var bios = SpecialTuningCatalog.Describe(FireStormSample.Rtx40, Board).DualBios;
        var current = bios.Observe(boot, DualBiosMode.Quiet);
        var pending = current.RecordRequest(DualBiosMode.Amplify);
        foreach (var other in new[] { Board with { PciId = 0x1E0410DE }, Board with { SubsystemId = 0x250019DA },
                     Board with { Bus = 2 }, Board with { Slot = 1 }, Board with { Demo = true }, Board with { Controller = "X" } })
            Assert.ThrowsException<InvalidDataException>(() => pending.Recheck(other, Guid.NewGuid(), DualBiosMode.Amplify));
        Assert.ThrowsException<InvalidDataException>(() => bios.Observe(Guid.Empty, DualBiosMode.Quiet));
        Assert.ThrowsException<InvalidDataException>(() => bios.Observe(boot, (DualBiosMode)42));
        Assert.ThrowsException<InvalidDataException>(() => bios.Observe(boot, DualBiosMode.Unknown).RecordRequest(DualBiosMode.Quiet));
        Assert.ThrowsException<InvalidDataException>(() => current.RecordRequest(DualBiosMode.Unknown));
        Assert.ThrowsException<InvalidDataException>(() => current.RecordRequest(DualBiosMode.Quiet));
        Assert.ThrowsException<InvalidDataException>(() => pending.RecordRequest(DualBiosMode.Amplify));
        Assert.ThrowsException<InvalidDataException>(() => pending.Recheck(Board, Guid.Empty, DualBiosMode.Amplify));
        Assert.ThrowsException<InvalidDataException>(() => pending.Recheck(Board, Guid.NewGuid(), (DualBiosMode)42));
        Assert.ThrowsException<InvalidDataException>(() => SpecialTuningCatalog.Describe(FireStormSample.Rtx40,
            Board with { Bus = null }).DualBios.Observe(boot, DualBiosMode.Quiet));
        Assert.ThrowsException<InvalidDataException>(() => SpecialTuningCatalog.Describe(FireStormSample.Gtx10,
            Board).DualBios.Observe(boot, DualBiosMode.Quiet));
    }

    [TestMethod]
    public void NvLinkNeedsMatchingVendorDeviceAndExactlyTwoNodesAndHasSeparateLightingEvidence()
    {
        foreach (var sample in new[] { FireStormSample.Early3, FireStormSample.Rtx20, FireStormSample.Rtx30 })
        {
            var link = SpecialTuningCatalog.Describe(sample, Board).NvLink;
            Assert.IsTrue(link.MatchesAdapter(0x10DE, 0x1E07, 2));
            Assert.IsFalse(link.MatchesAdapter(0x10DE, 0x1E07, 1));
            Assert.IsFalse(link.MatchesAdapter(0x10DE, 0x1E07, 3));
            Assert.IsFalse(link.MatchesAdapter(0x10DE, 0x1E04, 2));
            Assert.IsFalse(link.MatchesAdapter(0x1002, 0x1E07, 2));
            Assert.AreEqual(sample == FireStormSample.Rtx20, link.LightingSource != null);
        }
        foreach (var sample in new[] { FireStormSample.Gtx10, FireStormSample.Rtx40, FireStormSample.Rtx50 })
            Assert.IsFalse(SpecialTuningCatalog.Describe(sample, Board).NvLink.MatchesAdapter(0x10DE, 0x1E07, 2));
        Assert.IsFalse(SpecialTuningCatalog.Describe(FireStormSample.Rtx20).NvLink.MatchesAdapter(0x10DE, 0x1E07, 2));
    }

    [TestMethod]
    public void ExtensionsRetainIndependentScopeAndDiagnosticsSerializeEvidence()
    {
        var early = SpecialTuningCatalog.Describe(FireStormSample.Early3, Board);
        Assert.AreEqual("VID_2047/PID_0310", early.Extensions.Single().Scope);
        Assert.AreEqual("pcpartner LAN", SpecialTuningCatalog.Describe(FireStormSample.Rtx30).Extensions.Single().Name);
        Assert.AreEqual(0, SpecialTuningCatalog.Describe(FireStormSample.Rtx40).Extensions.Count);
        var modern = SpecialTuningCatalog.Describe(FireStormSample.Rtx50);
        Assert.AreEqual("ZT-B50710B-10P", modern.Extensions.Single(e => e.Name == "SPECTRA LINK").Scope);
        var json = JsonSerializer.SerializeToElement(modern);
        Assert.AreEqual("Rtx50", json.GetProperty("Sample").GetString());
        Assert.AreEqual("Scanner30_FDD0FF9C", json.GetProperty("Scanners")[1].GetProperty("Source").GetString());
        Assert.AreEqual("Millivolts", json.GetProperty("Voltages")[2].GetProperty("Unit").GetString());
        Assert.IsFalse(json.GetProperty("CanWrite").GetBoolean());
    }
}
