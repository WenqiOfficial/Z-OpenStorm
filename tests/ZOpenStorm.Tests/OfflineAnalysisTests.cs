using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class OfflineAnalysisTests
{
    [TestMethod]
    public void KnownBinariesDoNotImplyHardwareAuthority()
    {
        CollectionAssert.AreEquivalent(Enum.GetValues<FireStormSample>().Where(s => s != FireStormSample.Unknown).ToArray(),
            OfflineAnalysis.Versions.Select(OfflineAnalysis.Sample).ToArray());
        Assert.ThrowsException<InvalidDataException>(() => OfflineAnalysis.Sample("6.0.0.001E"));
        var gtx = OfflineAnalysis.Inspect("""
            {"FileVersion":"2.0.0.026E","Legacy":{"Layout":1},
             "Trace":[{"IsRead":false,"Device":144,"Register":0,"Data":"F3000000"}]}
            """);
        Assert.AreEqual(new LegacyGtxCommand(0xf3), gtx.Decoded);
        Assert.IsFalse(gtx.CanWrite);
    }

    [TestMethod]
    public void RecordedControllerAndSelectedReadShareOneRoute()
    {
        var result = OfflineAnalysis.Inspect("""
            {
              "FileVersion": "3.0.0.1",
              "VersionRead": { "IsRead": true, "Device": 146, "Register": 160, "Data": "4E353135432D3130303700000000000000000000000000000000000000000000" },
              "Trace": [
                { "IsRead": false, "Device": 146, "Register": null, "Data": "A0F0000000010000" },
                { "IsRead": true, "Device": 146, "Register": 160, "Data": "01000100010000FF000032640000000000000000000000000000000000000000" }
              ]
            }
            """);
        Assert.IsFalse(result.CanWrite);
        Assert.AreEqual(LegacyFamily.EarlyUi30, ((LegacyRoute)result.Route).Family);
        var selected = (LegacySelectedRecord)result.Decoded!;
        Assert.AreEqual(new LegacyIndex(1, 0), selected.Index);
        CollectionAssert.AreEqual(Convert.FromHexString("00FF000032640000"), selected.Record);
    }

    [TestMethod]
    public void ModernCardCannotInheritPreviouslySelectedVersion()
    {
        const string capture = """
            {"FileVersion":"4.0.0.023E","VersionRead":{"IsRead":true,"Device":148,"Register":90,
            "Data":"4E37313745000000000000000000000000000000000000000000000000000000"}}
            """;
        var first = OfflineAnalysis.Inspect(capture);
        var next = OfflineAnalysis.Inspect(capture.Replace("4.0.0.023E", "5.0.0.017E"));
        Assert.AreEqual(9, JsonSerializer.SerializeToElement(first.Route).GetProperty("Branch").GetProperty("MainType").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, JsonSerializer.SerializeToElement(next.Route).GetProperty("Branch").GetProperty("MainType").ValueKind);
        Assert.IsFalse(next.CanWrite);
    }

    [TestMethod]
    public void OnlySequencedThirtyByteBranchAcceptsConfirmationTrace()
    {
        var plain = OfflineAnalysis.Inspect("""
            {"FileVersion":"3.0.0.039E","Legacy":{"Mode188":0,"Subtype190":1}}
            """);
        var sequenced = OfflineAnalysis.Inspect("""
            {"FileVersion":"3.0.0.040E","Legacy":{"Mode188":0,"Subtype190":2}}
            """);
        Assert.AreEqual(LegacyFamily.Plain30, ((LegacyRoute)plain.Route).Family);
        Assert.AreEqual(LegacyFamily.Sequenced30, ((LegacyRoute)sequenced.Route).Family);
        Assert.ThrowsException<InvalidDataException>(() => OfflineAnalysis.Inspect("""
            {"FileVersion":"3.0.0.039E","Legacy":{"Mode188":0,"Subtype190":1},"Trace":[
              {"IsRead":false,"Device":146,"Register":160,"Data":"01000100010000FF00003264000000000000000000000000000000000000"},
              {"IsRead":false,"Device":146,"Register":null,"Data":"A4"},
              {"IsRead":true,"Device":146,"Register":160,"Data":"00000000000100000000"}]}
            """));
    }

    [TestMethod]
    public void AmbiguousOrCrossVersionCaptureFailsClosed()
    {
        Assert.ThrowsException<JsonException>(() => OfflineAnalysis.Inspect("""
            {"FileVersion":"2.0.0.026E","FileVersion":"3.0.0.1"}
            """));
        Assert.ThrowsException<JsonException>(() => OfflineAnalysis.Inspect("""
            {"FileVersion":"2.0.0.026E","Legacy":{"Layout":1},"Trace":[{"Device":144,"Data":"F8000000"}]}
            """));
        Assert.ThrowsException<InvalidDataException>(() => OfflineAnalysis.Inspect("""
            {"FileVersion":"3.0.0.039E","Legacy":{"Mode188":2},"Modern":{"Read96":true}}
            """));
        Assert.ThrowsException<InvalidDataException>(() => OfflineAnalysis.Inspect("""
            {"FileVersion":"3.0.0.040E","Legacy":{"Mode188":1,"Subtype190":2},
            "Trace":[{"IsRead":true,"Device":146,"Register":160,"Data":"00010000000000000000"}]}
            """));
    }
}
