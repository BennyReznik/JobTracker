using System.Text.Json;

namespace JobTracker.Api.Connector;

/// <summary>
/// Remembers that an AI app has used the connector, so the page stops pointing new users to
/// "Connect your AI". Kept in data/ai-connected.json next to the database.
/// </summary>
public class AiConnection(string dataDir)
{
    private readonly string _path = Path.Combine(dataDir, "ai-connected.json");
    private readonly Lock _lock = new();
    private bool _known;

    private record Info(DateTime FirstUsedUtc);

    /// <summary>When an AI app first used the connector, or null if none has yet.</summary>
    public DateTime? FirstUsedUtc
    {
        get
        {
            lock (_lock)
            {
                if (!File.Exists(_path)) return null;
                try
                {
                    return JsonSerializer.Deserialize<Info>(File.ReadAllText(_path), JsonSerializerOptions.Web)?.FirstUsedUtc;
                }
                catch (JsonException)
                {
                    return File.GetLastWriteTimeUtc(_path);
                }
            }
        }
    }

    /// <summary>Records the first use; later calls do nothing.</summary>
    public void MarkUsed()
    {
        if (_known) return;
        lock (_lock)
        {
            if (!File.Exists(_path))
                File.WriteAllText(_path, JsonSerializer.Serialize(new Info(DateTime.UtcNow), JsonSerializerOptions.Web));
            _known = true;
        }
    }
}
