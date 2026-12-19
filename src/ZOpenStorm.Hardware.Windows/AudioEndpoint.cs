using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ZOpenStorm.Hardware.Windows;

public sealed record PlaybackDevice(string? Id, string Name);

[SupportedOSPlatform("windows")]
public static class AudioDevices
{
    public static IReadOnlyList<PlaybackDevice> Playback() => AudioEndpoint.ListActive();
}

[SupportedOSPlatform("windows")]
internal sealed class AudioEndpoint : IDisposable
{
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint state, out IDeviceCollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IAudioDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IAudioDevice device);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-C0A4C6DB8AEB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IAudioDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevice
    {
        void Activate(ref Guid iid, uint context, nint parameters, [MarshalAs(UnmanagedType.Interface)] out object result);
        void OpenPropertyStore(uint access, out IPropertyStore properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out uint state);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropertyValue value);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Category; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint String;
    }
    [DllImport("ole32")] private static extern int PropVariantClear(ref PropertyValue value);
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPeakMeter { void GetPeakValue(out float peak); }

    private IDeviceEnumerator? enumerator;
    private IPeakMeter? meter;
    private string? endpointId;
    private static IDeviceEnumerator CreateEnumerator() => (IDeviceEnumerator)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), true)!)!;

    public static IReadOnlyList<PlaybackDevice> ListActive()
    {
        var enumerator = CreateEnumerator();
        try
        {
            enumerator.EnumAudioEndpoints(0, 1, out var devices);
            try
            {
                devices.GetCount(out var count);
                var results = new List<PlaybackDevice>();
                for (uint index = 0; index < count; index++)
                {
                    devices.Item(index, out var device);
                    try
                    {
                        device.GetId(out var id);
                        results.Add(new(id, DeviceName(device) ?? $"播放设备 {index + 1}"));
                    }
                    catch (COMException) { }
                    finally { Marshal.ReleaseComObject(device); }
                }
                return results.OrderBy(device => device.Name, StringComparer.CurrentCulture).ToArray();
            }
            finally { Marshal.ReleaseComObject(devices); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static string? DeviceName(IAudioDevice device)
    {
        device.OpenPropertyStore(0, out var properties);
        try
        {
            var key = new PropertyKey { Category = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
            properties.GetValue(ref key, out var value);
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.String) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(properties); }
    }

    public void Bind(string? selected)
    {
        enumerator ??= CreateEnumerator();
        IAudioDevice device;
        if (selected == null) enumerator.GetDefaultAudioEndpoint(0, 0, out device);
        else enumerator.GetDevice(selected, out device);
        try
        {
            device.GetState(out var state);
            if ((state & 1) == 0) throw new InvalidOperationException("播放端点不可用。");
            device.GetId(out var id);
            if (meter != null && id == endpointId) return;
            var iid = typeof(IPeakMeter).GUID;
            device.Activate(ref iid, 0x17, 0, out var instance);
            if (meter != null) Marshal.ReleaseComObject(meter);
            meter = (IPeakMeter)instance;
            endpointId = id;
        }
        finally { Marshal.ReleaseComObject(device); }
    }
    public float Read()
    {
        if (meter == null) throw new InvalidOperationException("播放端点不可用。");
        meter.GetPeakValue(out var peak);
        return peak;
    }
    public void Dispose()
    {
        if (meter != null) Marshal.ReleaseComObject(meter);
        if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        meter = null;
        enumerator = null;
        endpointId = null;
    }
}
