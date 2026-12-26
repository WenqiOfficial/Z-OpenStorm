using System.Text.Json.Serialization;
using ZOpenStorm.Core.Protocols;

namespace ZOpenStorm.Core.Tuning;

// H3 describes particular packages. None of the evidence here authorizes a driver call.
public static class SpecialTuningCatalog
{
    public static SpecialTuningCapabilities Describe(FireStormSample sample, DeviceIdentity? device = null)
    {
        if (!Enum.IsDefined(sample)) throw new ArgumentOutOfRangeException(nameof(sample));
        return new(sample, device);
    }

    internal static bool HasScanners(FireStormSample sample) => sample is FireStormSample.Early3
        or FireStormSample.Rtx20 or FireStormSample.Rtx30 or FireStormSample.Rtx40 or FireStormSample.Rtx50;
}

public sealed class SpecialTuningCapabilities
{
    [JsonConverter(typeof(JsonStringEnumConverter<FireStormSample>))]
    public FireStormSample Sample { get; }
    public string? DeviceKey { get; }
    public bool CanWrite => false;
    public IReadOnlyList<VoltageCapability> Voltages { get; }
    public OneClickEvidence OneClick { get; }
    public IReadOnlyList<ScannerLayout> Scanners { get; }
    public bool CanEditCurve => false;
    public DualBiosEvidence DualBios { get; }
    public NvLinkEvidence NvLink { get; }
    public IReadOnlyList<ExtensionEvidence> Extensions { get; }

    internal SpecialTuningCapabilities(FireStormSample sample, DeviceIdentity? device)
    {
        Sample = sample;
        DeviceKey = device?.Key;
        Voltages = Array.AsReadOnly(new VoltageCapability[]
        {
            new(sample, VoltageKind.Measured, DeviceKey),
            new(sample, VoltageKind.Limit, DeviceKey),
            new(sample, VoltageKind.Target, DeviceKey)
        });
        OneClick = new(sample, device);
        Scanners = SpecialTuningCatalog.HasScanners(sample)
            ? Array.AsReadOnly(new ScannerLayout[] { new(sample, ScannerFormat.Scanner), new(sample, ScannerFormat.Scanner30) })
            : [];
        DualBios = new(sample, device);
        NvLink = new(sample, device);
        Extensions = sample switch
        {
            FireStormSample.Early3 => [new("USB HID", "VID_2047/PID_0310", "protocols/62_elves_hid_channel.md")],
            FireStormSample.Rtx20 or FireStormSample.Rtx30 =>
                [new("pcpartner LAN", "独立网络端点", "protocols/60_pcpartner_lan.md")],
            FireStormSample.Rtx50 =>
            [
                new("SPECTRA LINK", "ZT-B50710B-10P", "RTX50/PNG/354.bin, ZT-B50710B-10P-brochure.pdf"),
                new("三区灯光", "ZT-B50710B-10P", "ZT-B50710B-10P-brochure.pdf"),
                new("压力", "仅界面资源", "H3/RTX50"),
                new("供电", "仅界面资源", "H3/RTX50")
            ],
            _ => []
        };
    }
}

public sealed class OneClickEvidence
{
    public string? Source { get; }
    public IReadOnlyList<ushort> NvidiaDeviceIds { get; }
    public bool? MatchesDevice { get; }
    public bool CanRun => false;

    internal OneClickEvidence(FireStormSample sample, DeviceIdentity? device)
    {
        // Compare both halves of our packed PCI identifier. OC2 and Scaner are separate controls.
        switch (sample)
        {
            case FireStormSample.Gtx10:
                Source = "GTX10/all_functions.c:20369-20381,24899-24904 (KeyOC/KeyLoad)";
                NvidiaDeviceIds = [0x1B82];
                break;
            case FireStormSample.Early3:
                Source = "EARLY3/all_functions.c:16590-16615,17677-17681 (OC2)";
                NvidiaDeviceIds = [0x1E04, 0x1E82, 0x1F02];
                break;
            default:
                NvidiaDeviceIds = [];
                break;
        }
        if (Source != null && device != null)
            MatchesDevice = (device.PciId & 0xffff) == 0x10DE && NvidiaDeviceIds.Contains((ushort)(device.PciId >> 16));
    }
}

public sealed class NvLinkEvidence
{
    private readonly uint? pciId;
    public string? DetectionSource { get; }
    public string? LightingSource { get; }
    public bool CanConfigure => false;
    public bool CanReadBandwidth => false;
    public bool CanWriteLighting => false;

    internal NvLinkEvidence(FireStormSample sample, DeviceIdentity? device)
    {
        pciId = device?.PciId;
        if (sample is FireStormSample.Early3 or FireStormSample.Rtx20 or FireStormSample.Rtx30)
            DetectionSource = "NvLink_2FCC6042/all_functions.c:116-214,246-255";
        if (sample == FireStormSample.Rtx20)
            LightingSource = "RTX20/all_functions.c:23249-23278,44235,45029-45039";
    }

    // Replays the helper's predicate against an offline DXGI descriptor and D3D12 node count.
    // A hit says nothing about physical connectivity, throughput or lighting support.
    public bool MatchesAdapter(uint vendorId, uint deviceId, int nodeCount) =>
        DetectionSource != null && pciId is uint pci && vendorId == 0x10DE && vendorId == (pci & 0xffff)
        && deviceId is > 0 and < 0xffff && deviceId == pci >> 16 && nodeCount == 2;
}

public sealed record ExtensionEvidence(string Name, string Scope, string Source)
{
    public bool CanWrite => false;
}
