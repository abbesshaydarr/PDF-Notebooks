using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PDF_Notebooks.Services;

/// <summary>One rendered PDF page: page size in points and a JPEG image of the page with ink.</summary>
public sealed record PdfExportPage(
    double WidthPoints,
    double HeightPoints,
    int PixelWidth,
    int PixelHeight,
    byte[] JpegBytes);

/// <summary>
/// Writes a small PDF file where each page is one full-page JPEG image. Ink
/// strokes are already drawn into the image by the caller.
/// </summary>
public static class PdfExportService
{
    public static byte[] CreatePdf(IReadOnlyList<PdfExportPage> pages)
    {
        if (pages.Count == 0)
            throw new ArgumentException("A PDF needs at least one page.", nameof(pages));

        int objectCount = 2 + pages.Count * 3;
        var offsets = new long[objectCount + 1];

        using var output = new MemoryStream();

        void WriteAscii(string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }

        void BeginObject(int number)
        {
            offsets[number] = output.Position;
            WriteAscii($"{number} 0 obj\n");
        }

        void EndObject() => WriteAscii("\nendobj\n");

        WriteAscii("%PDF-1.4\n");
        output.Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3 }, 0, 4);
        WriteAscii("\n");

        BeginObject(1);
        WriteAscii("<< /Type /Catalog /Pages 2 0 R >>");
        EndObject();

        BeginObject(2);
        WriteAscii("<< /Type /Pages /Kids [");
        for (int i = 0; i < pages.Count; i++)
            WriteAscii($"{3 + i * 3} 0 R ");
        WriteAscii($"] /Count {pages.Count} >>");
        EndObject();

        for (int i = 0; i < pages.Count; i++)
        {
            PdfExportPage page = pages[i];
            int pageObject = 3 + i * 3;
            int contentObject = pageObject + 1;
            int imageObject = pageObject + 2;

            string width = Number(page.WidthPoints);
            string height = Number(page.HeightPoints);

            byte[] content = Encoding.ASCII.GetBytes(
                $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q\n");

            BeginObject(pageObject);
            WriteAscii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] " +
                       $"/Resources << /XObject << /Im0 {imageObject} 0 R >> >> " +
                       $"/Contents {contentObject} 0 R >>");
            EndObject();

            BeginObject(contentObject);
            WriteAscii($"<< /Length {content.Length} >>\nstream\n");
            output.Write(content, 0, content.Length);
            WriteAscii("endstream");
            EndObject();

            BeginObject(imageObject);
            WriteAscii($"<< /Type /XObject /Subtype /Image /Width {page.PixelWidth} /Height {page.PixelHeight} " +
                       $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {page.JpegBytes.Length} >>\nstream\n");
            output.Write(page.JpegBytes, 0, page.JpegBytes.Length);
            WriteAscii("\nendstream");
            EndObject();
        }

        long xrefPosition = output.Position;
        WriteAscii($"xref\n0 {objectCount + 1}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int number = 1; number <= objectCount; number++)
            WriteAscii($"{offsets[number].ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {objectCount + 1} /Root 1 0 R >>\nstartxref\n{xrefPosition}\n%%EOF\n");

        return output.ToArray();
    }

    private static string Number(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}
