using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using PDF_Notebooks.Models;

namespace PDF_Notebooks.Services;

/// <summary>
/// Owns all on-disk layout for the app.
///
/// Layout:
///
///   &lt;AppDir&gt;\AppData\                          (unpackaged run)
///   %LOCALAPPDATA%\Packages\&lt;Package&gt;\LocalState\AppData\   (installed MSIX package)
///       library.json          <- the full Notebook/Section/Pdf index (the "database")
///       Pdfs\                 <- flat folder of every COPIED pdf, named by Guid.pdf
///       Ink\                  <- freehand pencil strokes per PDF (one .json per PdfItem.Id)
///
/// An MSIX install lives in WindowsApps, which is read-only, so packaged runs
/// keep their data in the user's local app data folder instead.
///
/// IMPORTANT: Sections are never represented as folders. Only Notebooks and the
/// flat Pdfs store exist on disk; Section structure lives exclusively inside library.json.
/// </summary>
public static class StorageService
{
    private const string AppDataDirName = "AppData";
    private const string PdfsDirName = "Pdfs";
    private const string InkDirName = "Ink";
    private const string SearchIndexDirName = "SearchIndex";
    private const string PencilsFileName = "pencils.json";
    private const string LibraryFileName = "library.json";
    private const string LibraryBackupFileName = "library.json.bak";

    public static string BaseDir { get; } = AppContext.BaseDirectory;
    public static string AppDataFolderPath { get; } = ResolveAppDataFolderPath();

    private static string ResolveAppDataFolderPath()
    {
        try
        {
            // Throws when the app has no package identity (unpackaged run).
            if (Windows.ApplicationModel.Package.Current is not null)
            {
                string localFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                if (!string.IsNullOrEmpty(localFolder))
                    return Path.Combine(localFolder, AppDataDirName);
            }
        }
        catch
        {
            // Unpackaged run: fall through to the folder next to the .exe.
        }
        return Path.Combine(BaseDir, AppDataDirName);
    }
    public static string PdfsFolderPath { get; } = Path.Combine(AppDataFolderPath, PdfsDirName);
    public static string InkFolderPath { get; } = Path.Combine(AppDataFolderPath, InkDirName);
    public static string SearchIndexFolderPath { get; } = Path.Combine(AppDataFolderPath, SearchIndexDirName);
    public static string LibraryFilePath { get; } = Path.Combine(AppDataFolderPath, LibraryFileName);
    public static string LibraryBackupFilePath { get; } = Path.Combine(AppDataFolderPath, LibraryBackupFileName);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // Page changes can ask for a save while another save is still running.
    // Run library saves one at a time so two saves never use the same temp file.
    private static readonly System.Threading.SemaphoreSlim LibrarySaveLock = new(1, 1);

    public static void EnsureFoldersExist()
    {
        Directory.CreateDirectory(AppDataFolderPath);
        Directory.CreateDirectory(PdfsFolderPath);
        Directory.CreateDirectory(InkFolderPath);
        Directory.CreateDirectory(SearchIndexFolderPath);
    }

    public static string GetInkFilePath(string pdfId) => Path.Combine(InkFolderPath, pdfId + ".json");

    /// <summary>Saves the freehand ink strokes for one PDF entry.</summary>
    public static void SaveInkFile(string pdfId, string json)
    {
        WriteAllTextAtomic(GetInkFilePath(pdfId), json);
    }

