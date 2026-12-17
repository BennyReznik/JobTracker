using System.IO.Compression;
using System.Text;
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
        new ResumeStore(_dir.Path).Add(null, "Backend.txt", "Dana   Example  \r\n\r\n\r\n\r\nC#\t\t.NET\r\n");
        var r = Assert.Single(new ResumeStore(_dir.Path).All());
        Assert.Equal(("Backend", "Backend.txt"), (r.Name, r.FileName));
        Assert.Equal("Dana Example\n\nC#\t\t.NET", r.Text);
    }

    [Fact]
    public void Keeps_several_in_the_order_they_were_added_each_with_its_own_name()
    {
        var store = new ResumeStore(_dir.Path);
        store.Add(null, "cv.pdf", "one");
        store.Add(null, "CV.docx", "two");
        store.Add("Full stack", "cv.pdf", "three");
        Assert.Equal(["cv", "CV (2)", "Full stack"], store.All().Select(r => r.Name));
        Assert.Equal("three", store.Find(" full STACK ")?.Text);
        Assert.Null(store.Find("other"));
        Assert.Null(store.Find(null));
    }

    [Fact]
    public void Only_the_file_name_is_kept_not_the_path()
    {
        var store = new ResumeStore(_dir.Path);
        Assert.Equal("cv.txt", store.Add(null, Path.Combine("C:", "Users", "me", "cv.txt"), "text").FileName);
        Assert.Equal("Pasted text", store.Add(null, "   ", "text").FileName);
    }

    [Fact]
    public void Empty_text_is_refused()
    {
        var store = new ResumeStore(_dir.Path);
        Assert.Throws<InvalidDataException>(() => store.Add(null, "resume.txt", " \n\t "));
        Assert.Empty(store.All());
    }

    [Fact]
    public void Very_long_text_is_cut()
    {
        var saved = new ResumeStore(_dir.Path).Add(null, "big.txt", new string('a', ResumeStore.MaxChars + 500));
        Assert.Equal(ResumeStore.MaxChars, saved.Text.Length);
    }

    [Fact]
    public void A_change_keeps_the_rest_and_a_name_can_be_used_only_once()
    {
        var store = new ResumeStore(_dir.Path);
        var first = store.Add("Backend", "a.pdf", "one");
        store.Add("Full stack", "b.pdf", "two");

        Assert.Throws<InvalidDataException>(() => store.Update(first.Id, "full stack", null, null));
        Assert.Throws<InvalidDataException>(() => store.Update(first.Id, "  ", null, null));
        Assert.Null(store.Update(Guid.NewGuid(), "x", null, null));

        var renamed = store.Update(first.Id, "BACKEND", null, null)!.Value;
        Assert.Equal(("Backend", "BACKEND", "one"), (renamed.Before.Name, renamed.After.Name, renamed.After.Text));
        var replaced = store.Update(first.Id, null, "new.pdf", "three")!.Value.After;
        Assert.Equal(("BACKEND", "new.pdf", "three"), (replaced.Name, replaced.FileName, replaced.Text));
        Assert.Equal(["BACKEND", "Full stack"], store.All().Select(r => r.Name));
    }

    [Fact]
    public void There_is_a_limit()
    {
        var store = new ResumeStore(_dir.Path);
        for (var i = 0; i < ResumeStore.MaxResumes; i++) store.Add(null, "cv.txt", "text");
        Assert.Contains("Remove one first", Assert.Throws<InvalidDataException>(() => store.Add(null, "cv.txt", "text")).Message);
    }

    [Fact]
    public void A_damaged_file_reads_as_none()
    {
        File.WriteAllText(_dir.File("resumes.json"), "{ not json");
        Assert.Empty(new ResumeStore(_dir.Path).All());
    }

    private void SavedByVersion1_8() =>
        File.WriteAllText(_dir.File("resume.json"), """{ "fileName": "Dana Example.pdf", "savedUtc": "2026-11-01T10:00:00Z", "text": "C# developer" }""");

    [Fact]
    public void The_single_resume_of_an_older_version_is_the_first()
    {
        SavedByVersion1_8();
        var store = new ResumeStore(_dir.Path);
        var old = Assert.Single(store.All());
        Assert.Equal(("Dana Example", "C# developer"), (old.Name, old.Text));
        // Nothing changed yet, so the older version would still find it.
        Assert.True(File.Exists(_dir.File("resume.json")));

        store.Update(old.Id, "Backend", null, null);
        store.Add("Full stack", "b.pdf", "two");
        Assert.Equal(["Backend", "Full stack"], new ResumeStore(_dir.Path).All().Select(r => r.Name));
        Assert.False(File.Exists(_dir.File("resume.json")));
    }

    [Fact]
    public void Removing_the_resume_of_an_older_version_removes_it_for_good()
    {
        SavedByVersion1_8();
        var store = new ResumeStore(_dir.Path);
        store.Remove(store.All()[0].Id);
        Assert.Empty(new ResumeStore(_dir.Path).All());
        Assert.False(File.Exists(_dir.File("resume.json")));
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
