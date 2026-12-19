using System.Runtime.InteropServices;
using System.Text;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

internal sealed class NvApiException(int status, string operation) : IOException($"{operation}失败（NVAPI {status}）。")
{
    public int Status { get; } = status;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct I2cInfo
{
    public uint Version, DisplayMask;
    public byte Ddc, Address;
    public byte* Register;
    public uint RegisterSize;
    public byte* Data;
    public uint Length, DeprecatedSpeed, Speed;
    public byte Port;
    public uint PortSet;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ThermalSettings
{
    public uint Version, Count;
    public fixed int Sensors[3 * 5];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FanStatus
{
    public uint Version, Count;
    public fixed ulong Header[4];
    public fixed uint Entries[32 * 13];
}

internal sealed unsafe class NvApi
{
    private readonly delegate* unmanaged[Cdecl]<uint, nint> query;
    private readonly Dictionary<uint, nint> interfaces;
    private static readonly uint[] Functions = [0x0150E828, 0xE5AC921F, 0xCEEE8E9F, 0x2DDFB66E,
        0x1BE0B8E5, 0x2A0A350F, 0xA561FD7D, 0x2926AAAD, 0xE3640A56, 0x35AED5E8, 0x927DA4F6,
        0x4D7B0709, 0x283AC65A];
    private static readonly object Initialization = new();
    private static NvApi? instance;
    public static NvApi Instance
    {
        get { lock (Initialization) return instance ??= new NvApi(); }
    }

    private NvApi()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("需要 64 位 Windows。");
        var dll = NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"));
        try
        {
            query = (delegate* unmanaged[Cdecl]<uint, nint>)NativeLibrary.GetExport(dll, "nvapi_QueryInterface");
            interfaces = Functions.ToDictionary(id => id, id => query(id));
            var init = (delegate* unmanaged[Cdecl]<int>)Required(0x0150E828);
            Check(init(), "初始化 NVIDIA 驱动");
        }
        catch { NativeLibrary.Free(dll); throw; }
    }
    private nint Required(uint id) => interfaces[id] != 0 ? interfaces[id]
        : throw new NotSupportedException($"驱动缺少 NVAPI 接口 0x{id:X8}。");
    private static void Check(int status, string operation)
    {
        if (status != 0) throw new NvApiException(status, operation);
    }
    public bool HasI2c => interfaces[0x4D7B0709] != 0 && interfaces[0x283AC65A] != 0;
    public nint[] Handles()
    {
        var enumerate = (delegate* unmanaged[Cdecl]<nint*, uint*, int>)Required(0xE5AC921F);
        nint* items = stackalloc nint[64];
        uint count = 0;
        Check(enumerate(items, &count), "枚举显卡");
        if (count > 64) throw new InvalidDataException("驱动返回了无效的显卡数量。");
        return new ReadOnlySpan<nint>(items, (int)count).ToArray();
    }
    public DeviceIdentity Describe(nint handle)
    {
        var pci = (delegate* unmanaged[Cdecl]<nint, uint*, uint*, uint*, uint*, int>)Required(0x2DDFB66E);
        uint id = 0, sub = 0, revision = 0, external = 0;
        Check(pci(handle, &id, &sub, &revision, &external), "读取 PCI 身份");
        return new(ReadString(handle, 0xCEEE8E9F), id, sub, ReadNumber(handle, 0x1BE0B8E5),
            ReadNumber(handle, 0x2A0A350F), ReadString(handle, 0xA561FD7D), DriverVersion(), "");
    }
    private static string Text(byte* buffer)
    {
        var bytes = new ReadOnlySpan<byte>(buffer, 64);
        var end = bytes.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]);
    }
    private string ReadString(nint handle, uint id)
    {
        var get = (delegate* unmanaged[Cdecl]<nint, byte*, int>)interfaces[id];
        byte* buffer = stackalloc byte[64];
        return get != null && get(handle, buffer) == 0 ? Text(buffer) : "—";
    }
    private string DriverVersion()
    {
        var get = (delegate* unmanaged[Cdecl]<uint*, byte*, int>)interfaces[0x2926AAAD];
        uint version = 0;
        byte* branch = stackalloc byte[64];
        return get != null && get(&version, branch) == 0 ? $"{version / 100}.{version % 100:D2}" : "—";
    }
    private uint? ReadNumber(nint handle, uint id)
    {
        var get = (delegate* unmanaged[Cdecl]<nint, uint*, int>)interfaces[id];
        uint value = 0;
        if (get == null) return null;
        var status = get(handle, &value);
        CheckHandle(status);
        return status == 0 ? value : null;
    }
    private static void CheckHandle(int status)
    {
        if (status is -10 or -8) Check(status, "显卡连接");
    }
    public Telemetry Sample(nint handle)
    {
        int? celsius = null;
        ThermalSettings thermal = new() { Version = (2u << 16) | (uint)sizeof(ThermalSettings) };
        var temperatures = (delegate* unmanaged[Cdecl]<nint, uint, ThermalSettings*, int>)interfaces[0xE3640A56];
        var status = temperatures == null ? -104 : temperatures(handle, 15, &thermal);
        CheckHandle(status);
        if (status == 0 && thermal.Count <= 3)
            for (int i = 0; i < thermal.Count; i++)
                if (thermal.Sensors[5 * i + 4] == 1) { celsius = thermal.Sensors[5 * i + 3]; break; }

        var fans = new List<FanReading>();
        FanStatus cooling = new() { Version = (1u << 16) | (uint)sizeof(FanStatus) };
        var getFans = (delegate* unmanaged[Cdecl]<nint, FanStatus*, int>)interfaces[0x35AED5E8];
        status = getFans == null ? -104 : getFans(handle, &cooling);
        CheckHandle(status);
        if (status == 0 && cooling.Count <= 32)
        {
            for (int i = 0; i < cooling.Count; i++)
            {
                uint* entry = cooling.Entries + 13 * i;
                fans.Add(new(entry[0], entry[1], entry[4] <= 100 ? entry[4] : null));
            }
        }
        var pstate = ReadNumber(handle, 0x927DA4F6);
        return new(DateTimeOffset.UtcNow, celsius, fans.OrderBy(f => f.Channel).ToArray(), pstate <= 15 ? (int?)pstate : null);
    }
    public void Transfer(nint handle, byte address, bool read, byte? register, Span<byte> bytes, uint speed = 4)
    {
        var transfer = (delegate* unmanaged[Cdecl]<nint, I2cInfo*, uint*, int>)Required(read ? 0x4D7B0709u : 0x283AC65Au);
        byte reg = register.GetValueOrDefault();
        uint* extra = stackalloc uint[2] { 0, 0 };
        fixed (byte* data = bytes)
        {
            var info = new I2cInfo
            {
                Version = (3u << 16) | (uint)sizeof(I2cInfo), DisplayMask = 1, Ddc = 1, Address = address,
                Register = register.HasValue ? &reg : null, RegisterSize = register.HasValue ? 1u : 0u,
                Data = data, Length = (uint)bytes.Length, DeprecatedSpeed = 0xffff, Speed = speed, Port = 1, PortSet = 1
            };
            Check(transfer(handle, &info, extra), read ? "读取灯控" : "发送灯控命令");
        }
    }
    public static (int I2c, int Thermal, int Fans) Layout => (sizeof(I2cInfo), sizeof(ThermalSettings), sizeof(FanStatus));
}
