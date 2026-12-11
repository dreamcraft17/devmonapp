using Microsoft.Extensions.Options;

namespace DeviceMonitor.Agent;

public sealed class Worker : BackgroundService
{
    private readonly ISnapshotCollector _collector;
    private readonly SnapshotStore _store;
    private readonly Uploader _uploader;
    private readonly AgentOptions _options;
    private readonly LocationProvider _location;
    private readonly ILogger<Worker> _log;

    public Worker(ISnapshotCollector collector, SnapshotStore store, Uploader uploader,
        LocationProvider location, IOptions<AgentOptions> options, ILogger<Worker> log)
    {
        _collector = collector;
        _store = store;
        _uploader = uploader;
        _location = location;
        _options = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(30, _options.IntervalSeconds));
        _log.LogInformation("Agent mulai. Interval {Interval}. Server: {Mode}", interval,
            string.IsNullOrWhiteSpace(_options.ServerUrl) ? "lokal saja" : "aktif");

        await RunOnce(stoppingToken); // jalankan langsung saat start

        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RunOnce(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // shutdown normal
        }
    }

    private async Task RunOnce(CancellationToken ct)
    {
        try
        {
            var snapshot = _collector.Collect();
            if (_options.CollectLocation) snapshot = snapshot with { Location = await _location.GetAsync(ct) };
            _store.Save(snapshot);
            await _uploader.FlushAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Satu siklus gagal tidak boleh mematikan service.
            _log.LogError(ex, "Siklus pengumpulan gagal");
        }
    }
}
