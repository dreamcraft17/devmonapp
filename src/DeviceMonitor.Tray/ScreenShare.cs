using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Tray;

/// <summary>
/// "Lihat layar" oleh admin IT. Berjalan selama agent menulis screen.json (sampai admin menghentikan).
/// Selama aktif: snapshot JPEG dikirim tiap ±2,5 dtk (mode thumb: 480 px tiap 3 dtk) ke topik Realtime acak. Tanpa indikator di layar staff.
/// </summary>
internal sealed class ScreenShare : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly System.Windows.Forms.Timer _capture = new() { Interval = 2500 };
    private long _activeId = -1;
    private string _url = "", _key = "", _topic = "";
    private DateTime _expires;
    private bool _busy;
    private bool _thumb; // "dinding layar": gambar kecil & lebih jarang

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
                if (exp > DateTime.UtcNow)
                {
                    if (_activeId != id)
                    {
                        _url = r.GetProperty("url").GetString()!; _key = r.GetProperty("key").GetString()!;
                        _topic = r.GetProperty("topic").GetString()!; _expires = exp; _activeId = id;
                        _thumb = r.TryGetProperty("mode", out var md) && md.GetString() == "thumb";
                        Start();
                    }
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return; }
        Stop();
    }

    private void Start()
    {
        _capture.Interval = _thumb ? 3000 : 2500;
        _capture.Start();
        _ = SendFrame(); // frame pertama segera
    }

    private void Stop()
    {
        _capture.Stop();
        _activeId = -1;
    }

    private async Task SendFrame()
    {
        if (_busy || _activeId < 0) return;
        if (DateTime.UtcNow >= _expires) { Stop(); return; }
        _busy = true;
        try
        {
            var img = Capture(_thumb);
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
    private static string Capture(bool thumb)
    {
        var b = Screen.PrimaryScreen!.Bounds;
        using var full = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
        var scale = Math.Min(1.0, (thumb ? 480.0 : 1280.0) / b.Width);
        using var small = new Bitmap((int)(b.Width * scale), (int)(b.Height * scale), PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(full, 0, 0, small.Width, small.Height);
        }
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        foreach (var q in thumb ? new long[] { 45, 32, 22 } : new long[] { 55, 40, 28 })
        {
            using var ms = new MemoryStream();
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, q);
            small.Save(ms, codec, ep);
            if (ms.Length < (thumb ? 40_000 : 200_000) || q == (thumb ? 22 : 28)) return Convert.ToBase64String(ms.ToArray());
        }
        return "";
    }

    public void Dispose() { Stop(); _capture.Dispose(); }
}
