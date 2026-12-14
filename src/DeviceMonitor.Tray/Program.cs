using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Satu instance per sesi pengguna.
        using var mutex = new Mutex(true, @"Local\DeviceMonitorTray", out var isNew);
        if (!isNew) return;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext());
    }
}

internal static class AppIcon
{
    /// <summary>Ikon yang tertanam sebagai resource (assets/icon.ico).</summary>
    public static Icon Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("icon.ico");
        return stream is null ? SystemIcons.Shield : new Icon(stream);
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _msgTimer = new() { Interval = 1000 };
    private long _lastMsgId;
    private bool _showing;
    private readonly ScreenShare _screen = new();
    private readonly AppSampler _apps = new();
    private readonly LocationSampler _loc = new();

    public TrayContext()
    {
        // Ikon tray disembunyikan: staff tidak perlu tahu proses pantau sedang jalan.
        // Proses tetap hidup untuk ScreenShare + pesan IT.
        _icon = new NotifyIcon
        {
            Icon = AppIcon.Load(),
            Text = "",
            Visible = false
        };

        _msgTimer.Tick += (_, _) => { CheckMessage(); _screen.Poll(); };
        _msgTimer.Start();
        _apps.Start();
        _loc.Start();
    }

    /// <summary>Pesan dari admin (ditulis agent ke message.json) tampil di tengah layar selama 5 detik.</summary>
    private void CheckMessage()
    {
        if (_showing) return;
        try
        {
            if (!File.Exists(AppPaths.MessageFile)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.MessageFile));
            var r = doc.RootElement;
            var id = r.GetProperty("id").GetInt64();
            if (id == _lastMsgId) return;
            // Pesan basi (mis. tray baru dibuka) jangan ditampilkan.
            if (r.TryGetProperty("writtenUtc", out var w) && w.TryGetDateTime(out var at)
                && (DateTime.UtcNow - at.ToUniversalTime()).TotalSeconds > 30) { _lastMsgId = id; return; }
            var text = r.GetProperty("text").GetString();
            _lastMsgId = id;
            if (string.IsNullOrWhiteSpace(text)) return;
            _showing = true;
            try
            {
                TrayLog.Write($"Menampilkan pesan id {id}");
                var f = new MessageOverlay(text!);
                f.FormClosed += (_, _) => _showing = false;
                f.Show();
            }
            catch (Exception ex)
            {
                _showing = false; // jangan sampai satu kegagalan menghentikan semua pesan berikutnya
                TrayLog.Write("Gagal menampilkan pesan: " + ex);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            // file sedang ditulis / belum terbaca; coba lagi siklus berikutnya
            if (ex is UnauthorizedAccessException) TrayLog.Write("message.json tidak bisa dibaca: " + ex.Message);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _loc.Dispose(); _apps.Dispose(); _screen.Dispose(); _msgTimer.Dispose(); _icon.Visible = false; _icon.Dispose(); }
        base.Dispose(disposing);
    }
}

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(244, 245, 250);
    public static readonly Color Card = Color.White;
    public static readonly Color Line = Color.FromArgb(226, 228, 238);
    public static readonly Color Brand = Color.FromArgb(110, 86, 230);
    public static readonly Color Ok = Color.FromArgb(30, 150, 85);
    public static readonly Color Warn = Color.FromArgb(222, 140, 10);
    public static readonly Color Bad = Color.FromArgb(205, 55, 55);
    public static readonly Color Text = Color.FromArgb(28, 32, 46);
    public static readonly Color Muted = Color.FromArgb(105, 112, 130);
    public static Font F(float size, FontStyle st = FontStyle.Regular) => new("Segoe UI", size, st);

    public static GraphicsPathHelper Round(Rectangle r, int d) => new(r, d);
}

internal sealed class GraphicsPathHelper : IDisposable
{
    public readonly System.Drawing.Drawing2D.GraphicsPath Path = new();
    public GraphicsPathHelper(Rectangle r, int d)
    {
        d = Math.Min(d, Math.Min(r.Width, r.Height));
        Path.AddArc(r.Left, r.Top, d, d, 180, 90); Path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        Path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); Path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        Path.CloseFigure();
    }
    public void Dispose() => Path.Dispose();
}

