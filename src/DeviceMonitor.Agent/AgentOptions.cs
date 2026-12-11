namespace DeviceMonitor.Agent;

public sealed class AgentOptions
{
    public int IntervalSeconds { get; set; } = 60;

    /// <summary>Kosong = mode lokal saja (data tidak dikirim ke mana pun).</summary>
    public string ServerUrl { get; set; } = "";

    public string ApiKey { get; set; } = "";
    /// <summary>Supabase Realtime untuk pesan instan dari admin (kosong = pesan lewat laporan berkala saja).</summary>
    public string RealtimeUrl { get; set; } = "";
    public string RealtimeKey { get; set; } = "";

    public int MaxOutboxFiles { get; set; } = 500;
    public int HistoryMaxMb { get; set; } = 20;

    /// <summary>Kumpulkan perkiraan lokasi (IP publik). Staff diberi tahu lewat teks kebijakan.</summary>
    public bool CollectLocation { get; set; } = true;
}
