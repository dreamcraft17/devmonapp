using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DeviceMonitor.Core;

namespace DeviceMonitor.Agent;

/// <summary>
/// Mengumpulkan metadata kesehatan perangkat lewat WMI dan API .NET standar.
/// Sengaja TIDAK mengumpulkan: keystroke, rekaman/arsip layar, riwayat browsing, isi file/email.
/// Tiap bagian dibungkus try/catch: satu sumber gagal tidak membatalkan snapshot.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSnapshotCollector : ISnapshotCollector
{
    private readonly ILogger<WindowsSnapshotCollector> _log;
    private readonly string _deviceId;
    private readonly string _agentVersion =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";

    public WindowsSnapshotCollector(ILogger<WindowsSnapshotCollector> log)
    {
        _log = log;
        _deviceId = DeviceIdentity.LoadOrCreate();
    }

    public DeviceSnapshot Collect()
    {
        var cs = Row("SELECT UserName, Manufacturer, Model FROM Win32_ComputerSystem",
            new[] { "UserName", "Manufacturer", "Model" });
        var bios = Row("SELECT SerialNumber FROM Win32_BIOS", new[] { "SerialNumber" });

        return new DeviceSnapshot
        {
            DeviceId = _deviceId,
            MachineName = Environment.MachineName,
            LoggedInUser = Str(cs, "UserName"), // pengguna yang sedang login di konsol; null bila tidak ada
            Manufacturer = Str(cs, "Manufacturer"),
            Model = Str(cs, "Model"),
            SerialNumber = Str(bios, "SerialNumber"),
            OsDescription = RuntimeInformation.OSDescription,
            AgentVersion = _agentVersion,
            CollectedAt = DateTimeOffset.UtcNow,
            UptimeSeconds = Environment.TickCount64 / 1000,
            CpuPercent = Cpu(),
            Memory = Memory(),
            Disks = Disks(),
            Battery = Battery(),
            Network = Network(),
            Security = Security(),
            AppsToday = AppsTodayTracker.Merge(RunningGuiApps())
        };
    }

    /// <summary>
    /// Aplikasi GUI yang terbuka. Service berjalan di Session 0 sehingga tidak bisa melihat jendela di desktop pengguna
    /// (MainWindowHandle selalu 0); karena itu daftar diambil dari sampel yang ditulis Tray di sesi pengguna.
    /// </summary>
    private IEnumerable<string> RunningGuiApps()
    {
        var names = new List<string>();
        try
        {
            if (!Directory.Exists(AppPaths.DataDir)) return names;
            foreach (var file in Directory.EnumerateFiles(AppPaths.DataDir, AppPaths.AppsSampleGlob))
            {
                try
                {
                    // Abaikan sampel basi (Tray tidak jalan / pengguna sudah logout).
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(3)) continue;
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                    foreach (var e in doc.RootElement.EnumerateArray())
                        if (e.GetString() is { Length: > 0 } n) names.Add(n);
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "Gagal membaca sampel aplikasi GUI"); }
        return names;
    }

    private double? Cpu()
    {
        var r = Row("SELECT PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name = '_Total'",
            new[] { "PercentProcessorTime" });
        return r is not null && r.TryGetValue("PercentProcessorTime", out var v) && v is not null
            ? Convert.ToDouble(v)
            : null;
    }

    private MemoryInfo? Memory()
    {
        // Nilai Win32_OperatingSystem dalam KB.
        var r = Row("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem",
            new[] { "TotalVisibleMemorySize", "FreePhysicalMemory" });
        if (r is null || r["TotalVisibleMemorySize"] is null || r["FreePhysicalMemory"] is null) return null;
        return new MemoryInfo(
            Convert.ToInt64(r["TotalVisibleMemorySize"]) / 1024,
            Convert.ToInt64(r["FreePhysicalMemory"]) / 1024);
    }

    private IReadOnlyList<DiskInfo> Disks()
    {
        const long gb = 1024L * 1024 * 1024;
        var list = new List<DiskInfo>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new DiskInfo(d.Name, d.TotalSize / gb, d.AvailableFreeSpace / gb));
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Gagal membaca disk"); }
        return list;
    }

    private BatteryInfo? Battery()
    {
        // BatteryStatus 2 = AC power terhubung (dokumentasi Win32_Battery). Tidak ada baris = PC desktop/tanpa baterai.
        var r = Row("SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery",
            new[] { "EstimatedChargeRemaining", "BatteryStatus" });
        if (r is null) return null;
        int? pct = r["EstimatedChargeRemaining"] is { } c ? Convert.ToInt32(c) : null;
        bool? ac = r["BatteryStatus"] is { } s ? Convert.ToInt32(s) == 2 : null;
        return new BatteryInfo(pct, ac);
    }

    private IReadOnlyList<NetworkInfo> Network()
    {
        var list = new List<NetworkInfo>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                list.Add(new NetworkInfo(nic.Name, nic.NetworkInterfaceType.ToString(),
                    nic.GetPhysicalAddress().ToString()));
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Gagal membaca jaringan"); }
        return list;
    }

    private SecurityInfo Security()
    {
        bool? defender = null, realtime = null, bitlocker = null;
        DateTimeOffset? sigUpdated = null;

        var d = Row("SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureLastUpdated FROM MSFT_MpComputerStatus",
            new[] { "AntivirusEnabled", "RealTimeProtectionEnabled", "AntivirusSignatureLastUpdated" },
            scope: @"root\Microsoft\Windows\Defender");
        if (d is not null)
        {
            defender = d["AntivirusEnabled"] as bool?;
            realtime = d["RealTimeProtectionEnabled"] as bool?;
            sigUpdated = ToDate(d["AntivirusSignatureLastUpdated"]);
        }

        // ProtectionStatus: 0 = off, 1 = on, 2 = unknown. Butuh hak admin (service jalan sebagai LocalSystem).
        var sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\');
        var b = Row($"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = '{sysDrive}'",
            new[] { "ProtectionStatus" }, scope: @"root\CIMV2\Security\MicrosoftVolumeEncryption");
        if (b is not null && b["ProtectionStatus"] is { } p)
        {
            var code = Convert.ToInt32(p);
            bitlocker = code == 2 ? null : code == 1;
        }

        return new SecurityInfo
        {
            DefenderEnabled = defender,
            RealTimeProtection = realtime,
            DefenderSignatureUpdated = sigUpdated,
            DiskEncryptionOn = bitlocker
        };
    }

    // ---------- helpers ----------

    private static string? Str(Dictionary<string, object?>? row, string key) =>
        row is not null && row.TryGetValue(key, out var v) ? v?.ToString()?.Trim() : null;

    private static DateTimeOffset? ToDate(object? v)
    {
        try
        {
            return v switch
            {
                string s when s.Length > 0 => new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(s)),
                DateTime dt => new DateTimeOffset(dt),
                _ => null
            };
        }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>Ambil baris pertama hasil WQL sebagai dictionary. Null bila tidak ada baris atau query gagal.</summary>
    private Dictionary<string, object?>? Row(string wql, string[] props, string scope = @"root\cimv2")
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    var dict = new Dictionary<string, object?>();
                    foreach (var p in props) dict[p] = obj[p];
                    return dict;
                }
            }
        }
        catch (ManagementException ex) { _log.LogDebug(ex, "WMI gagal: {Query}", wql); }
        catch (UnauthorizedAccessException ex) { _log.LogDebug(ex, "WMI ditolak: {Query}", wql); }
        catch (System.Runtime.InteropServices.COMException ex) { _log.LogDebug(ex, "WMI COM error: {Query}", wql); }
        return null;
    }
}
