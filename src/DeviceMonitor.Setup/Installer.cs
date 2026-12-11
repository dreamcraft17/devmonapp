using System.Diagnostics;
using System.Drawing;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;

namespace DeviceMonitor.Setup;

public sealed record SetupOptions(bool Silent, bool Uninstall, string ServerUrl, string ApiKey, int IntervalSeconds, string Password = "")
{
    public static SetupOptions Parse(string[] args)
    {
        bool silent = false, uninstall = false;
        string url = "", key = "", pw = "";
        int interval = 60;
        foreach (var a in args)
        {
            if (a.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
            else if (a.StartsWith("/ServerUrl=", StringComparison.OrdinalIgnoreCase)) url = a["/ServerUrl=".Length..];
            else if (a.StartsWith("/ApiKey=", StringComparison.OrdinalIgnoreCase)) key = a["/ApiKey=".Length..];
            else if (a.StartsWith("/Password=", StringComparison.OrdinalIgnoreCase)) pw = a["/Password=".Length..];
            else if (a.StartsWith("/Interval=", StringComparison.OrdinalIgnoreCase) && int.TryParse(a["/Interval=".Length..], out var i)) interval = i;
        }
        return new SetupOptions(silent, uninstall, url, key, interval, pw);
    }
}

public static class Installer
{
    public const string ServiceName = "DeviceMonitorAgent";
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DeviceMonitor";

    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeviceMonitor");