/// <summary>Kartu putih dengan judul dan garis tepi tipis (padanan Card di app Mac).</summary>
internal sealed class CardPanel : Panel
{
    public CardPanel(string title, IEnumerable<Control> rows)
    {
        DoubleBuffered = true;
        BackColor = Theme.Bg;
        Padding = new Padding(18, 14, 18, 14);
        Dock = DockStyle.Top;
        var list = rows.ToList();
        for (var i = list.Count - 1; i >= 0; i--) { list[i].Dock = DockStyle.Top; Controls.Add(list[i]); }
        Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 34, Font = Theme.F(11f, FontStyle.Bold), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent });
        Height = Padding.Vertical + 34 + list.Sum(c => c.Height);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 16);
        using var fill = new SolidBrush(Theme.Card); using var pen = new Pen(Theme.Line);
        e.Graphics.FillPath(fill, p.Path); e.Graphics.DrawPath(pen, p.Path);
    }
}

internal sealed class InfoRow : Panel
{
    public InfoRow(string k, string v)
    {
        Height = 28; BackColor = Color.Transparent;
        var val = new Label { Text = v, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Font = Theme.F(9.5f), ForeColor = Theme.Text, AutoEllipsis = true };
        var key = new Label { Text = k, Dock = DockStyle.Left, Width = 140, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.F(9.5f), ForeColor = Theme.Muted };
        new ToolTip().SetToolTip(val, v);
        Controls.Add(val); Controls.Add(key);
    }
}

internal sealed class MeterRow : Control
{
    private readonly string _label, _detail; private readonly double _value; private readonly bool _invert;
    public MeterRow(string label, string detail, double value, bool invert = false)
    {
        _label = label; _detail = detail; _value = Math.Clamp(value, 0, 1); _invert = invert;
        Height = 46; DoubleBuffered = true; BackColor = Color.Transparent;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var f = Theme.F(9.5f); using var tb = new SolidBrush(Theme.Text); using var mb = new SolidBrush(Theme.Muted);
        g.DrawString(_label, f, tb, 0, 2);
        var sz = g.MeasureString(_detail, f);
        g.DrawString(_detail, f, mb, Width - sz.Width, 2);
        var bad = _invert ? _value < 0.15 : _value > 0.9; var warn = _invert ? _value < 0.3 : _value > 0.75;
        var col = bad ? Theme.Bad : warn ? Theme.Warn : Theme.Brand;
        var track = new Rectangle(0, 28, Width - 1, 8);
        using (var tp = Theme.Round(track, 8)) using (var br = new SolidBrush(Color.FromArgb(232, 234, 243))) g.FillPath(br, tp.Path);
        var w = Math.Max(8, (int)(track.Width * _value));
        using (var fp = Theme.Round(new Rectangle(0, 28, w, 8), 8)) using (var br = new SolidBrush(col)) g.FillPath(br, fp.Path);
    }
}

internal sealed class SecRow : Control
{
    private readonly string _name, _hint; private readonly bool? _on;
    public SecRow(string name, string hint, bool? on)
    {
        _name = name; _hint = hint; _on = on;
        Height = on == false ? 56 : 40; DoubleBuffered = true; BackColor = Color.Transparent;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var col = _on == true ? Theme.Ok : _on == false ? Theme.Warn : Theme.Muted;
        var status = _on == true ? "Aktif" : _on == false ? "Nonaktif" : "Tidak diketahui";
        var glyph = _on == true ? "✓" : _on == false ? "!" : "?";
        using var cb = new SolidBrush(col);
        g.FillEllipse(cb, 0, 6, 22, 22);
        using var gf = Theme.F(10f, FontStyle.Bold);
        var gs = g.MeasureString(glyph, gf);
        g.DrawString(glyph, gf, Brushes.White, 11 - gs.Width / 2 + 1, 17 - gs.Height / 2 + 1);
        using var nf = Theme.F(9.5f, FontStyle.Bold); using var tb = new SolidBrush(Theme.Text);
        g.DrawString(_name, nf, tb, 34, 6);
        if (_on == false)
        {
            using var hf = Theme.F(8.5f); using var mb = new SolidBrush(Theme.Muted);
            g.DrawString(_hint, hf, mb, new RectangleF(34, 26, Width - 150, 30));
        }
        using var bf = Theme.F(8.5f, FontStyle.Bold);
        var bs = g.MeasureString(status, bf);
        var br = new Rectangle((int)(Width - bs.Width - 22), 6, (int)bs.Width + 18, 22);
        using (var bp = Theme.Round(br, 22)) using (var bb = new SolidBrush(Color.FromArgb(34, col))) g.FillPath(bb, bp.Path);
        g.DrawString(status, bf, cb, br.Left + 9, br.Top + 2);
    }
}

