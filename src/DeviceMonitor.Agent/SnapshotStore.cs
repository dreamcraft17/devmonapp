using System.Text.Json;
using DeviceMonitor.Core;
using Microsoft.Extensions.Options;

namespace DeviceMonitor.Agent;

/// <summary>Menyimpan snapshot ke disk lokal: latest.json (dibaca tray), history.jsonl (berputar), outbox (antrean kirim).</summary>
public sealed class SnapshotStore
{
    private readonly AgentOptions _options;

    public SnapshotStore(IOptions<AgentOptions> options)
    {
        _options = options.Value;
        Directory.CreateDirectory(AppPaths.DataDir);
        Directory.CreateDirectory(AppPaths.OutboxDir);
    }

    public void Save(DeviceSnapshot snapshot)
    {
        // latest.json: tulis ke file sementara lalu timpa, supaya tray tidak pernah membaca file setengah jadi.
        var tmp = AppPaths.LatestFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, Json.Pretty));
        File.Move(tmp, AppPaths.LatestFile, overwrite: true);

        var line = JsonSerializer.Serialize(snapshot, Json.Options);
        RotateHistoryIfNeeded();
        File.AppendAllText(AppPaths.HistoryFile, line + Environment.NewLine);

        if (!string.IsNullOrWhiteSpace(_options.ServerUrl))
        {
            var name = $"{snapshot.CollectedAt.UtcDateTime:yyyyMMddHHmmssfff}.json";
            File.WriteAllText(Path.Combine(AppPaths.OutboxDir, name), line);
            PruneOutbox();
        }
    }

    private void RotateHistoryIfNeeded()
    {
        var f = new FileInfo(AppPaths.HistoryFile);
        if (!f.Exists || f.Length < _options.HistoryMaxMb * 1024L * 1024) return;
        File.Move(AppPaths.HistoryFile, AppPaths.HistoryFile + ".1", overwrite: true);
    }

    private void PruneOutbox()
    {
        var files = Directory.GetFiles(AppPaths.OutboxDir, "*.json");
        var excess = files.Length - _options.MaxOutboxFiles;
        if (excess <= 0) return;
        foreach (var f in files.OrderBy(x => x, StringComparer.Ordinal).Take(excess))
            File.Delete(f);
    }
}
