using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.LegacyProtocols;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class LegacyTraceTests
{
    [TestMethod]
    public void LayoutTwoStillUsesTlvAndHidRequiresItsOwnObjectGate()
    {
        Assert.IsTrue(LegacyHid.MatchesDiscovery(Early3, 0x2047, 0x0310));
        Assert.IsFalse(LegacyHid.MatchesDiscovery(Early3, 0x2047, 0x0311));
        Assert.IsFalse(LegacyHid.MatchesDiscovery(Rtx20, 0x2047, 0x0310));
        var route = Dispatch(new(Early3, Layout: 2));
        Assert.AreEqual(LegacyFamily.Tlv, route.Family);
        Assert.AreEqual("FFAA0000312E30000400050102030401FF55",
            Convert.ToHexString(route.EncodeTlv(4, [1, 2, 3, 4, 1]).Data));
        byte[] payload = [0xf5, 0, 0, 0, 0, 0, 0];
        var report = LegacyHid.EncodeOutputReports(Early3, 1, 64, payload).Single();
        Assert.AreEqual("3F0700F5000000000000", Convert.ToHexString(report.AsSpan(0, 10)));
        Assert.AreEqual((byte)0xf5, LegacyHid.DecodeCommand(Early3, 1, report));
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.DecodeCommand(Early3, 0, report));
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.DecodeCommand(Gtx10, 1, report));
        report[9] = 1;
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.DecodeCommand(Early3, 1, report));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeTlvCommand(new(route, 0x90, 0, report)));
    }

    [TestMethod]
    public void HidRejectsBrokenContinuationTruncationAndOversizePayload()
    {
        var payload = Enumerable.Range(0, 125).Select(i => (byte)i).ToArray();
        var reports = LegacyHid.EncodeOutputReports(Early3, 1, 64, payload);
        CollectionAssert.AreEqual(new byte[] { 61, 61, 3 }, reports.Select(b => b[1]).ToArray());
        CollectionAssert.AreEqual(payload, LegacyHid.DecodeOutputReports(Early3, 1, reports));
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.DecodeOutputReports(Early3, 1, reports[..2]));
        reports[2][1] = 4;
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.DecodeOutputReports(Early3, 1, reports));
        reports[2][1] = 3;
        reports[0][2] = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.DecodeOutputReports(Early3, 1, reports));
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.EncodeOutputReports(Early3, 1, 64, new byte[126]));
        Assert.ThrowsExactly<InvalidDataException>(() => LegacyHid.EncodeOutputReports(Early3, 1, 63, payload));
    }

    [TestMethod]
    public void LanNeedsBothPairsAndFastClassificationNeverReturnsSlots()
    {
        var lan = Dispatch(new(Rtx20, LegacyPath.LanDescriptor));
        var status = new LegacyFrame(lan, 0x90, 0, Convert.FromHexString("FFAA0000312E30000D00010C"));
        var p0d = lan.EncodeTlv(0x0d, [0x10]);
        var p01 = lan.EncodeTlv(1, [0x10]);
        var bytes = new byte[411];
        Convert.FromHexString("FFAA0000312E300001018E").CopyTo(bytes, 0);
        bytes[^2] = 0xff;
        bytes[^1] = 0x55;
        var reply = new LegacyFrame(lan, 0x90, 0, bytes);
        var result = lan.DecodeTlvProbe([p0d, status, p01, reply]);
        Assert.AreEqual(0, result.Status);
        Assert.AreEqual(398, result.Descriptor!.Payload.Length);
        Assert.ThrowsExactly<InvalidDataException>(() => lan.DecodeTlvProbe([p01, reply]));
        Assert.ThrowsExactly<InvalidDataException>(() => lan.DecodeTlvProbe([p01, status, p0d, reply]));
        var fast = Dispatch(new(Rtx20, LegacyPath.FastClassifier));
        var classification = fast.DecodeTlvProbe([fast.EncodeTlv(1, [0x10]), new(fast, 0x90, 0, bytes)]);
        Assert.IsTrue(classification.HeaderMatched);
        Assert.IsNull(classification.Descriptor);
        Assert.IsNull(classification.Status);
    }

    [TestMethod]
    public void RetriesNeedNewCounterSameBodyAndStopOnFirstPositiveAck()
    {
        var route = Dispatch(new(Rtx20, Mode188: 0, Subtype190: 2));
        var region = new LegacyRegion(true, new(1, 1), new(3, new(4, 5, 6)), 52, 60, 1, 2, 0);
        var first = route.EncodeRegion(region, 0);
        var second = route.EncodeRegion(region, 1);
        var changed = route.EncodeRegion(region with { Speed = 53 }, 1);
        var a4 = route.EncodeSubmit();
        var ack = new LegacyFrame(route, 0x92, 0xa0, [0, 0, 0, 0, 2, 1, 0, 0, 0, 0]);
        Assert.IsFalse(route.VerifyAttempts([first, a4, ack]));
        Assert.IsTrue(route.VerifyAttempts([first, a4, ack, second, a4, ack]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAttempts([first, a4, ack, first, a4, ack]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAttempts([first, a4, ack, changed, a4, ack]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAttempts([second, a4, ack, first, a4, ack]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAttempts([first, ack]));
        var early = Dispatch(new(Early3, Layout: 5, C0: 1, C4: 2));
        LegacyFrame[] attempt = [early.EncodeColor8(region.Color), early.EncodeSubmit(), new(early, 0x92, 0xa0, new byte[10])];
        Assert.IsFalse(early.VerifyAttempts(Enumerable.Repeat(attempt, 5).SelectMany(a => a).ToArray()));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            early.VerifyAttempts(Enumerable.Repeat(attempt, 6).SelectMany(a => a).ToArray()));
    }
}
