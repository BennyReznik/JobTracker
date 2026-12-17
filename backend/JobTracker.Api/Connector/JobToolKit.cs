using System.Globalization;
using System.Text.Json;
using JobTracker.Api.Data;
using JobTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Api.Connector;

/// <summary>
/// Job tools used by the MCP connector, so every AI app
/// fills jobs the same way.
/// </summary>
public static class JobToolKit
{
    /// <summary>How to fill each field. Part of the connector instructions.</summary>
    public const string FieldGuide = """
        Filling the fields:
        - status: "wishlist" for a job the user is only considering; "applied" only if they say they applied.
        - applied: the date they applied (yyyy-MM-dd), only if they applied.
        - resume: the name of the resume they sent (get_profile lists them), only if they said which one; don't guess.
        - url: the posting link, if you have one.
        - location: city and, if known, the address and work arrangement (remote, hybrid with N office days, on-site).
        - carMin/carMax/transitMin/transitMax (minutes) with short carNote/transitNote: only when the user's profile says where they live. They are estimates; say so in the notes.
        - notes: plain text in short paragraphs: what the company does, the role, key requirements, pay and benefits if stated, and questions worth asking. If the profile lists the user's skills, add a short "Fit:" line with matches and gaps. Don't invent facts; write "not stated" where it matters.
        """;

    /// <summary>Readable JSON for the AI: camelCase, and non-English text kept as is (not \uXXXX escapes).</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static async Task<string> ListJobsJson(AppDbContext db, string? query, CancellationToken ct)
    {
        var jobs = await db.Jobs.AsNoTracking().OrderByDescending(j => j.UpdatedUtc).ToListAsync(ct);
        var q = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var hits = jobs
            .Where(j => q is null
                || j.Company.Contains(q, StringComparison.OrdinalIgnoreCase)
                || j.Role.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (j.Location ?? "").Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(100)
            .Select(j => new
            {
                j.Id,
                j.Company,
                j.Role,
                Status = j.Status.ToString().ToLowerInvariant(),
                j.Applied,
                j.Resume,
                j.Location,
            });
        return JsonSerializer.Serialize(hits, Json);
    }

    public static async Task<Job?> FindJob(AppDbContext db, string? id, CancellationToken ct, bool track = false)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        var query = track ? db.Jobs : db.Jobs.AsNoTracking();
        return await query.FirstOrDefaultAsync(j => j.Id == guid, ct);
    }

    /// <summary>
    /// Start from an existing job (or an empty one) and apply the fields given.
    /// A key that is present but empty clears the field; "notesAppend" adds a line to the notes.
    /// Throws FormatException with a message for the AI when a value is invalid.
    /// </summary>
    public static JobInput Merge(Job? job, IReadOnlyDictionary<string, JsonElement> i, out string[] changed)
    {
        var changes = new List<string>();
        string? S(string key, string? current)
        {
            if (!i.ContainsKey(key)) return current;
            var v = Str(i, key);
            if (v != current) changes.Add(key);
            return v;
        }
        int? N(string key, int? current)
        {
            if (!i.TryGetValue(key, out var e)) return current;
            int? v = e.ValueKind == JsonValueKind.Number ? e.GetInt32() : int.TryParse(e.ToString(), out var n) ? n : null;
            if (v != current) changes.Add(key);
            return v;
        }
        DateOnly? D(string key, DateOnly? current)
        {
            if (!i.ContainsKey(key)) return current;
            var s = Str(i, key);
            DateOnly? v = s is null ? null
                : DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
                : throw new FormatException($"{key} must be a date like 2026-01-31.");
            if (v != current) changes.Add(key);
            return v;
        }

        var status = job?.Status ?? JobStatus.Wishlist;
        if (Str(i, "status") is { } st)
        {
            if (!Enum.TryParse<JobStatus>(st, ignoreCase: true, out var parsed))
                throw new FormatException("status must be one of wishlist, applied, interviewing, offer, rejected, withdrawn, skipped.");
            if (parsed != status) changes.Add("status");
            status = parsed;
        }

        var notes = S("notes", job?.Notes);
        if (Str(i, "notesAppend") is { } append)
        {
            notes = string.IsNullOrWhiteSpace(notes) ? append : notes.TrimEnd() + "\n" + append;
            changes.Add("notes");
        }

        var result = new JobInput(
            Company: S("company", job?.Company),
            Role: S("role", job?.Role),
            Status: status,
            Applied: D("applied", job?.Applied),
            NextStep: S("nextStep", job?.NextStep),
            NextDate: D("nextDate", job?.NextDate),
            Url: S("url", job?.Url),
            Notes: notes,
            Location: S("location", job?.Location),
            CarMin: N("carMin", job?.CarMin),
            CarMax: N("carMax", job?.CarMax),
            CarNote: S("carNote", job?.CarNote),
            TransitMin: N("transitMin", job?.TransitMin),
            TransitMax: N("transitMax", job?.TransitMax),
            TransitNote: S("transitNote", job?.TransitNote),
            Resume: S("resume", job?.Resume));

        changed = changes.Distinct().ToArray();
        return result;
    }

    public static string? Str(IReadOnlyDictionary<string, JsonElement> i, string key) =>
        i.TryGetValue(key, out var e) && e.ValueKind != JsonValueKind.Null
            ? (e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString()) is { Length: > 0 } s ? s.Trim() : null
            : null;
}
