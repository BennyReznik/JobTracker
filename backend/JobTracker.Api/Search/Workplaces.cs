using System.Text.RegularExpressions;
using JobTracker.Api.Models;

namespace JobTracker.Api.Search;

/// <summary>
/// Where a job is done: on-site, hybrid or remote. Some boards have a field for it; others (Greenhouse) only say it in
/// the location or the text. Only clear wording counts ("hybrid cloud" and "remote access" are about the work, not the
/// workplace); null when the posting doesn't say.
/// </summary>
public static partial class Workplaces
{
    public static Workplace? From(Workplace? stated, string? location, string? description)
    {
        var place = stated ?? Named(InLocation().Match(location ?? ""));
        if (place is null or Workplace.OnSite)
        {
            // Some companies leave their field on "onsite" and write "3 days in the office" in the text.
            var text = FromText(description);
            if (place is null || text == Workplace.Hybrid) place = text ?? place;
        }
        return place;
    }

    private static Workplace? FromText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        // LinkedIn's tag at the end of many postings: #LI-Hybrid.
        if (Named(LinkedInTag().Match(text)) is { } tag) return tag;
        // A line that is only about the place: "Hybrid", "Glilot (hybrid)", "Full time | Hybrid | Tokyo",
        // "Location: Tel Aviv - Hybrid, Full-time".
        foreach (var line in text.Split('\n'))
            if (line.Length <= 80 && (Named(OwnLine().Match(line)) ?? LineParts().Split(line).Select(p => Named(OwnPart().Match(p))).FirstOrDefault(p => p is not null)) is { } own)
                return own;
        if (HybridWords().IsMatch(text)) return Workplace.Hybrid;
        if (OnSiteWords().IsMatch(text)) return Workplace.OnSite;
        return RemoteWords().IsMatch(text) ? Workplace.Remote : null;
    }

    private static Workplace? Named(Match m) => !m.Success ? null : m.Groups[1].Value.ToLowerInvariant() switch
    {
        "hybrid" => Workplace.Hybrid,
        "remote" => Workplace.Remote,
        _ => Workplace.OnSite,
    };

    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\b(hybrid|remote|on-?site)\b", Any)]
    private static partial Regex InLocation();

    [GeneratedRegex(@"#LI-(hybrid|remote|on-?site)\b", Any)]
    private static partial Regex LinkedInTag();

    [GeneratedRegex(@"^(?:[^,]*\(|(?:location|workplace|work (?:model|mode|arrangement|type|setup))\b.*[-–—:,|(]\s*|\W*)(hybrid|remote|on-?site)\s*(?:\)|[,|·]\s*(?:full|part)[- ]time\b.*|\(.*\)\W*$|\W*$)", Any)]
    private static partial Regex OwnLine();

    [GeneratedRegex(@"\s*[|·•]\s*|\s+[-–—]\s+")]
    private static partial Regex LineParts();

    [GeneratedRegex(@"^\W*(hybrid|remote|on-?site)(?: on-?site)?\W*$", Any)]
    private static partial Regex OwnPart();

    // One to four days in the office, or from home.
    [GeneratedRegex(@"\bhybrid[- ](?:work(?:ing|place|style)?|model|role|position|job|schedule|office|arrangement|setup|policy)\b"
        + @"|\b(?:[1-4]|one|two|three|four)(?:\s?[-–]\s?[2-4])?\+?\s+days?\s*(?:(?:a|per|each|every|/)\s*week\s*)?(?:\w+\s+){0,2}(?:in|from|at)\s+(?:(?:the|our)\s+)?(?:\w+\s+)?(?:office|home)\b"
        + @"|\b(?:[1-4]|one|two|three|four)\s+days?\s+(?:in[- ]office|remote)\b"
        + @"|\bon-?site\b[^.\n]{0,40}\b(?:[1-4]|one|two|three|four)\s+days?\s+(?:a|per)\s+week\b"
        + @"|\bin-office presence (?:one|two|three|four|[1-4]) days\b", Any)]
    private static partial Regex HybridWords();

    [GeneratedRegex(@"\b(?:5|five)\s+days?\s*(?:(?:a|per|/)\s*week\s*)?(?:\w+\s+){0,2}(?:in|from|at)\s+(?:(?:the|our)\s+)?office\b"
        + @"|\b(?:fully|100%)\s+on-?site\b|\bon-?site\s+(?:role|position|job)\b", Any)]
    private static partial Regex OnSiteWords();

    [GeneratedRegex(@"\b(?:fully|100%|all)[- ]remote\b|\bremote[- ]first\b|\bremote\s+(?:role|position|job)\b|\b(?:roles?|positions?|jobs?)\s+(?:is|are)\s+(?:\w+\s+)?remote\b", Any)]
    private static partial Regex RemoteWords();
}
