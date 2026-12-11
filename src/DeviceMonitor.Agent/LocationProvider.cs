using System.Text.Json;
using DeviceMonitor.Core;

namespace DeviceMonitor.Agent;

/// <summary>
/// Perkiraan lokasi dari IP publik lewat https://ipwho.is (hanya IP perangkat yang terlihat oleh layanan itu).
/// Akurasinya setingkat kota; bukan GPS. Hasil di-cache 10 menit; bila gagal dipakai hasil terakhir yang berhasil.
/// </summary>
public sealed class LocationProvider
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly ILogger<LocationProvider> _log;
    private LocationInfo? _last;
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    public LocationProvider(ILogger<LocationProvider> log) => _log = log;

    public async Task<LocationInfo?> GetAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _checkedAt < TimeSpan.FromMinutes(10)) return _last;
        _checkedAt = DateTimeOffset.UtcNow;
        try
        {
            using var resp = await Http.GetAsync("https://ipwho.is/?fields=success,ip,city,region,country,latitude,longitude,connection", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            if (!(r.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)) return _last;
            string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            double? Num(string n) => r.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
            string? isp = r.TryGetProperty("connection", out var c) && c.ValueKind == JsonValueKind.Object ? Str(c, "isp") : null;
            _last = new LocationInfo(Str(r, "ip"), Str(r, "city"), Str(r, "region"), Str(r, "country"),
                Num("latitude"), Num("longitude"), isp, "ip", DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.LogWarning("Lokasi belum terbaca ({Msg}); memakai data terakhir bila ada", ex.Message);
        }
        return _last;
    }
}
