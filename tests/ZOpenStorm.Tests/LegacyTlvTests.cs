using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.LegacyProtocols;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class LegacyTlvTests
{
    private static byte[] Envelope(int length)
    {
        byte[] data = new byte[length];
        Convert.FromHexString("FFAA0000312E300001").CopyTo(data, 0);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(9), (ushort)(length - 13));
        data[^2] = 0xff;
        data[^1] = 0x55;
        return data;
    }

    [TestMethod]
    public void CommandCatalogRejectsForeignCommandsAndVariableOrFixedFieldErrors()
    {
        var early = Dispatch(new(Early3, Layout: 3));
        var gtx = Dispatch(new(Gtx10, Layout: 2));
        var local = Dispatch(new(Rtx20, LegacyPath.LocalDescriptor));
        Assert.AreEqual("FFAA0000312E300001000110FF55", Convert.ToHexString(gtx.EncodeTlv(1, [0x10]).Data));
        Assert.AreEqual("FFAA0000312E30000D000110FF55", Convert.ToHexString(early.EncodeTlv(13, [0x10]).Data));
        Assert.AreEqual("FFAA0000312E30000C000142FF55", Convert.ToHexString(gtx.EncodeTlv(12, [0x42]).Data));
        Assert.ThrowsExactly<InvalidDataException>(() => gtx.EncodeTlv(13, [0x10]));
        Assert.ThrowsExactly<InvalidDataException>(() => local.EncodeTlv(12, [0]));
        Assert.ThrowsExactly<InvalidDataException>(() => local.EncodeTlv(1, [0]));
        (byte Command, byte[] Payload)[] cases =
        [
            (11, [1, 2]), (6, [0, 1, 2, 3]), (5, [2, 3]), (4, [1, 2, 3, 4, 1]),
            (3, [9, 8, 1]), (7, [1, 0xff, 1]), (9, [3, 2, 1]), (8, [0, 1, 2, 3, 4, 5]),
            (8, [0, 1, 2, 3, 4, 5, 6, 7]), (10, [3, 0])
        ];
        foreach (var (command, payload) in cases)
        {
            var encoded = early.EncodeTlv(command, payload);
            Assert.AreEqual((byte)0, encoded.Register);
            Assert.AreEqual(payload.Length + 13, encoded.Data.Length);
            var decoded = early.DecodeTlvCommand(encoded);
            Assert.AreEqual(command, decoded.Command);
            CollectionAssert.AreEqual(payload, decoded.Payload);
            Assert.ThrowsExactly<InvalidDataException>(() => early.EncodeTlv(command, payload[..^1]));
            Assert.ThrowsExactly<InvalidDataException>(() => gtx.EncodeTlv(command, payload));
            Assert.ThrowsExactly<InvalidDataException>(() => local.EncodeTlv(command, payload));
        }
        Assert.ThrowsExactly<InvalidDataException>(() => early.EncodeTlv(4, [1, 2, 3, 4, 0]));
        Assert.ThrowsExactly<InvalidDataException>(() => early.EncodeTlv(7, [1, 0, 1]));
        Assert.ThrowsExactly<InvalidDataException>(() => early.EncodeTlv(10, [1, 1]));
        Assert.ThrowsExactly<InvalidDataException>(() => early.EncodeTlv(0x80, new byte[1000]));
        Assert.ThrowsExactly<InvalidDataException>(() => early.DecodeTlvCommand(new(early, 0x90, 0, [])));
    }

    [TestMethod]
    public void DescriptorRequiresExactTransferAndCompleteEnvelope()
    {
        var legacy = Dispatch(new(Gtx10, Layout: 2));
        var early3 = Dispatch(new(Early3, Layout: 3));
        var early4 = Dispatch(new(Early3, Layout: 4));
        foreach (var (route, length) in new[] { (legacy, 413), (early3, 413), (early4, 151) })
        {
            var bytes = Envelope(length);
            bytes[3] = 7;
            bytes[11] = 0x45;
            var valid = route.DecodeDescriptor(new(route, 0x90, 0, bytes));
            Assert.AreEqual(7, (int)valid.Status);
            Assert.AreEqual(length - 13, valid.Payload.Length);
            Assert.AreEqual(0x45, (int)valid.Payload[0]);
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeDescriptor(new(route, 0x90, null, bytes)));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeDescriptor(new(route, 0x90, 0, bytes[..^1])));
            Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeDescriptor(new(route, 0x90, 0, Envelope(411))));
            foreach (int index in new[] { 0, 1, 2, 4, 5, 6, 7, 8, 9, 10, length - 2, length - 1 })
            {
                var corrupted = bytes.ToArray();
                corrupted[index] ^= 1;
                Assert.ThrowsExactly<InvalidDataException>(() => route.DecodeDescriptor(new(route, 0x90, 0, corrupted)));
            }
        }
        Assert.ThrowsExactly<InvalidDataException>(() => early4.EncodeTlv(0x0d, [0x10]));
    }

    [TestMethod]
    public void ShortProbeStatusTablesAndFastHeaderAreCallSiteSpecific()
    {
        var early = Dispatch(new(Early3, Layout: 3));
        var lan = Dispatch(new(Rtx30, LegacyPath.LanDescriptor));
        var fast = Dispatch(new(Rtx30, LegacyPath.FastClassifier));
        int Status(LegacyRoute route, int length, byte state)
        {
            var raw = new byte[length];
            raw[0] = 0xff;
            raw[1] = 0xaa;
            raw[11] = state;
            return route.DecodeProbeStatus(new(route, 0x90, 0, raw));
        }
        Assert.AreEqual(0, Status(early, 14, 8));
        Assert.AreEqual(1, Status(early, 14, 12));
        Assert.AreEqual(2, Status(early, 14, 0));
        Assert.AreEqual(0, Status(lan, 12, 12));
        Assert.AreEqual(1, Status(lan, 12, 0));
        Assert.ThrowsExactly<InvalidDataException>(() => Status(lan, 12, 8));
        Assert.ThrowsExactly<InvalidDataException>(() => Status(lan, 14, 12));
        Assert.ThrowsExactly<InvalidDataException>(() => Status(early, 12, 12));
        Assert.ThrowsExactly<InvalidDataException>(() => Status(fast, 12, 12));
        var bytes = new byte[411];
        bytes[0] = 0xff;
        bytes[1] = 0xaa;
        Assert.IsTrue(fast.MatchesFastHeader(new(fast, 0x90, 0, bytes)));
        bytes[2] = 1;
        Assert.IsFalse(fast.MatchesFastHeader(new(fast, 0x90, 0, bytes)));
        Assert.ThrowsExactly<InvalidDataException>(() => fast.DecodeDescriptor(new(fast, 0x90, 0, Envelope(411))));
        Assert.ThrowsExactly<InvalidDataException>(() => lan.MatchesFastHeader(new(lan, 0x90, 0, bytes)));
    }

    [TestMethod]
    public void SlotGatesUseBigEndianPayloadOffsetsAndDoNotPadLanOrInheritLocalLayout()
    {
        foreach (var sample in new[] { Rtx20, Rtx30 })
        foreach (var path in new[] { LegacyPath.LocalDescriptor, LegacyPath.LanDescriptor })
        {
            bool local = path == LegacyPath.LocalDescriptor;
            var route = Dispatch(new(sample, path));
            var bytes = Envelope(local ? 413 : 411);
            var p = bytes.AsSpan(11);
            LegacyDescriptor Decode(byte selector = 0) => route.DecodeRtxSlots(new(route, 0x90, 0, bytes), selector);
            Assert.ThrowsExactly<InvalidDataException>(() => Decode());
            p[0x45] = 1;
            p[0x3c] = p[0x47] = 1;
            p[0x3d] = 3;
            p[0x52] = 4;
            p[0xfc] = 6;
            p[0x107] = 5;
            p[0x112] = 3;
            p[0x180] = 71;
            p[0] = 5;
            p[0x0f] = 8;
            p[0xc0] = 10;
            p[0xcf] = 12;
            var decoded = Decode();
            Assert.AreEqual(local ? (byte?)71 : null, decoded.Layout);
            CollectionAssert.AreEqual(new byte[] { 3, 1, 2, 4, 0, 3 }, decoded.Slots.Select(s => s.Type).ToArray());
            Assert.AreEqual(8, (int)decoded.Slots[0].Color.R);
            Assert.AreEqual(local ? 5 : 8, (int)decoded.Slots[1].Color.R);
            Assert.AreEqual(12, (int)decoded.Slots[3].Color.R);
            Assert.AreEqual(10, (int)Decode(1).Slots[3].Color.R);
            Assert.ThrowsExactly<InvalidDataException>(() => Decode(2));
            p[0x45] = 0xff;
            p[0x4f] = 3;
            p[0x5a] = 4;
            if (local) Assert.AreEqual((ushort)0x300, Decode().B);
            else Assert.ThrowsExactly<InvalidDataException>(() => Decode());
            p[0x45] = 0x78;
            p[0x50] = 0x87;
            Assert.AreEqual((ushort)0x400, Decode().C);
            p[0x5a] = 0;
            p[0x5b] = 4;
            Assert.ThrowsExactly<InvalidDataException>(() => Decode());
        }
    }
}
