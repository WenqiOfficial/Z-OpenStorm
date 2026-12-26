using System.Text.Json.Serialization;

namespace ZOpenStorm.Core;

public sealed record ProfileZone(ZoneKey Key, ZoneStyle Style);
public sealed record ProfileValue(TuningParameter Parameter, int Value);

public sealed record LightingProfile(Guid Id, string Name, string Device, bool? Power, ProfileZone[] Zones)
{
    public ProfileValue[] Tuning { get; init; } = [];
    public FanSchedule[]? Cooling { get; init; }
    [JsonIgnore] public bool HasLighting => Power.HasValue || Zones.Length != 0;
    [JsonIgnore] public bool HasControls => Tuning.Length > 0 || Cooling != null;

    public static LightingProfile Capture(string name, string device, ZoneRecord[] records,
        TuningRange[]? tuning = null, FanSchedule[]? cooling = null)
    {
        if (records.Length is not (0 or 6)) throw new InvalidOperationException("灯光记录尚未读取。");
        if (records.Length > 0 && (!records.Select(r => r.Key).SequenceEqual(ZoneKey.All) ||
            records.Any(r => r.Power != records[0].Power)))
            throw new InvalidDataException("灯区顺序或整卡开关不一致，无法保存完整方案。");
        var zones = records.Where(record => record.Key.Zone < 2)
            .Select(record => new ProfileZone(record.Key, record.Style)).ToArray();
        foreach (var zone in zones)
        {
            try { zone.Style.Validate(); }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"灯区 {zone.Key.Bank}/{zone.Key.Zone} 包含未知参数，无法保存完整灯光。", ex);
            }
        }
        var profile = new LightingProfile(Guid.NewGuid(), name.Trim(), device, records.FirstOrDefault()?.Power,
            zones)
        {
            Tuning = tuning?.Select(range => new ProfileValue(range.Parameter, range.Current)).ToArray() ?? [],
            Cooling = cooling
        };
        profile.Validate(device);
        return profile;
    }

    public void Validate(string device)
    {
        if (Id == Guid.Empty || Name is not { Length: >= 1 and <= 64 } || Name != Name.Trim() ||
            Device != device || Zones is null || Zones.Length > 4 || Tuning == null || (!HasLighting && !HasControls) ||
            Tuning.Any(item => item == null || !Enum.IsDefined(item.Parameter)) ||
            Tuning.DistinctBy(item => item.Parameter).Count() != Tuning.Length ||
            (Cooling != null && (Cooling.Any(item => item == null) || Cooling.DistinctBy(item => item.Channel).Count() != Cooling.Length)) ||
            Zones.Any(zone => zone?.Style == null || zone.Key.Zone >= 2) ||
            Zones.Select(zone => zone.Key).Distinct().Count() != Zones.Length)
            throw new InvalidDataException("设备方案无效或与当前显卡不匹配。");
        foreach (var zone in Zones) zone.Style.Validate();
        if (Cooling != null)
            foreach (var schedule in Cooling) schedule.Validate(new(32, 0, 100));
    }

    public bool Matches(ZoneRecord[] records, TuningRange[]? tuning = null, FanSchedule[]? cooling = null) =>
        (!HasLighting || (records.Length == 6 && records.Zip(Target(records)).All(pair => pair.First.Matches(pair.Second)))) &&
        Tuning.All(value => tuning?.Any(range => range.Parameter == value.Parameter && range.Current == value.Value) == true) &&
        (Cooling == null || (cooling != null && Cooling.Length == cooling.Length && Cooling.All(saved =>
            cooling.Any(current => current.Channel == saved.Channel && current.Points.SequenceEqual(saved.Points)))));

    internal ZoneRecord[] Target(ZoneRecord[] records)
    {
        var styles = Zones.ToDictionary(zone => zone.Key, zone => zone.Style);
        return records.Select(record =>
        {
            var target = styles.TryGetValue(record.Key, out var style) && style != record.Style
                ? record.WithStyle(style) : record;
            return Power is { } enabled ? target.WithPower(enabled) : target;
        }).ToArray();
    }
}

public sealed record ProgramRule(string Path, Guid ProfileId, bool Enabled)
{
    public string Program => System.IO.Path.GetFileName(Path);
}

public sealed record ProfileLibrary(int Version, LightingProfile[] Profiles, ProgramRule[] Rules,
    Guid? DefaultId, Guid? ManualId, bool Automatic)
{
    public static ProfileLibrary Empty { get; } = new(1, [], [], null, null, false);

    public void Validate(string device)
    {
        if (Version != 1 || Profiles is null || Rules is null || Profiles.Any(item => item is null) ||
            Profiles.Select(item => item.Id).Distinct().Count() != Profiles.Length ||
            Profiles.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Profiles.Length)
            throw new InvalidDataException("方案文件格式无效或包含重复方案。");
        foreach (var profile in Profiles) profile.Validate(device);
        var ids = Profiles.Select(profile => profile.Id).ToHashSet();
        if ((DefaultId is { } fallback && !ids.Contains(fallback)) ||
            (ManualId is { } manual && !ids.Contains(manual)) ||
            Rules.Any(rule => rule?.Path is not { Length: > 0 } || !ids.Contains(rule.ProfileId) ||
                !Path.IsPathFullyQualified(rule.Path) ||
                !string.Equals(Path.GetExtension(rule.Path), ".exe", StringComparison.OrdinalIgnoreCase)) ||
            Rules.Select(rule => rule.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Rules.Length)
            throw new InvalidDataException("程序规则无效或引用了不存在的方案。");
    }

    public Guid? AutomaticTarget(Func<string, bool> isRunning) => Automatic && !ManualId.HasValue
        ? Rules.FirstOrDefault(rule => rule.Enabled && isRunning(rule.Path))?.ProfileId ?? DefaultId
        : null;
}
