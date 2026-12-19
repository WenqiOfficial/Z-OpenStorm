using System.Text;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

Console.OutputEncoding = new UTF8Encoding(false);
try
{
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
            session.RequestBank(1);
            if (!session.Undo().Zip(before).All(pair => pair.First.Matches(pair.Second))) throw new IOException("撤销回读不符。");
            Console.Error.WriteLine("回放通过 · 六区读取、Logo 调色、输出请求、撤销");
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
