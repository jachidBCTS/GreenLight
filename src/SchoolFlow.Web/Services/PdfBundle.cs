using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #96: one PDF of a finished request — its memos and printout (made by the server's Edge), then the request's
/// PDF and picture attachments, each picture on a page of its own. Word, Excel and other files cannot be added; the
/// printout lists them by name.
/// </summary>
public static class PdfBundle
{
    /// <summary>Letter size, in points, with a half-inch margin round a picture.</summary>
    private const double PageWidth = 612, PageHeight = 792, Margin = 36;

    /// <summary>Kinds of file that can be added to the PDF.</summary>
    public static bool CanAdd(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".pdf" or ".png" or ".jpg" or ".jpeg";

    private static bool IsPdf(string fileName) => Path.GetExtension(fileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this file can really be added (not damaged, not password-protected).</summary>
    public static bool Opens(string fileName, byte[] bytes)
    {
        try
        {
            if (IsPdf(fileName))
            {
                using var pdf = PdfReader.Open(new MemoryStream(bytes, writable: false), PdfDocumentOpenMode.Import);
                return pdf.PageCount > 0;
            }
            using var image = XImage.FromStream(new MemoryStream(bytes, writable: false));
            return image.PixelWidth > 0 && image.PixelHeight > 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>The printout, followed by each file (all of them must have passed <see cref="Opens"/>).</summary>
    public static byte[] Combine(byte[] printout, IEnumerable<(string Name, byte[] Bytes)> files)
    {
        using var output = new PdfDocument();
        AddPages(output, printout);
        foreach (var (name, bytes) in files)
        {
            if (IsPdf(name)) { AddPages(output, bytes); continue; }
            using var image = XImage.FromStream(new MemoryStream(bytes, writable: false));
            var page = output.AddPage();
            page.Width = XUnit.FromPoint(PageWidth);
            page.Height = XUnit.FromPoint(PageHeight);
            var scale = Math.Min(1, Math.Min((PageWidth - 2 * Margin) / image.PointWidth, (PageHeight - 2 * Margin) / image.PointHeight));
            var (w, h) = (image.PointWidth * scale, image.PointHeight * scale);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(image, (PageWidth - w) / 2, Margin, w, h);
        }
        using var result = new MemoryStream();
        output.Save(result, closeStream: false);
        return result.ToArray();
    }

    private static void AddPages(PdfDocument output, byte[] pdf)
    {
        using var source = PdfReader.Open(new MemoryStream(pdf, writable: false), PdfDocumentOpenMode.Import);
        foreach (var page in source.Pages) output.AddPage(page);
    }
}
