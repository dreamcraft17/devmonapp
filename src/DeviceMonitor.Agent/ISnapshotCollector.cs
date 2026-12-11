using DeviceMonitor.Core;

namespace DeviceMonitor.Agent;

public interface ISnapshotCollector
{
    DeviceSnapshot Collect();
}

internal static class DeviceIdentity
{
    /// <summary>ID perangkat acak yang stabil, disimpan di folder data.</summary>
    public static string LoadOrCreate()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        if (File.Exists(AppPaths.DeviceIdFile))
        {
            var existing = File.ReadAllText(AppPaths.DeviceIdFile).Trim();
            if (existing.Length > 0) return existing;
        }
        var id = Guid.NewGuid().ToString("D");
        File.WriteAllText(AppPaths.DeviceIdFile, id);
        return id;
    }
}
