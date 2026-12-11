using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Tray;

/// <summary>
/// "Lihat layar" oleh admin IT. Berjalan hanya selama agent menulis screen.json (sesi dari server, maks. 5 menit).
/// Selama aktif: banner merah permanen di atas layar (dengan tombol Hentikan untuk staff) dan snapshot JPEG
/// dikirim tiap ±2,5 dtk ke topik Realtime acak. Tidak ada mode diam-diam: tanpa banner, tidak ada capture.
/// </summary>
internal sealed class ScreenShare : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly System.Windows.Forms.Timer _capture = new() { Interval = 2500 };
    private ScreenBanner? _banner;
    private long _stoppedByStaff = -1;
    private long _activeId = -1;
    private string _url = "", _key = "", _topic = "";
    private DateTime _expires;
    private bool _busy;

    public ScreenShare() => _capture.Tick += async (_, _) => await SendFrame();

    /// <summary>Dipanggil tiap detik oleh TrayContext.</summary>
    public void Poll()
    {
        try
        {
            if (File.Exists(AppPaths.ScreenFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.ScreenFile));
                var r = doc.RootElement;
                var id = r.GetProperty("sessionId").GetInt64();
                var exp = r.GetProperty("expiresUtc").GetDateTime().ToUniversalTime();
                if (id != _stoppedByStaff && exp > DateTime.UtcNow)
                {
                    if (_activeId != id)
                    {
                        _url = r.GetProperty("url").GetString()!; _key = r.GetProperty("key").GetString()!;
                        _topic = r.GetProperty("topic").GetString()!; _expires = exp; _activeId = id;
                        Start(id);
                    }
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return; }
        Stop();
    }

    private void Start(long id)
    {
        _banner?.Close();
        _banner = new ScreenBanner();
        _banner.StopClicked += () => { _stoppedByStaff = id; Stop(); };
        _banner.Show();
        _capture.Start();
    }

    private void Stop()
    {
        _capture.Stop();
        _activeId = -1;
        if (_banner is not null) { _banner.Close(); _banner.Dispose(); _banner = null; }
    }

    private async Task SendFrame()
    {
        if (_busy || _activeId < 0) return;
        if (DateTime.UtcNow >= _expires) { Stop(); return; }
        _busy = true;
        try
        {
            var img = Capture();
            var payload = JsonSerializer.Serialize(new
            {
                messages = new[] { new { topic = _topic, @event = "frame", payload = new { img, t = DateTime.UtcNow }, @private = false } }
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, _url + "/realtime/v1/api/broadcast")
            { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
            req.Headers.Add("apikey", _key);
            req.Headers.Add("Authorization", "Bearer " + _key);
            using var resp = await Http.SendAsync(req);
        }
        catch { /* jaringan putus: coba lagi di frame berikutnya */ }
        finally { _busy = false; }
    }

    /// <summary>Tangkap layar utama, perkecil ke lebar maks. 1280, JPEG; turunkan kualitas bila >200 KB (batas Realtime 250 KB).</summary>
    private static string Capture()
    {
        var b = Screen.PrimaryScreen!.Bounds;
        using var full = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
        var scale = Math.Min(1.0, 1280.0 / b.Width);
        using var small = new Bitmap((int)(b.Width * scale), (int)(b.Height * scale), PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(full, 0, 0, small.Width, small.Height);
        }
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        foreach (var q in new long[] { 55, 40, 28 })
        {
            using var ms = new MemoryStream();
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, q);
            small.Save(ms, codec, ep);
            if (ms.Length < 200_000 || q == 28) return Convert.ToBase64String(ms.ToArray());
        }
        return "";
    }

    public void Dispose() { Stop(); _capture.Dispose(); }
}

/// <summary>Banner merah di tepi atas layar utama selama layar dilihat. Tidak mencuri fokus; staff bisa menghentikan.</summary>
internal sealed class ScreenBanner : Form
{
    public event Action? StopClicked;

    public ScreenBanner()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(185, 28, 28);
        var wa = Screen.PrimaryScreen!.Bounds;
        Size = new Size(Math.Min(560, wa.Width), 34);
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top);
        var label = new Label
        {
            Text = "●  IT sedang melihat layar Anda", ForeColor = Color.White, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter
        };
        var stop = new Button
        {
            Text = "Hentikan", Dock = DockStyle.Right, Width = 90, FlatStyle = FlatStyle.Flat, ForeColor = Color.White,
            BackColor = Color.FromArgb(127, 29, 29), Cursor = Cursors.Hand
        };
        stop.FlatAppearance.BorderSize = 0;
        stop.Click += (_, _) => StopClicked?.Invoke();
        Controls.Add(label); Controls.Add(stop);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 /* NOACTIVATE */ | 0x00000080 /* TOOLWINDOW */; return cp; }
    }
}
