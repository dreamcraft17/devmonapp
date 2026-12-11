using System.Globalization;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceMonitor.Core;

namespace DeviceMonitor.Agent;

/// <summary>
/// Kolektor macOS memakai utilitas bawaan (sysctl, vm_stat, top, pmset, system_profiler, fdesetup, dll).
/// Sama seperti versi Windows: hanya metadata kesehatan, tanpa konten pengguna.
/// Beberapa perintah (fdesetup, csrutil) butuh root; daemon launchd berjalan sebagai root.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacSnapshotCollector : ISnapshotCollector
{
    private const long Mb = 1024L * 1024;
    private const long Gb = 1024L * 1024 * 1024;

    private readonly ILogger<MacSnapshotCollector> _log;
    private readonly string _deviceId;
    private readonly string _agentVersion =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";

    // Data perangkat keras tidak berubah; system_profiler lambat, jadi cukup sekali.
    private readonly Lazy<(string? Model, string? Serial)> _hardware;
    private readonly Lazy<string> _os;

    public MacSnapshotCollector(ILogger<MacSnapshotCollector> log)
    {
        _log = log;
        _deviceId = DeviceIdentity.LoadOrCreate();
        _hardware = new Lazy<(string?, string?)>(ReadHardware);
        _os = new Lazy<string>(() =>
        {
            var v = Cmd.Run("/usr/bin/sw_vers", "-productVersion")?.Trim();
            return string.IsNullOrEmpty(v) ? "macOS" : "macOS " + v;
        });
    }

    public DeviceSnapshot Collect()
    {
        var (model, serial) = _hardware.Value;
        return new DeviceSnapshot
        {
            DeviceId = _deviceId,
            MachineName = Environment.MachineName,
            LoggedInUser = ConsoleUser(),
            Manufacturer = "Apple",
            Model = model,
            SerialNumber = serial,
            OsDescription = _os.Value,
            AgentVersion = _agentVersion,
            CollectedAt = DateTimeOffset.UtcNow,
            UptimeSeconds = Uptime(),
            CpuPercent = Cpu(),
            Memory = Memory(),
            Disks = Disks(),
            Battery = Battery(),
            Network = Network(),
            Security = Security(),
            AppsToday = AppsTodayTracker.Merge(RunningGuiApps())
        };
    }

    /// <summary>Aplikasi non-background milik user console (System Events). Fallback: nama proses dari ps.</summary>
    private IEnumerable<string> RunningGuiApps()
    {
        var user = ConsoleUser();
        if (!string.IsNullOrEmpty(user))
        {
            // Jalankan sebagai user login supaya System Events melihat sesi desktop-nya.
            var script = "tell application \"System Events\" to get name of every process whose background only is false";
            var o = Cmd.Run("/usr/bin/sudo", "-n", "-u", user, "/usr/bin/osascript", "-e", script);
            if (!string.IsNullOrWhiteSpace(o))
            {
                return o.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }

        // Fallback kasar: proses dengan nama kapital (banyak app GUI) — tetap difilter noise di tracker.
        var ps = Cmd.Run("/bin/ps", "-axc", "-o", "comm=");
        if (string.IsNullOrWhiteSpace(ps)) return Array.Empty<string>();
        return ps.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => n.Length > 1 && char.IsUpper(n[0]));
    }

    private (string?, string?) ReadHardware()
    {
        string? model = null, serial = null;
        var json = Cmd.Run("/usr/sbin/system_profiler", "SPHardwareDataType", "-json");
        try
        {
            if (json is not null)
            {
                using var doc = JsonDocument.Parse(json);
                var hw = doc.RootElement.GetProperty("SPHardwareDataType")[0];
                serial = hw.TryGetProperty("serial_number", out var s) ? s.GetString() : null;
                model = hw.TryGetProperty("machine_name", out var n) ? n.GetString() : null;
                if (hw.TryGetProperty("machine_model", out var m)) model = $"{model} ({m.GetString()})";
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            _log.LogWarning(ex, "Gagal membaca system_profiler");
        }
        model ??= Cmd.Run("/usr/sbin/sysctl", "-n", "hw.model")?.Trim();
        return (model, serial);
    }

    private static string? ConsoleUser()
    {
        var u = Cmd.Run("/usr/bin/stat", "-f", "%Su", "/dev/console")?.Trim();
        // "root" = tidak ada yang login (layar login).
        return string.IsNullOrEmpty(u) || u == "root" ? null : u;
    }

    private static long Uptime()
    {
        var m = Regex.Match(Cmd.Run("/usr/sbin/sysctl", "-n", "kern.boottime") ?? "", @"sec\s*=\s*(\d+)");
        return m.Success ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    private static double? Cpu()
    {
        // Sampel pertama `top` = rata-rata sejak boot; ambil sampel kedua (baris "CPU usage" terakhir).
        var output = Cmd.Run("/usr/bin/top", "-l", "2", "-n", "0", "-s", "1");
        if (output is null) return null;
        var line = output.Split('\n').LastOrDefault(l => l.Contains("CPU usage:"));
        var m = line is null ? Match.Empty : Regex.Match(line, @"([\d.]+)%\s*idle");
        return m.Success ? Math.Round(100 - double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1) : null;
    }

    private static MemoryInfo? Memory()
    {
        if (!long.TryParse(Cmd.Run("/usr/sbin/sysctl", "-n", "hw.memsize")?.Trim(), out var totalBytes)) return null;
        var vm = Cmd.Run("/usr/bin/vm_stat");
        if (vm is null) return new MemoryInfo(totalBytes / Mb, 0);

        var page = Regex.Match(vm, @"page size of (\d+) bytes");
        long pageSize = page.Success ? long.Parse(page.Groups[1].Value, CultureInfo.InvariantCulture) : 16384;
        long Pages(string label)
        {
            var m = Regex.Match(vm, label + @":\s+(\d+)");
            return m.Success ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }
        // "Tersedia" = free + inactive + speculative (aproksimasi, seperti Activity Monitor).
        var freeBytes = (Pages("Pages free") + Pages("Pages inactive") + Pages("Pages speculative")) * pageSize;
        return new MemoryInfo(totalBytes / Mb, freeBytes / Mb);
    }

    private IReadOnlyList<DiskInfo> Disks()
    {
        var list = new List<DiskInfo>();
        try
        {
            // Di APFS semua volume berbagi satu container; "/" cukup mewakili.
            var d = new DriveInfo("/");
            list.Add(new DiskInfo(d.Name, d.TotalSize / Gb, d.AvailableFreeSpace / Gb));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log.LogWarning(ex, "Gagal membaca disk");
        }
        return list;
    }

    private static BatteryInfo? Battery()
    {
        var o = Cmd.Run("/usr/bin/pmset", "-g", "batt");
        if (o is null || !o.Contains("InternalBattery")) return null; // desktop Mac tanpa baterai
        var m = Regex.Match(o, @"(\d+)%");
        int? pct = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        return new BatteryInfo(pct, o.Contains("'AC Power'"));
    }

    private IReadOnlyList<NetworkInfo> Network()
    {
        var list = new List<NetworkInfo>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                // Abaikan antarmuka virtual macOS (utun, awdl, llw, bridge, dll).
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)) continue;
                if (!nic.Name.StartsWith("en", StringComparison.Ordinal)) continue;
                list.Add(new NetworkInfo(nic.Name, nic.NetworkInterfaceType.ToString(), nic.GetPhysicalAddress().ToString()));
            }
        }
        catch (NetworkInformationException ex) { _log.LogWarning(ex, "Gagal membaca jaringan"); }
        return list;
    }

    private static SecurityInfo Security()
    {
        var fv = Cmd.Run("/usr/bin/fdesetup", "status");
        var fw = Cmd.Run("/usr/libexec/ApplicationFirewall/socketfilterfw", "--getglobalstate");
        var sip = Cmd.Run("/usr/bin/csrutil", "status");
        var gk = Cmd.Run("/usr/sbin/spctl", "--status");

        return new SecurityInfo
        {
            DiskEncryptionOn = fv is null ? null : fv.Contains("FileVault is On") ? true : fv.Contains("FileVault is Off") ? false : null,
            FirewallEnabled = fw is null ? null : fw.Contains("State = 0") || fw.Contains("disabled") ? false : fw.Contains("enabled") ? true : null,
            SipEnabled = sip is null ? null : sip.Contains("disabled") ? false : sip.Contains("enabled") ? true : null,
            GatekeeperEnabled = gk is null ? null : gk.Contains("assessments disabled") ? false : gk.Contains("assessments enabled") ? true : null
        };
    }
}
