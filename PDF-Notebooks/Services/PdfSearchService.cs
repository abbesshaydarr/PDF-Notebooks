using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PDF_Notebooks.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace PDF_Notebooks.Services;

/// <summary>
/// Extracts and caches the text of every PDF page for full-text search.
/// Text is kept in AppData/SearchIndex, one JSON file per PDF entry.
/// </summary>
public static class PdfSearchService
{
    private sealed class PageTextCache
    {
        public string StoredFileName { get; set; } = string.Empty;
        public List<string> Pages { get; set; } = new();
    }

    private static readonly Dictionary<string, PageTextCache> Cache = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };
    private static readonly SemaphoreSlim IndexGate = new(1, 1);

    /// <summary>Returns the text of each source PDF page, in source page order.</summary>
    public static async Task<IReadOnlyList<string>> GetPageTextsAsync(PdfItem pdf, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(pdf.StoredFileName))
            return Array.Empty<string>();

        lock (Cache)
        {
            if (Cache.TryGetValue(pdf.Id, out var cached) &&
                string.Equals(cached.StoredFileName, pdf.StoredFileName, StringComparison.Ordinal))
                return cached.Pages;
        }

        await IndexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(pdf.Id, out var cached) &&
                    string.Equals(cached.StoredFileName, pdf.StoredFileName, StringComparison.Ordinal))
                    return cached.Pages;
            }

            string indexPath = GetIndexPath(pdf.Id);
            PageTextCache? disk = await TryLoadFromDiskAsync(indexPath, pdf.StoredFileName, cancellationToken).ConfigureAwait(false);
            if (disk is not null)
            {
                lock (Cache) Cache[pdf.Id] = disk;
                return disk.Pages;
            }

            List<string> pages;
            try
            {
                byte[] pdfBytes = await LoadPdfBytesAsync(pdf.StoredFileName, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                pages = await Task.Run(() => ExtractPageTexts(pdfBytes, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A damaged or protected PDF has no searchable text. Keep an empty
                // index in memory so the same file is not retried on every search.
                var failed = new PageTextCache { StoredFileName = pdf.StoredFileName };
                lock (Cache) Cache[pdf.Id] = failed;
                return failed.Pages;
            }

            var index = new PageTextCache
            {
                StoredFileName = pdf.StoredFileName,
                Pages = pages
            };
            lock (Cache) Cache[pdf.Id] = index;
            await TrySaveToDiskAsync(indexPath, index, cancellationToken).ConfigureAwait(false);
            return index.Pages;
        }
        finally
        {
            IndexGate.Release();
        }
    }

    /// <summary>Removes the cached text for one PDF entry.</summary>
    public static void DeleteIndex(string pdfId)
    {
        lock (Cache) Cache.Remove(pdfId);
        try
        {
            string path = GetIndexPath(pdfId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A leftover index file is harmless.
        }
    }

    private static string GetIndexPath(string pdfId)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            pdfId = pdfId.Replace(invalid, '_');
        return Path.Combine(StorageService.SearchIndexFolderPath, pdfId + ".json");
    }

    private static async Task<PageTextCache?> TryLoadFromDiskAsync(string path, string storedFileName, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return null;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
            var cache = await JsonSerializer.DeserializeAsync<PageTextCache>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (cache is not null && string.Equals(cache.StoredFileName, storedFileName, StringComparison.Ordinal))
                return cache;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // A bad cache file is rebuilt from the PDF.
        }
        return null;
    }

    private static async Task TrySaveToDiskAsync(string path, PageTextCache index, CancellationToken cancellationToken)
    {
        string tmpPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(StorageService.SearchIndexFolderPath);
            await using (var stream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, useAsync: true))
                await JsonSerializer.SerializeAsync(stream, index, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmpPath, path);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Search still works when the cache cannot be written.
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
            catch
            {
                // Leftover temp file is harmless.
            }
        }
    }

    private static async Task<byte[]> LoadPdfBytesAsync(string storedFileName, CancellationToken cancellationToken)
    {
        string fullPath = StorageService.GetPdfFullPath(storedFileName);
        if (fullPath.EndsWith(NoteboxService.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            var package = await NoteboxService.ReadPackageAsync(fullPath).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return package.PdfBytes;
        }
        return await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
    }

    private static List<string> ExtractPageTexts(byte[] pdfBytes, CancellationToken cancellationToken)
    {
        var pages = new List<string>();
        using PdfDocument document = PdfDocument.Open(pdfBytes);
        foreach (var page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text;
            try
            {
                text = ContentOrderTextExtractor.GetText(page);
            }
            catch
            {
                text = page.Text ?? string.Empty;
            }
            pages.Add(NormalizeWhitespace(text));
        }
        return pages;
    }

    /// <summary>Collapses line breaks and runs of spaces so matches can span lines.</summary>
    public static string NormalizeWhitespace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var builder = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(c);
        }
        return builder.ToString();
    }
}
