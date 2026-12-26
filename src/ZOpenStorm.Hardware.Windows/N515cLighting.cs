using System.Text;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

internal interface ILightingController
{
    string Identify();
    ZoneRecord ReadZone(ZoneKey key);
    void WriteZone(ZoneRecord record);
    void SetPower(bool enabled);
    void RequestBank(byte bank);
    void SendEnvelope(byte level);
}

internal sealed class N515cLighting(NvApi api, nint handle) : ILightingController
{
    public string Identify()
    {
        var raw = ReadSelected([0xa0, 0xf1, 0, 0, 0, 0, 0, 0], 100);
        var end = Array.IndexOf(raw, (byte)0);
        var text = Encoding.ASCII.GetString(raw, 0, end >= 0 ? end : raw.Length);
        return text.All(c => c is >= ' ' and <= '~') ? text : "";
    }

    public ZoneRecord ReadZone(ZoneKey key)
    {
        return new(key, Convert.ToHexString(ReadSelected(key.Selector(), 50)));
    }
    private byte[] ReadSelected(byte[] selector, int settleMs)
    {
        // A transient NACK can affect either half. Repeat the whole read selection under the device mutex.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                api.Transfer(handle, 0x92, false, null, selector);
                Thread.Sleep(settleMs);
                var bytes = new byte[32];
                api.Transfer(handle, 0x92, true, 0xA0, bytes);
                return bytes;
            }
            catch (NvApiException ex) when (ex.Status == -1 && attempt < 3) { Thread.Sleep(150 * attempt); }
        }
    }
    public void WriteZone(ZoneRecord record)
    {
        N515cWritePolicy.ValidateZone(record);
        if (DeviceCatalog.FireStormRunning()) throw new InvalidOperationException("请先退出 FireStorm。");
        api.Transfer(handle, 0x92, false, 0xa0, record.Frame());
    }
    public void SetPower(bool enabled)
    {
        var frame = N515cWritePolicy.GateFrame(ReadZone(new(0, 0)), enabled);
        if (frame == null) return;
        if (DeviceCatalog.FireStormRunning()) throw new InvalidOperationException("请先退出 FireStorm。");
        api.Transfer(handle, 0x92, false, 0xa0, frame);
    }
    public void RequestBank(byte bank)
    {
        if (bank > 1) throw new ArgumentOutOfRangeException(nameof(bank));
        if (DeviceCatalog.FireStormRunning()) throw new InvalidOperationException("请先退出 FireStorm。");
        api.Transfer(handle, 0x92, false, 0xa2, [bank]);
    }
    public void SendEnvelope(byte level)
    {
        if (level > 100) throw new ArgumentOutOfRangeException(nameof(level));
        api.Transfer(handle, 0x92, false, 0xa3, [level], 3);
    }
}
