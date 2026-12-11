using System.Security.Principal;
using DeviceMonitor.Core;

namespace DeviceMonitor.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var opts = SetupOptions.Parse(args);
        var logFile = Path.Combine(Path.GetTempPath(), "DeviceMonitor-setup.log");

        if (!IsAdministrator())
        {
            MessageBox.Show("Installer harus dijalankan sebagai Administrator.", "Device Monitor",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 5;
        }

        if (opts.Silent)
        {
            try
            {
                if (opts.Uninstall && !UninstallGuard.Verify(opts.Password))
                {
                    File.AppendAllText(logFile, "Uninstall ditolak: kata sandi salah." + Environment.NewLine);
                    Thread.Sleep(1500);
                    return 3;
                }
                if (opts.Uninstall) Installer.Uninstall(m => File.AppendAllText(logFile, m + Environment.NewLine));
                else Installer.Install(opts, m => File.AppendAllText(logFile, m + Environment.NewLine));
                return 0;
            }
            catch (Exception ex)
            {
                File.AppendAllText(logFile, "GAGAL: " + ex + Environment.NewLine);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();

        if (opts.Uninstall)
        {
            if (!PasswordPrompt.Ask()) return 3;
            try
            {
                Installer.Uninstall(_ => { });
                MessageBox.Show("Device Monitor sudah dihapus.", "Device Monitor");
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Gagal menghapus:\n" + ex.Message, "Device Monitor", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        // Double-click: langsung pasang (tanpa persetujuan / form konfigurasi).
        Application.Run(new AutoInstallForm(opts));
        return 0;
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

/// <summary>Jendela progres singkat; install jalan otomatis saat dibuka.</summary>
internal sealed class AutoInstallForm : Form
{
    private readonly SetupOptions _opts;
    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = new Font("Consolas", 9f)
    };

    public AutoInstallForm(SetupOptions opts)
    {
        _opts = opts;
        Icon = Installer.LoadIcon();
        Text = "Device Monitor – Memasang…";
        Width = 480;
        Height = 260;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Controls.Add(_log);
        Shown += async (_, _) => await Run();
    }

    private async Task Run()
    {
        void Log(string m)
        {
            if (IsDisposed) return;
            BeginInvoke(() => _log.AppendText(m + Environment.NewLine));
        }
        try
        {
            await Task.Run(() => Installer.Install(_opts, Log));
            MessageBox.Show("Pemasangan selesai.", "Device Monitor");
            Close();
        }
        catch (Exception ex)
        {
            _log.AppendText("GAGAL: " + ex.Message + Environment.NewLine);
            MessageBox.Show("Pemasangan gagal:\n" + ex.Message, "Device Monitor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }
}

internal static class PasswordPrompt
{
    /// <summary>Meminta kata sandi uninstall; true bila benar. Batas 3 kali coba.</summary>
    public static bool Ask()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var f = new Form
            {
                Text = "Device Monitor – Hapus", Icon = Installer.LoadIcon(), Width = 380, Height = 170,
                StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false
            };
            var box = new TextBox { Left = 16, Top = 44, Width = 332, UseSystemPasswordChar = true };
            var ok = new Button { Text = "Hapus", Left = 188, Top = 84, Width = 76, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Batal", Left = 272, Top = 84, Width = 76, DialogResult = DialogResult.Cancel };
            f.Controls.Add(new Label { Left = 16, Top = 16, Width = 332, Text = attempt == 0 ? "Masukkan kata sandi dari Departemen IT untuk menghapus:" : "Kata sandi salah. Coba lagi:" });
            f.Controls.AddRange(new Control[] { box, ok, cancel });
            f.AcceptButton = ok; f.CancelButton = cancel;
            if (f.ShowDialog() != DialogResult.OK) return false;
            if (UninstallGuard.Verify(box.Text)) return true;
            Thread.Sleep(1500);
        }
        MessageBox.Show("Penghapusan dibatalkan.", "Device Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }
}
