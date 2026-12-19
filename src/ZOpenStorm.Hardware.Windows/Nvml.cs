using System.Runtime.InteropServices;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

internal sealed unsafe partial class Nvml
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PciInfo
    {
        public fixed byte LegacyBusId[16];
        public uint Domain, Bus, Device, PciDeviceId, SubsystemId;
        public fixed byte BusId[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo { public ulong Total, Free, Used; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfoV2 { public uint Version; public ulong Total, Reserved, Free, Used; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization { public uint Gpu, Memory; }

    private static readonly Lazy<Nvml?> Instance = new(Create);
    private readonly delegate* unmanaged[Cdecl]<uint*, int> count;
    private readonly delegate* unmanaged[Cdecl]<uint, nint*, int> byIndex;
    private readonly delegate* unmanaged[Cdecl]<nint, PciInfo*, int> pciInfo;
    private readonly delegate* unmanaged[Cdecl]<nint, MemoryInfo*, int> memoryInfo;
    private readonly delegate* unmanaged[Cdecl]<nint, MemoryInfoV2*, int> memoryInfoV2;
    private readonly delegate* unmanaged[Cdecl]<nint, Utilization*, int> utilization;
    private readonly delegate* unmanaged[Cdecl]<nint, int, uint*, int> clock;
    private readonly delegate* unmanaged[Cdecl]<nint, uint*, int> power;

    private Nvml(nint library)
    {
        this.library = library;
        nint Export(string name) => NativeLibrary.TryGetExport(library, name, out var pointer) ? pointer : 0;
        count = (delegate* unmanaged[Cdecl]<uint*, int>)Export("nvmlDeviceGetCount_v2");
        byIndex = (delegate* unmanaged[Cdecl]<uint, nint*, int>)Export("nvmlDeviceGetHandleByIndex_v2");
        pciInfo = (delegate* unmanaged[Cdecl]<nint, PciInfo*, int>)Export("nvmlDeviceGetPciInfo_v3");
        memoryInfo = (delegate* unmanaged[Cdecl]<nint, MemoryInfo*, int>)Export("nvmlDeviceGetMemoryInfo");
        memoryInfoV2 = (delegate* unmanaged[Cdecl]<nint, MemoryInfoV2*, int>)Export("nvmlDeviceGetMemoryInfo_v2");
        utilization = (delegate* unmanaged[Cdecl]<nint, Utilization*, int>)Export("nvmlDeviceGetUtilizationRates");
        clock = (delegate* unmanaged[Cdecl]<nint, int, uint*, int>)Export("nvmlDeviceGetClockInfo");
        power = (delegate* unmanaged[Cdecl]<nint, uint*, int>)Export("nvmlDeviceGetPowerUsage");
        var initialize = (delegate* unmanaged[Cdecl]<int>)Export("nvmlInit_v2");
        if (count == null || byIndex == null || pciInfo == null || initialize == null || initialize() != 0)
            throw new NotSupportedException("NVIDIA NVML 不可用。");
    }

    private static Nvml? Create()
    {
        string[] locations = [Path.Combine(Environment.SystemDirectory, "nvml.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll")];
        foreach (var path in locations)
        {
            if (!Path.IsPathFullyQualified(path) || !NativeLibrary.TryLoad(path, out var library)) continue;
            try { return new(library); }
            catch (NotSupportedException) { NativeLibrary.Free(library); }
        }
        return null;
    }

    public static nint Bind(DeviceIdentity identity) => Instance.Value?.Find(identity) ?? 0;
    public static PerformanceReading? Sample(nint device) => device == 0 ? null : Instance.Value?.Read(device);

    private nint Find(DeviceIdentity identity)
    {
        uint devices = 0;
        if (identity.Bus is not { } bus || identity.Slot is not { } slot || count(&devices) != 0 || devices > 64)
            return 0;
        nint match = 0;
        for (uint index = 0; index < devices; index++)
        {
            nint device = 0;
            PciInfo pci = default;
            if (byIndex(index, &device) != 0 || pciInfo(device, &pci) != 0 ||
                pci.Bus != bus || pci.Device != slot || pci.PciDeviceId != identity.PciId ||
                pci.SubsystemId != identity.SubsystemId) continue;
            if (match != 0) return 0; // The NVAPI identity does not supply the PCI domain.
            match = device;
        }
        return match;
    }

    private PerformanceReading Read(nint device)
    {
        Utilization load = default;
        uint core = 0, ram = 0, milliwatts = 0;
        bool hasLoad = utilization != null && utilization(device, &load) == 0 && load.Gpu <= 100;
        var (used, total) = ReadMemory(device);
        bool hasCore = clock != null && clock(device, 0, &core) == 0;
        bool hasRam = clock != null && clock(device, 2, &ram) == 0;
        bool hasPower = power != null && power(device, &milliwatts) == 0;
        return new(hasLoad ? load.Gpu : null, used, total,
            hasCore ? core : null, hasRam ? ram : null, hasPower ? milliwatts / 1000d : null);
    }

    private (ulong? Used, ulong? Total) ReadMemory(nint device)
    {
        MemoryInfoV2 memory = new() { Version = (2u << 24) | (uint)sizeof(MemoryInfoV2) };
        if (memoryInfoV2 != null && memoryInfoV2(device, &memory) == 0 && memory.Used <= memory.Total)
            return (memory.Used, memory.Total);
        MemoryInfo legacy = default;
        if (memoryInfo != null && memoryInfo(device, &legacy) == 0 && legacy.Used <= legacy.Total)
            return (legacy.Used, legacy.Total);
        return (null, null);
    }
}
