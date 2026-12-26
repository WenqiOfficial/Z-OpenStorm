using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.ModernProtocol;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class ModernTraceTests
{
    private static ModernTransfer Payload(ModernDispatch branch, byte device, string hex) =>
        new(branch, false, device, null, Convert.FromHexString(hex));

    private static ModernTransfer[] Registers(ModernDispatch branch, byte device, string addresses, string values)
    {
        byte[] data = Convert.FromHexString(values);
        return Convert.FromHexString(addresses)
            .Select((address, i) => new ModernTransfer(branch, true, device, address, [data[i]])).ToArray();
    }

    private static ModernTransfer[] Commands(ModernDispatch branch, byte device, string hex) =>
        hex.Split(' ').Select(pair => Payload(branch, device, pair)).ToArray();

    private static readonly byte[] Ramp = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    [TestMethod]
    public void UnifiedCaptureRejectsASecondCardsConfigWithSameLengthAndMainType()
    {
        const string capture = """
            {"FileVersion":"5.0.0.017E",
             "VersionRead":{"IsRead":true,"Device":148,"Register":90,
                "Data":"4E373634452D3130000000000000000000000000000000000000000000000000"},
             "Modern":{"Special":true},
             "Trace":[{"IsRead":true,"Device":148,"Register":90,
                "Data":"4E373634452D3130000001050203040000060000000000000000000000000000"}]}
            """;
        var result = OfflineAnalysis.Inspect(capture);
        Assert.IsFalse(result.CanWrite);
        Assert.AreEqual(new ModernFields(4, 2, 3, 4, Field7: 6), ((ModernReadback)result.Decoded!).Fields);
        Assert.ThrowsException<InvalidDataException>(() =>
            OfflineAnalysis.Inspect(capture.Replace("313000000105", "313100000105", StringComparison.Ordinal)));
        // Same 10 suffix and subtype, but a different full version header.
        Assert.ThrowsException<InvalidDataException>(() =>
            OfflineAnalysis.Inspect(capture.Replace("313000000105", "313030310105", StringComparison.Ordinal)));
        Assert.ThrowsException<InvalidDataException>(() =>
            OfflineAnalysis.Inspect(capture.Replace("5.0.0.017E", "4.0.0.023E", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void SingleAndLoopPathsDoNotShareImplicitGates()
    {
        var single = InspectBranch(Rtx40, 3, null, new(true, true, false, true));
        var block = Commands(single, 0x96, "200A06060708091011120B0A0C0D130F00 1701");
        Assert.AreEqual((byte)6, DecodeWrites(single, block).Records.Single().Item);
        Assert.AreEqual(ModernWritePath.Unknown, InspectBranch(Rtx40, 3, null, new(true, true, false)).Write);
        Assert.AreEqual(ModernWritePath.NoSend, InspectBranch(Rtx40, 5, null, new(Special: false)).Write);
        Assert.AreEqual(3, InspectBranch(Rtx40, 1, null, new(false, false, false, false)).WriteItems);
        Assert.AreEqual(4, InspectBranch(Rtx40, 8, null, new(true, true, false, false)).WriteItems);
        Assert.AreEqual(2, InspectBranch(Rtx50, 10, null, new(true, true, false, true)).WriteItems);
        Assert.AreEqual(ModernReadPath.Unknown, InspectBranch(Rtx40, 11, 9, new(true, true, false, false)).Read);
        Assert.AreEqual(ModernWritePath.Unknown, InspectBranch(Rtx50, 11, null, new(true, true, false, false)).Write);
        Assert.AreEqual(ModernWritePath.Unknown, InspectBranch(Rtx50, 11, 8, new(true, true, false, false)).Write);
    }

    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void NonzeroReadFlagUsesDirectRegistersInSampleOrder(FireStormSample sample)
    {
        var branch = InspectBranch(sample, 3, null, new(Read96: true));
        Assert.AreEqual(ModernReadPath.Direct96, branch.Read);
        Assert.AreEqual(9, branch.ReadItems);
        Assert.AreEqual(ModernWritePath.Unknown, branch.Write);
        Assert.IsTrue(branch.RequiresSelection);
        ModernTransfer[] trace =
        [
            Payload(branch, 0x96, "2000"), Payload(branch, 0x96, "2108"),
            .. Registers(branch, 0x96, "10222324252627282B292A2E2C2D2F", "F1060708091011120C0B0A0F0D130E")
        ];
        var read = DecodeRead(branch, trace);
        Assert.AreEqual(8, read.Item);
        Assert.AreEqual((byte)0xF1, read.Header);
        Assert.AreEqual((byte)14, read.Flag);
        Assert.AreEqual(new ModernFields(5, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19), read.Fields);
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, trace[2..]));
        trace[1] = Payload(branch, 0x96, "2109");
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, trace));
        trace[1] = Payload(branch, 0x96, "2100");
        (trace[10], trace[11]) = (trace[11], trace[10]);
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, trace));
    }

    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void ZeroReadFlagRequiresA0SelectorAndSeparatesSecondPass(FireStormSample sample)
    {
        var branch = InspectBranch(sample, 3, null, new(Read96: false));
        Assert.AreEqual(ModernReadPath.SelectedA0, branch.Read);
        Assert.IsTrue(branch.RequiresSelection);
        byte[] raw = [.. Ramp];
        ModernTransfer response = new(branch, true, 0x92, 0xA0, raw);
        Array.Fill(raw, (byte)0xFF);
        var first = DecodeRead(branch, [Payload(branch, 0x92, "A0F0000000000300"), response]);
        var second = DecodeRead(branch, [Payload(branch, 0x92, "A0F0000000010300"), response]);
        Assert.AreEqual(new ModernFields(6, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19), first.Fields);
        Assert.AreEqual((byte)0, first.Header);
        Assert.AreEqual((byte)14, first.Flag);
        Assert.AreEqual(first.Fields, second.Fields);
        Assert.IsNull(second.Header);
        Assert.IsNull(second.Flag);
        Assert.AreEqual(1, second.Pass);
        Assert.AreEqual(3, second.Item);
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, [response]));
        foreach (string invalid in new[] { "A0F1000000000300", "A0F0000000020300", "A0F0000000000900", "A0F0000000000301" })
            Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, [Payload(branch, 0x92, invalid), response]));
        var selector = Payload(branch, 0x92, "A0F0000000000300");
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, [selector, new(branch, true, 0x94, 0x5A, Ramp)]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, [selector, new(branch, true, 0x92, 0xA0, Ramp[..31])]));
    }

    [TestMethod]
    public void SameLengthCannotCrossCardSampleOrDirection()
    {
        var a = InspectBranch(Rtx40, 7, null, new(Special: true));
        var b = InspectBranch(Rtx40, 7, null, new(Special: true));
        var c = InspectBranch(Rtx50, 7, 12, new(Special: true));
        Assert.AreEqual(ModernWritePath.Config94, a.Write);
        Assert.IsFalse(a.RequiresSelection);
        byte[] bytes = [.. Ramp];
        bytes[11] = 5;
        ModernTransfer response = new(a, true, 0x94, 0x5A, bytes);
        var read = DecodeRead(a, [response]);
        Assert.AreEqual((byte)10, read.Header);
        Assert.AreEqual(new ModernFields(4, 12, 13, 14, Field7: 17), read.Fields);
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(b, [response]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(c, [response]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(a, [response]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(a, [new(a, false, 0x94, 0x5A, bytes)]));
        Assert.AreEqual(read, DecodeRead(c, [new(c, true, 0x94, 0x5A, bytes)]));
    }

    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void Type4UsesDedicatedReadAndOnlySendsOnSpecialBranch(FireStormSample sample)
    {
        var normal = InspectBranch(sample, 4, null, new(true, true, false));
        Assert.AreEqual(ModernReadPath.Type4At92, normal.Read);
        Assert.AreEqual(1, normal.ReadPasses);
        Assert.AreEqual(1, normal.ReadItems);
        Assert.AreEqual(ModernConfirmation.NoSend, DecodeWrites(normal, []).Confirmation);
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(normal, [Payload(normal, 0x92, "1701")]));
        var branch = InspectBranch(sample, 4, null, new(Special: true));
        Assert.AreEqual(ModernWritePath.Type4At92, branch.Write);
        Assert.IsFalse(branch.CanWrite);
        var regs = Registers(branch, 0x92, "10222324252627282B292A", "AA06FFFF001DFF000C0B0A");
        var result = DecodeRead(branch, [Payload(branch, 0x92, "21FF"), .. regs]);
        Assert.AreEqual(new ModernFields(5, 255, 255, 0, 10, 11, 12, 2, null, 29, 255, 0, 1), result.Fields);
        Assert.ThrowsException<InvalidDataException>(() => DecodeRead(branch, [Payload(branch, 0x92, "2100"), .. regs]));
        var commands = Commands(branch, 0x92, "2206 23FF 24FF 2500 261D 27FF 2800 290B 2A0A 2B0C 1800 1701");
        var report = DecodeWrites(branch, commands);
        Assert.AreEqual(ModernConfirmation.CommitOnly, report.Confirmation);
        Assert.AreEqual(result.Fields with { Field7 = null, Field12 = null }, report.Records.Single().Fields);
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, [commands[10], .. commands[..10], commands[11]]));
        commands[10] = Payload(branch, 0x96, "1800");
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, commands));
        commands[10] = Payload(branch, 0x92, "2C00");
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, commands));
    }

    [TestMethod]
    public void ConfigWriteChecksSubtypeConstantsAndPadding()
    {
        var older = InspectBranch(Rtx40, 9, null, new(Special: true));
        var twelve = InspectBranch(Rtx50, 7, 12, default);
        var other = InspectBranch(Rtx50, 7, 0, default);
        byte[] config = [0, 1, 4, 10, 20, 30, 0x2D, 10, 42, .. new byte[23]];
        ModernWriteReport Check(ModernDispatch target) => DecodeWrites(target, [new(target, false, 0x94, 0x5A, config)]);
        Assert.AreEqual(new ModernFields(4, 10, 20, 30, Field7: 42), Check(twelve).Records.Single().Fields);
        Assert.ThrowsException<InvalidDataException>(() => Check(older));
        Assert.ThrowsException<InvalidDataException>(() => Check(other));
        config[2] = 5;
        Assert.AreEqual(ModernConfirmation.Unconfirmed, Check(older).Confirmation);
        Assert.AreEqual((byte)5, Check(other).Records.Single().Fields.Code);
        config[2] = 1;
        Assert.ThrowsException<InvalidDataException>(() => Check(twelve));
        config[6] = 0x14;
        Assert.AreEqual((byte)1, Check(twelve).Records.Single().Fields.Code);
        config[31] = 1;
        Assert.ThrowsException<InvalidDataException>(() => Check(twelve));
    }

    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void BlockLoopUsesActiveMaskDuplicateAndRemap(FireStormSample sample)
    {
        var branch = InspectBranch(sample, 3, null, new(true, true, false, false));
        Assert.AreEqual(5, branch.WriteItems);
        Assert.AreEqual(ModernWritePath.Block96, branch.Write);
        var trace = Commands(branch, 0x96, "200A01060708091011120B0A0C0D130F00 1701 " +
            "200A02060708091011120B0A0C0D130F00 1701 200A05060708091011120B0A0C0D130F00 1701");
        var report = DecodeWrites(branch, trace, 0b00110);
        Assert.AreEqual(ModernConfirmation.CommitOnly, report.Confirmation);
        Assert.AreEqual(new ModernFields(5, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19), report.Records[0].Fields);
        CollectionAssert.AreEqual(new[] { 1, 1, 2 }, report.Records.Select(r => r.Slot).ToArray());
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace));
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace, 0b100110));
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace[..4], 6));
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace[..2], 2));
        trace[2] = Payload(branch, 0x96, "200A020607080910FF120B0A0C0D130F00");
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace, 6));
    }

    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void ItemsRequirePayloadCommitAndRejectBorrowedAck(FireStormSample sample)
    {
        var branch = InspectBranch(sample, 3, null, new(true, true, true));
        var trace = Commands(branch, 0x96, "200A 2104 2206 2307 2408 2509 2610 2711 2812 290B 2A0A 2B0C 2E0F 2C0D 2D13 2F80 1701");
        var report = DecodeWrites(branch, trace);
        Assert.AreEqual(ModernConfirmation.CommitOnly, report.Confirmation);
        Assert.AreEqual(new ModernWriteRecord(0, 10, 4, 128, new(5, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19)),
            report.Records.Single());
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace[..^1]));
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, [.. trace, new(branch, true, 0x92, 0xA0, new byte[10])]));
        trace[^1] = new(branch, false, 0x96, 0x17, [1]);
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace));
        trace[^1] = Payload(branch, 0x96, "1700");
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, trace));
    }

    [TestMethod]
    [DataRow(Rtx40)]
    [DataRow(Rtx50)]
    public void A0FallbackIsUnsequencedAndUsesByteFive(FireStormSample sample)
    {
        var branch = InspectBranch(sample, 3, null, new(false, false, false, false));
        byte[] frame = [1, 0, 0, 0, 8, 5, 6, 7, 8, 9, 10, 11, 12, 13, 0, 15, 16, 17, 18, 19, .. new byte[10]];
        ModernTransfer Capture() => new(branch, false, 0x92, 0xA0, frame);
        var report = DecodeWrites(branch, [Capture()], 4);
        Assert.AreEqual(ModernConfirmation.Unconfirmed, report.Confirmation);
        Assert.AreEqual(new ModernWriteRecord(2, 8, 5, 0, new(6, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19)),
            report.Records.Single());
        (frame[4], frame[5]) = (frame[5], frame[4]);
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, [Capture()], 4));
        frame[5] = 5;
        frame[29] = 0x77;
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(branch, [Capture()], 4));
        var special = InspectBranch(sample, 3, null, new(false, false, true));
        frame[29] = 0;
        Assert.ThrowsException<InvalidDataException>(() => DecodeWrites(special, [new(special, false, 0x92, 0xA0, frame)]));
        frame[14] = 1;
        Assert.AreEqual(ModernConfirmation.Unconfirmed,
            DecodeWrites(special, [new(special, false, 0x92, 0xA0, frame)]).Confirmation);
    }
}
