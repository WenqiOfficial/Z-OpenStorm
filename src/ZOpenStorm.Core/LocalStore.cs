using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace ZOpenStorm.Core;

public sealed record Snapshot(int Version, string Device, DateTimeOffset Captured, ZoneRecord[] Records);
public sealed record ChangeJournal(Snapshot Before, Snapshot Desired, bool Complete);
public sealed record Preset(string Name, ZoneStyle Style);

public sealed class LocalStore
{
    private readonly string directory;
    public string DirectoryPath => directory;
    public LocalStore(string root, DeviceIdentity device)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Key)));
        directory = Path.Combine(root, key);
    }
    internal bool Exists(string name) => File.Exists(Path.Combine(directory, name + ".json"));
    internal T? Load<T>(string name) where T : class => JsonFile.Load<T>(Path.Combine(directory, name + ".json"));
    internal void Save<T>(string name, T value) => JsonFile.Save(Path.Combine(directory, name + ".json"), value);
    internal void ClearJournal() => File.Delete(Path.Combine(directory, "change.json"));
    public IReadOnlyList<Preset> Presets() => Load<PresetFile>("presets") switch
    {
        null => [],
        { Version: 1, Items: { } items } => items,
        _ => throw new InvalidDataException("预设文件版本不受支持。")
    };
    public void SavePreset(string name, ZoneStyle style)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 64) throw new ArgumentException("预设名称应为 1–64 个字符。");
        style.Validate();
        DeviceLock.Run(directory, () =>
        {
            var items = Presets().Where(p => !StringComparer.OrdinalIgnoreCase.Equals(p.Name, name))
                .Append(new Preset(name, style)).OrderBy(p => p.Name).ToArray();
            Save("presets", new PresetFile(1, items));
            return true;
        });
    }
    private sealed record PresetFile(int Version, Preset[] Items);

    public ProfileLibrary ReadProfiles(string deviceKey)
    {
        var library = Load<ProfileLibrary>("profiles") ?? ProfileLibrary.Empty;
        library.Validate(deviceKey);
        return library;
    }

    public void SaveProfiles(string deviceKey, ProfileLibrary library)
    {
        library.Validate(deviceKey);
        Save("profiles", library);
    }
}

public static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException($"无法读取 {Path.GetFileName(path)}。");
    }

    public static void Save<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
