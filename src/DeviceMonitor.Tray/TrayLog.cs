namespace DeviceMonitor.Tray;

/// <summary>Log kecil di %LOCALAPPDATA%\DeviceMonitor\tray.log untuk diagnosis pesan/overlay (dipangkas bila >200 KB).</summary>
internal static class TrayLog
{
    public static void Write(string line)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeviceMonitor");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "tray.log");
            if (File.Exists(path) && new FileInfo(path).Length > 200_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { /* log tidak boleh mengganggu */ }
    }
}
