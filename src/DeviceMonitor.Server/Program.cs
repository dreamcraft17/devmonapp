using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceMonitor.Core;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration.GetSection("Server");
var apiKey = cfg["ApiKey"] ?? "";
var adminUser = cfg["AdminUser"] ?? "admin";
var adminPass = cfg["AdminPassword"] ?? "";
var offlineHours = cfg.GetValue("OfflineAfterHours", 24);
var dbPath = cfg["DatabasePath"] ?? "devicemonitor.db";

if (apiKey.Length < 16 || adminPass.Length < 8)
{
    Console.Error.WriteLine("Set Server__ApiKey (min 16 karakter) dan Server__AdminPassword (min 8 karakter) lewat environment/appsettings.");
    return 1;
}

var connStr = $"Data Source={dbPath}";
Db.Init(connStr);

var app = builder.Build();

static bool FixedEq(string a, string b) =>
    CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

// Dashboard & /api/devices* dilindungi Basic auth. /api/snapshots memakai X-Api-Key milik agent.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    if (path.StartsWithSegments("/api/snapshots") || path.StartsWithSegments("/healthz")) { await next(); return; }

    var h = ctx.Request.Headers.Authorization.ToString();
    if (h.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(h[6..])).Split(':', 2);
            if (parts.Length == 2 && FixedEq(parts[0], adminUser) && FixedEq(parts[1], adminPass)) { await next(); return; }
        }
        catch (FormatException) { }
    }
    ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"Device Monitor\"";
    ctx.Response.StatusCode = 401;
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/healthz", () => Results.Ok("ok"));

app.MapPost("/api/snapshots", async (HttpRequest req) =>
{
    if (!req.Headers.TryGetValue("X-Api-Key", out var k) || !FixedEq(k.ToString(), apiKey))
        return Results.Unauthorized();

    DeviceSnapshot? snap;
    try { snap = await JsonSerializer.DeserializeAsync<DeviceSnapshot>(req.Body, Json.Options); }
    catch (JsonException) { return Results.BadRequest("JSON tidak valid"); }
    if (snap is null || string.IsNullOrWhiteSpace(snap.DeviceId) || snap.DeviceId.Length > 100)
        return Results.BadRequest("DeviceId wajib");

    Db.Save(connStr, snap);
    return Results.NoContent();
}).DisableAntiforgery();

app.MapGet("/api/devices", () => Results.Json(Db.ListDevices(connStr, offlineHours), Json.Options));

app.MapGet("/api/devices/{id}/locations", (string id, int? limit) =>
    Results.Json(Db.Locations(connStr, id, Math.Clamp(limit ?? 200, 1, 2000)), Json.Options));

app.MapGet("/api/devices/{id}", (string id) =>
{
    var d = Db.GetDevice(connStr, id, offlineHours);
    return d is null ? Results.NotFound() : Results.Json(d, Json.Options);
});

app.Run();
return 0;

static class Db
{
    public static void Init(string cs)
    {
        using var c = new SqliteConnection(cs);
        c.Open();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, """
            CREATE TABLE IF NOT EXISTS devices(
              device_id TEXT PRIMARY KEY, machine_name TEXT, user_name TEXT, os TEXT, model TEXT, serial TEXT,
              agent_version TEXT, last_seen TEXT NOT NULL, latest_json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS locations(
              id INTEGER PRIMARY KEY AUTOINCREMENT, device_id TEXT NOT NULL, collected_at TEXT NOT NULL,
              public_ip TEXT, city TEXT, region TEXT, country TEXT, lat REAL, lon REAL);
            CREATE INDEX IF NOT EXISTS ix_loc ON locations(device_id, collected_at DESC);
            """);
    }

    public static void Save(string cs, DeviceSnapshot s)
    {
        using var c = new SqliteConnection(cs);
        c.Open();
        using var tx = c.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToString("o");

        // Jangan biarkan snapshot lama (outbox terlambat) menimpa data yang lebih baru.
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO devices(device_id,machine_name,user_name,os,model,serial,agent_version,last_seen,latest_json)
                VALUES($id,$mn,$u,$os,$m,$sn,$av,$ls,$j)
                ON CONFLICT(device_id) DO UPDATE SET machine_name=$mn,user_name=$u,os=$os,model=$m,serial=$sn,agent_version=$av,
                  last_seen=$ls,latest_json=$j
                WHERE excluded.last_seen >= devices.last_seen;
                """;
            cmd.Parameters.AddWithValue("$id", s.DeviceId);
            cmd.Parameters.AddWithValue("$mn", s.MachineName);
            cmd.Parameters.AddWithValue("$u", (object?)s.LoggedInUser ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$os", s.OsDescription);
            cmd.Parameters.AddWithValue("$m", (object?)s.Model ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sn", (object?)s.SerialNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$av", s.AgentVersion);
            cmd.Parameters.AddWithValue("$ls", s.CollectedAt.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(s, Json.Options));
            cmd.ExecuteNonQuery();
        }

        if (s.Location is { Latitude: not null, Longitude: not null } l)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            // Hindari baris dobel bila lokasi sama dengan catatan terakhir.
            cmd.CommandText = """
                INSERT INTO locations(device_id,collected_at,public_ip,city,region,country,lat,lon)
                SELECT $id,$t,$ip,$ci,$re,$co,$la,$lo
                WHERE NOT EXISTS (SELECT 1 FROM (SELECT public_ip,lat,lon FROM locations WHERE device_id=$id ORDER BY collected_at DESC LIMIT 1)
                                  WHERE public_ip IS $ip AND lat=$la AND lon=$lo);
                """;
            cmd.Parameters.AddWithValue("$id", s.DeviceId);
            cmd.Parameters.AddWithValue("$t", s.CollectedAt.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$ip", (object?)l.PublicIp ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ci", (object?)l.City ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$re", (object?)l.Region ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$co", (object?)l.Country ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$la", l.Latitude);
            cmd.Parameters.AddWithValue("$lo", l.Longitude);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static List<object> ListDevices(string cs, int offlineHours)
    {
        using var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT latest_json,last_seen FROM devices ORDER BY last_seen DESC";
        return Read(cmd, offlineHours);
    }

    public static object? GetDevice(string cs, string id, int offlineHours)
    {
        using var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT latest_json,last_seen FROM devices WHERE device_id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        return Read(cmd, offlineHours).FirstOrDefault();
    }

    private static List<object> Read(SqliteCommand cmd, int offlineHours)
    {
        var list = new List<object>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var snap = JsonSerializer.Deserialize<DeviceSnapshot>(r.GetString(0), Json.Options)!;
            var seen = DateTimeOffset.Parse(r.GetString(1));
            list.Add(new { snapshot = snap, lastSeen = seen, offline = DateTimeOffset.UtcNow - seen > TimeSpan.FromHours(offlineHours) });
        }
        return list;
    }

    public static List<object> Locations(string cs, string id, int limit)
    {
        using var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT collected_at,public_ip,city,region,country,lat,lon FROM locations WHERE device_id=$id ORDER BY collected_at DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$n", limit);
        var list = new List<object>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new
            {
                collectedAt = r.GetString(0),
                publicIp = r.IsDBNull(1) ? null : r.GetString(1),
                city = r.IsDBNull(2) ? null : r.GetString(2),
                region = r.IsDBNull(3) ? null : r.GetString(3),
                country = r.IsDBNull(4) ? null : r.GetString(4),
                lat = r.GetDouble(5),
                lon = r.GetDouble(6)
            });
        return list;
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
