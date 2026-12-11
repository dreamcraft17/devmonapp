using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DeviceMonitor.Core;
using Microsoft.Extensions.Options;

namespace DeviceMonitor.Agent;

/// <summary>
/// Mendengarkan sinyal "ada pesan" dari Supabase Realtime (websocket, protokol Phoenix). Begitu sinyal datang,
/// agent langsung mengambil pesan dari /api/inbox (pakai API key) dan menampilkannya, tanpa menunggu laporan berikutnya.
/// Sinyal tidak membawa isi pesan, jadi anon key yang terlihat di perangkat tidak bisa dipakai memalsukan pesan.
/// </summary>
public sealed class RealtimeListener : BackgroundService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly AgentOptions _options;
    private readonly MessageRelay _relay;
    private readonly ILogger<RealtimeListener> _log;

    public RealtimeListener(IOptions<AgentOptions> options, MessageRelay relay, ILogger<RealtimeListener> log)
    {
        _options = options.Value; _relay = relay; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.RealtimeUrl) || string.IsNullOrWhiteSpace(_options.RealtimeKey)
            || string.IsNullOrWhiteSpace(_options.ServerUrl) || string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _log.LogInformation("Realtime tidak diatur; pesan hanya lewat laporan berkala.");
            return;
        }
        var delay = 5;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try { await RunSession(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { _log.LogDebug(ex, "Koneksi realtime putus"); }
            // Backoff: sesi yang bertahan lama dianggap sehat -> reset.
            delay = (DateTime.UtcNow - started).TotalSeconds > 120 ? 5 : Math.Min(delay * 2, 60);
            try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task RunSession(CancellationToken ct)
    {
        var host = _options.RealtimeUrl.TrimEnd('/').Replace("https://", "wss://");
        var uri = new Uri($"{host}/realtime/v1/websocket?apikey={Uri.EscapeDataString(_options.RealtimeKey)}&vsn=1.0.0");
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(uri, ct);

        int n = 0;
        Task Send(string topic, string ev, object payload) => ws.SendAsync(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { topic, @event = ev, payload, @ref = (++n).ToString() })),
            WebSocketMessageType.Text, true, ct);

        await Send("realtime:devmon", "phx_join", new
        {
            config = new { broadcast = new { self = false, ack = false }, presence = new { enabled = false }, @private = false }
        });
        _log.LogInformation("Terhubung ke realtime untuk pesan instan");
        await FetchInbox(ct); // kejar pesan yang masuk saat koneksi terputus

        using var hb = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, hb.Token);
        var heartbeat = Task.Run(async () =>
        {
            while (!linked.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), linked.Token);
                await Send("phoenix", "heartbeat", new { });
            }
        }, linked.Token);

        var buf = new byte[16 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buf, ct);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buf, 0, r.Count);
                } while (!r.EndOfMessage);
                if (HandleFrame(Encoding.UTF8.GetString(ms.ToArray()))) await FetchInbox(ct);
            }
        }
        finally { hb.Cancel(); try { await heartbeat; } catch { } }
    }

    /// <summary>true bila frame ini sinyal ping untuk perangkat ini.</summary>
    private bool HandleFrame(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("event", out var ev) && ev.GetString() == "phx_reply"
                && r.TryGetProperty("payload", out var rp) && rp.TryGetProperty("status", out var st) && st.GetString() == "error")
                _log.LogWarning("Realtime menolak join: {Json}", json.Length > 300 ? json[..300] : json);
            if (!(r.TryGetProperty("event", out var e) && e.GetString() == "broadcast")) return false;
            if (!r.TryGetProperty("payload", out var p)) return false;
            if (p.TryGetProperty("payload", out var inner) && inner.ValueKind == JsonValueKind.Object
                && inner.TryGetProperty("deviceId", out var d) && d.ValueKind == JsonValueKind.String
                && d.GetString() != ReadDeviceId()) return false; // ditujukan ke perangkat lain
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static string? ReadDeviceId()
    {
        try { return File.Exists(AppPaths.DeviceIdFile) ? File.ReadAllText(AppPaths.DeviceIdFile).Trim() : null; }
        catch (IOException) { return null; }
    }

    private async Task FetchInbox(CancellationToken ct)
    {
        var id = ReadDeviceId();
        if (id is null || !Uri.TryCreate(_options.ServerUrl, UriKind.Absolute, out var server)) return;
        try
        {
            var url = new UriBuilder(server) { Path = "/api/inbox", Query = "deviceId=" + Uri.EscapeDataString(id) }.Uri;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-Api-Key", _options.ApiKey);
            using var resp = await Http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode) _relay.Relay(await resp.Content.ReadAsStringAsync(ct));
            else _log.LogWarning("Inbox ditolak: {Status}", (int)resp.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogDebug(ex, "Inbox tidak terjangkau");
        }
    }
}
