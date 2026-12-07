using System.Text.Json;

namespace JobTracker.Api.Profile;

/// <summary>
/// "About you": free text such as where the user lives and what they look for. AI apps read it
/// through the connector's get_profile tool for commute estimates and fit notes.
/// Kept in data/profile.json next to the database.
/// </summary>
public class ProfileStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public ProfileStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "profile.json");
        RemovedOldSettings = MoveOldSettings(dataDir);
    }

    /// <summary>True when the old ai-settings.json (from the removed built-in chat) was found and deleted.</summary>
    public bool RemovedOldSettings { get; }

    public string Get()
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return "";
            try
            {
                return JsonSerializer.Deserialize<ProfileFile>(File.ReadAllText(_path), Json)?.Profile ?? "";
            }
            catch (JsonException)
            {
                return "";
            }
        }
    }

    public void Set(string? profile)
    {
        lock (_lock)
        {
            var text = string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
            File.WriteAllText(_path, JsonSerializer.Serialize(new ProfileFile(text), Json));
        }
    }

    // Versions up to 1.1 had a built-in chat that stored a Claude API key, a model name and the
    // profile in ai-settings.json. Keep the profile and delete that file, so no key stays on disk.
    private bool MoveOldSettings(string dataDir)
    {
        var old = Path.Combine(dataDir, "ai-settings.json");
        if (!File.Exists(old)) return false;
        try
        {
            if (!File.Exists(_path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(old));
                if (doc.RootElement.TryGetProperty("profile", out var p) && p.ValueKind == JsonValueKind.String)
                    Set(p.GetString());
            }
        }
        catch (JsonException)
        {
            // Unreadable: nothing to keep.
        }
        File.Delete(old);
        return true;
    }

    private record ProfileFile(string? Profile);
}