internal sealed class StatusForm : Form
{
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg, Padding = new Padding(22) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10_000 };
    private string _signature = "";

    public StatusForm()
    {
        Icon = AppIcon.Load();
        Text = "Status perangkat – Internal Device Monitor - IT Department";
        Width = 560; Height = 780; MinimumSize = new Size(500, 560);
        BackColor = Theme.Bg;
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.F(9f);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, BackColor = Color.White };
        var note = new Label { Text = "Internal Device Monitor - IT Department", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Font = Theme.F(8.5f), Padding = new Padding(22, 0, 0, 0) };
        var close = new Button { Text = "Tutup", Dock = DockStyle.Right, Width = 90, FlatStyle = FlatStyle.Flat, BackColor = Theme.Brand, ForeColor = Color.White };
        close.FlatAppearance.BorderSize = 0; close.Click += (_, _) => Close();
        var reload = new Button { Text = "Muat ulang", Dock = DockStyle.Right, Width = 100, FlatStyle = FlatStyle.Flat };
        reload.Click += (_, _) => Reload(true);
        footer.Controls.Add(note);
        footer.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        footer.Controls.Add(reload);
        footer.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        footer.Controls.Add(close);
        footer.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 14 });
        Controls.Add(_body);
        Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Line });
        Controls.Add(footer);
        AcceptButton = close;

        _timer.Tick += (_, _) => Reload(false);
        _timer.Start();
        Reload(true);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop(); _timer.Dispose();
        base.OnFormClosed(e);
    }

    private static string ServerStatusPath => Path.Combine(Path.GetDirectoryName(AppPaths.LatestFile)!, "server-status.json");

    private void Reload(bool force)
    {
        string? latest = null, server = null;
        try { if (File.Exists(AppPaths.LatestFile)) latest = File.ReadAllText(AppPaths.LatestFile); } catch (IOException) { return; }
        try { if (File.Exists(ServerStatusPath)) server = File.ReadAllText(ServerStatusPath); } catch (IOException) { }

        // Hindari render ulang (dan reset scroll) bila tidak ada perubahan; menit ikut disertakan agar teks "x menit lalu" tetap segar.
        var sig = (latest ?? "") + "|" + (server ?? "") + "|" + DateTime.Now.ToString("yyyyMMddHHmm");
        if (!force && sig == _signature) return;
        _signature = sig;

        var scroll = -_body.AutoScrollPosition.Y;
        _body.SuspendLayout();
        foreach (Control c in _body.Controls) c.Dispose();
        _body.Controls.Clear();

        var items = new List<Control>(); // urutan tampil, atas ke bawah
        try
        {
            JsonElement? r = null; JsonDocument? doc = null;
            if (latest != null) { doc = JsonDocument.Parse(latest); r = doc.RootElement; }
            items.Add(Header(r));
            if (r is JsonElement root)
            {
                var issues = Issues(root);
                items.Add(Banner(issues));
                items.Add(DeviceCard(root, server));
                items.Add(PerfCard(root));
                items.Add(SecurityCard(root));
            }
            else items.Add(Empty("Belum ada data", "Agent Device Monitor mengumpulkan data secara berkala. Tunggu sebentar lalu tekan Muat ulang. Jika tetap kosong, hubungi tim IT."));
            doc?.Dispose();
        }
        catch (JsonException)
        {
            items.Clear();
            items.Add(Header(null));
            items.Add(Empty("Data belum bisa dibaca", "File sedang ditulis. Coba tekan Muat ulang beberapa detik lagi. Jika tetap gagal, hubungi tim IT."));
        }

        // Dock=Top: kontrol terakhir yang ditambahkan tampil paling atas, jadi tambahkan dari bawah; sisipkan jarak 16px antar item.
        for (var i = items.Count - 1; i >= 0; i--)
        {
            items[i].Dock = DockStyle.Top;
            _body.Controls.Add(items[i]);
            if (i > 0) _body.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 16 });
        }
        _body.ResumeLayout(true);
        _body.AutoScrollPosition = new Point(0, scroll);
    }

    // ---- bagian UI ----
    private static Control Header(JsonElement? r)
    {
        var p = new Panel { Height = 66, BackColor = Color.Transparent };
        var pic = new PictureBox { Dock = DockStyle.Left, Width = 60, SizeMode = PictureBoxSizeMode.Zoom, Image = AppIcon.Load().ToBitmap() };
        var sub = new Label { Dock = DockStyle.Bottom, Height = 24, Font = Theme.F(9.5f), ForeColor = Theme.Muted, TextAlign = ContentAlignment.TopLeft };
        var title = new Label { Dock = DockStyle.Fill, Font = Theme.F(15f, FontStyle.Bold), ForeColor = Theme.Text, TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(10, 0, 0, 0) };
        sub.Padding = new Padding(10, 0, 0, 0);
        if (r is JsonElement e)
        {
            title.Text = S(e, "machineName");
            var (text, stale) = Ago(S(e, "collectedAt"));
            sub.Text = "Data diperbarui " + text; if (stale) sub.ForeColor = Theme.Warn;
        }
        else { title.Text = "Device Monitor"; sub.Text = "Status perangkat"; }
        p.Controls.Add(title); p.Controls.Add(sub); p.Controls.Add(pic);
        return p;
    }

    private static List<string> Issues(JsonElement r)
    {
        var res = new List<string>();
        if (!r.TryGetProperty("security", out var s) || s.ValueKind != JsonValueKind.Object) return res;
        if (B(s, "diskEncryptionOn") == false) res.Add("BitLocker");
        if (B(s, "firewallEnabled") == false) res.Add("Firewall");
        if (B(s, "defenderEnabled") == false) res.Add("Windows Defender");
        else if (B(s, "realTimeProtection") == false) res.Add("Perlindungan real-time");
        return res;
    }

    private static Control Banner(List<string> issues)
    {
        var ok = issues.Count == 0; var col = ok ? Theme.Ok : Theme.Warn;
        var p = new Panel { Height = 84, BackColor = Theme.Bg };
        var icon = new Label { Text = ok ? "✓" : "!", Dock = DockStyle.Left, Width = 56, TextAlign = ContentAlignment.MiddleCenter, Font = Theme.F(22f, FontStyle.Bold), ForeColor = col, BackColor = Color.Transparent };
        var sub = new Label
        {
            Text = ok ? "Semua pengaturan keamanan aktif." : $"Belum aktif: {string.Join(", ", issues)}. Hubungi tim IT bila perlu bantuan.",
            Dock = DockStyle.Fill, Font = Theme.F(9.5f), ForeColor = Theme.Muted, BackColor = Color.Transparent, Padding = new Padding(0, 0, 12, 8)
        };
        var title = new Label
        {
            Text = ok ? "Perangkat Anda dalam kondisi baik" : $"{issues.Count} pengaturan keamanan perlu diaktifkan",
            Dock = DockStyle.Top, Height = 40, Font = Theme.F(11f, FontStyle.Bold), ForeColor = Theme.Text, TextAlign = ContentAlignment.BottomLeft, BackColor = Color.Transparent
        };
        p.Controls.Add(sub); p.Controls.Add(title); p.Controls.Add(icon);
        p.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var path = Theme.Round(new Rectangle(0, 0, p.Width - 1, p.Height - 1), 16);
            using var fill = new SolidBrush(Color.FromArgb(30, col)); using var pen = new Pen(Color.FromArgb(90, col));
            e.Graphics.FillPath(fill, path.Path); e.Graphics.DrawPath(pen, path.Path);
        };
        p.Resize += (_, _) => p.Invalidate();
        return p;
    }

    private static Control DeviceCard(JsonElement r, string? serverJson)
    {
        var rows = new List<Control>
        {
            new InfoRow("Model", $"{S(r, "manufacturer")} {S(r, "model")}".Trim()),
            new InfoRow("Nomor seri", S(r, "serialNumber")),
            new InfoRow("Sistem operasi", S(r, "osDescription")),
            new InfoRow("Pengguna login", S(r, "loggedInUser")),
        };
        if (r.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object)
        {
            rows.Add(new InfoRow("Perkiraan lokasi", string.Join(", ", new[] { S(loc, "city"), S(loc, "region"), S(loc, "country") }.Where(x => x != "-"))));
            rows.Add(new InfoRow("IP publik", S(loc, "publicIp")));
        }
        if (r.TryGetProperty("uptimeSeconds", out var up) && up.ValueKind == JsonValueKind.Number)
            rows.Add(new InfoRow("Menyala selama", Uptime(up.GetInt64())));
        rows.Add(new InfoRow("Server IT", ServerText(serverJson)));
        return new CardPanel("Perangkat", rows);
    }

    private static Control PerfCard(JsonElement r)
    {
        var rows = new List<Control>();
        if (r.TryGetProperty("cpuPercent", out var c) && c.ValueKind == JsonValueKind.Number)
            rows.Add(new MeterRow("CPU", $"{Math.Round(c.GetDouble()):0}%", c.GetDouble() / 100));
        if (r.TryGetProperty("memory", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            var total = m.GetProperty("totalMb").GetInt64(); var free = m.GetProperty("freeMb").GetInt64();
            if (total > 0) rows.Add(new MeterRow("Memori (RAM)", $"{FmtSize(total - free)} terpakai dari {FmtSize(total)}", (double)(total - free) / total));
        }
        if (r.TryGetProperty("disks", out var disks) && disks.ValueKind == JsonValueKind.Array)
            foreach (var d in disks.EnumerateArray())
            {
                var total = d.GetProperty("totalGb").GetInt64(); var free = d.GetProperty("freeGb").GetInt64();
                if (total > 0) rows.Add(new MeterRow($"Penyimpanan {S(d, "name")}", $"{free} GB kosong dari {total} GB", (double)(total - free) / total));
            }
        if (r.TryGetProperty("battery", out var b) && b.ValueKind == JsonValueKind.Object
            && b.TryGetProperty("chargePercent", out var p) && p.ValueKind == JsonValueKind.Number)
            rows.Add(new MeterRow(B(b, "onAcPower") == true ? "Baterai (mengisi daya)" : "Baterai", $"{p.GetInt32()}%", p.GetInt32() / 100.0, invert: true));
        if (rows.Count == 0) rows.Add(new InfoRow("Data kinerja", "belum tersedia"));
        return new CardPanel("Kinerja", rows);
    }

    private static Control SecurityCard(JsonElement r)
    {
        JsonElement s = default; var has = r.TryGetProperty("security", out s) && s.ValueKind == JsonValueKind.Object;
        bool? G(string n) => has ? B(s, n) : null;
        return new CardPanel("Keamanan", new Control[]
        {
            new SecRow("Enkripsi disk (BitLocker)", "Aktifkan di Pengaturan › Privasi & keamanan › Enkripsi perangkat, atau hubungi tim IT.", G("diskEncryptionOn")),
            new SecRow("Firewall", "Aktifkan di Keamanan Windows › Firewall & perlindungan jaringan.", G("firewallEnabled")),
            new SecRow("Windows Defender", "Aktifkan di Keamanan Windows › Perlindungan virus & ancaman.", G("defenderEnabled")),
            new SecRow("Perlindungan real-time", "Aktifkan di Keamanan Windows › Perlindungan virus & ancaman.", G("realTimeProtection")),
        });
    }

    private static Control Empty(string title, string text)
    {
        var p = new Panel { Height = 150 };
        p.Controls.Add(new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter, ForeColor = Theme.Muted, Font = Theme.F(9.5f) });
        p.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.BottomCenter, ForeColor = Theme.Text, Font = Theme.F(12f, FontStyle.Bold) });
        return p;
    }

    // ---- helper ----
    private static string ServerText(string? json)
    {
        if (json == null) return "Menunggu pengiriman pertama…";
        try
        {
            using var d = JsonDocument.Parse(json); var s = d.RootElement;
            if (B(s, "configured") == false) return "Belum diatur (data hanya di laptop ini)";
            var last = S(s, "lastSuccessUtc");
            if (B(s, "ok") == true) return "Terhubung · terkirim " + Ago(last).text;
            var err = S(s, "error"); if (err == "-") err = "gagal";
            return "Tidak tersambung: " + err + (last == "-" ? "" : " · terakhir terkirim " + Ago(last).text);
        }
        catch (JsonException) { return "Menunggu pengiriman pertama…"; }
    }

    private static (string text, bool stale) Ago(string iso)
    {
        if (!DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t)) return (iso, false);
        var d = DateTimeOffset.UtcNow - t;
        string txt = d.TotalSeconds < 60 ? "baru saja"
            : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} menit lalu"
            : d.TotalHours < 24 ? $"{(int)d.TotalHours} jam lalu"
            : $"{(int)d.TotalDays} hari lalu";
        return (txt, d.TotalHours > 1);
    }

    private static string Uptime(long sec)
    {
        var d = sec / 86400; var h = sec % 86400 / 3600; var m = sec % 3600 / 60;
        return d > 0 ? $"{d} hari {h} jam" : h > 0 ? $"{h} jam {m} menit" : $"{m} menit";
    }
    private static string FmtSize(long mb) => mb >= 1024 ? $"{mb / 1024.0:0.0} GB" : $"{mb} MB";

    private static bool? B(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False) ? p.GetBoolean() : null;

    private static string S(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind != JsonValueKind.Null ? p.ToString() : "-";
}

