using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #96: the request as one PDF, with its PDF and picture attachments added after the printout.</summary>
public sealed class PdfBundleTests
{
    private static byte[] Pdf(int pages)
    {
        using var doc = new PdfDocument();
        for (var i = 0; i < pages; i++) doc.AddPage();
        using var memory = new MemoryStream();
        doc.Save(memory, false);
        return memory.ToArray();
    }

    // A 2×1 red PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAADUlEQVR4nGP4z8AARAAI/gH/xp559wAAAABJRU5ErkJggg==");

    [Fact]
    public void Combine_AddsPdfPagesAndAPagePerPicture_AfterThePrintout()
    {
        Assert.True(PdfBundle.Opens("receipt.pdf", Pdf(2)));
        Assert.True(PdfBundle.Opens("photo.png", Png));
        var combined = PdfBundle.Combine(Pdf(1), new[] { ("receipt.pdf", Pdf(2)), ("photo.png", Png) });
        using var result = PdfReader.Open(new MemoryStream(combined), PdfDocumentOpenMode.Import);
        Assert.Equal(4, result.PageCount);
    }

    [Fact]
    public void OnlyPdfsAndPictures_ThatReallyOpen_AreAdded()
    {
        Assert.True(PdfBundle.CanAdd("Scan.PDF"));
        Assert.True(PdfBundle.CanAdd("photo.jpeg"));
        Assert.False(PdfBundle.CanAdd("budget.xlsx"));
        Assert.False(PdfBundle.CanAdd("letter.docx"));
        Assert.False(PdfBundle.Opens("broken.pdf", "not a pdf"u8.ToArray()));
        Assert.False(PdfBundle.Opens("broken.png", "not a picture"u8.ToArray()));
    }
}
