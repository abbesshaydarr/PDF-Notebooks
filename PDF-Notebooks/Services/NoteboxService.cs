using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Tasks;
using PDF_Notebooks.Models;

namespace PDF_Notebooks.Services;

/// <summary>
/// Reads and writes .notebox packages. A package is a zip file that holds:
///   manifest.json   page order, page sizes, canvas positions (NoteboxManifest)
///   document.pdf    the original PDF bytes, kept unchanged
/// </summary>
public static class NoteboxService
{
    public const string FileExtension = ".notebox";
    private const string ManifestEntryName = "manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public sealed record NoteboxPackage(NoteboxManifest Manifest, byte[] PdfBytes);

    /// <summary>Creates a .notebox package from a PDF file.</summary>
    public static async Task CreatePackageAsync(string sourcePdfFullPath, string destFullPath, NoteboxCanvas? canvas = null)
    {
        string? folder = Path.GetDirectoryName(destFullPath);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        string tmpPath = destFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var manifest = new NoteboxManifest();
                if (canvas is not null) manifest.Canvas = canvas;

                var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using (var manifestStream = manifestEntry.Open())
                    await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions);

                // The PDF is already compressed, so store it without extra compression.
                var pdfEntry = zip.CreateEntry("document.pdf", CompressionLevel.NoCompression);
                using (var pdfDestination = pdfEntry.Open())
                using (var pdfSource = new FileStream(sourcePdfFullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                    await pdfSource.CopyToAsync(pdfDestination);
            }

            File.Move(tmpPath, destFullPath, overwrite: true);
        }
        finally
        {
            TryDelete(tmpPath);
        }
    }

    /// <summary>Reads the manifest and the PDF bytes from a .notebox package.</summary>
    public static async Task<NoteboxPackage> ReadPackageAsync(string packageFullPath)
    {
        var manifest = new NoteboxManifest();
        byte[]? pdfBytes = null;

        using var fs = new FileStream(packageFullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var manifestEntry = zip.GetEntry(ManifestEntryName);
        if (manifestEntry is not null)
        {
            using var manifestStream = manifestEntry.Open();
            var loaded = await JsonSerializer.DeserializeAsync<NoteboxManifest>(manifestStream, JsonOptions);
            if (loaded is not null) manifest = loaded;
        }

        var pdfEntry = zip.GetEntry(manifest.SourceFileName) ?? zip.GetEntry("document.pdf");
        if (pdfEntry is not null)
        {
            using var pdfStream = pdfEntry.Open();
            using var memory = new MemoryStream();
            await pdfStream.CopyToAsync(memory);
            pdfBytes = memory.ToArray();
        }

        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new FileNotFoundException("This .notebox package has no PDF source.");

        return new NoteboxPackage(manifest, pdfBytes);
    }

    /// <summary>Reads only the manifest from a .notebox package.</summary>
    public static async Task<NoteboxManifest> ReadManifestAsync(string packageFullPath)
    {
        using var fs = new FileStream(packageFullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var manifestEntry = zip.GetEntry(ManifestEntryName);
        if (manifestEntry is null) return new NoteboxManifest();

        using var manifestStream = manifestEntry.Open();
        return await JsonSerializer.DeserializeAsync<NoteboxManifest>(manifestStream, JsonOptions) ?? new NoteboxManifest();
    }

    /// <summary>Replaces manifest.json inside an existing .notebox package.</summary>
    public static async Task SaveManifestAsync(string packageFullPath, NoteboxManifest manifest)
    {
        string tmpPath = packageFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(packageFullPath, tmpPath, overwrite: true);

            using (var fs = new FileStream(tmpPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: false))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Update))
            {
                zip.GetEntry(ManifestEntryName)?.Delete();
                var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using var manifestStream = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions);
            }

            File.Move(tmpPath, packageFullPath, overwrite: true);
        }
        finally
        {
            TryDelete(tmpPath);
        }
    }

    /// <summary>
    /// Converts an old library entry that still points to a bare .pdf file
    /// into a .notebox package. Returns the stored file name to use.
    /// </summary>
    public static async Task<string> ConvertLegacyPdfAsync(string storedFileName)
    {
        if (storedFileName.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
            return storedFileName;

        string sourcePath = StorageService.GetPdfFullPath(storedFileName);
        if (!File.Exists(sourcePath))
            return storedFileName;

        string newName = Guid.NewGuid().ToString("N") + FileExtension;
        string newPath = StorageService.GetPdfFullPath(newName);
        await CreatePackageAsync(sourcePath, newPath);

        StorageService.DeletePdfFile(storedFileName);
        return newName;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A leftover temp file is harmless.
        }
    }
}
