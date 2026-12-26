using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.LegacyProtocols;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class LegacyColorTests
{
    private static LegacyRoute Early(int c0, int? c4 = null) => Dispatch(new(Early3, Layout: 5, C0: c0, C4: c4));
    private static LegacyColor Color => new(3, new(0xf0, 0xad, 0x39));

    [TestMethod]
    public void GtxModeFieldsAreNotRgbOrTlv()
    {
        var gtx = Dispatch(new(Gtx10, Layout: 1));
        (LegacyGtxCommand Command, string Hex)[] cases =
        [
            (new(0xf8), "F8000000"), (new(0xf7, 1, 0), "F7010000"),
            (new(0xf0, 6, 6, 7), "F00606E0"), (new(0xf1, 2, 3), "F1020307"),
            (new(0xf2, 1, 5), "F2010507"), (new(0xf3), "F3000000")
        ];
        foreach (var (command, hex) in cases)
        {
            var frame = gtx.EncodeGtx(command);
            Assert.AreEqual(hex, Convert.ToHexString(frame.Data));
            Assert.AreEqual(command, gtx.DecodeGtx(frame));
        }
        foreach (string bad in new[] { "F00102E1", "F1010200", "F3000100", "F7010201", "F4000000", "F80200" })
            Assert.ThrowsExactly<InvalidDataException>(() => gtx.DecodeGtx(new(gtx, 0x90, 0, Convert.FromHexString(bad))));
        Assert.ThrowsExactly<InvalidDataException>(() => gtx.EncodeGtx(new(0xf0, 0, 0, 8)));
        Assert.ThrowsExactly<InvalidDataException>(() => gtx.EncodeTlv(1, [0x10]));
        Assert.ThrowsExactly<InvalidDataException>(() => gtx.EncodeSubmit());
    }

    [TestMethod]
    public void ConfigurationUsesDifferentFlagOffsetsAndRequiresSourceMarker()
    {
        var config = Dispatch(new(Early3, Layout: 5));
        byte[] wheel = [2, 3, 4, 5, 6, 7, 8, 9, 0x4e, 5];
        var decoded = config.DecodeEarlyConfiguration(new(config, 0x94, 0, wheel));
        Assert.AreEqual(new LegacyConfiguration(new(2, new(3, 4, 5)), 6), decoded);
        wheel[9] = (byte)'5';
        Assert.ThrowsExactly<InvalidDataException>(() => config.DecodeEarlyConfiguration(new(config, 0x94, 0, wheel)));
        byte[] data = new byte[32];
        data[4] = 8;
        data[12] = 9;
        Assert.ThrowsExactly<InvalidDataException>(() => config.DecodeEarlyConfiguration(new(config, 0x92, 0xa0, data)));
        "N617C"u8.CopyTo(data.AsSpan(20));
        Assert.AreEqual(9, (int)config.DecodeEarlyConfiguration(new(config, 0x92, 0xa0, data)).Flag);
        Assert.ThrowsExactly<InvalidDataException>(() => config.EncodeColor8(Color));
        data[0] = 0xff;
        Assert.ThrowsExactly<InvalidDataException>(() => config.DecodeEarlyConfiguration(new(config, 0x92, 0xa0, data)));
    }

    [TestMethod]
    public void EarlyRawCheckedAndTuringCannotBorrowEachOthersBytes()
    {
        var raw = Early(1, 0xff);
        var check = Early(1, 2);
        var turing = Dispatch(new(Rtx20, LegacyPath.TuringApi));
        LegacyRoute[] routes = [raw, check, turing];
        string[] colors = ["A00003F0AD396404", "A00003F0AD39647D", "A00003F0AD390004"];
        string[] init = ["A0FA000000000000", "A0FA00000000003A", "A0FCB20000000000"];
        for (int i = 0; i < routes.Length; i++)
        {
            var route = routes[i];
            var frame = route.EncodeColor8(Color);
            var startup = route.EncodeInitialization8(i == 2 ? (byte)0xb2 : (byte)0);
            Assert.IsNull(frame.Register);
            Assert.AreEqual(colors[i], Convert.ToHexString(frame.Data));
            Assert.AreEqual(init[i], Convert.ToHexString(startup.Data));
            Assert.AreEqual(Color, route.DecodeColor8(frame));
            Assert.AreEqual(startup.Data[2], route.DecodeInitialization8(startup));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeColor8(startup));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeColor8(new(route, 0x92, 0xa0, frame.Data)));
            foreach (var other in routes.Where(r => r != route))
                Assert.ThrowsExactly<InvalidDataException>(() => other.DecodeColor8(new(other, 0x92, null, frame.Data)));
        }
        Assert.ThrowsExactly<InvalidDataException>(() => raw.EncodeSubmit());
        Assert.ThrowsExactly<InvalidDataException>(() => turing.EncodeSubmit());
    }

    [TestMethod]
    public void CheckedEarlyAckUsesActualBufferOffsetFiveForBothCallers()
    {
        var route = Early(1, 2);
        var submit = route.EncodeSubmit();
        var ok = new LegacyFrame(route, 0x92, 0xa0, [0, 0, 0, 0, 0, 1, 0, 0, 0, 0]);
        var oldTable = new LegacyFrame(route, 0x92, 0xa0, [0, 1, 0, 0, 0, 0, 0, 0, 0, 0]);
        foreach (var frame in new[] { route.EncodeColor8(Color), route.EncodeInitialization8(0) })
        {
            Assert.IsTrue(route.VerifyAcknowledgement(frame, submit, ok));
            Assert.IsFalse(route.VerifyAcknowledgement(frame, submit, oldTable));
            Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAcknowledgement(frame,
                new(route, 0x92, null, [0xa3]), ok));
            var data = frame.Data.ToArray();
            data[7] ^= 1;
            Assert.ThrowsExactly<InvalidDataException>(() => route.VerifyAcknowledgement(
                new(route, 0x92, null, data), submit, ok));
        }
    }

    [TestMethod]
    public void TuringReadIsIndependentOfThirtyByteRecordAndAck()
    {
        foreach (var sample in new[] { Rtx20, Rtx30 })
        {
            var route = Dispatch(new(sample, LegacyPath.TuringApi));
            var data = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            var response = new LegacyFrame(route, 0x92, 0xa0, data);
            data[0] = 0xff;
            Assert.AreEqual(new LegacyConfiguration(new(0, new(1, 2, 3)), 12, 4), route.DecodeTuringRead(response));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeTuringRead(new(route, 0x92, 0xa0, data)));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeTuringRead(new(route, 0x92, 0xa0, new byte[10])));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeTuringRead(new(route, 0x92, null, response.Data)));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSelected(route.EncodeColor8(Color), response));
        }
    }

    [TestMethod]
    public void WheelKeepsNonstandardBlueSectorAndRejectsTamperedDerivedFields()
    {
        var wheel = Early(0);
        (LegacyRgb Rgb, string Hsl)[] cases =
        [
            (new(255, 0, 0), "F0F078"), (new(0, 255, 0), "50F078"), (new(0, 100, 255), "A0F078"),
            (new(255, 0, 255), "C8F078"), (new(255, 255, 255), "A000F0"), (new(0, 0, 0), "A00000")
        ];
        foreach (var (rgb, hsl) in cases)
        {
            var frame = wheel.EncodeColor8(new(4, rgb));
            Assert.IsNull(frame.Register);
            Assert.AreEqual(0xf4, (int)frame.Data[1]);
            Assert.AreEqual(hsl, Convert.ToHexString(frame.Data[5..]));
            Assert.AreEqual(rgb, wheel.DecodeColor8(frame).Rgb);
            var data = frame.Data.ToArray();
            data[5] ^= 1;
            Assert.ThrowsExactly<InvalidDataException>(() => wheel.DecodeColor8(new(wheel, 0x94, null, data)));
        }
        Assert.ThrowsExactly<InvalidDataException>(() => wheel.EncodeColor8(new(5, default)));
        Assert.AreEqual("A0FD000000000000", Convert.ToHexString(wheel.EncodeInitialization8(0).Data));
    }

    [TestMethod]
    public void Spectra2RejectsReorderingMissingStepAndFalseAck()
    {
        var route = Dispatch(new(Rtx30, Mode188: 2, Subtype190: 2));
        var steps = route.EncodeSpectra2(Color.Rgb);
        CollectionAssert.AreEqual(new byte?[] { 0x60, 0x6c, 8 }, steps.Select(s => s.Register).ToArray());
        Assert.AreEqual("F0AD3964", Convert.ToHexString(steps[1].Data));
        Assert.AreEqual(Color.Rgb, route.DecodeSpectra2(steps));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSpectra2(steps[..2]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSpectra2([steps[2], steps[1], steps[0]]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeSpectra2(
            [steps[0], new(route, 0x94, 0x6c, [0, 0, 0, 99]), steps[2]]));
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeColor8(Color));
        Assert.ThrowsExactly<InvalidDataException>(() => route.EncodeSubmit());
    }
}
