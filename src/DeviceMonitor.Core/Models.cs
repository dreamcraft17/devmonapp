using System.Text.Json;

namespace DeviceMonitor.Core;

/// <summary>Satu potret kondisi perangkat. Hanya metadata kesehatan/inventaris, tidak ada konten pengguna.</summary>
public sealed record DeviceSnapshot
{
    public required string DeviceId { get; init; }
    public required string MachineName { get; init; }
    public string? LoggedInUser { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
    public string? SerialNumber { get; init; }
    public required string OsDescription { get; init; }
    public required string AgentVersion { get; init; }
    public required DateTimeOffset CollectedAt { get; init; }
    public long UptimeSeconds { get; init; }
    public double? CpuPercent { get; init; }
    public MemoryInfo? Memory { get; init; }
    public IReadOnlyList<DiskInfo> Disks { get; init; } = Array.Empty<DiskInfo>();
    public BatteryInfo? Battery { get; init; }
    public IReadOnlyList<NetworkInfo> Network { get; init; } = Array.Empty<NetworkInfo>();
    public SecurityInfo Security { get; init; } = new();

    /// <summary>Perkiraan lokasi (dari IP publik, setingkat kota). Null bila dimatikan/belum berhasil.</summary>
    public LocationInfo? Location { get; init; }

    /// <summary>Nama aplikasi GUI yang pernah terbuka hari ini (waktu lokal perangkat), unik & terurut.</summary>
    public IReadOnlyList<string> AppsToday { get; init; } = Array.Empty<string>();
}

/// <summary>Lokasi perkiraan perangkat. Source = "ip" (akurasi kota) atau "wifi"/"gps"/"device" (dari layanan lokasi perangkat, ~puluhan meter).</summary>
public sealed record LocationInfo(string? PublicIp, string? City, string? Region, string? Country,
    double? Latitude, double? Longitude, string? Isp, string Source, DateTimeOffset LocatedAt, double? AccuracyMeters = null);

public sealed record MemoryInfo(long TotalMb, long FreeMb);

public sealed record DiskInfo(string Name, long TotalGb, long FreeGb);

public sealed record BatteryInfo(int? ChargePercent, bool? OnAcPower);

public sealed record NetworkInfo(string Name, string Type, string? MacAddress);

public sealed record SecurityInfo
{
    public bool? DefenderEnabled { get; init; }
    public bool? RealTimeProtection { get; init; }
    public DateTimeOffset? DefenderSignatureUpdated { get; init; }
    /// <summary>BitLocker (Windows) atau FileVault (macOS) pada drive sistem.</summary>
    public bool? DiskEncryptionOn { get; init; }
    public bool? FirewallEnabled { get; init; }
    /// <summary>macOS: System Integrity Protection.</summary>
    public bool? SipEnabled { get; init; }
    /// <summary>macOS: Gatekeeper.</summary>
    public bool? GatekeeperEnabled { get; init; }
}

public static class AppPaths
{
    /// <summary>Windows: C:\ProgramData\DeviceMonitor. macOS: /Library/Application Support/DeviceMonitor. Ditulis agent, dibaca staff.</summary>
    public static string DataDir { get; } = ResolveDataDir();

    private static string ResolveDataDir()
    {
        // Override untuk pengujian lokal tanpa hak admin/root.
        var overrideDir = Environment.GetEnvironmentVariable("DEVICEMONITOR_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir;
        // Di .NET/Unix, CommonApplicationData = /usr/share (bukan lokasi yang benar untuk macOS).
        if (OperatingSystem.IsMacOS()) return "/Library/Application Support/DeviceMonitor";
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DeviceMonitor");
    }

    public static string LatestFile => Path.Combine(DataDir, "latest.json");
    public static string HistoryFile => Path.Combine(DataDir, "history.jsonl");
    public static string OutboxDir => Path.Combine(DataDir, "outbox");
    /// <summary>Pesan dari admin untuk ditampilkan app staff (ditulis agent, dibaca Tray/Notifier).</summary>
    public static string ScreenFile => Path.Combine(DataDir, "screen.json");
    public static string MessageFile => Path.Combine(DataDir, "message.json");
    public static string AppsTodayFile => Path.Combine(DataDir, "apps-today.json");
    /// <summary>Windows: sampel aplikasi GUI per pengguna, ditulis Tray (sesi desktop), dibaca agent (service, Session 0).</summary>
    public static string AppsSampleFile(string user) => Path.Combine(DataDir, $"apps-sample-{user}.json");
    public const string AppsSampleGlob = "apps-sample-*.json";
    /// <summary>Windows: posisi presisi dari layanan lokasi OS, ditulis Tray (sesi user), dibaca agent.</summary>
    public static string LocationSampleFile(string user) => Path.Combine(DataDir, $"location-{user}.json");
    public const string LocationSampleGlob = "location-*.json";
    public static string DeviceIdFile => Path.Combine(DataDir, "device-id.txt");
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public static readonly JsonSerializerOptions Pretty = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
}
