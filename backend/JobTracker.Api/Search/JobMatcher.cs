using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using JobTracker.Api.Models;
using JobTracker.Api.Profile;

namespace JobTracker.Api.Search;

/// <summary>
/// How well a job fits the resume. Percent is null when it can't be said, and Why says why: "noResume",
/// "noDescription" (the board's list has none) or "fewSkills" (too few known skills in the posting).
/// </summary>
/// <param name="Resume">Which resume this is about; null when there is only one.</param>
/// <param name="Sent">The job says this resume was sent, so it's used even when another fits better.</param>
/// <param name="Resumes">The percentage of each resume, best first; empty when there is only one.</param>
public record JobMatch(int? Percent, IReadOnlyList<string> Have, IReadOnlyList<string> Missing, string? Why,
    string? Resume = null, bool Sent = false, IReadOnlyList<ResumePercent>? Resumes = null)
{
    public IReadOnlyList<ResumePercent> Resumes { get; init; } = Resumes ?? [];
}

public record ResumePercent(string Name, int Percent);

/// <summary>
/// Estimates how well a job fits the resume, on this computer and without AI: the part of the job's skills
/// that the resume names, lowered when the job's title is another kind of work than the resume shows. It can't judge
/// years, office days or how deep the experience goes; "Check fit" asks the user's AI for that.
/// </summary>
public sealed partial class JobMatcher(ResumeStore resumes)
{
    /// <summary>With fewer skills than this in a posting, a percentage would say nothing.</summary>
    public const int FewestSkills = 3;

    /// <summary>What a job asks for: one skill, or several of which one is enough ("Java, Go or C#").</summary>
    private record Need(string[] AnyOf, double Weight);
    private record JobText(string Role, int TextHash, Need[] Needs, HashSet<string> Title);

    // Reading the skills of thousands of postings takes a moment, so it's done once for each text.
    private readonly ConcurrentDictionary<Guid, JobText> _read = new();

    /// <summary>The matcher for the resumes as they are now; use one for a whole list.</summary>
    public ForResumes Now() => new(this, resumes.All());

    /// <summary>Compares jobs with every resume; a job's match is that of the resume that fits it best.</summary>
    public sealed class ForResumes
    {
        private readonly JobMatcher _matcher;
        private readonly ForResume[] _resumes;

        internal ForResumes(JobMatcher matcher, IReadOnlyList<ResumeStore.Resume> resumes)
        {
            _matcher = matcher;
            _resumes = resumes.Select(r => new ForResume(r.Name, r.Text)).ToArray();
        }

        public bool HasResume => _resumes.Length > 0;
        public IEnumerable<string> Names => _resumes.Select(r => r.Name);

        public JobMatch Match(FoundJob job) => Match(job.Id, job.Role, job.Description);

        /// <param name="id">The job's own, so its text is read only once.</param>
        /// <param name="sent">The resume the user sent to this job: the match is that one's, if it's still there.</param>
        public JobMatch Match(Guid id, string role, string? description, string? sent = null)
        {
            if (!HasResume) return new(null, [], [], "noResume");
            if (string.IsNullOrWhiteSpace(description)) return new(null, [], [], "noDescription");
            var text = _matcher.Read(id, role, description);
            if (_resumes.Length == 1) return _resumes[0].Match(text);

            // The sort keeps the order they were added in for equal ones.
            var matches = _resumes.Select(r => (r.Name, Match: r.Match(text)))
                .OrderByDescending(m => m.Match.Percent ?? m.Match.Have.Count).ToList();
            var sentAt = sent is null ? -1 : matches.FindIndex(m => string.Equals(m.Name, sent, StringComparison.OrdinalIgnoreCase));
            var used = matches[Math.Max(sentAt, 0)];
            return used.Match with
            {
                Resume = used.Name,
                Sent = sentAt >= 0,
                Resumes = matches.Where(m => m.Match.Percent is not null).Select(m => new ResumePercent(m.Name, m.Match.Percent!.Value)).ToList(),
            };
        }
    }

    private sealed class ForResume
    {
        private readonly HashSet<string> _skills;
        private readonly HashSet<string> _words;

        public ForResume(string name, string text)
        {
            Name = name;
            _skills = Skills.InResume(text);
            _words = Words(text);
            if (_words.Contains("fullstack")) _words.UnionWith(["backend", "frontend"]);
        }

        public string Name { get; }

        public JobMatch Match(JobText text)
        {
            var have = text.Needs.Where(n => n.AnyOf.Any(_skills.Contains)).ToList();
            var missing = text.Needs.Except(have).OrderByDescending(n => n.Weight).Select(n => string.Join(" or ", n.AnyOf)).ToList();
            var known = have.OrderByDescending(n => n.Weight).SelectMany(n => n.AnyOf.Where(_skills.Contains)).Distinct().ToList();
            if (text.Needs.Length < FewestSkills) return new(null, known, missing, "fewSkills");

            var skills = have.Sum(n => n.Weight) / text.Needs.Sum(n => n.Weight);
            var title = text.Title.Count == 0 ? 1 : (double)text.Title.Count(_words.Contains) / text.Title.Count;
            return new((int)Math.Round(100 * skills * (0.4 + 0.6 * title)), known, missing, null);
        }
    }