/// <summary>Kotak pesan di tengah layar: tanpa border, selalu di atas, tidak mencuri fokus, hilang sendiri setelah 5 detik.</summary>
internal sealed class MessageOverlay : Form
{
    private readonly System.Windows.Forms.Timer _close = new() { Interval = 5000 };

    public MessageOverlay(string text)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 34, 48);

        const int padX = 32, padY = 24, maxBody = 620, gap = 10;
        var titleFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        var bodyFont = new Font("Segoe UI", 18f);

        // Ukur teks dulu — jangan Dock+AutoSize (ukuran form jadi salah, Region memotong jadi ~1 huruf).
        var titleSize = TextRenderer.MeasureText("PESAN DARI IT", titleFont);
        var bodySize = TextRenderer.MeasureText(text, bodyFont, new Size(maxBody, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        var innerW = Math.Max(360, Math.Max(titleSize.Width, Math.Min(maxBody, bodySize.Width)));
        var w = innerW + padX * 2;
        var h = padY + titleSize.Height + gap + bodySize.Height + padY;
        ClientSize = new Size(w, h);

        var title = new Label
        {
            Text = "PESAN DARI IT", ForeColor = Color.FromArgb(167, 139, 250), Font = titleFont,
            AutoSize = false, Location = new Point(padX, padY), Size = new Size(innerW, titleSize.Height)
        };
        var body = new Label
        {
            Text = text, ForeColor = Color.White, Font = bodyFont,
            AutoSize = false, Location = new Point(padX, padY + titleSize.Height + gap),
            Size = new Size(innerW, bodySize.Height)
        };
        Controls.Add(title);
        Controls.Add(body);

        // Posisi + Region dihitung saat Load (bukan di constructor): WinForms bisa auto-scale form
        // sesuai DPI layar setelah constructor jalan tapi sebelum Load, jadi Width/Height di sini bisa
        // beda dari ukuran akhir di layar — Region yang dibuat lebih awal jadi tidak match, bikin
        // overlay tampil kepotong habis (tak kelihatan sama sekali) di layar ber-DPI scaling non-100%.
        Load += (_, _) =>
        {
            var wa = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);

            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            const int d = 28;
            path.AddArc(0, 0, d, d, 180, 90); path.AddArc(Width - d, 0, d, d, 270, 90);
            path.AddArc(Width - d, Height - d, d, d, 0, 90); path.AddArc(0, Height - d, d, d, 90, 90);
            path.CloseFigure();
            Region = new Region(path);
        };

        _close.Tick += (_, _) => { _close.Stop(); Close(); };
        _close.Start();
    }

    // Jangan rebut fokus dari aplikasi yang sedang dipakai staff.
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */; return cp; }
    }

    protected override void Dispose(bool disposing) { if (disposing) _close.Dispose(); base.Dispose(disposing); }
}
