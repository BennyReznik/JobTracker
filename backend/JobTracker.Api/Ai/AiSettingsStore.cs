using System.Text.Json;

namespace JobTracker.Api.Ai;

/// <summary>
/// AI assistant settings, kept in data/ai-settings.json next to the database
/// (never in the database export and never in the repo). The API key can also
/// come from the ANTHROPIC_API_KEY environment variable.
/// </summary>
public class AiSettingsStore(string dataDir)
{
    public const string DefaultModel = "claude-opus-5-5";

    private readonly string _path = Path.Combine(dataDir, "ai-settings.json");
    private readonly Lock _lock = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public AiSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return new AiSettings();
            try
            {
                return JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(_path), Json) ?? new AiSettings();
            }
            catch (JsonException)
            {
                return new AiSettings();
            }
        }
    }

    public void Save(AiSettings settings)
    {
        lock (_lock)
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(settings, Json));
        }
    }

    /// <summary>The key to use: the saved one, else ANTHROPIC_API_KEY.</summary>
    public string? ApiKey(AiSettings s) =>
        !string.IsNullOrWhiteSpace(s.ApiKey) ? s.ApiKey
        : Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is { Length: > 0 } env ? env
        : null;

    /// <summary>What the browser may see: never the key itself.</summary>
    public AiSettingsView View()
    {
        var s = Load();
        var source = !string.IsNullOrWhiteSpace(s.ApiKey) ? "saved"
            : Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is { Length: > 0 } ? "environment"
            : "none";
        var hint = ApiKey(s) is { Length: > 8 } k ? "…" + k[^4..] : null;
        return new AiSettingsView(source != "none", source, hint, s.Model ?? DefaultModel, s.Profile ?? "");
    }
}

public class AiSettings
{
    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    /// <summary>Free text about the user (home town, preferences) given to the assistant.</summary>
    public string? Profile { get; set; }
}

public record AiSettingsView(bool HasKey, string KeySource, string? KeyHint, string Model, string Profile);

/// <summary>ApiKey: null = keep, "" = remove, otherwise the new key.</summary>
public record AiSettingsInput(string? ApiKey, string? Model, string? Profile);
