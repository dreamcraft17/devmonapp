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
        var precise = ReadPrecise();
        if (DateTimeOffset.UtcNow - _checkedAt < TimeSpan.FromMinutes(10)) return Merge(_last, precise);
        _checkedAt = DateTimeOffset.UtcNow;
        try
        {
            using var resp = await Http.GetAsync("https://ipwho.is/?fields=success,ip,city,region,country,latitude,longitude,connection", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            if (!(r.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)) return Merge(_last, precise);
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
        return Merge(_last, precise);
    }

    /// <summary>Koordinat presisi dari Tray (layanan lokasi OS: Wi-Fi/GPS); kota/IP tetap dari IP publik.</summary>
    private static LocationInfo? Merge(LocationInfo? ip, LocationInfo? precise)
    {
        if (precise is null) return ip;
        return precise with
        {
            PublicIp = ip?.PublicIp, City = ip?.City, Region = ip?.Region, Country = ip?.Country, Isp = ip?.Isp
        };
    }

    private static LocationInfo? ReadPrecise()
    {
        try
        {
            if (!Directory.Exists(AppPaths.DataDir)) return null;
            LocationInfo? best = null;
            foreach (var f in Directory.EnumerateFiles(AppPaths.DataDir, AppPaths.LocationSampleGlob))
            {
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromMinutes(15)) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    var r = doc.RootElement;
                    if (!(r.TryGetProperty("lat", out var la) && la.TryGetDouble(out var lat)
                       && r.TryGetProperty("lon", out var lo) && lo.TryGetDouble(out var lon))) continue;
                    double? acc = r.TryGetProperty("acc", out var a) && a.TryGetDouble(out var av) ? av : null;
                    var src = r.TryGetProperty("src", out var s) && s.GetString() is { Length: > 0 } sv ? sv : "device";
                    if (best is null || (acc ?? double.MaxValue) < (best.AccuracyMeters ?? double.MaxValue))
                        best = new LocationInfo(null, null, null, null, lat, lon, null, src, File.GetLastWriteTimeUtc(f), acc);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
            }
            return best;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
