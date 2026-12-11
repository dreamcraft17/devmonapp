using System.Text;
using System.Text.Json;
using DeviceMonitor.Core;
using Microsoft.Extensions.Options;

namespace DeviceMonitor.Agent;

/// <summary>Mengirim antrean outbox ke server (bila ServerUrl diisi). Gagal = coba lagi di siklus berikutnya.</summary>
public sealed class Uploader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly AgentOptions _options;
    private readonly ILogger<Uploader> _log;
    private readonly MessageRelay _relay;

    public Uploader(IOptions<AgentOptions> options, ILogger<Uploader> log, MessageRelay relay)
    {
        _relay = relay;
        _options = options.Value;
        _log = log;
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ServerUrl)) { WriteStatus(false, false, null); return; }
        if (!Uri.TryCreate(_options.ServerUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            _log.LogWarning("ServerUrl harus berupa URL https yang valid; pengiriman dilewati.");
            WriteStatus(true, false, "Alamat server tidak valid");
            return;
        }

        var files = Directory.GetFiles(AppPaths.OutboxDir, "*.json")
            .OrderBy(f => f, StringComparer.Ordinal);

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(await File.ReadAllTextAsync(file, ct), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrEmpty(_options.ApiKey))
                    req.Headers.Add("X-Api-Key", _options.ApiKey);

                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    _log.LogWarning("Server menolak snapshot: {Status}", (int)resp.StatusCode);
                    WriteStatus(true, false, $"Server menolak data (kode {(int)resp.StatusCode})");
                    return; // jaga urutan; coba lagi nanti
                }
                var body = resp.StatusCode == System.Net.HttpStatusCode.OK ? await resp.Content.ReadAsStringAsync(ct) : null;
                File.Delete(file);
                WriteStatus(true, true, null);
                if (body is not null) _relay.Relay(body);
            }
            catch (HttpRequestException ex)
            {
                _log.LogWarning(ex, "Server tidak terjangkau; {File} tetap di antrean", Path.GetFileName(file));
                WriteStatus(true, false, "Server tidak terjangkau");
                return;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                _log.LogWarning("Timeout mengirim ke server; akan dicoba lagi.");
                WriteStatus(true, false, "Server tidak merespons (timeout)");
                return;
            }
        }
    }

    private DateTime? _lastSuccess;

    /// <summary>Catat hasil kirim ke server-status.json (dibaca app status staff). Tidak berisi API key.</summary>
    private void WriteStatus(bool configured, bool ok, string? error)
    {
        try
        {
            if (ok) _lastSuccess = DateTime.UtcNow;
            var json = JsonSerializer.Serialize(new
            {
                configured, ok, error,
                lastSuccessUtc = _lastSuccess,
                checkedUtc = DateTime.UtcNow
            });
            File.WriteAllText(Path.Combine(AppPaths.DataDir, "server-status.json"), json);
        }
        catch (Exception ex) { _log.LogDebug(ex, "Gagal menulis server-status.json"); }
    }
}
