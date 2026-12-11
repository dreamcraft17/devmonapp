using System.ComponentModel;
using System.Diagnostics;

namespace DeviceMonitor.Agent;

internal static class Cmd
{
    /// <summary>
    /// Jalankan program (tanpa shell) dan kembalikan stdout+stderr. Null bila gagal start atau melewati timeout.
    /// Argumen lewat ArgumentList, jadi tidak ada injeksi shell.
    /// </summary>
    public static string? Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi);
            if (p is null) return null;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20_000))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            Task.WaitAll(stdout, stderr);
            return stdout.Result + stderr.Result;
        }
        catch (Win32Exception) { return null; }      // program tidak ditemukan / tidak boleh dijalankan
        catch (InvalidOperationException) { return null; }
    }
}
