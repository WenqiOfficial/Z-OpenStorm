using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;
using ZOpenStorm.Core.Protocols;
using ZOpenStorm.Core.Tuning;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class SpecialScannerTests
{
    // Synthetic values, literal Data.txt wire format from the two writers, independent of the catalog.
    private const string Legacy = "Success";
    private const string Modern = "Scanner complete Success!";
    private const string Tail = "-123:0";
    private static readonly DeviceIdentity Board = new("A", 0x1E0710DE, 0x251319DA, 1, 0, "BIOS", "driver", "N515C-1007");

    private static string Data(string header, int count, string? tail = null, string eol = "\r\n")
    {
        var rows = Enumerable.Range(0, count).Select(i =>
            FormattableString.Invariant($"{600001 + i * 6250}:{1500003 + (i % 5) * 15000}"));
        return header + eol + string.Join(eol, rows) + eol + (tail == null ? "" : tail + eol);
    }

    private static InvalidDataException Reject(string text, FireStormSample sample = FireStormSample.Rtx20) =>
        Assert.ThrowsException<InvalidDataException>(() => ScannerParser.Parse(sample, text));

    [TestMethod]
    [DataRow("\r\n")]
    [DataRow("\r\r\n")]
    [DataRow("\n")]
    public void LegacyPreservesBothColumnsAndBindsOnlyToDeclaredDevice(string eol)
    {
        var device = Board;
        string text = Data(Legacy, 128, eol: eol);
        var result = ScannerParser.Parse(FireStormSample.Early3, text, device);
        Assert.AreEqual(ScannerFormat.Scanner, result.Format);
        Assert.AreEqual(ScannerPointUnits.MicrovoltsKilohertz, result.PointUnits);
        Assert.AreEqual("Scanner_AFA45CBB", result.Source);
        Assert.AreEqual(128, result.Points.Count);
        Assert.AreEqual(new ScannerPoint(600001, 1500003), result.Points[0]);
        Assert.AreEqual(new ScannerPoint(631251, 1500003), result.Points[5]);
        Assert.AreEqual(new ScannerPoint(1393751, 1530003), result.Points[^1]);
        Assert.IsNull(result.Tail);
        Assert.IsFalse(result.CanWrite);
        Assert.IsTrue(result.Matches(FireStormSample.Early3, device));
        Assert.IsFalse(result.Matches(FireStormSample.Rtx20, device));
        Assert.IsFalse(result.Matches(FireStormSample.Early3, device with { Slot = 1 }));
        Assert.IsFalse(ScannerParser.Parse(FireStormSample.Early3, text).Matches(FireStormSample.Early3, device));
        Assert.ThrowsException<NotSupportedException>(() => ((IList<ScannerPoint>)result.Points)[0] = default);
    }

    [TestMethod]
    public void CurveImportNeedsConfirmedUnitsAndAnExplicitCompleteDeviceBinding()
    {
        const FireStormSample sample = FireStormSample.Early3;
        string text = Data(Legacy, 128);
        var result = ScannerParser.Parse(sample, text, Board);
        var curve = result.ImportCurve(sample, Board);
        Assert.AreEqual(128, curve.Count);
        Assert.AreEqual(600001, curve[0].Microvolts);
        Assert.AreEqual(1530003, curve[^1].Kilohertz);
        Assert.ThrowsException<InvalidDataException>(() => result.ImportCurve(FireStormSample.Rtx30, Board));
        Assert.ThrowsException<InvalidDataException>(() => result.ImportCurve(sample, Board with { Bus = 2 }));
        Assert.ThrowsException<InvalidDataException>(() => ScannerParser.Parse(sample, text).ImportCurve(sample, Board));
        var incomplete = Board with { Slot = null };
        Assert.ThrowsException<InvalidDataException>(() =>
            ScannerParser.Parse(sample, text, incomplete).ImportCurve(sample, incomplete));
    }

    [TestMethod]
    [DataRow(FireStormSample.Early3, "Scanner30_84DCEA8F")]
    [DataRow(FireStormSample.Rtx20, "Scanner30_FDD0FF9C")]
    [DataRow(FireStormSample.Rtx30, "Scanner30_FDD0FF9C")]
    [DataRow(FireStormSample.Rtx40, "Scanner30_FDD0FF9C")]
    [DataRow(FireStormSample.Rtx50, "Scanner30_FDD0FF9C")]
    public void Scanner30Has132PointsAndAnOpaqueSignedTail(FireStormSample sample, string component)
    {
        var result = ScannerParser.Parse(sample, Data(Modern, 132, "-2147483648:2147483647", "\r\r\n"), Board);
        Assert.AreEqual(sample, result.Sample);
        Assert.AreEqual(ScannerFormat.Scanner30, result.Format);
        Assert.AreEqual(component, result.Source);
        Assert.AreEqual(Modern, result.Status);
        Assert.AreEqual(132, result.Points.Count);
        Assert.AreEqual(new ScannerPoint(1418751, 1515003), result.Points[^1]);
        Assert.AreEqual(new ScannerTail(int.MinValue, int.MaxValue), result.Tail);
        Assert.AreEqual(ScannerPointUnits.Unknown, result.PointUnits);
        Assert.IsTrue(result.Matches(sample, Board));
        StringAssert.Contains(Assert.ThrowsException<InvalidDataException>(() => result.ImportCurve(sample, Board)).Message, "单位");
        Assert.IsFalse(result.CanWrite);
    }

    [TestMethod]
    public void UnlabelledScanner30IntegersCanOnlyBeInspectedAsRawData()
    {
        var text = Data(Modern, 132, Tail).Replace("1418751:1515003", "0:-5");
        var result = ScannerParser.Parse(FireStormSample.Rtx20, text, Board);
        Assert.AreEqual(new ScannerPoint(0, -5), result.Points[^1]);
        Assert.AreEqual(new ScannerTail(-123, 0), result.Tail);
        Assert.ThrowsException<InvalidDataException>(() => result.ImportCurve(FireStormSample.Rtx20, Board));
        Reject(text.Replace("0:-5", "2147483648:-5"));
        Reject(text.Replace("0:-5", "0:-2147483649"));
    }

    [TestMethod]
    public void HeaderDeterminesShapeAndNoTruncatedRowsAreRepaired()
    {
        Reject(Data(Legacy, 127));
        Reject(Data(Legacy, 128, Tail));
        Reject(Data(Legacy, 132, Tail));
        Reject(Data(Modern, 128));
        Reject(Data(Modern, 131, Tail));
        Reject(Data(Modern, 132));
        Reject(Data(Modern, 133, Tail));
        Reject(Data(Modern, 132, Tail) + "\r\n");
        Reject(Data(Modern, 132, "1:22")[..^3]); // Last surviving digit still forms an integer.
        Reject(Data(Legacy, 128)[..^2]);
        Reject(Data(Legacy, 128).Replace("600001:1500003", ""));
        Reject(Data(Legacy, 128, eol: "\r\r\r\n"));
        Reject(string.Empty);
        Reject(new string('9', ScannerParser.MaxTextLength + 1));
    }

    [TestMethod]
    [DataRow("Cancelled")]
    [DataRow("Point Not Operable")]
    [DataRow("Other Failure")]
    [DataRow("Scanner complete False!")]
    public void RecognizedFailureReportsExactStatusEvenWithTrailingPoints(string status)
    {
        StringAssert.Contains(Reject(status + "\r\n").Message, status);
        StringAssert.Contains(Reject(Data(status, 128)).Message, status);
    }

    [TestMethod]
    public void WrongComponentsAndSubstringSuccessAreRejected()
    {
        foreach (var sample in new[] { FireStormSample.Unknown, FireStormSample.Gtx10, (FireStormSample)99 })
        {
            Reject(Data(Legacy, 128), sample);
            Reject(Data(Modern, 132, Tail), sample);
        }
        foreach (string status in new[] { "Not Success", "Scan complete, status: Success", "success", "Success ",
                     "Scanner complete Success", "Success\0", "Nvidia Scanner Error -1Success" })
            Reject(Data(status, 128));
        const string error = "Nvidia Scanner Error -17\r\n";
        StringAssert.Contains(Reject(error).Message, "-17");
        StringAssert.Contains(Reject(error, FireStormSample.Early3).Message, "状态无效");
        StringAssert.Contains(Reject("Nvidia Scanner Error 2147483648\r\n").Message, "状态无效");
    }

    [TestMethod]
    public void BadPairsAreRejectedInBothBodyAndTail()
    {
        foreach (string pair in new[] { "", ":1", "1:", "1:2:3", "1.5:2", "1e5:3", "1,2", " 1:2", "+1:2",
                     "1:02", "1:2\0", "０:1", "2147483648:0", "0:-2147483649", "600001uV: 1500003kHZ" })
        {
            Reject(Data(Modern, 132, pair));
            Reject(Data(Legacy, 128).Replace("600001:1500003", pair));
        }
    }

    [TestMethod]
    public void RejectsMixedScalesAndOutOfOrderVoltagesWithoutSortingOrClamping()
    {
        foreach (string pair in new[] { "0:1500003", "600:1500003", "600001:1500", "600001:-1", "600001:0",
                     "600001:10000001", "-600001:1500003", "606251:1500003", "606252:1500003" })
            Reject(Data(Legacy, 128).Replace("600001:1500003", pair));
        Reject(Data(Legacy, 128).Replace("1393751:1530003", "2000001:1530003"));
    }
}