    private JobText Read(Guid id, string role, string description)
    {
        var hash = description.GetHashCode();
        if (_read.TryGetValue(id, out var read) && read.Role == role && read.TextHash == hash) return read;
        if (_read.Count > 50_000) _read.Clear();
        return _read[id] = new(role, hash, Needs(role, description), TitleWords(role));
    }

    /// <summary>The skills a posting asks for. One in the title counts double, a nice-to-have counts half.</summary>
    private static Need[] Needs(string role, string description)
    {
        var single = new Dictionary<string, double>();
        var groups = new Dictionary<string, (string[] AnyOf, double Weight)>();
        foreach (var skill in Skills.In(role)) single[skill] = 2;

        var optionalPart = false;
        foreach (var line in description.Split('\n'))
        {
            if (line.Length < 80 && Optional().IsMatch(line)) optionalPart = true;
            else if (line.Length is > 0 and < 60 && (line.EndsWith(':') || Heading().IsMatch(line))) optionalPart = false;
            foreach (var sentence in SentenceEnd().Split(line))
            {
                var skills = Skills.In(sentence);
                if (skills.Count == 0) continue;
                var weight = optionalPart || Optional().IsMatch(sentence) ? 0.5 : 1;
                if (skills.Count > 1 && Alternatives().IsMatch(sentence))
                    foreach (var kind in skills.GroupBy(Skills.KindOf).Where(g => g.Key is not (Skills.Kind.Other or Skills.Kind.Office) && g.Count() > 1))
                    {
                        var anyOf = kind.Order().ToArray();
                        var key = string.Join("|", anyOf);
                        groups[key] = (anyOf, Math.Max(weight, groups.GetValueOrDefault(key).Weight));
                        skills.ExceptWith(anyOf);
                    }
                foreach (var skill in skills) single[skill] = Math.Max(weight, single.GetValueOrDefault(skill));
            }
        }
        // A technical posting also names office skills in passing ("we sell to SAP customers", "our recruiting team").
        if (single.Keys.Count(s => Skills.KindOf(s) != Skills.Kind.Office) + groups.Count >= FewestSkills)
            foreach (var (skill, weight) in single)
                if (weight < 2 && Skills.KindOf(skill) == Skills.Kind.Office) single.Remove(skill);

        return single.Select(s => new Need([s.Key], s.Value))
            // "C# or Java" when C# is also asked for by itself: already counted.
            .Concat(groups.Values.Where(g => !g.AnyOf.Any(single.ContainsKey)).Select(g => new Need(g.AnyOf, g.Weight)))
            .ToArray();
    }

    /// <summary>The words of a title that say what work it is: "Senior Backend Engineer, Payments" -> backend, developer.</summary>
    private static HashSet<string> TitleWords(string role)
    {
        var words = Words(TitleEnd().Split(role)[0]);
        return words.Count > 0 ? words : Words(role);
    }

    private static HashSet<string> Words(string text)
    {
        var t = BackEnd().Replace(text.ToLowerInvariant(), "$1end");
        t = FullStack().Replace(t, "fullstack");
        t = Programmer().Replace(t, "developer");
        return Word().Matches(t).Select(m => m.Value).Where(w => !Ignored.Contains(w)).ToHashSet();
    }

    private static readonly HashSet<string> Ignored =
        ["senior", "sr", "junior", "jr", "mid", "level", "lead", "staff", "principal", "experienced", "expert", "ii", "iii", "iv", "and", "or", "of", "the", "for", "in", "at", "to", "with", "software"];

    [GeneratedRegex(@"\b(?:nice[- ]to[- ]haves?|advantages?|a plus|bonus|preferred|big plus)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Optional();

    [GeneratedRegex(@"\b(?:requirements?|qualifications|responsibilities|about|benefits|you(?:'ll|’ll)?|we|who|what|why|how)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Heading();

    [GeneratedRegex(@"\b(?:or(?! (?:more|higher|equivalent|above|related))|one of|similar|such as|like)\b|\be\.g\.", RegexOptions.IgnoreCase)]
    private static partial Regex Alternatives();

    [GeneratedRegex(@"(?<=[.;!?])\s+(?<!e\.g\.\s+)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\s[-–—|]\s|[,(|:\[]")]
    private static partial Regex TitleEnd();

    [GeneratedRegex(@"\b(back|front)[- ]end\b")]
    private static partial Regex BackEnd();

    [GeneratedRegex(@"\bfull[- ]?stack\b")]
    private static partial Regex FullStack();

    [GeneratedRegex(@"\b(?:engineer|engineering|engineers|developers|development|programmer)\b")]
    private static partial Regex Programmer();

    [GeneratedRegex(@"[\p{L}][\p{L}\p{N}+#]*")]
    private static partial Regex Word();
}