    /// <summary>Returns the saved ink JSON for one PDF entry, or null if it has none.</summary>
    public static string? LoadInkFile(string pdfId)
    {
        string path = GetInkFilePath(pdfId);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>Deletes the saved ink file for one PDF entry, if it exists.</summary>
    public static void DeleteInkFile(string pdfId)
    {
        try
        {
            string path = GetInkFilePath(pdfId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Non-fatal: index update still proceeds even if the ink file
            // was already missing or locked.
        }
    }

    public static string PencilsFilePath { get; } = Path.Combine(InkFolderPath, PencilsFileName);

    /// <summary>Saves the user's pencils (color and size).</summary>
    public static void SavePencils(IReadOnlyList<PencilPreset> pencils)
    {
        WriteAllTextAtomic(PencilsFilePath, JsonSerializer.Serialize(pencils));
    }

    /// <summary>Returns the saved pencils, or an empty list if there are none.</summary>
    public static List<PencilPreset> LoadPencils()
    {
        try
        {
            if (!File.Exists(PencilsFilePath)) return new List<PencilPreset>();
            string json = File.ReadAllText(PencilsFilePath);
            if (string.IsNullOrWhiteSpace(json)) return new List<PencilPreset>();

            try
            {
                var pencils = JsonSerializer.Deserialize<List<PencilPreset>>(json);
                if (pencils is not null) return pencils;
            }
            catch
            {
                // Older file format: a list of color strings only.
            }

            var colors = JsonSerializer.Deserialize<List<string>>(json);
            var result = new List<PencilPreset>();
            if (colors is not null)
            {
                foreach (string color in colors)
                    result.Add(new PencilPreset { Color = color });
            }
            return result;
        }
        catch
        {
            return new List<PencilPreset>();
        }
    }

    public static string GetPdfFullPath(string storedFileName) => Path.Combine(PdfsFolderPath, storedFileName);

    /// <summary>
    /// Copies the given source PDF into the app's managed Pdfs folder as a
    /// .notebox package under a new guid-based name. The package holds the
    /// original PDF plus a manifest, and never references the original path.
    /// Returns the new stored file name (no directory part).
    /// </summary>
    public static async Task<string> CopyPdfIntoStorageAsync(string sourceFullPath, NoteboxCanvas? canvas = null)
    {
        EnsureFoldersExist();
        string storedName = Guid.NewGuid().ToString("N") + NoteboxService.FileExtension;
        string destPath = GetPdfFullPath(storedName);

        await NoteboxService.CreatePackageAsync(sourceFullPath, destPath, canvas);
        return storedName;
    }

    public static void DeletePdfFile(string storedFileName)
    {
        try
        {
            string path = GetPdfFullPath(storedFileName);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Non-fatal: index update still proceeds even if the physical file
            // was already missing/locked.
        }
    }

    public static async Task SaveLibraryAsync(ObservableCollection<Notebook> notebooks)
    {
        var list = new System.Collections.Generic.List<Notebook>(notebooks);
        string json = JsonSerializer.Serialize(list, JsonOptions);

        await LibrarySaveLock.WaitAsync();
        try
        {
            EnsureFoldersExist();

            // One temp file per save, so a second save can never consume the
            // temp file that the first save is about to replace.
            string tmpPath = LibraryFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(tmpPath, json);

            try
            {
                // Atomic-ish replace so a crash mid-write never corrupts the real file.
                // The previous good index is kept in library.json.bak.
                if (File.Exists(LibraryFilePath))
                    File.Replace(tmpPath, LibraryFilePath, LibraryBackupFilePath);
                else
                    File.Move(tmpPath, LibraryFilePath);
            }
            finally
            {
                TryDeleteFile(tmpPath);
            }
        }
        finally
        {
            LibrarySaveLock.Release();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A leftover temp file is harmless; the next save ignores it.
        }
    }

    /// <summary>Writes a text file through a temp file, so a crash mid-write keeps the old file.</summary>
    private static void WriteAllTextAtomic(string path, string content)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tmpPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmpPath, content);
            if (File.Exists(path))
                File.Replace(tmpPath, path, null);
            else
                File.Move(tmpPath, path);
        }
        finally
        {
            TryDeleteFile(tmpPath);
        }
    }

    public static async Task<ObservableCollection<Notebook>> LoadLibraryAsync()
    {
        EnsureFoldersExist();

        string? json = File.Exists(LibraryFilePath) ? await File.ReadAllTextAsync(LibraryFilePath) : null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var list = JsonSerializer.Deserialize<System.Collections.Generic.List<Notebook>>(json, JsonOptions);
                if (list is not null)
                    return new ObservableCollection<Notebook>(list);
            }
            catch
            {
                // Corrupt file: keep a copy, then try the last good index below.
                try
                {
                    string corruptPath = LibraryFilePath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}.bak";
                    File.Copy(LibraryFilePath, corruptPath, overwrite: true);
                }
                catch
                {
                }
            }
        }

        // Fall back to the previous good index kept by the last save.
        if (File.Exists(LibraryBackupFilePath))
        {
            try
            {
                string backupJson = await File.ReadAllTextAsync(LibraryBackupFilePath);
                var backupList = JsonSerializer.Deserialize<System.Collections.Generic.List<Notebook>>(backupJson, JsonOptions);
                if (backupList is not null)
                {
                    var restored = new ObservableCollection<Notebook>(backupList);
                    await SaveLibraryAsync(restored);
                    return restored;
                }
            }
            catch
            {
                // The backup copy is unreadable too: start empty rather than fail.
            }
        }

        return new ObservableCollection<Notebook>();
    }
}
