using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace JobTracker.Api.Profile;

/// <summary>
/// The user's resume as plain text, so their AI app can judge how well a job fits (get_resume tool).
/// Kept in data/resume.json next to the database; it never leaves the computer unless an AI app reads it.
/// </summary>
public class ResumeStore(string dataDir)
{
    /// <summary>Longer resumes are cut, so a stray file can't flood the AI app.</summary>
    public const int MaxChars = 60_000;

    private readonly string _path = Path.Combine(dataDir, "resume.json");
    private readonly Lock _lock = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public record Resume(string FileName, DateTime SavedUtc, string Text);

    public Resume? Get()
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return null;
            try
            {
                var r = JsonSerializer.Deserialize<Resume>(File.ReadAllText(_path), Json);
                return string.IsNullOrWhiteSpace(r?.Text) ? null : r;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    public Resume Set(string fileName, string text)
    {
        text = Clean(text);
        if (text.Length == 0) throw new InvalidDataException("No text was found in the resume.");
        if (text.Length > MaxChars) text = text[..MaxChars];
        var resume = new Resume(Path.GetFileName(fileName.Trim()) is { Length: > 0 } f ? f : "Pasted text", DateTime.UtcNow, text);
        lock (_lock) File.WriteAllText(_path, JsonSerializer.Serialize(resume, Json));
        return resume;
    }

    public void Clear()
    {
        lock (_lock) File.Delete(_path);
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
