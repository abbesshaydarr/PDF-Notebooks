using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PDF_Notebooks.Models;

namespace PDF_Notebooks.Services;

/// <summary>
/// Pure search matching, snippet formatting, and page-index mapping helpers.
/// </summary>
public static class SearchHelpers
{
    public static string BuildMetadataText(Notebook notebook, Section section, PdfItem pdf) =>
        $"{notebook.Name}\n{section.Name}\n{pdf.Title}\n{pdf.OriginalFileName}\n{pdf.Notes ?? string.Empty}";

    public static bool MatchesAll(string? text, string[] terms)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (string term in terms)
            if (!ContainsIgnoreCase(text, term)) return false;
        return true;
    }

    public static bool ContainsIgnoreCase(string? source, string query) =>
        !string.IsNullOrEmpty(source) && source.Contains(query, StringComparison.OrdinalIgnoreCase);

    public static string BuildSnippet(string text, string term)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return text.Length <= 160 ? text : text[..160].TrimEnd() + "…";

        int start = Math.Max(0, index - 55);
        int end = Math.Min(text.Length, index + term.Length + 95);
        if (start > 0)
        {
            int space = text.IndexOf(' ', start);
            if (space >= 0 && space < index) start = space + 1;
        }
        if (end < text.Length)
        {
            int space = text.LastIndexOf(' ', end);
            if (space > index + term.Length) end = space;
        }
        string snippet = text[start..end].Trim();
        return (start > 0 ? "…" : string.Empty) + snippet + (end < text.Length ? "…" : string.Empty);
    }

    public static async Task<Dictionary<int, int>> LoadSourceToDisplayPageMapAsync(PdfItem pdf)
    {
        var map = new Dictionary<int, int>();
        string path = StorageService.GetPdfFullPath(pdf.StoredFileName);
        if (!path.EndsWith(NoteboxService.FileExtension, StringComparison.OrdinalIgnoreCase))
            return map;
        try
        {
            NoteboxManifest manifest = await NoteboxService.ReadManifestAsync(path);
            for (int i = 0; i < manifest.Pages.Count; i++)
                map[manifest.Pages[i].SourcePageIndex] = i + 1;
        }
        catch
        {
            // Fall back to source page order.
        }
        return map;
    }
}
