using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class N515cFirmwareTests
{
    private static readonly ZoneKey Idle = new(0, 0), Logo = new(1, 0), Ring = new(1, 1);
    private readonly N515cFirmwareReplay firmware = new();
    private ZoneRecord[] ReadAll() => ZoneKey.All.Select(firmware.ReadZone).ToArray();

    [TestMethod]
    public void FirstGateTransitionIgnoresPayloadButRepeatingBlankGateOverwritesIdleAndEnvelope()
    {
        var fixture = new ReplayDevice();
        CollectionAssert.AreEqual(ZoneKey.All.Select(fixture.ReadZone).ToArray(), ReadAll());
        firmware.SendEnvelope(73);
        var before = ReadAll();
        firmware.ReplayA0(new byte[30]);
        CollectionAssert.AreEqual(before.Select(r => r.WithPower(false)).ToArray(), ReadAll());
        Assert.IsFalse(ZoneKey.All.Any(firmware.Scheduled));

        firmware.ReplayA0(new byte[30]);
        var after = ReadAll();
        Assert.IsTrue(after.All(record => !record.Power && record.AudioLevel == 0 && record.OutputBank == 1));
        Assert.AreEqual(new ZoneStyle("#000000", 0, 0, 1), after[0].Style);
        CollectionAssert.AreEqual(before.Skip(1).Select(r => r.Style).ToArray(), after.Skip(1).Select(r => r.Style).ToArray());
    }

    [TestMethod]
    public void ChangedGateIgnoresEvenResetAndBankFieldsBeforeValidatingRecordPayload()
    {
        firmware.SendEnvelope(61);
        var before = ReadAll();
        var frame = new byte[30];
        frame[1] = 1;
        frame[11] = 255;
        frame[14] = 1;
        firmware.ReplayA0(frame);
        var expected = before.Select(r => r.WithPower(false)).ToArray();
        CollectionAssert.AreEqual(expected, ReadAll());
        frame[1] = 0;
        Assert.ThrowsException<InvalidDataException>(() => firmware.ReplayA0(frame));
        CollectionAssert.AreEqual(expected, ReadAll());
    }

    [TestMethod]
    public void GlobalFieldsPrecedeAddressChecksAndResetUsesImageDefaults()
    {
        var before = ReadAll();
        var frame = firmware.ReadZone(Logo).Frame();
        frame[1] = 2;
        frame[3] = 88;
        frame[5] = 3;
        frame[14] = 1;
        firmware.ReplayA0(frame);
        foreach (var record in before)
        {
            var read = firmware.ReadZone(record.Key);
            Assert.AreEqual("01020158", read.Raw[..8]);
            Assert.AreEqual(record.Raw[8..], read.Raw[8..]);
        }

        frame[1] = 1;
        firmware.ReplayA0(frame);
        Assert.IsTrue(ReadAll().All(r => r.Power && r.AudioLevel == 0 && r.OutputBank == 0 && r.Raw[28..30] == "01"));
        Assert.AreEqual(new ZoneStyle("#0000FF", 100, 8, ColorIndex: 5), firmware.ReadZone(Idle).Style);
        Assert.AreEqual(new ZoneStyle("#FF0000", 100, 8), firmware.ReadZone(Ring).Style);
        Assert.AreEqual(500, firmware.ReadWork(0).Interval);
    }

    [TestMethod]
    public void BankSelectorIsSharedButOnlyA2ChangesOutputAndA3ChangesNoStoredStyle()
    {
        var frame = firmware.ReadZone(Idle).Frame();
        frame[3] = 45;
        frame[10] = 0;
        frame[14] = 2;
        frame.AsSpan(15).Fill(0xCC);
        firmware.ReplayA0(frame);
        foreach (var record in ReadAll())
        {
            Assert.AreEqual((byte)1, record.OutputBank);
            Assert.AreEqual((byte)45, record.AudioLevel);
            Assert.AreEqual(record.Key.Bank == 0 ? "02" : "00", record.Raw[28..30]);
            Assert.AreEqual(new string('0', 34), record.Raw[30..]);
        }
        Assert.AreEqual((byte)1, firmware.ReadZone(Idle).Style.Speed);
        CollectionAssert.AreEqual(new[] { Logo, Ring }, ZoneKey.All.Where(firmware.Scheduled).ToArray());
        var saved = ReadAll();
        firmware.RequestBank(0);
        firmware.SendEnvelope(99);
        Assert.AreEqual(17840, firmware.ReadWork(0).Interval);
        CollectionAssert.AreEqual(new ZoneKey[] { new(0, 2) }, ZoneKey.All.Where(firmware.Scheduled).ToArray());
        foreach (var record in saved)
        {
            var read = firmware.ReadZone(record.Key);
            Assert.IsTrue(record.Matches(read));
            Assert.AreEqual((byte)99, read.AudioLevel);
            Assert.AreEqual((byte)0, read.OutputBank);
        }
        Assert.ThrowsException<InvalidOperationException>(() => firmware.ReadZone(new(0, 2)).WithStyle(new("#FFFFFF", 100, 1)));
    }

    [TestMethod]
    public void SlideSurvivesStorageAndReadbackButFailsInWorkArea()
    {
        var frame = firmware.ReadZone(Ring).Frame();
        frame[6] = 12;
        frame[11] = 25;
        frame[12] = 4;
        firmware.ReplayA0(frame);
        Assert.AreEqual((byte)0x2C, firmware.StoredEffect(Ring));
        var read = firmware.ReadZone(Ring);
        Assert.AreEqual(new ZoneStyle("#00FF00", 25, 12, 50, 4), read.Style);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => firmware.WriteZone(read));
        var work = firmware.ReadWork(1);
        Assert.IsTrue(work.Fallback);
        Assert.AreEqual((byte)0x23, work.Effect);
        Assert.AreEqual(100, work.Interval);
        Assert.AreEqual((byte)4, work.Direction);
        Assert.AreEqual(new N515cRgb(255, 0, 0), work.InitialColor);
        Assert.AreEqual(work.InitialColor, work.Color);
        firmware.RequestBank(0);
        Assert.IsFalse(firmware.ReadWork(1).Fallback);
        firmware.RequestBank(1);
        Assert.AreEqual(work, firmware.ReadWork(1));
        Assert.AreEqual(read, firmware.ReadZone(Ring));
    }

    [TestMethod]
    public void PaletteHelperRunsAfterFallbackAndWrapsAtSevenWithoutTouchingStorage()
    {
        N515cRgb[] raw = [new(255, 0, 0), new(255, 50, 0), new(255, 180, 0), new(0, 255, 0),
            new(0, 255, 255), new(0, 0, 255), new(255, 0, 100)];
        CollectionAssert.AreEqual(raw, N515cRgb.Palette.ToArray());
        N515cRgb[] half = [new(128, 0, 0), new(128, 26, 0), new(128, 89, 0), new(0, 128, 0),
            new(0, 128, 128), new(0, 0, 128), new(128, 0, 51)];
        var frame = firmware.ReadZone(Logo).Frame();
        frame[6] = 12;
        frame[11] = 50;
        frame[13] = 7;
        firmware.ReplayA0(frame);
        var stored = firmware.ReadZone(Logo);
        Assert.AreEqual(raw[0], firmware.ReadWork(0).InitialColor);
        for (int i = 0; i < half.Length; i++)
        {
            firmware.SendEnvelope((byte)i);
            Assert.AreEqual(half[i], firmware.ReadWork(0).Color);
            Assert.AreEqual((byte)((i + 1) % 7), firmware.ReadWork(0).NextPaletteIndex);
            firmware.AdvancePalette(0);
        }
        Assert.AreEqual(half[0], firmware.ReadWork(0).Color);
        Assert.IsTrue(stored.Matches(firmware.ReadZone(Logo)));
    }

    [TestMethod]
    public void ShineUsesQuantizedPaletteColorAndLiveEnvelopeWhileDanceKeepsItsColor()
    {
        var shine = new ZoneStyle("#000000", 10, 5, ColorIndex: 7);
        var dance = new ZoneStyle("#00FF00", 100, 11, Direction: 3);
        firmware.WriteZone(firmware.ReadZone(Logo).WithStyle(shine));
        firmware.WriteZone(firmware.ReadZone(Ring).WithStyle(dance));
        for (int i = 0; i < 6; i++) firmware.AdvancePalette(0);
        Assert.AreEqual(new N515cRgb(26, 0, 11), firmware.ReadWork(0).Color);
        Assert.AreEqual(default, firmware.EnvelopeColor(0));
        firmware.SendEnvelope(91);
        Assert.AreEqual(new N515cRgb(19, 0, 9), firmware.EnvelopeColor(0));
        Assert.AreEqual(new N515cRgb(0, 255, 0), firmware.EnvelopeColor(1));
        Assert.AreEqual(shine, firmware.ReadZone(Logo).Style);
        Assert.AreEqual(dance, firmware.ReadZone(Ring).Style);
    }

    [TestMethod]
    public void DefaultSpeedTableAndInvalidInRangeEntriesUseDifferentBranches()
    {
        int[] centers = [10000, 150, 150, 500, 260, 20, 10, 500, 500, 500, 40, 20];
        int[] fast = [2000, 5, 20, 100, 80, 1, 1, 50, 50, 50, 10, 1];
        var frame = firmware.ReadZone(Logo).Frame();
        for (byte mode = 0; mode < 12; mode++)
        {
            frame[6] = mode;
            frame[10] = 50;
            firmware.ReplayA0(frame);
            var work = firmware.ReadWork(0);
            Assert.AreEqual((byte)(0x20 + mode), work.Effect);
            Assert.IsFalse(work.Fallback);
            Assert.AreEqual(centers[mode], work.Interval);
            Assert.AreEqual(mode != 4, firmware.Scheduled(Logo));
            frame[10] = 100;
            firmware.ReplayA0(frame);
            Assert.AreEqual(fast[mode], firmware.ReadWork(0).Interval);
        }
        var table = Enumerable.Repeat((10, 2), 12).ToArray();
        table[1] = (10, 10);
        table[2] = (2, 10);
        var custom = new N515cFirmwareReplay(table);
        for (byte mode = 0; mode < 3; mode++)
        {
            frame[6] = mode;
            custom.ReplayA0(frame);
            Assert.AreEqual(mode != 0, custom.ReadWork(0).Fallback);
            Assert.AreEqual(mode == 0 ? 2 : 100, custom.ReadWork(0).Interval);
            Assert.AreEqual(mode, custom.ReadZone(Logo).Style.Mode);
        }
    }

    [TestMethod]
    public void Hsl240ScalesLightnessBeforeShineAndHonorsFirmwareRounding()
    {
        var pastel = new N515cRgb(255, 128, 128);
        var dim = pastel.WithBrightness(50);
        Assert.AreEqual(new N515cRgb(191, 0, 0), dim);
        Assert.AreEqual(new N515cRgb(47, 0, 0), dim.Shine(50));
        Assert.AreEqual(new N515cRgb(96, 0, 0), pastel.Shine(50));
        Assert.AreEqual(new N515cRgb(127, 127, 127), new N515cRgb(255, 255, 255).WithBrightness(50));
        Assert.AreEqual(new N515cRgb(17, 17, 43), new N515cRgb(17, 29, 43).WithBrightness(100));
        Assert.AreEqual(new N515cRgb(255, 0, 102), N515cRgb.Palette[6].WithBrightness(100));
        Assert.AreEqual(default, pastel.WithBrightness(0));
        Assert.AreEqual(default, pastel.Shine(0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => pastel.WithBrightness(101));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => pastel.Shine(101));
    }
}
