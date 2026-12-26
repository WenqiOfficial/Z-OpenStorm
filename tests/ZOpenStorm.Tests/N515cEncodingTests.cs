using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.Core;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class N515cEncodingTests
{
    [TestMethod]
    public void L7ChecksAll21060HostInputsIncludingRejectedSlide()
    {
        Assert.AreEqual(12, ZoneStyle.Effects.Count);
        Assert.AreEqual("Dance", ZoneStyle.Effects[11]);
        // Indexed by wire B13, independently of the picker order and the full-colour cycle.
        string[] colors = ["FF0000", "FFFF00", "FF00FF", "00FF00", "00FFFF", "0000FF", "FFFFFF", "000000", "EC3580"];
        byte[] limits = [0, 1, 100];
        int accepted = 0, rejected = 0;
        var device = new ReplayDevice();
        foreach (var key in new ZoneKey[] { new(0, 0), new(0, 1), new(1, 0), new(1, 1) })
        {
            // Non-zero sentinels expose lost shared bytes and overlong frames. Encoding only.
            var source = Convert.FromHexString(device.ReadZone(key).Raw);
            source[1] = 0x42;
            source[2] = 1;
            source[3] = 73;
            for (int i = 14; i < source.Length; i++) source[i] = (byte)(0x80 + i);
            var original = new ZoneRecord(key, Convert.ToHexString(source));
            for (byte mode = 0; mode <= 12; mode++)
            for (byte index = 0; index < colors.Length; index++)
            foreach (byte brightness in limits)
            foreach (byte speed in limits)
            for (byte direction = 0; direction <= 4; direction++)
            {
                var style = original.Style.SelectColor(index, "#ec3580") with
                {
                    Mode = mode, Brightness = brightness, Speed = speed, Direction = direction
                };
                if (mode == 12)
                {
                    var error = Assert.ThrowsException<ArgumentOutOfRangeException>(() => original.WithStyle(style));
                    Assert.AreEqual(nameof(ZoneStyle.Mode), error.ParamName);
                    rejected++;
                    continue;
                }

                var expected = source.ToArray();
                expected[6] = brightness == 0 ? (byte)0 : mode;
                Convert.FromHexString(brightness == 0 ? "010101" : colors[index]).CopyTo(expected, 7);
                expected[10] = speed == 0 ? (byte)1 : speed;
                expected[11] = brightness;
                expected[12] = direction;
                expected[13] = brightness == 0 ? (byte)0 : index;
                var edited = original.WithStyle(style);
                Assert.AreEqual(Convert.ToHexString(expected), edited.Raw);
                expected[2] = 0;
                if (!expected.AsSpan(0, 30).SequenceEqual(edited.Frame()))
                    Assert.Fail($"错误帧 {key} · {style} · 预期 {Convert.ToHexString(expected, 0, 30)} · 实际 {Convert.ToHexString(edited.Frame())}");
                accepted++;
            }
            Assert.AreEqual(Convert.ToHexString(source), original.Raw);
        }
        Assert.AreEqual(19440, accepted);
        Assert.AreEqual(1620, rejected);
    }

    [DataTestMethod]
    [DataRow(12)]
    [DataRow(99)]
    [DataRow(255)]
    public void OldModesRemainReadableButCannotPassValidationOrDarkening(int mode)
    {
        var key = new ZoneKey(1, 1);
        var bytes = Convert.FromHexString("010001450101001122330037040800000000000000000000000000000000CAFE");
        bytes[6] = (byte)mode;
        var raw = Convert.ToHexString(bytes);
        var record = new ZoneRecord(key, raw);
        var restored = JsonSerializer.Deserialize<ZoneRecord>(JsonSerializer.Serialize(record))!;
        Assert.AreEqual(raw, restored.Raw);
        Assert.AreEqual(new ZoneStyle("#112233", 55, (byte)mode, 0, 4, 8), restored.Style);
        Assert.ThrowsException<ArgumentOutOfRangeException>(restored.Style.Validate);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => restored.WithStyle(restored.Style with { Brightness = 0 }));
        var legacy = new LightingProfile(Guid.NewGuid(), "旧灯效", "demo", true,
            [new(key, restored.Style with { Speed = 50 })]);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => legacy.Validate("demo"));
        Assert.AreEqual(raw, restored.Raw);
    }

    [TestMethod]
    public void CustomWhiteAndPresetWhiteKeepDistinctSelectorsAcrossFirmwareReadback()
    {
        var firmware = new N515cFirmwareReplay();
        var key = new ZoneKey(1, 0);
        foreach (byte index in new byte[] { 6, 8 })
        {
            var record = firmware.ReadZone(key);
            var style = record.Style.SelectColor(index, "#ffffff");
            firmware.WriteZone(record.WithStyle(style));
            var read = firmware.ReadZone(key).Style;
            Assert.AreEqual("#FFFFFF", read.Color);
            Assert.AreEqual(index, read.ColorIndex);
            Assert.AreEqual(index, read.SelectedColor);
        }
    }
}
