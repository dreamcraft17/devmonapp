using System.Diagnostics;
using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Tray;

/// <summary>
/// Mencatat aplikasi yang punya jendela di desktop pengguna dan menulisnya ke ProgramData,
/// karena agent (service Session 0) tidak bisa melihat jendela di sesi pengguna.
/// </summary>
internal sealed class AppSampler : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15_000 };

    public void Start()
    {
        _timer.Tick += (_, _) => Sample();
        _timer.Start();
        Sample();
    }

    private static void Sample()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    string? label = null;
                    try { label = p.MainModule?.FileVersionInfo.FileDescription; } catch { /* akses modul ditolak */ }
                    if (string.IsNullOrWhiteSpace(label)) label = p.ProcessName;
                    if (!string.IsNullOrWhiteSpace(label)) names.Add(label.Trim());
                }
                catch { /* proses hilang di tengah jalan */ }
                finally { p.Dispose(); }
            }
            Directory.CreateDirectory(AppPaths.DataDir);
            var path = AppPaths.AppsSampleFile(Environment.UserName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(names.ToArray()));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception) { /* coba lagi siklus berikutnya */ }
    }

    public void Dispose() => _timer.Dispose();
}
