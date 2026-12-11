using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Agent;

/// <summary>
/// `DeviceMonitor.Agent status [--dialog]` dan `... policy [--dialog]`.
/// Dipakai staff macOS (lewat app "Device Monitor Status") untuk melihat data yang terkumpul.
/// </summary>
internal static class StatusCommand
{
    public static int Run(string[] args)
    {
        var text = args[0] == "policy" ? PolicyText.Body : BuildStatus();
        if (args.Contains("--dialog") && OperatingSystem.IsMacOS()) ShowMacDialog(text);
        else Console.WriteLine(text);
        return 0;
    }

    private static string BuildStatus()
    {
        if (!File.Exists(AppPaths.LatestFile))
            return "Belum ada data. Pastikan agent Device Monitor berjalan.";

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.LatestFile));
            var r = doc.RootElement;
            var sb = new StringBuilder();
            void Line(string k, string v) => sb.AppendLine($"{k}: {v}");

            Line("Perangkat", S(r, "machineName"));
            Line("Pengguna login", S(r, "loggedInUser"));
            Line("Model", S(r, "model"));
            Line("Nomor seri", S(r, "serialNumber"));
            Line("Sistem operasi", S(r, "osDescription"));
            Line("CPU", r.TryGetProperty("cpuPercent", out var c) && c.ValueKind == JsonValueKind.Number ? $"{c.GetDouble():0}%" : "-");
            if (r.TryGetProperty("memory", out var m) && m.ValueKind == JsonValueKind.Object)
                Line("RAM bebas", $"{m.GetProperty("freeMb").GetInt64()} MB dari {m.GetProperty("totalMb").GetInt64()} MB");
            if (r.TryGetProperty("disks", out var disks))
                foreach (var d in disks.EnumerateArray())
                    Line($"Disk {S(d, "name")}", $"{d.GetProperty("freeGb").GetInt64()} GB bebas dari {d.GetProperty("totalGb").GetInt64()} GB");
            if (r.TryGetProperty("battery", out var b) && b.ValueKind == JsonValueKind.Object)
                Line("Baterai", $"{S(b, "chargePercent")}% (AC: {S(b, "onAcPower")})");
            if (r.TryGetProperty("security", out var sec))
            {
                Line("Enkripsi disk", S(sec, "diskEncryptionOn"));
                Line("Firewall", S(sec, "firewallEnabled"));
                Line("SIP", S(sec, "sipEnabled"));
                Line("Gatekeeper", S(sec, "gatekeeperEnabled"));
            }
            Line("Menyala selama", TimeSpan.FromSeconds(r.GetProperty("uptimeSeconds").GetInt64()).ToString(@"d\.hh\:mm\:ss"));
            sb.AppendLine();
            Line("Terakhir dikumpulkan", S(r, "collectedAt"));
            return sb.ToString();
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "Data belum bisa dibaca: " + ex.Message;
        }
    }

    private static string S(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind != JsonValueKind.Null ? p.ToString() : "-";

    private static void ShowMacDialog(string text)
    {
        // Lewat ArgumentList (tanpa shell); escape hanya untuk literal string AppleScript.
        var esc = text.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var script = $"display dialog \"{esc}\" with title \"Device Monitor\" buttons {{\"OK\"}} default button \"OK\"";
        var psi = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        using var p = Process.Start(psi);
        p?.WaitForExit(); // tanpa timeout: menunggu user menekan OK
    }
}
