using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core.Protocols;
using static ZOpenStorm.Core.Protocols.FireStormSample;
using static ZOpenStorm.Core.Protocols.ModernVersionSource;
using static ZOpenStorm.Core.Protocols.ModernProtocol;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class ModernIdentityTests
{
    private static byte[] Response(string text)
    {
        byte[] bytes = new byte[32];
        Encoding.ASCII.GetBytes(text, bytes);
        return bytes;
    }

    [TestMethod]
    public void FileVersionsAndResponseEnvelopesAreExact()
    {
        Assert.AreEqual(Rtx40, SampleForVersion("4.0.0.023E"));
        Assert.AreEqual(Rtx50, SampleForVersion("5.0.0.017E"));
        Assert.AreEqual(FireStormSample.Unknown, SampleForVersion("5.0.0.017e"));
        Assert.AreEqual(FireStormSample.Unknown, SampleForVersion("5.0.0.023E"));
        var bytes = Response("N702E");
        Assert.IsTrue(Identify(Rtx40, 0x94, 0x5A, bytes).IsRecognized);
        Assert.IsFalse(Identify(Rtx40, 0x94, 0x60, bytes).IsRecognized);
        Assert.IsFalse(Identify(Rtx40, 0x96, 0xF0, bytes).IsRecognized);
        Assert.IsFalse(Identify(Rtx50, Config94, bytes).IsRecognized);
        Assert.IsFalse(Identify(Rtx30, Config94, bytes).IsRecognized);
        Assert.AreEqual(ModernIdentityStatus.InvalidLength, Identify(Rtx40, Config94, bytes[..31]).Status);
        Assert.AreEqual(ModernIdentityStatus.InvalidLength, Identify(Rtx40, Config94, [.. bytes, 0]).Status);
        var tail = Identify(Rtx40, 0x90, null, Response("N675A-1019"));
        Assert.IsTrue(tail.RequiresVersionSelector);
        Assert.AreEqual(ModernIdentityStatus.NoAssignment, tail.Status);
        Assert.IsNull(tail.MainType);
        Assert.IsNull(tail.Transport96);
        Assert.AreEqual(ModernIdentityStatus.Unknown, Identify(Rtx40, 0x90, 0xA0, Response("N675A-1019")).Status);
    }

    [TestMethod]
    [DataRow(Config94, "N702E", 7)]
    [DataRow(Config94, "N717E", 9)]
    [DataRow(Direct96, "N696E", 5)]
    [DataRow(Direct96, "N696A", 6)]
    [DataRow(Direct96, "N675A-1019", 3)]
    [DataRow(Direct96, "N707E", 8)]
    [DataRow(A0At92, "N675E-1019", 0)]
    [DataRow(A0At92, "N675E-1020", 1)]
    [DataRow(A0At92, "N675A-1019", 2)]
    [DataRow(A0At92, "N675A-1018", 3)]
    [DataRow(A0At92, "N675a-1019", 4)]
    [DataRow(A0At92, "N696E", 5)]
    [DataRow(A0At92, "N696A", 6)]
    public void Rtx40ComparesSourceCaseAndFourDigitSuffix(ModernVersionSource source, string version, int main)
    {
        var id = Identify(Rtx40, source, Response(version));
        Assert.IsTrue(id.IsRecognized);
        Assert.AreEqual(main, id.MainType);
        Assert.IsNull(id.SubType);
        Assert.AreEqual(source == Direct96, id.Transport96);
        Assert.AreEqual(source == A0At92, id.RequiresVersionSelector);
    }

    [TestMethod]
    [DataRow("N764E-10", 4)]
    [DataRow("N764E-11", 5)]
    [DataRow("N764E-12", 6)]
    [DataRow("N764E-13", 7)]
    [DataRow("N764E-14", 8)]
    [DataRow("N765E-10", 0)]
    [DataRow("N765E-11", 1)]
    [DataRow("N765E-12", 2)]
    [DataRow("N765E-13", 3)]
    [DataRow("N777C-10", 12)]
    public void Rtx50ConfigComparesBytesSixAndSeven(string version, int sub)
    {
        var id = Identify(Rtx50, Config94, Response(version));
        Assert.IsTrue(id.IsRecognized);
        Assert.AreEqual(version[..5], id.Controller);
        Assert.AreEqual(version[6..], id.Suffix);
        Assert.AreEqual(7, id.MainType);
        Assert.AreEqual(sub, id.SubType);
        Assert.AreEqual(false, id.Transport96);
        var branch = Dispatch(id, new(Special: true));
        Assert.AreEqual(ModernReadPath.Config94, branch.Read);
        Assert.AreEqual(ModernWritePath.Config94, branch.Write);
    }

    [TestMethod]
    [DataRow(Rtx50, Config94, "N764E10", ModernIdentityStatus.InvalidSuffix)]
    [DataRow(Rtx50, Config94, "N764E-15", ModernIdentityStatus.InvalidSuffix)]
    [DataRow(Rtx50, Config94, "N765E-14", ModernIdentityStatus.InvalidSuffix)]
    [DataRow(Rtx50, Config94, "N777C-11", ModernIdentityStatus.InvalidSuffix)]
    [DataRow(Rtx50, Config94, "N717E", ModernIdentityStatus.NoAssignment)]
    [DataRow(Rtx50, Config94, "N771E", ModernIdentityStatus.Unknown)]
    [DataRow(Rtx50, Direct96, "N762E", ModernIdentityStatus.MissingSubType)]
    [DataRow(Rtx50, Direct96, "N764E-10", ModernIdentityStatus.Unknown)]
    [DataRow(Rtx40, A0At92, "N675E", ModernIdentityStatus.InvalidSuffix)]
    [DataRow(Rtx40, A0At92, "N675A-10xx", ModernIdentityStatus.InvalidSuffix)]
    [DataRow(Rtx40, Direct96, "N675a", ModernIdentityStatus.Unknown)]
    [DataRow(Rtx40, Payload90, "N675E", ModernIdentityStatus.NoAssignment)]
    [DataRow(Rtx50, Direct96, "N999E", ModernIdentityStatus.Unknown)]
    public void InvalidOrPartialVersionsCannotDispatch(FireStormSample sample, ModernVersionSource source,
        string version, ModernIdentityStatus expected)
    {
        var id = Identify(sample, source, Response(version));
        Assert.AreEqual(expected, id.Status);
        Assert.IsFalse(id.IsRecognized);
        Assert.IsNull(id.SubType);
        if (expected == ModernIdentityStatus.MissingSubType) Assert.AreEqual(10, id.MainType);
        Assert.AreEqual(ModernWritePath.Unknown, Dispatch(id, new(true, true, true, true)).Write);
        Assert.AreEqual(ModernReadPath.Unknown, SwitchCard(id, true).Read);
    }

    [TestMethod]
    [DataRow("N762A", 9, 3)]
    [DataRow("N761W", 10, 4)]
    [DataRow("N774C", 11, 2)]
    public void Type11UsesDifferentReadAndWriteBounds(string version, int sub, int count)
    {
        var id = Identify(Rtx50, Direct96, Response(version));
        var branch = SwitchCard(id, true, false, false);
        Assert.AreEqual(11, branch.MainType);
        Assert.AreEqual(sub, branch.SubType);
        Assert.AreEqual(ModernReadPath.Direct96, branch.Read);
        Assert.IsTrue(branch.ReadsStatus18);
        Assert.AreEqual(2, branch.ReadPasses);
        Assert.AreEqual(count + 1, branch.ReadItems);
        Assert.AreEqual(ModernWritePath.Block96, branch.Write);
        Assert.AreEqual(count, branch.WriteItems);
        Assert.AreEqual(1, Dispatch(id, new(Special: false, Single: true)).WriteItems);
        Assert.AreEqual(ModernWritePath.Items96, Dispatch(id, new(Special: true)).Write);
        Assert.AreEqual(ModernWritePath.Unknown, Dispatch(id, new(Write96: false, Special: true)).Write);
    }

    [TestMethod]
    public void SwitchNeverInheritsOldTransportOrSubType()
    {
        var first = Identify(Rtx50, Direct96, Response("N761W"));
        Assert.AreEqual(10, SwitchCard(first, true).SubType);
        var next = Identify(Rtx50, Direct96, Response("N822A"));
        var selected = SwitchCard(next, true, false);
        Assert.AreEqual(6, selected.MainType);
        Assert.AreEqual(0, selected.SubType);
        Assert.AreEqual(2, selected.WriteItems);
        Assert.AreEqual(ModernWritePath.Unknown, SwitchCard(next, false, false).Write);
        var five = Identify(Rtx50, Direct96, Response("N822E"));
        Assert.AreEqual(0, five.SubType);
        Assert.AreEqual(ModernWritePath.NoSend, SwitchCard(five, true, false).Write);
        Assert.AreEqual(ModernWritePath.Items96, SwitchCard(five, true, true).Write);

        var older = Identify(Rtx40, Direct96, Response("N707E"));
        Assert.AreEqual(ModernWritePath.Block96, Dispatch(older, new(true, true, false, false)).Write);
        var switched = SwitchCard(older, true, false, false);
        Assert.AreEqual(8, switched.MainType);
        Assert.IsNull(switched.Flags.Read96);
        Assert.IsNull(switched.Flags.Write96);
        Assert.AreEqual(ModernReadPath.Unknown, switched.Read);
        Assert.AreEqual(ModernWritePath.Unknown, switched.Write);
        Assert.AreEqual(ModernWritePath.Unknown, Dispatch(older, new(true, false, false, false)).Write);
    }
}
