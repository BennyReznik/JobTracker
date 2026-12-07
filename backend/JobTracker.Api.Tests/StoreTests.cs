using System.IO.Compression;
using System.Text;
using JobTracker.Api.Connector;
using JobTracker.Api.Profile;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

namespace JobTracker.Api.Tests;

public class ResumeStoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Reads_a_text_file()
    {
        var text = ResumeStore.ExtractText("resume.txt", Bytes("Dana Example\nC# and .NET"));
        Assert.Equal("Dana Example\nC# and .NET", text);
    }

    [Fact]
    public void Reads_a_Word_file()
    {
        var text = ResumeStore.ExtractText("resume.DOCX", Docx("Dana Example", "Senior Backend Engineer"));
        Assert.Contains("Dana Example", text);
        Assert.Contains("Senior Backend Engineer", text);
    }

    [Fact]
    public void Reads_a_PDF_file()
    {
        var text = ResumeStore.ExtractText("resume.pdf", Pdf("Dana Example C# .NET AWS"));
        Assert.Contains("Dana Example", text);
        Assert.Contains("AWS", text);
    }

    [Fact]
    public void A_broken_PDF_gets_a_clear_message()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ResumeStore.ExtractText("resume.pdf", Bytes("not a pdf")));
        Assert.Contains("PDF", ex.Message);
    }

    [Fact]
    public void A_broken_Word_file_gets_a_clear_message()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ResumeStore.ExtractText("resume.docx", Bytes("not a zip")));
        Assert.Contains("Word", ex.Message);
    }

    [Theory]
    [InlineData("resume.doc", ".docx")]
    [InlineData("resume.png", "PDF")]
    [InlineData("resume", "PDF")]
    public void Other_files_are_refused_with_advice(string fileName, string advice)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ResumeStore.ExtractText(fileName, Bytes("x")));
        Assert.Contains(advice, ex.Message);
    }

    [Fact]
    public void Saved_text_is_tidied_and_read_back()
    {
        var store = new ResumeStore(_dir.Path);
        store.Set("resume.txt", "Dana   Example  \r\n\r\n\r\n\r\nC#\t\t.NET\r\n");
        var r = store.Get();

        Assert.NotNull(r);
        Assert.Equal("resume.txt", r.FileName);
        Assert.Equal("Dana Example\n\nC#\t\t.NET", r.Text);
    }

    [Fact]
    public void Only_the_file_name_is_kept_not_the_path()
    {
        var store = new ResumeStore(_dir.Path);
        Assert.Equal("cv.txt", store.Set(Path.Combine("C:", "Users", "me", "cv.txt"), "text").FileName);
        Assert.Equal("Pasted text", store.Set("   ", "text").FileName);
    }

    [Fact]
    public void Empty_text_is_refused()
    {
        var store = new ResumeStore(_dir.Path);
        Assert.Throws<InvalidDataException>(() => store.Set("resume.txt", " \n\t "));
        Assert.Null(store.Get());
    }

    [Fact]
    public void Very_long_text_is_cut()
    {
        var store = new ResumeStore(_dir.Path);
        var saved = store.Set("big.txt", new string('a', ResumeStore.MaxChars + 500));
        Assert.Equal(ResumeStore.MaxChars, saved.Text.Length);
    }

    [Fact]
    public void Clear_removes_it_and_a_damaged_file_reads_as_none()
    {
        var store = new ResumeStore(_dir.Path);
        store.Set("resume.txt", "text");
        store.Clear();
        Assert.Null(store.Get());

        File.WriteAllText(_dir.File("resume.json"), "{ not json");
        Assert.Null(store.Get());
    }

    private static MemoryStream Docx(params string[] paragraphs)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var body = string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t>{p}</w:t></w:r></w:p>"));
            using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            w.Write($"""<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}</w:body></w:document>""");
        }
        ms.Position = 0;
        return ms;
    }

    private static MemoryStream Pdf(string text)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText(text, 12, new PdfPoint(40, 750), font);
        return new MemoryStream(builder.Build());
    }
}

public class ProfileStoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Saves_trimmed_text_and_clears_blank_text()
    {
        var store = new ProfileStore(_dir.Path);
        Assert.Equal("", store.Get());

        store.Set("  I live in Springfield.  ");
        Assert.Equal("I live in Springfield.", new ProfileStore(_dir.Path).Get());

        store.Set("   ");
        Assert.Equal("", store.Get());
    }

    [Fact]
    public void The_old_settings_file_is_deleted_but_its_profile_is_kept()
    {
        File.WriteAllText(_dir.File("ai-settings.json"), """{ "apiKey": "sk-test", "model": "x", "profile": "I live in Springfield." }""");

        var store = new ProfileStore(_dir.Path);

        Assert.True(store.RemovedOldSettings);
        Assert.False(File.Exists(_dir.File("ai-settings.json")));
        Assert.Equal("I live in Springfield.", store.Get());
    }

    [Fact]
    public void An_unreadable_old_settings_file_is_still_deleted()
    {
        File.WriteAllText(_dir.File("ai-settings.json"), "{ broken");
        var store = new ProfileStore(_dir.Path);
        Assert.True(store.RemovedOldSettings);
        Assert.False(File.Exists(_dir.File("ai-settings.json")));
    }
}

public class AiConnectionTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Remembers_the_first_use_only()
    {
        var connection = new AiConnection(_dir.Path);
        Assert.Null(connection.FirstUsedUtc);

        connection.MarkUsed();
        var first = connection.FirstUsedUtc;
        Assert.NotNull(first);

        // Another process (the "mcp" command) sees it too, and marking again keeps the first time.
        var other = new AiConnection(_dir.Path);
        other.MarkUsed();
        Assert.Equal(first, other.FirstUsedUtc);
    }
}
