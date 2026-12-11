using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Agent;

/// <summary>
/// Menggabungkan sampel aplikasi GUI yang sedang terbuka ke daftar unik untuk hari lokal perangkat.
/// Reset otomatis saat tanggal lokal berganti. Disimpan di apps-today.json.
/// </summary>
internal static class AppsTodayTracker
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost", "SystemSettings", "TextInputHost", "ShellExperienceHost",
        "SearchHost", "StartMenuExperienceHost", "LockApp", "LogonUI", "dwm",
        "csrss", "smss", "winlogon", "fontdrvhost", "RuntimeBroker", "conhost",
        "WindowsTerminal", "Taskmgr", "WidgetService", "Widgets",
        "loginwindow", "WindowServer", "Dock", "ControlCenter", "SystemUIServer",
        "NotificationCenter", "Spotlight", "UserNotificationCenter", "universalAccessAuthWarn",
        "coreautha", "securityd", "kernel_task"
    };

    public static IReadOnlyList<string> Merge(IEnumerable<string> sample)
    {
        lock (Gate)
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var set = Load(today);
            foreach (var raw in sample)
            {
                var name = Clean(raw);
                if (name is null) continue;
                set.Add(name);
            }
            Save(today, set);
            return set.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    private static string? Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var name = raw.Trim();
        if (name.Length > 120) name = name[..120];
        if (Noise.Contains(name)) return null;
        // Buang ekstensi .exe / .app yang kadang ikut.
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static HashSet<string> Load(DateOnly today)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(AppPaths.AppsTodayFile)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.AppsTodayFile));
            var root = doc.RootElement;
            var day = root.TryGetProperty("date", out var d) ? d.GetString() : null;
            if (day != today.ToString("yyyy-MM-dd")) return set; // hari baru → mulai kosong
            if (root.TryGetProperty("apps", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in arr.EnumerateArray())
                {
                    var n = Clean(a.GetString());
                    if (n is not null) set.Add(n);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* mulai kosong */ }
        return set;
    }

    private static void Save(DateOnly today, HashSet<string> set)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var tmp = AppPaths.AppsTodayFile + ".tmp";
            var payload = JsonSerializer.Serialize(new
            {
                date = today.ToString("yyyy-MM-dd"),
                apps = set.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToArray()
            });
            File.WriteAllText(tmp, payload);
            File.Move(tmp, AppPaths.AppsTodayFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* biarkan; siklus berikutnya coba lagi */ }
    }
}
