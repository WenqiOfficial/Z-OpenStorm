using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZOpenStorm.Core;
using ZOpenStorm.Core.Protocols;
using ZOpenStorm.Core.Tuning;
using ZOpenStorm.Hardware.Windows;

Console.OutputEncoding = new UTF8Encoding(false);
try
{
    // Parse offline requests before any platform discovery. Invalid requests must never fall
    // through to the default device scan, even if the caller mixed in unrelated options.
    if (args.Contains("--offline"))
    {
        static string ReadInput(string file, int limit)
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > limit) throw new InvalidDataException("离线输入超出大小限制。");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        object result = args switch
        {
            ["--offline", "catalog"] => OfflineAnalysis.Versions.Select(version => new
            {
                FileVersion = version,
                Capabilities = SpecialTuningCatalog.Describe(OfflineAnalysis.Sample(version))
            }),
            ["--offline", "inspect", var path] => OfflineAnalysis.Inspect(ReadInput(path, 131072)),
            ["--offline", "scanner", var version, var path] =>
                ScannerParser.Parse(OfflineAnalysis.Sample(version), ReadInput(path, ScannerParser.MaxTextLength * 2 + 2)),
            _ => throw new ArgumentException("请使用 --offline catalog、--offline inspect capture.json 或 --offline scanner 文件版本 Data.txt。")
        };
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        }));
        return 0;
    }
    bool demo = false, exercise = false, abi = false;
    string? output = null;
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--demo": demo = true; break;
            case "--exercise": exercise = true; break;
            case "--abi": abi = true; break;
            case "--output" when i + 1 < args.Length: output = args[++i]; break;
            case "--help":
                Console.WriteLine("ZOpenStorm.Diagnostics [--demo [--exercise]] [--abi] [--output report.json]");
                Console.WriteLine("ZOpenStorm.Diagnostics --offline catalog | --offline inspect capture.json | --offline scanner FILEVERSION Data.txt");
                return 0;
            default: throw new ArgumentException($"未知或不完整的参数 {args[i]}。");
        }
    }
    if (exercise && !demo) throw new ArgumentException("--exercise 需要 --demo。");
    if (abi)
    {
        var layout = DeviceCatalog.Abi;
        Console.WriteLine($"I2C={layout.I2c}  Thermal={layout.Thermal}  Fans={layout.Fans}");
        if (layout != (64, 68, 1704)) return 1;
        if (args.Length == 1) return 0;
    }
    var discovery = DeviceCatalog.Scan(demo);
    var reports = new List<DeviceReport>();
    foreach (var device in discovery.Devices)
    {
        var root = exercise ? Path.Combine(Path.GetTempPath(), "ZOpenStorm", Guid.NewGuid().ToString("N"))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Z-OpenStorm");
        var session = new DeviceSession(device, new(root, device.Identity));
        if (exercise)
        {
            var before = session.ReadRecords();
            var logo = new ZoneKey(1, 0);
            var edited = session.Apply(new Dictionary<ZoneKey, ZoneStyle> { [logo] = new("#FFE4BD", 80, 0) });
            if (edited.Single(r => r.Key == logo).Style != new ZoneStyle("#FFE4BD", 80, 0))
                throw new InvalidDataException("预览应用后的颜色回读不符。");
            byte prior = ZoneRecord.SelectedBank(before) ?? throw new InvalidDataException("输出组未知。");
            byte alternate = (byte)(1 - prior);
            session.RequestBank(alternate);
            if (ZoneRecord.SelectedBank(session.ReadRecords()) != alternate) throw new IOException("输出组没有变化。");
            session.RequestBank(prior);
            if (!session.Undo().Zip(before).All(pair => pair.First.Matches(pair.Second))) throw new IOException("撤销回读不符。");
            Console.Error.WriteLine("回放通过 · 六条记录、Logo 调色、双向输出切换、撤销");
        }
        reports.Add(DeviceReport.Read(session, discovery.Issues));
    }
    var json = DeviceReport.Format(new { demo, issues = discovery.Issues, devices = reports });
    if (output is not null) File.WriteAllText(output, json, new UTF8Encoding(false));
    else Console.WriteLine(json);
    return reports.Count > 0 && reports.All(r => r.Issues.Length == 0) ? 0 : 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.GetBaseException().Message);
    return 1;
}
