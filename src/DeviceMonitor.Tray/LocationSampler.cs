using System.Text.Json;
using DeviceMonitor.Core;
using Windows.Devices.Geolocation;

namespace DeviceMonitor.Tray;

/// <summary>
/// Posisi presisi (Wi-Fi/GPS) dari layanan lokasi Windows. Hanya bisa di sesi user, bukan service,
/// jadi Tray yang mengambil dan menulisnya ke ProgramData untuk dibaca agent. Gagal/dimatikan = agent pakai lokasi IP.
/// </summary>
internal sealed class LocationSampler : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5 * 60_000 };
    private bool _busy;

    public void Start()
    {
        _timer.Tick += async (_, _) => await Sample();
        _timer.Start();
        _ = Sample();
    }

    private async Task Sample()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var access = await Geolocator.RequestAccessAsync();
            if (access != GeolocationAccessStatus.Allowed)
            {
                TrayLog.Write($"Layanan lokasi Windows tidak diizinkan ({access}); agent memakai lokasi IP");
                return;
            }
            var geo = new Geolocator { DesiredAccuracy = PositionAccuracy.High };
            var pos = await geo.GetGeopositionAsync(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(25));
            var c = pos.Coordinate;
            var src = c.PositionSource.ToString().ToLowerInvariant(); // satellite/wifi/cellular/ipaddress/default/unknown
            if (src == "satellite") src = "gps";
            if (src == "ipaddress" || c.Accuracy > 5000)
            {   // Windows hanya menebak dari IP: tidak lebih baik dari lokasi IP agent
                TrayLog.Write($"Lokasi Windows kasar ({src}, {c.Accuracy:F0} m); diabaikan");
                return;
            }
            Directory.CreateDirectory(AppPaths.DataDir);
            var path = AppPaths.LocationSampleFile(Environment.UserName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new
            {
                lat = c.Point.Position.Latitude, lon = c.Point.Position.Longitude, acc = c.Accuracy, src
            }));
            File.Move(tmp, path, overwrite: true);
            TrayLog.Write($"Lokasi {src}, akurasi {c.Accuracy:F0} m");
        }
        catch (Exception ex) { TrayLog.Write("Lokasi gagal: " + ex.Message); }
        finally { _busy = false; }
    }

    public void Dispose() => _timer.Dispose();
}
