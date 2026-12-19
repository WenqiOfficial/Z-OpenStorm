using System.Text.Json;
using System.Reflection;
using Microsoft.Win32;
using ZOpenStorm.Core;

namespace ZOpenStorm.Hardware.Windows;

public sealed record DeviceReport(int Schema, DateTimeOffset Captured, string AppVersion, string Windows,
    DeviceIdentity Device, Telemetry Sensors, ZoneRecord[] Records, string[] Issues)
{
    public TuningRange[] Tuning { get; init; } = [];
    public FanLimits? FanLimits { get; init; }
    public byte? OutputBank => ZoneRecord.SelectedBank(Records);
    public byte? AudioLevel => Records.LastOrDefault()?.AudioLevel;
    public static DeviceReport Read(DeviceSession session, IEnumerable<string> discoveryIssues)
    {
        var issues = discoveryIssues.ToList();
        var sensors = Telemetry.Unavailable;
        ZoneRecord[] records = [];
        try { sensors = session.Sample(); }
        catch (Exception ex) { issues.Add(ex.Message); }
        if (session.Identity.HasLighting)
        {
            try { records = session.ReadRecords(); }
            catch (Exception ex) { issues.Add(ex.Message); }
        }
        var version = typeof(DeviceReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
        return new(1, DateTimeOffset.UtcNow, version, SystemVersion(), session.Identity, sensors, records, issues.ToArray())
        {
            Tuning = session.Tuning(), FanLimits = session.Fans?.Limits
        };
    }
    private static string SystemVersion()
    {
        var kernel = Environment.OSVersion.Version;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var windows = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (windows?.GetValue("UBR") is int revision)
                    return $"Windows {kernel.Major}.{kernel.Minor}.{kernel.Build}.{revision} · {windows.GetValue("EditionID")} · {windows.GetValue("DisplayVersion")}";
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        return Environment.OSVersion.VersionString;
    }
    public static string Format(object value) => JsonSerializer.Serialize(value, new JsonSerializerOptions
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
}
