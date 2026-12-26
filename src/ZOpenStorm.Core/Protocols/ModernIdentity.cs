using System.Text;

namespace ZOpenStorm.Core.Protocols;

public enum ModernVersionSource { Unknown, Config94, Direct96, A0At92, Payload90 }
public enum ModernIdentityStatus
{
    Unknown, Recognized, InvalidLength, InvalidSuffix, MissingSubType, NoAssignment
}

/// <summary>Version comparator output for one capture. No PCI binding or device authority.</summary>
public sealed class ModernIdentity
{
    public FireStormSample Sample { get; }
    public ModernVersionSource Source { get; }
    public ModernIdentityStatus Status { get; }
    public string Controller { get; }
    public string? Suffix { get; }
    // Preserve the complete ten-byte prefix including the separator and any bytes the classifier skips.
    // +10 is the first consumed configuration byte on 94/5A.
    public string VersionHeaderHex { get; }
    public int? MainType { get; }
    public int? SubType { get; }
    // Probe fields +88BC (40) and +8A34 (50). A subsequent card switch may lose this value.
    public bool? Transport96 { get; }
    public bool IsRecognized => Status == ModernIdentityStatus.Recognized;
    public bool RequiresVersionSelector => Source is ModernVersionSource.A0At92 or ModernVersionSource.Payload90;

    internal ModernIdentity(FireStormSample sample, ModernVersionSource source, ModernIdentityStatus status,
        ReadOnlySpan<byte> response, string? suffix = null, int? mainType = null, int? subType = null,
        bool? transport96 = null)
    {
        Sample = sample;
        Source = source;
        Status = status;
        Controller = response.IsEmpty ? "" : Encoding.ASCII.GetString(response[..5]);
        VersionHeaderHex = response.IsEmpty ? "" : Convert.ToHexString(response[..10]);
        Suffix = suffix;
        MainType = mainType;
        SubType = subType;
        Transport96 = transport96;
    }
}

public static partial class ModernProtocol
{
    public static FireStormSample SampleForVersion(string? fileVersion)
    {
        var sample = ReferenceBinaries.Find(fileVersion);
        return sample is FireStormSample.Rtx40 or FireStormSample.Rtx50 ? sample : FireStormSample.Unknown;
    }

    // null register means regAddrSize=0, including the final RTX40 probe (00418C05).
    public static ModernIdentity Identify(FireStormSample sample, byte device, byte? register,
        ReadOnlySpan<byte> response) => Identify(sample, (device, register) switch
        {
            (0x94, 0x5A) => ModernVersionSource.Config94,
            (0x96, 0xF0) => ModernVersionSource.Direct96,
            (0x92, 0xA0) => ModernVersionSource.A0At92,
            (0x90, null) => ModernVersionSource.Payload90,
            _ => ModernVersionSource.Unknown
        }, response);

    /// <summary>Classify a recorded 32-byte response from the indicated version read only.</summary>
    public static ModernIdentity Identify(FireStormSample sample, ModernVersionSource source,
        ReadOnlySpan<byte> response)
    {
        if (response.Length != 32)
            return new(sample, source, ModernIdentityStatus.InvalidLength, []);

        string id = Encoding.ASCII.GetString(response[..5]);
        return sample switch
        {
            FireStormSample.Rtx40 => Identify40(source, id, response),
            FireStormSample.Rtx50 => Identify50(source, id, response),
            _ => new(sample, source, ModernIdentityStatus.Unknown, response)
        };
    }

    // RTX40 00418670. Case matters even for the same device and source.
    private static ModernIdentity Identify40(ModernVersionSource source, string id, ReadOnlySpan<byte> response)
    {
        const FireStormSample sample = FireStormSample.Rtx40;
        if (source == ModernVersionSource.Payload90 && id is "N675A" or "N675E")
            return new(sample, source, ModernIdentityStatus.NoAssignment, response);

        string? suffix = null;
        if (source == ModernVersionSource.A0At92 && id is "N675A" or "N675E")
        {
            suffix = Encoding.ASCII.GetString(response[6..10]);
            // The original else branch also catches malformed bytes. Keep those out of dispatch.
            if (response[6..10].ContainsAnyExceptInRange((byte)'0', (byte)'9'))
                return new(sample, source, ModernIdentityStatus.InvalidSuffix, response, suffix);
        }
        int? main = (source, id) switch
        {
            (ModernVersionSource.Config94, "N702E") => 7,
            (ModernVersionSource.Config94, "N717E") => 9,
            (ModernVersionSource.Direct96, "N707E") => 8,
            (ModernVersionSource.Direct96, "N675A") => 3,
            (ModernVersionSource.Direct96 or ModernVersionSource.A0At92, "N696E") => 5,
            (ModernVersionSource.Direct96 or ModernVersionSource.A0At92, "N696A") => 6,
            (ModernVersionSource.A0At92, "N675E") => suffix == "1019" ? 0 : 1,
            (ModernVersionSource.A0At92, "N675A") => suffix == "1019" ? 2 : 3,
            (ModernVersionSource.A0At92, "N675a") => 4,
            _ => null
        };
        return main is null ? new(sample, source, ModernIdentityStatus.Unknown, response)
            : new(sample, source, ModernIdentityStatus.Recognized, response, suffix, main,
                transport96: source == ModernVersionSource.Direct96);
    }

    // RTX50 0041B9F0 compares +8A56/+8A57 against a buffer starting at +8A50.
    private static ModernIdentity Identify50(ModernVersionSource source, string id, ReadOnlySpan<byte> response)
    {
        const FireStormSample sample = FireStormSample.Rtx50;
        if (source == ModernVersionSource.Config94)
        {
            if (id == "N717E")
                return new(sample, source, ModernIdentityStatus.NoAssignment, response);
            if (id is "N764E" or "N765E" or "N777C")
            {
                string suffix = Encoding.ASCII.GetString(response[6..8]);
                int? sub = (id, suffix) switch
                {
                    ("N764E", "10" or "11" or "12" or "13" or "14") => 4 + suffix[1] - '0',
                    ("N765E", "10" or "11" or "12" or "13") => suffix[1] - '0',
                    ("N777C", "10") => 12,
                    _ => null
                };
                return new(sample, source, sub.HasValue ? ModernIdentityStatus.Recognized :
                    ModernIdentityStatus.InvalidSuffix, response, suffix, 7, sub, false);
            }
        }
        if (source == ModernVersionSource.Direct96)
        {
            (int Main, int? Sub)? types = id switch
            {
                "N761W" => (11, 10),
                "N762E" => (10, null),
                "N762A" => (11, 9),
                "N774C" => (11, 11),
                "N822A" => (6, 0),
                "N822E" => (5, 0),
                _ => null
            };
            if (types is { } pair)
                return new(sample, source, pair.Sub.HasValue ? ModernIdentityStatus.Recognized :
                    ModernIdentityStatus.MissingSubType, response, null, pair.Main, pair.Sub, true);
        }
        return new(sample, source, ModernIdentityStatus.Unknown, response);
    }
}
