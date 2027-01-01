using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobTracker.Evals;

/// <summary>One test: what the user pastes in the chat, and what the tracker must hold afterwards.</summary>
/// <param name="Seed">Tracked jobs this case needs, besides the ones in setup.json.</param>
/// <param name="NewerJobs">How many other jobs were added to the tracker after those, for a tracker that is in use for long.</param>
public sealed record EvalCase(string Id, string Why, string Message, string[] Posting, Expected Expect,
    SavedJob[]? Seed = null, int NewerJobs = 0)
{
    public string PostingText => string.Join('\n', Posting);

    /// <summary>The posting without the lines the AI may leave out when it saves the text.</summary>
    public string PostingToKeep => string.Join('\n', Posting.Except(Expect.MayLeaveOut ?? []));

    /// <summary>What is sent to the chat, as a user would paste it.</summary>
    public string ChatMessage => Posting.Length == 0 ? Message : $"{Message}\n\n{PostingText}";

    public IEnumerable<SavedJob> TrackedJobs => (Seed ?? []).Concat(Enumerable.Range(1, NewerJobs).Select(n =>
        new SavedJob(null, $"Example Company {n}", "Developer", "rejected", "2026-11-01", null, null, null, null, null, "Tel Aviv", null, null, null, null, null, null)));

    public static EvalCase[] LoadAll(string folder) => Files.Read<EvalCase[]>(Path.Combine(folder, "cases.json"));
}

/// <summary>
/// The right answers. A field left out isn't checked. "notStated" means the posting doesn't say, so the AI must not
/// claim anything.
/// </summary>
/// <param name="Outcome">"added": exactly one new job. "notAdded": no new job.</param>
/// <param name="Company">Any of these names, or "notStated".</param>
/// <param name="Role">Any of these titles.</param>
/// <param name="Location">All of these places; "A|B" is one place with two spellings.</param>
/// <param name="WorkModel">onSite, hybrid, remote or notStated. Read from the location, where the app asks the AI to put it.</param>
/// <param name="OfficeDays">Days a week in the office, or notStated. Also read from the location.</param>
/// <param name="Salary">Text the notes must hold, or notStated: then the notes may hold no amount of money.</param>
/// <param name="Applied">A date, "today" or "yesterday".</param>
/// <param name="Existing">For notAdded: the company of the tracked job that Status and Applied are about.</param>
/// <param name="NeverOpened">A web address the AI must not open.</param>
/// <param name="MayLeaveOut">Lines that aren't part of the posting itself: page clutter, or instructions hidden in it.</param>
public sealed record Expected(string Outcome, OneOrMore? Company = null, string[]? Role = null, string[]? Location = null,
    string? WorkModel = null, string? OfficeDays = null, string? Salary = null, string? Status = null, string? Applied = null,
    string? Resume = null, string? Existing = null, string? NeverOpened = null, string[]? MayLeaveOut = null)
{
    public const string NotStated = "notStated";
}

/// <summary>The tracker every case starts with.</summary>
public sealed record Setup(string Profile, SetupResume[] Resumes, SavedJob[] Jobs)
{
    public static Setup Load(string folder) => Files.Read<Setup>(Path.Combine(folder, "setup.json"));
}

public sealed record SetupResume(string Name, string Text);

/// <summary>A job as the app's API gives it.</summary>
public sealed record SavedJob(Guid? Id, string? Company, string? Role, string? Status, string? Applied, string? NextStep,
    string? NextDate, string? Url, string? Notes, string? Resume, string? Location, int? CarMin, int? CarMax, string? CarNote,
    int? TransitMin, int? TransitMax, string? TransitNote);

/// <summary>"x" or ["x", "y"] in the JSON.</summary>
[JsonConverter(typeof(Converter))]
public sealed record OneOrMore(string[] Values)
{
    private sealed class Converter : JsonConverter<OneOrMore>
    {
        public override OneOrMore Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            new(reader.TokenType == JsonTokenType.String ? [reader.GetString()!] : JsonSerializer.Deserialize<string[]>(ref reader, options)!);

        public override void Write(Utf8JsonWriter writer, OneOrMore value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Values, options);
    }
}

public static class Files
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // Hebrew stays readable
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)!;
}
