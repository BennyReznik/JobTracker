using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace JobTracker.Api.Profile;

/// <summary>
/// The user's resumes as plain text (say one for backend and one for full stack jobs), so the match percentage and
/// their AI app (get_resume tool) can say how well a job fits. Kept in data/resumes.json next to the database; they
/// never leave the computer unless an AI app reads them.
/// </summary>
public class ResumeStore(string dataDir)
{
    /// <summary>Longer resumes are cut, so a stray file can't flood the AI app.</summary>
    public const int MaxChars = 60_000;

    /// <summary>More would flood the AI app, which reads them all.</summary>
    public const int MaxResumes = 10;
    public const int MaxNameChars = 60;

    private readonly string _path = Path.Combine(dataDir, "resumes.json");
    /// <summary>Versions up to 1.8 kept a single resume here. It's the first of the list until something changes, so going back to an older version still finds it.</summary>
    private readonly string _oldPath = Path.Combine(dataDir, "resume.json");
    private static readonly Guid OldId = new("00000000-0000-0000-0000-000000000001");
    private readonly Lock _lock = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <param name="Name">What the user calls it, unique: "Backend". Jobs remember the resume that was sent by this name.</param>
    public record Resume(Guid Id, string Name, string FileName, DateTime SavedUtc, string Text);

    /// <summary>In the order they were added.</summary>
    public IReadOnlyList<Resume> All()
    {
        lock (_lock) return Read();
    }

    public Resume? Find(string? name) => All().FirstOrDefault(r => Same(r.Name, name));

    /// <summary>name: null for one made from the file's name.</summary>
    public Resume Add(string? name, string fileName, string text)
    {
        text = Tidy(text);
        fileName = Path.GetFileName(fileName.Trim()) is { Length: > 0 } f ? f : "Pasted text";
        lock (_lock)
        {
            var all = Read();
            if (all.Count >= MaxResumes) throw new InvalidDataException($"Job Tracker keeps up to {MaxResumes} resumes. Remove one first.");
            var resume = new Resume(Guid.NewGuid(),
                string.IsNullOrWhiteSpace(name) ? FreeName(all, Path.GetFileNameWithoutExtension(fileName)) : CheckedName(all, name, null),
                fileName, DateTime.UtcNow, text);
            Write([.. all, resume]);
            return resume;
        }
    }

    /// <summary>Changes what isn't null. Returns the resume before and after, or null when it doesn't exist.</summary>
    public (Resume Before, Resume After)? Update(Guid id, string? name, string? fileName, string? text)
    {
        if (text is not null) text = Tidy(text);
        lock (_lock)
        {
            var all = Read();
            var at = all.FindIndex(r => r.Id == id);
            if (at < 0) return null;
            var before = all[at];
            var after = before with
            {
                Name = name is null ? before.Name : CheckedName(all, name, id),
                FileName = fileName is null ? before.FileName : Path.GetFileName(fileName.Trim()),
                Text = text ?? before.Text,
                SavedUtc = text is null || text == before.Text ? before.SavedUtc : DateTime.UtcNow,
            };
            all[at] = after;
            Write(all);
            return (before, after);
        }
    }

    public void Remove(Guid id)
    {
        lock (_lock)
        {
            var all = Read();
            if (all.RemoveAll(r => r.Id == id) > 0) Write(all);
        }
    }

    private List<Resume> Read()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<List<Resume>>(File.ReadAllText(_path), Json) ?? [];
            if (File.Exists(_oldPath) && JsonSerializer.Deserialize<Resume>(File.ReadAllText(_oldPath), Json) is { } old && !string.IsNullOrWhiteSpace(old.Text))
                return [old with { Id = OldId, Name = FreeName([], Path.GetFileNameWithoutExtension(old.FileName)) }];
        }
        catch (JsonException)
        {
            // A damaged file reads as none.
        }
        return [];
    }

    private void Write(List<Resume> all)
    {
        // Through another file, so a crash halfway never leaves half a list.
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(all, Json));
        File.Move(_path + ".tmp", _path, overwrite: true);
        File.Delete(_oldPath);
    }

    private static bool Same(string a, string? b) => string.Equals(a, b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string CheckedName(List<Resume> all, string name, Guid? own)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidDataException("Give the resume a name, for example Backend.");
        if (name.Length > MaxNameChars) throw new InvalidDataException($"The name can be up to {MaxNameChars} characters.");
        if (all.Any(r => r.Id != own && Same(r.Name, name))) throw new InvalidDataException($"There is already a resume called \"{name}\".");
        return name;
    }

    private static string FreeName(List<Resume> all, string? wanted)
    {
        wanted = string.IsNullOrWhiteSpace(wanted) ? "Resume" : wanted.Trim();
        if (wanted.Length > MaxNameChars - 5) wanted = wanted[..(MaxNameChars - 5)].TrimEnd();
        var name = wanted;
        for (var n = 2; all.Any(r => Same(r.Name, name)); n++) name = $"{wanted} ({n})";
        return name;
    }

    private static string Tidy(string text)
    {
        text = Clean(text);
        if (text.Length == 0) throw new InvalidDataException("No text was found in the resume.");
        return text.Length > MaxChars ? text[..MaxChars] : text;
    }

    /// <summary>Reads the text out of a .pdf, .docx, .txt or .md file.</summary>
    public static string ExtractText(string fileName, Stream content)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        buffer.Position = 0;
        return ext switch
        {
            ".pdf" => FromPdf(buffer),
            ".docx" => FromDocx(buffer),
            ".txt" or ".md" or ".text" => new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true).ReadToEnd(),
            ".doc" => throw new InvalidDataException("Old Word files (.doc) can't be read. Save it as .docx or PDF, or paste the text."),
            _ => throw new InvalidDataException("Use a PDF, Word (.docx) or text file, or paste the text."),
        };
    }

    private static string FromPdf(Stream s)
    {
        try
        {
            using var pdf = PdfDocument.Open(s);
            var sb = new StringBuilder();
            foreach (var page in pdf.GetPages())
                sb.AppendLine(ContentOrderTextExtractor.GetText(page)).AppendLine();
            var text = sb.ToString();
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidDataException("This PDF has no text (it may be a scanned image). Paste the text instead.");
            return text;
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException("This PDF couldn't be read. Try a Word file, or paste the text.");
        }
    }

    private static string FromDocx(Stream s)
    {
        try
        {
            using var zip = new ZipArchive(s, ZipArchiveMode.Read);
            var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("This isn't a Word document.");
            using var xml = entry.Open();
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var doc = XDocument.Load(xml);
            var lines = doc.Descendants(w + "p").Select(p =>
                string.Concat(p.Descendants().Select(e =>
                    e.Name == w + "t" ? e.Value
                    : e.Name == w + "tab" ? "\t"
                    : e.Name == w + "br" ? "\n"
                    : "")));
            return string.Join("\n", lines);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidDataException("This Word file couldn't be read. Try a PDF, or paste the text.");
        }
    }

    /// <summary>Normalizes line ends and squeezes runs of blank lines and spaces.</summary>
    private static string Clean(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"[  ]{2,}", " ").TrimEnd());
        var sb = new StringBuilder();
        var blank = 0;
        foreach (var l in lines)
        {
            blank = l.Length == 0 ? blank + 1 : 0;
            if (blank <= 1) sb.Append(l).Append('\n');
        }
        return sb.ToString().Trim();
    }
}
