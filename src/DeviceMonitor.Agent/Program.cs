using DeviceMonitor.Agent;
using DeviceMonitor.Core;

// Dipakai uninstall.sh: kata sandi dibaca dari stdin (tidak lewat argumen agar tidak terlihat di `ps`).
if (args.Length > 0 && args[0] == "verify-password")
{
    var ok = UninstallGuard.Verify(Console.In.ReadLine());
    if (!ok) Thread.Sleep(1500);
    return ok ? 0 : 1;
}

// Mode CLI untuk staff: `status` / `policy` (tanpa menjalankan service).
if (args.Length > 0 && args[0] is "status" or "policy")
    return StatusCommand.Run(args);

var builder = Host.CreateApplicationBuilder(args);

if (OperatingSystem.IsWindows())
{
    builder.Services.AddWindowsService(options => options.ServiceName = "DeviceMonitorAgent");
    builder.Services.AddSingleton<ISnapshotCollector, WindowsSnapshotCollector>();
}
else if (OperatingSystem.IsMacOS())
{
    // Override konfigurasi oleh IT (mis. ServerUrl/ApiKey), folder ini hanya bisa ditulis root.
    builder.Configuration.AddJsonFile(Path.Combine(AppPaths.DataDir, "config.json"), optional: true, reloadOnChange: false);
    builder.Services.AddSingleton<ISnapshotCollector, MacSnapshotCollector>();
}
else
{
    throw new PlatformNotSupportedException("Device Monitor hanya mendukung Windows dan macOS.");
}

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection("Agent"));
builder.Services.AddSingleton<SnapshotStore>();
builder.Services.AddSingleton<MessageRelay>();
builder.Services.AddSingleton<Uploader>();
builder.Services.AddSingleton<LocationProvider>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<RealtimeListener>();

builder.Build().Run();
return 0;
