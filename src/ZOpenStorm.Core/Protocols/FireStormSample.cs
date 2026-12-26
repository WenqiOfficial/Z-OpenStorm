namespace ZOpenStorm.Core.Protocols;

// Identifies one of the six reference binaries, never a hardware authorization.
public enum FireStormSample { Unknown, Gtx10, Early3, Rtx20, Rtx30, Rtx40, Rtx50 }

internal static class ReferenceBinaries
{
    private static readonly Dictionary<string, FireStormSample> Files = new(StringComparer.Ordinal)
    {
        ["2.0.0.026E"] = FireStormSample.Gtx10,
        ["3.0.0.1"] = FireStormSample.Early3,
        ["3.0.0.039E"] = FireStormSample.Rtx20,
        ["3.0.0.040E"] = FireStormSample.Rtx30,
        ["4.0.0.023E"] = FireStormSample.Rtx40,
        ["5.0.0.017E"] = FireStormSample.Rtx50
    };
    public static IReadOnlyList<string> Versions { get; } = Array.AsReadOnly(Files.Keys.ToArray());
    public static FireStormSample Find(string? version) =>
        version == null ? FireStormSample.Unknown : Files.GetValueOrDefault(version);
}
