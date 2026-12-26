using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.ModernChannel;
using static ZOpenStorm.Core.Protocols.ModernProtocol;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class ModernAuxiliaryTests
{
    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void PStateSwitchIsNeitherCommitNorSelectorReadback(FireStormSample sample)
    {
        var direct = InspectBranch(sample, 3, null, new(Write96: true, Special: true));
        var legacy = InspectBranch(sample, 3, null, new(Write96: false, Special: true));
        Assert.AreEqual((byte)0, DecodeAuxiliary(direct, PState, [new(direct, false, 0x96, null, [0x16, 0])]));
        Assert.AreEqual((byte)1, DecodeAuxiliary(legacy, PState, [new(legacy, false, 0x92, 0xA2, [1])]));
        Assert.AreEqual(ModernConfirmation.NoSend, CheckPState(direct, 0, 0, []));
        Assert.AreEqual(ModernConfirmation.Unconfirmed,
            CheckPState(direct, 0, 8, [new(direct, false, 0x96, null, [0x16, 0])]));
        Assert.AreEqual(ModernConfirmation.Unconfirmed,
            CheckPState(legacy, 0, 2, [new(legacy, false, 0x92, 0xA2, [1])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            CheckPState(legacy, 8, 0, [new(legacy, false, 0x92, 0xA2, [0])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(direct, PState, [new(direct, false, 0x96, null, [0x17, 1])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(legacy, PState, [new(legacy, true, 0x92, 0xA2, [1])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(legacy, PState, [new(legacy, false, 0x92, 0xA2, [2])]));
        Assert.AreEqual(ModernConfirmation.Unconfirmed, legacy.Confirmation);
    }

    [TestMethod]
    public void SubtypeElevenReturnsBeforePStatePolling()
    {
        var disabled = InspectBranch(Rtx50, 11, 11, new(true, true));
        var active = InspectBranch(Rtx50, 11, 10, new(true, true));
        Assert.AreEqual(ModernConfirmation.NoSend, CheckPState(disabled, 8, 0, []));
        Assert.ThrowsException<InvalidDataException>(() => CheckPState(active, 8, 0, []));
        Assert.ThrowsException<InvalidDataException>(() =>
            CheckPState(disabled, 8, 0, [new(disabled, false, 0x96, null, [0x16, 1])]));
        Assert.IsFalse(InspectBranch(Rtx40, 7, null, new(false, false)).TracksPState);
    }

    [TestMethod]
    public void Rtx40SelectedStateAndRealRegistersAreDistinct()
    {
        var version = Identify(Rtx40, 0x92, 0xA0, [.. "N675E-1019"u8, .. new byte[22]]);
        var branch = Dispatch(version, new(false, false));
        ModernTransfer select = new(branch, false, 0x92, null, [0xB8]);
        ModernTransfer response = new(branch, true, 0x92, null, [1]);
        Assert.AreEqual((byte)1, DecodeAuxiliary(branch, State, [select, response]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeAuxiliary(branch, State, [response]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(branch, State, [select, new(branch, true, 0x92, 0xB8, [1])]));
        Assert.AreEqual((byte)0, DecodeAuxiliary(branch, Switch, [new(branch, false, 0x92, null, [0xB7, 0])]));
        Assert.AreEqual((byte)223, DecodeAuxiliary(branch, Brightness, [new(branch, false, 0x92, 0xA3, [223])]));
        Assert.AreEqual((byte)1, DecodeAuxiliary(branch, Enable, [new(branch, false, 0x92, 0xA0, [1, .. new byte[29]])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(branch, Enable, [new(branch, false, 0x92, 0xA0, [0x10, .. new byte[29]])]));
        var switched = SwitchCard(version, true);
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(switched, Switch, [new(switched, false, 0x92, null, [0xB7, 0])]));
    }

    [TestMethod]
    public void Rtx40BrightnessAndEnableRouteByIndependentFields()
    {
        var version = Identify(Rtx40, 0x96, 0xF0, [.. "N707E"u8, .. new byte[27]]);
        var branch = Dispatch(version, new(true, true));
        Assert.AreEqual((byte)1, DecodeAuxiliary(branch, State, [new(branch, true, 0x96, 0x12, [1])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(branch, State, [new(branch, true, 0x96, 0x12, [255])]));
        Assert.AreEqual((byte)1, DecodeAuxiliary(branch, Switch, [new(branch, false, 0x96, null, [0x12, 1])]));
        Assert.AreEqual((byte)42, DecodeAuxiliary(branch, Brightness, [new(branch, false, 0x96, null, [0x13, 42])]));
        Assert.AreEqual((byte)0, DecodeAuxiliary(branch, Enable, [new(branch, false, 0x96, null, [0x10, 0])]));
        var type4 = InspectBranch(Rtx40, 4, null, new(false, false));
        Assert.AreEqual((byte)42, DecodeAuxiliary(type4, Brightness, [new(type4, false, 0x92, null, [0x13, 42])]));
        Assert.AreEqual((byte)1, DecodeAuxiliary(type4, Enable, [new(type4, false, 0x92, null, [0x10, 1])]));
        Assert.AreEqual((byte)3, DecodeAuxiliary(type4, InitF1, [new(type4, false, 0x92, null, [0xF1, 3])]));
        var config = InspectBranch(Rtx40, 7, null, default);
        ModernTransfer disable = new(config, false, 0x94, 0x5A, [0, 0, 5, 1, 2, 3, 0x2D, 10, 5, .. new byte[23]]);
        Assert.AreEqual((byte)0, DecodeAuxiliary(config, Enable, [disable]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(config, [disable]));
    }

    [TestMethod]
    public void Rtx50Status18IsARegisterAndCommand18IsPayloadOnly()
    {
        var branch = InspectBranch(Rtx50, 11, 10, new(true, true));
        ModernTransfer command = new(branch, false, 0x96, null, [0x18, 2]);
        ModernTransfer status = new(branch, true, 0x96, 0x18, [2]);
        Assert.AreEqual((byte)2, DecodeAuxiliary(branch, Status18, [status]));
        Assert.AreEqual((byte)2, DecodeAuxiliary(branch, Command18, [command]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeAuxiliary(branch, Command18, [status]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeAuxiliary(branch, Status18, [command]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(branch, Command18, [new(branch, false, 0x96, null, [0x18, 0])]));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(branch, Brightness, [new(branch, false, 0x96, null, [0x13, 42])]));
        var older = InspectBranch(Rtx40, 8, null, new(true, true));
        Assert.ThrowsException<InvalidDataException>(() =>
            DecodeAuxiliary(older, Command18, [new(older, false, 0x96, null, [0x18, 2])]));
    }
}
