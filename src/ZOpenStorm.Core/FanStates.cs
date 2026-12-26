namespace ZOpenStorm.Core;

public interface IFanPolicyReader
{
    // Always query the driver. An unavailable or unrecognized policy must throw.
    bool IsAutomatic(uint channel);
}

public interface IFanStateSource : IFanPolicyReader
{
    FanChannelState[] ReadStates();
    void RestoreOwnedCurve(FanSchedule expected, FanSchedule original);
}

public enum FanPolicy { Unknown, Automatic, Manual }
public enum FanOwnership { Unknown, DriverAutomatic, LocalManual, ExternalManual, RecoveryPending }

// Channel is the NVML index. NVAPI sensor IDs and RPM are separate Telemetry readings.
public sealed record FanChannelState(uint Channel, FanOwnership Ownership, FanPolicy Policy,
    int? TargetPercent, DateTimeOffset ObservedAt, FanSchedule? Schedule, string Detail)
{
    public bool CanSet => TargetPercent.HasValue &&
        Ownership is FanOwnership.DriverAutomatic or FanOwnership.LocalManual;
}
