using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.LegacyProtocols;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class LegacyDispatchTests
{
    internal static byte[] VersionBytes(string id)
    {
        var bytes = new byte[32];
        Encoding.ASCII.GetBytes(id).CopyTo(bytes, 0);
        return bytes;
    }

    internal static LegacyController Version(FireStormSample sample, string id) =>
        ParseVersion(sample, 0x92, VersionBytes(id));

    [TestMethod]
    public void PackageNamesAndGpuMarketingDoNotResolveSampleVersions()
    {
        Assert.AreEqual(Gtx10, SampleForVersion("2.0.0.026E"));
        Assert.AreEqual(Early3, SampleForVersion("3.0.0.1"));
        Assert.AreEqual(Rtx20, SampleForVersion("3.0.0.039E"));
        Assert.AreEqual(Rtx30, SampleForVersion("3.0.0.040E"));
        foreach (string text in new[] { "GTX16", "3.0.0.001C-47", "3.0.0.040e", "4.0.0.023E" })
            Assert.AreEqual(Unknown, SampleForVersion(text));
    }

    [TestMethod]
    public void GtxIapPrecedesTlvAndNoHitDoesNotOpenAnEncoder()
    {
        byte[] iap = new byte[10], header = new byte[413];
        Assert.AreEqual(0, ClassifyGtx10(iap, header));
        Assert.ThrowsExactly<InvalidDataException>(() => Dispatch(new(Gtx10, Layout: 0)));
        header[0] = 0xff;
        header[1] = 0xaa;
        Assert.AreEqual(2, ClassifyGtx10(iap, header));
        var tlv = Dispatch(new(Gtx10, Layout: 2));
        Assert.ThrowsExactly<InvalidDataException>(() => tlv.DecodeDescriptor(new(tlv, 0x90, 0, header)));
        iap[0] = 2;
        Assert.AreEqual(1, ClassifyGtx10(iap));
        Assert.ThrowsExactly<InvalidDataException>(() => ClassifyGtx10(iap, header));
        Assert.ThrowsExactly<InvalidDataException>(() => ClassifyGtx10(new byte[9]));
        Assert.ThrowsExactly<InvalidDataException>(() => ClassifyGtx10(new byte[10], new byte[411]));
    }

    [TestMethod]
    public void SplitFallbackDoesNotInheritPrimaryAssignmentsOrPreviousCard()
    {
        foreach (var sample in new[] { Early3, Rtx20, Rtx30 })
        {
            string version = sample == Early3 ? "N507C-1007" : "N612E-1011";
            var raw = VersionBytes(version);
            var split = ParseVersion(sample, 0x90, raw[..4], raw[4..]);
            Assert.AreEqual(version, split.Version);
            Assert.IsNull(split.MainType);
            Assert.IsNull(split.Subtype);
            Assert.IsNull(split.Field7574);
            Assert.ThrowsExactly<InvalidDataException>(() => Dispatch(new(sample, Controller: split, Subtype190: 0)));
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x90, raw));
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x92, raw[..4], raw[4..]));
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x90, raw[..4], raw[4..31]));
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x94, raw));
        }
    }

    [TestMethod]
    public void VersionRegisterSizeIsDifferentForHeadAndTail()
    {
        foreach (var sample in new[] { Early3, Rtx20, Rtx30 })
        {
            var raw = VersionBytes("N617E");
            var controller = ParseVersion(sample, 0x90, null, raw[..4], 0xa0, raw[4..]);
            Assert.AreEqual("N617E", controller.Model);
            Assert.IsNull(controller.Subtype);
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x90, 0xa0, raw[..4], 0xa0, raw[4..]));
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x90, null, raw[..4], null, raw[4..]));
            Assert.ThrowsExactly<InvalidDataException>(() => ParseVersion(sample, 0x92, null, raw));
            Assert.IsNotNull(ParseVersion(sample, 0x92, 0xa0, raw).Subtype);
        }
    }

    [TestMethod]
    public void RejectForeignUnassignedAndContradictoryIdentityFields()
    {
        var n515 = Version(Early3, "N515C-1007");
        var n612 = Version(Rtx20, "N612E");
        foreach (string name in new[] { "N515c", "n515C", "N515C-10A7", "N515C-1007x", " N515C", "N513E" })
            Assert.ThrowsExactly<InvalidDataException>(() => Version(Early3, name));
        foreach (var sample in new[] { Unknown, Gtx10, Rtx40, Rtx50, Rtx20, Rtx30 })
            Assert.ThrowsExactly<InvalidDataException>(() => Version(sample, "N515C-1007"));

        LegacyContext[] bad =
        [
            new(Unknown), new(Gtx10), new(Rtx40, Mode188: 2), new(Rtx50, LegacyPath.TuringApi),
            new(Rtx20, Controller: n612), new(Rtx20, Mode188: 0), new(Rtx30, Mode188: 3, Subtype190: 2),
            new(Rtx20, Mode188: 1, Subtype190: 9), new(Rtx30, Controller: n612, Mode188: 0),
            new(Rtx20, Controller: n612, Mode188: 0, Subtype190: 1),
            new(Early3, Controller: n515, Layout: 3), new(Early3, Controller: n515, C0: 1, C4: 2),
            new(Early3, Layout: 6), new(Early3, Layout: 5, C0: 1), new(Early3, Layout: 5, C0: 255),
            new(Early3, LegacyPath.TuringApi), new(Gtx10, Layout: 1, Mode188: 2)
        ];
        foreach (var context in bad) Assert.ThrowsExactly<InvalidDataException>(() => Dispatch(context));
    }

    [TestMethod]
    public void SameModelCanHaveDifferentFieldsAcrossSamples()
    {
        var early = Version(Early3, "N653A");
        var later = Version(Rtx20, "N653A");
        Assert.AreEqual((7, 6, 2), (early.Layout!.Value, early.Subtype!.Value, early.Variant!.Value));
        Assert.AreEqual((4, 3, 2), (later.MainType!.Value, later.Subtype!.Value, later.Variant!.Value));
        Assert.AreEqual(2, Version(Early3, "N507C").Field7574);
        Assert.AreEqual(1, Version(Early3, "N666C").Field7584);
        Assert.IsNull(Version(Early3, "N618C").Field7584);
        Assert.IsFalse(Version(Rtx20, "N612E").InitializationEvidenceConflicts);
        Assert.IsTrue(Version(Rtx30, "N612E").InitializationEvidenceConflicts);
        Assert.IsFalse(Version(Rtx30, "N612E").InitializesB8);
    }

    [TestMethod]
    public void CountsArePerOperationAndPriorityIsIndependentOfProbeType()
    {
        (string Model, int Type, int Regions, int Reads)[] table =
        [
            ("N507E", 0, 6, 5), ("N513E", 1, 3, 3), ("N612E", 2, 3, 3), ("N653E", 2, 3, 3),
            ("N612A", 3, 3, 3), ("N653A", 3, 3, 3), ("N617E", 4, 4, 4), ("N618E", 5, 7, 7),
            ("N618W", 6, 5, 5), ("N618A", 7, 7, 7), ("N666E", 8, 7, 7)
        ];
        foreach (var sample in new[] { Rtx20, Rtx30 })
        foreach (var (id, type, regions, reads) in table)
        {
            var controller = Version(sample, id);
            Assert.AreEqual(type, controller.Subtype);
            Assert.AreEqual(type is 5 or 7 or 8, controller.InitializesB8);
            var context = new LegacyContext(sample, Controller: controller, Mode188: 1);
            var route = Dispatch(context);
            Assert.AreEqual(type == 2 ? LegacyFamily.Sequenced30 : LegacyFamily.Plain30, route.Family);
            Assert.AreEqual((regions, reads, 13), (route.RegionCount, route.ReadCount, route.RecordSize));
            Assert.IsFalse(route.CanWrite);
            Assert.AreEqual(LegacyFamily.Spectra2, Dispatch(context with { Mode188 = 2 }).Family);
        }
    }
}
