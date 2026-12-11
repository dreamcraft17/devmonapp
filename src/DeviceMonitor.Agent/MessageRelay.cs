using System.Text.Json;
using DeviceMonitor.Core;
using Microsoft.Extensions.Options;

namespace DeviceMonitor.Agent;

/// <summary>Meneruskan pesan admin ke app staff lewat message.json, satu per satu (tiap pesan tampil 5 dtk).</summary>
public sealed class MessageRelay
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly HashSet<long> _seen = new();
    private readonly ILogger<MessageRelay> _log;

    private readonly AgentOptions _options;

    public MessageRelay(IOptions<AgentOptions> options, ILogger<MessageRelay> log) { _options = options.Value; _log = log; }

    /// <summary>
    /// Sesi "lihat layar" dari server: tulis screen.json supaya app staff (Tray/Notifier) menampilkan banner dan mulai
    /// mengirim frame. screen null/tidak ada = hentikan (hapus file). App staff juga berhenti sendiri saat kedaluwarsa.
    /// </summary>
    private void ApplyScreen(JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("screen", out var s) || s.ValueKind != JsonValueKind.Object)
            {
                if (File.Exists(AppPaths.ScreenFile)) { File.Delete(AppPaths.ScreenFile); _log.LogInformation("Sesi lihat layar dihentikan"); }
                return;
            }
            if (string.IsNullOrWhiteSpace(_options.RealtimeUrl) || string.IsNullOrWhiteSpace(_options.RealtimeKey)) return;
            var topic = s.GetProperty("topic").GetString();
            var exp = s.GetProperty("expiresAt").GetDateTime().ToUniversalTime();
            if (string.IsNullOrWhiteSpace(topic) || exp <= DateTime.UtcNow) return;
            var tmp = AppPaths.ScreenFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new
            {
                sessionId = s.GetProperty("sessionId").GetInt64(), topic, expiresUtc = exp,
                url = _options.RealtimeUrl.TrimEnd('/'), key = _options.RealtimeKey,
            }));
            File.Move(tmp, AppPaths.ScreenFile, overwrite: true);
            _log.LogInformation("Sesi lihat layar dimulai (sampai {Exp:u})", exp);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FormatException or IOException or InvalidOperationException)
        { _log.LogWarning(ex, "Gagal memproses sesi lihat layar"); }
    }

    /// <summary>body = JSON {"messages":[{id,text}]} dari server (respons snapshot atau /api/inbox).</summary>
    public void Relay(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            // Hanya /api/inbox yang membawa field "screen"; respons snapshot tidak, jadi jangan dianggap "berhenti".
            if (doc.RootElement.TryGetProperty("messages", out _) && doc.RootElement.TryGetProperty("screen", out _)) ApplyScreen(doc.RootElement);
            if (!doc.RootElement.TryGetProperty("messages", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            var items = new List<(long Id, string Text)>();
            foreach (var m in arr.EnumerateArray())
            {
                if (!(m.TryGetProperty("id", out var i) && i.TryGetInt64(out var id) && id > 0)) continue;
                var text = m.TryGetProperty("text", out var t) ? t.GetString() : null;
                if (string.IsNullOrWhiteSpace(text)) continue;
                lock (_seen) { if (!_seen.Add(id)) continue; }   // sudah diteruskan (mis. dua jalur bersamaan)
                items.Add((id, text!));
            }
            if (items.Count == 0) return;
            _ = Task.Run(async () =>
            {
                await _lock.WaitAsync();
                try
                {
                    foreach (var (id, text) in items)
                    {
                        var tmp = AppPaths.MessageFile + ".tmp";
                        File.WriteAllText(tmp, JsonSerializer.Serialize(new { id, text, writtenUtc = DateTime.UtcNow }));
                        File.Move(tmp, AppPaths.MessageFile, overwrite: true);
                        _log.LogInformation("Pesan dari admin diteruskan ke layar staff (id {Id})", id);
                        await Task.Delay(TimeSpan.FromSeconds(7));
                    }
                }
                catch (Exception ex) { _log.LogWarning(ex, "Gagal meneruskan pesan"); }
                finally { _lock.Release(); }
            });
        }
        catch (JsonException) { /* respons tak dikenal: abaikan */ }
    }
}
