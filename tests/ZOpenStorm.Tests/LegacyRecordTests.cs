using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.LegacyProtocols;
using static ZOpenStorm.Tests.LegacyDispatchTests;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class LegacyRecordTests
{
    private static LegacyRegion Region => new(true, new(1, 2), new(11, new(255, 128, 64)), 50, 99, 4, 8, 3,
        true, new(1, 2, 3), 4);

    private static LegacyRoute Rtx(FireStormSample sample, int subtype = 2) =>
        Dispatch(new(sample, Mode188: 0, Subtype190: subtype));

    private static LegacyRoute Early(string id) => Dispatch(new(Early3, Controller: Version(Early3, id)));

    [TestMethod]
    public void SequencedBothBuildersUseBigEndianAndVerifyExactlyOneAttempt()
    {
        foreach (var sample in new[] { Rtx20, Rtx30 })
        {
            var route = Rtx(sample);
            var request = route.EncodeRegion(Region, 0x1234abcc);
            Assert.AreEqual("0100000001020BFF804032630408030101020304000000001234ABCD04DB",
                Convert.ToHexString(request.Data));
            Assert.AreEqual(Region, route.DecodeRegion(request, out var sequence));
            Assert.AreEqual(0x1234abcdu, sequence);
            Assert.AreEqual("spectra4_0x92a0_30b", route.RegionProtocolId(1));
            var pass0 = route.EncodeRegion(Region with { Index = new(0, 2) }, 0x1234abcc);
            Assert.AreEqual("0100000000020BFF804032630408030101020304000000001234ABCD04DA",
                Convert.ToHexString(pass0.Data));
            var submit = route.EncodeSubmit();
            Assert.IsNull(submit.Register);
            Assert.AreEqual("A4", Convert.ToHexString(submit.Data));
            LegacyFrame Ack(string hex) => new(route, 0x92, 0xa0, Convert.FromHexString(hex));
            var ack = Ack("001234ABCD0100000000");
            Assert.IsTrue(route.VerifyAcknowledgement(request, submit, ack));
            Assert.IsFalse(route.VerifyAcknowledgement(request, submit, Ack("001234ABCD0000000000")));
            Assert.IsFalse(route.VerifyAcknowledgement(request, submit, Ack("00CDAB34120100000000")));
            Assert.IsFalse(route.VerifyAcknowledgement(request, submit, Ack("00010000000000000000")));
            Assert.IsFalse(route.VerifyAcknowledgement(route.EncodeRegion(Region, sequence), submit, ack));
            Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAcknowledgement(request,
                new(route, 0x92, 0xa4, [0xa4]), ack));
            Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAcknowledgement(request, submit,
                new(route, 0x92, 0xa0, new byte[9])));
            Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeRegion(Region));
            var wrapped = route.EncodeRegion(Region, uint.MaxValue);
            Assert.IsTrue(route.VerifyAcknowledgement(wrapped, submit, Ack("00000000000100000000")));
        }
    }

    [TestMethod]
    public void EverySingleByteChangeInvalidatesTheSequencedFrameEvenWithGoodAck()
    {
        var route = Rtx(Rtx30);
        var request = route.EncodeRegion(Region, 0x1234abcc);
        var ack = new LegacyFrame(route, 0x92, 0xa0, [0, 0x12, 0x34, 0xab, 0xcd, 1, 0, 0, 0, 0]);
        for (int i = 0; i < 30; i++)
        {
            var corrupt = request.Data.ToArray();
            corrupt[i] ^= 1;
            var frame = new LegacyFrame(route, 0x92, 0xa0, corrupt);
            Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAcknowledgement(frame, route.EncodeSubmit(), ack));
        }
    }

    [TestMethod]
    public void EqualLengthAndEvenEqualContentsDoNotTransferFrameOwnership()
    {
        var first = Rtx(Rtx20);
        var frame = first.EncodeRegion(Region, 0);
        foreach (var another in new[] { Rtx(Rtx30), Rtx(Rtx20), Rtx(Rtx20, 1), Early("N617E") })
            Assert.ThrowsExactly<InvalidDataException>(() => another.DecodeRegion(frame, out _));

        var plain = Rtx(Rtx20, 1);
        Assert.ThrowsExactly<InvalidDataException>(() => plain.DecodeRegion(new(plain, 0x92, 0xa0, frame.Data), out _));
        var bare = plain.EncodeRegion(Region);
        Assert.ThrowsExactly<InvalidDataException>(() => first.DecodeRegion(new(first, 0x92, 0xa0, bare.Data), out _));
        Assert.AreEqual(Region, plain.DecodeRegion(bare, out var seq));
        Assert.IsNull(seq);
        Assert.ThrowsExactly<InvalidDataException>(() => plain.EncodeSubmit());
        Assert.ThrowsExactly<InvalidDataException>(() => plain.EncodeRegion(Region, 0));
        Assert.ThrowsExactly<InvalidDataException>(() => plain.DecodeRegion(new(plain, 0x92, null, bare.Data), out _));
        Assert.ThrowsExactly<InvalidDataException>(() => plain.DecodeRegion(new(plain, 0x92, 0xa0, bare.Data[..29]), out _));
    }

    [TestMethod]
    public void ToggleDependsOnSubtypeAndEarlyUiHasNoExtension()
    {
        foreach (int type in new[] { 0, 1, 3, 4, 5, 6, 7, 8 })
        {
            var route = Rtx(Rtx20, type);
            var frame = route.EncodeRegion(Region);
            Assert.AreEqual(type is 3 or 4 or 5 or 7 or 8 ? 0 : 1, (int)frame.Data[15]);
            Assert.IsFalse(frame.Data[20..].ContainsAnyExcept((byte)0));
            Assert.AreEqual(Region, route.DecodeRegion(frame, out _));
        }
        var ext = Early("N612A");
        var encoded = ext.EncodeRegion(Region);
        Assert.AreEqual("0100000001020BFF80403263040803000102030400000000000000000000",
            Convert.ToHexString(encoded.Data));
        Assert.AreEqual(Region, ext.DecodeRegion(encoded, out _));
        Assert.ThrowsExactly<InvalidDataException>(() => ext.EncodeSubmit());
        var ui = Early("N618C");
        Assert.ThrowsExactly<InvalidDataException>(() => ui.EncodeRegion(Region));
        var uiRegion = Region with { Toggle = false, Secondary = default, Unknown19 = 0 };
        Assert.AreEqual(uiRegion, ui.DecodeRegion(ui.EncodeRegion(uiRegion), out _));
        Assert.AreEqual("B50045", Convert.ToHexString(ui.EncodeEarlyPrewrite(new(0, 0), 0x45).Data));
        Assert.ThrowsExactly<InvalidDataException>(() => ui.EncodeEarlyPrewrite(new(1, 0), 0x45));
        Assert.ThrowsExactly<InvalidDataException>(() => Early("N615C").EncodeRegion(uiRegion with { Index = new(0, 0) }));
    }

    [TestMethod]
    public void LayoutSixAndSevenSkipField14AndKeepPassSeparateFromZone()
    {
        (string Id, int Count, int Width)[] table =
        [
            ("N507C", 6, 8), ("N515C", 3, 8), ("N615C", 2, 8), ("N618C", 6, 8), ("N666C", 6, 8),
            ("N617E", 4, 13), ("N612A", 3, 13), ("N653A", 3, 13), ("N666E", 7, 13)
        ];
        foreach (var (id, count, width) in table)
        {
            var route = Early(id);
            Assert.AreEqual((count, width), (route.ReadCount, route.RecordSize));
            var selector = route.EncodeSelector(new(1, 1));
            Assert.IsNull(selector.Register);
            Assert.AreEqual("A0F0000000010100", Convert.ToHexString(selector.Data));
            byte[] data = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            data[6] = 11;
            var decoded = route.DecodeSelected(selector, new(route, 0x92, 0xa0, data));
            Assert.AreEqual(14, (int)decoded.Field14);
            Assert.IsTrue(decoded.UsesAudio);
            Assert.AreEqual(width == 8 ? "0B0708090A0B0C0D" : "0B0708090A0B0C0D0F10111213",
                Convert.ToHexString(decoded.Record));
            Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeSelector(new(2, 0)));
            Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeSelector(new(0, (byte)count)));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSelected(selector, new(route, 0x92, null, data)));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSelected(selector, new(route, 0x92, 0xa0, new byte[32])));
        }
        var rtx = Rtx(Rtx30, 0);
        _ = rtx.EncodeRegion(Region with { Index = new(0, 5) });
        Assert.ThrowsExactly<InvalidDataException>(() => rtx.EncodeSelector(new(0, 5)));
    }

    [TestMethod]
    public void N515CFixtureRetainsReadOnlyThirdRecordAndDoesNotAcceptTlvOrMode12()
    {
        var route = Early("N515C-1007");
        var raw = Convert.FromHexString("010001000000000000FF32640000000000000000000000000000000000000000");
        var response = new LegacyFrame(route, 0x92, 0xa0, raw);
        var record = route.DecodeSelected(route.EncodeSelector(new(0, 0)), response);
        Assert.AreEqual("000000FF32640000", Convert.ToHexString(record.Record));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSelected(route.EncodeSelector(new(1, 0)), response));
        _ = route.EncodeSelector(new(1, 2));
        var plain = Region with { Toggle = false, Secondary = default, Unknown19 = 0 };
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeRegion(plain));
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeRegion(plain with
            { Index = new(1, 0), Color = new(12, default) }));
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeTlv(4, [1, 2, 3, 0, 1]));
        Assert.AreEqual(30, route.EncodeEarlyPower(true).Data.Length);
        Assert.AreEqual((byte)0xb0, route.EncodeEarlyPower(true, true).Register);
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeAuxiliary(0xa2, 2));
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeAuxiliary(0xa3, 101));
    }

    [TestMethod]
    public void B0AndB8StatusAreNotRegistersAndOnlyB0Inverts()
    {
        var route = Dispatch(new(Rtx30, Controller: Version(Rtx30, "N618A"), Mode188: 0));
        var b0 = route.EncodeStatusSelector(0xb0);
        var b8 = route.EncodeStatusSelector(0xb8);
        Assert.IsNull(b0.Register);
        Assert.IsNull(b8.Register);
        var reply = new LegacyFrame(route, 0x92, null, [1]);
        Assert.AreEqual(0, (int)route.DecodeStatus(b0, reply));
        Assert.AreEqual(1, (int)route.DecodeStatus(b8, reply));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeStatus(b0, new(route, 0x92, 0xb0, [1])));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeStatus(b0, new(route, 0x92, null, [2])));
        Assert.ThrowsExactly<InvalidDataException>(() => Early("N515C").EncodeStatusSelector(0xb8));
        Assert.AreEqual((byte)0xa3, route.EncodeAuxiliary(0xa3, 128).Register);
    }
}
