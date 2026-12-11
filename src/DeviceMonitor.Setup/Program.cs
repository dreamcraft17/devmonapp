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

        Application.Run(new SetupForm(opts));
        return 0;
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

internal sealed class SetupForm : Form
{
    private readonly SetupOptions _opts;
    private readonly TextBox _server = new() { Dock = DockStyle.Top };
    private readonly TextBox _key = new() { Dock = DockStyle.Top, UseSystemPasswordChar = true };
    private readonly CheckBox _agree = new() { Dock = DockStyle.Top, Height = 28, Text = "Saya sudah membaca informasi di atas" };
    private readonly Button _install = new() { Dock = DockStyle.Bottom, Height = 36, Text = "Pasang", Enabled = false };
    private readonly TextBox _log = new() { Dock = DockStyle.Bottom, Height = 90, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };

    public SetupForm(SetupOptions opts)
    {
        _opts = opts;
        Icon = Installer.LoadIcon();
        Text = "Device Monitor – Pemasangan (Internal Device Monitor - IT Department)";
        Width = 560;
        Height = 620;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;

        var policy = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Text = PolicyText.Body.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)
        };
        _server.Text = opts.ServerUrl;
        _key.Text = opts.ApiKey;

        // Urutan Dock: kontrol yang ditambahkan terakhir dipasang paling dulu.
        Controls.Add(policy);
        Controls.Add(_agree);
        Controls.Add(_key);
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 20, Text = "API key (opsional; kosong = pakai bawaan installer):" });
        Controls.Add(_server);
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 20, Text = "Alamat server https:// (opsional; kosong = pakai bawaan installer):" });
        Controls.Add(_log);
        Controls.Add(_install);

        _agree.CheckedChanged += (_, _) => _install.Enabled = _agree.Checked;
        _install.Click += async (_, _) => await DoInstall();
    }

    private async Task DoInstall()
    {
        _install.Enabled = false;
        _agree.Enabled = false;
        var o = _opts with { ServerUrl = _server.Text.Trim(), ApiKey = _key.Text.Trim() };
        void Log(string m) => BeginInvoke(() => _log.AppendText(m + Environment.NewLine));
        try
        {
            await Task.Run(() => Installer.Install(o, Log));
            MessageBox.Show("Terpasang. Ikon Device Monitor di taskbar menampilkan data yang dikumpulkan.", "Device Monitor");
            Close();
        }
        catch (Exception ex)
        {
            _log.AppendText("GAGAL: " + ex.Message + Environment.NewLine);
            MessageBox.Show("Pemasangan gagal:\n" + ex.Message, "Device Monitor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _install.Enabled = true;
            _agree.Enabled = true;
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