    public static Icon LoadIcon()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream);
    }

    public static void Install(SetupOptions o, Action<string> log)
    {
        if (!string.IsNullOrWhiteSpace(o.ServerUrl) &&
            !(Uri.TryCreate(o.ServerUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
            throw new InvalidOperationException("ServerUrl harus diawali https://");

        log("Menghentikan versi lama (jika ada)…");
        StopAndRemoveService();
        KillTray();

        log($"Menyalin berkas ke {InstallDir}…");
        Directory.CreateDirectory(InstallDir);
        ExtractPayload(InstallDir);

        log("Menulis konfigurasi…");
        // Kolom kosong = pakai server bawaan yang ditanam saat build (DM_SERVER_URL / DM_API_KEY).
        var (defUrl, defKey) = ReadBakedDefaults(Path.Combine(InstallDir, "appsettings.json"));
        if (string.IsNullOrWhiteSpace(o.ServerUrl)) o = o with { ServerUrl = defUrl };
        if (string.IsNullOrWhiteSpace(o.ApiKey)) o = o with { ApiKey = defKey };
        var (rtUrl, rtKey) = ReadBakedRealtime(Path.Combine(InstallDir, "appsettings.json"));
        var cfg = new
        {
            Agent = new
            {
                IntervalSeconds = o.IntervalSeconds,
                ServerUrl = o.ServerUrl,
                ApiKey = o.ApiKey,
                RealtimeUrl = rtUrl,
                RealtimeKey = rtKey,
                MaxOutboxFiles = 500,
                HistoryMaxMb = 20
            },
            Logging = new { LogLevel = new Dictionary<string, string> { ["Default"] = "Information" } }
        };
        var cfgPath = Path.Combine(InstallDir, "appsettings.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
        // Berisi ApiKey: hanya SYSTEM (baca) dan Administrators (penuh).
        Run("icacls.exe", cfgPath, "/inheritance:r", "/grant:r", "SYSTEM:(R)", "Administrators:(F)");

        // Salin installer ini sendiri supaya bisa di-uninstall dari "Apps & features".
        var selfPath = Environment.ProcessPath;
        var setupCopy = Path.Combine(InstallDir, "DeviceMonitor-Setup.exe");
        if (selfPath is not null && !string.Equals(selfPath, setupCopy, StringComparison.OrdinalIgnoreCase))
            File.Copy(selfPath, setupCopy, overwrite: true);

        log("Mendaftarkan service…");
        var agentExe = Path.Combine(InstallDir, "DeviceMonitor.Agent.exe");
        // Tanda kutip di dalam nilai binPath= wajib agar path dengan spasi aman.
        Run("sc.exe", "create", ServiceName, "binPath=", $"\"{agentExe}\"", "start=", "auto",
            "DisplayName=", "Device Monitor Agent");
        Run("sc.exe", "description", ServiceName, "Memantau kesehatan perangkat kantor (CPU, RAM, disk, keamanan).");
        Run("sc.exe", "failure", ServiceName, "reset=", "86400", "actions=", "restart/60000/restart/60000/restart/60000");
        Run("sc.exe", "start", ServiceName);

        // Ikon untuk entri "Apps & features"
        var iconPath = Path.Combine(InstallDir, "icon.ico");
        using (var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico"))
        using (var iconFile = File.Create(iconPath))
            iconStream?.CopyTo(iconFile);

        log("Mendaftarkan ikon tray & entri uninstall…");
        var trayExe = Path.Combine(InstallDir, "DeviceMonitor.Tray.exe");
        using (var run = Registry.LocalMachine.CreateSubKey(RunKey))
            run.SetValue("DeviceMonitorTray", $"\"{trayExe}\"");

        using (var un = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            un.SetValue("DisplayName", "Device Monitor");
            un.SetValue("DisplayIcon", iconPath);
            un.SetValue("DisplayVersion", "0.1.0");
            un.SetValue("Publisher", "IT Kantor");
            un.SetValue("InstallLocation", InstallDir);
            un.SetValue("UninstallString", $"\"{setupCopy}\" /uninstall");
            un.SetValue("NoModify", 1, RegistryValueKind.DWord);
            un.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        // Jalankan tray sebagai user biasa (bukan elevated) lewat explorer.
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{trayExe}\"") { UseShellExecute = true }); }
        catch (Exception) { /* tray akan muncul saat login berikutnya */ }

        log("Selesai.");
    }

    public static void Uninstall(Action<string> log)
    {
        log("Menghentikan service…");
        StopAndRemoveService();
        KillTray();

        using (var run = Registry.LocalMachine.OpenSubKey(RunKey, writable: true))
            run?.DeleteValue("DeviceMonitorTray", throwOnMissingValue: false);
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

        log("Menghapus berkas…");
        var self = Environment.ProcessPath;
        foreach (var f in Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(f, self, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        // File setup yang sedang berjalan tidak bisa menghapus dirinya; serahkan ke cmd setelah proses selesai.
        Process.Start(new ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", $"ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"{InstallDir}\"" },
            CreateNoWindow = true,
            UseShellExecute = false
        });
        log("Dihapus. Data lokal di C:\\ProgramData\\DeviceMonitor dibiarkan; hapus manual bila perlu.");
    }

    private static (string Url, string Key) ReadBakedDefaults(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var a = doc.RootElement.GetProperty("Agent");
            return (a.GetProperty("ServerUrl").GetString() ?? "", a.GetProperty("ApiKey").GetString() ?? "");
        }
        catch { return ("", ""); }
    }

    private static (string Url, string Key) ReadBakedRealtime(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var a = doc.RootElement.GetProperty("Agent");
            string S(string n) => a.TryGetProperty(n, out var p) ? p.GetString() ?? "" : "";
            return (S("RealtimeUrl"), S("RealtimeKey"));
        }
        catch { return ("", ""); }
    }

    private static void ExtractPayload(string dest)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("payload.zip tidak ada di installer (build rusak).");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        foreach (var e in zip.Entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue; // direktori
            var target = Path.GetFullPath(Path.Combine(dest, e.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Entri zip tidak valid: " + e.FullName); // cegah zip-slip
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: true);
        }
    }

    private static void StopAndRemoveService()
    {
        Exec("sc.exe", true, "stop", ServiceName);
        for (var i = 0; i < 20; i++) // tunggu service benar-benar berhenti (maks ~10 dtk)
        {
            var q = Exec("sc.exe", true, "query", ServiceName).Output;
            if (!q.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) &&
                !q.Contains("STOP_PENDING", StringComparison.OrdinalIgnoreCase)) break;
            Thread.Sleep(500);
        }
        Exec("sc.exe", true, "delete", ServiceName);
    }

    private static void KillTray()
    {
        foreach (var p in Process.GetProcessesByName("DeviceMonitor.Tray"))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch (Exception) { }
            p.Dispose();
        }
    }

    private static (int Code, string Output) Exec(string exe, bool ignoreFailure, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 && !ignoreFailure)
            throw new InvalidOperationException($"{exe} {string.Join(' ', args)} gagal ({p.ExitCode}): {output.Trim()}");
        return (p.ExitCode, output);
    }

    private static void Run(string exe, params string[] args) => Exec(exe, false, args);
}
