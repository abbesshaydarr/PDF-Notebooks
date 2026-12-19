using System;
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
    private const string LibraryFileName = "library.json";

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
    public static string LibraryFilePath { get; } = Path.Combine(AppDataFolderPath, LibraryFileName);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static void EnsureFoldersExist()
    {
        Directory.CreateDirectory(AppDataFolderPath);
        Directory.CreateDirectory(PdfsFolderPath);
    }

    public static string GetPdfFullPath(string storedFileName) => Path.Combine(PdfsFolderPath, storedFileName);

    /// <summary>
    /// Copies the given source PDF into the app's managed Pdfs folder under a new
    /// guid-based name, guaranteeing we never keep a reference to (or dependency on)
    /// the original path. Returns the new stored file name (no directory part).
    /// </summary>
    public static async Task<string> CopyPdfIntoStorageAsync(string sourceFullPath)
    {
        EnsureFoldersExist();
        string storedName = Guid.NewGuid().ToString("N") + ".pdf";
        string destPath = GetPdfFullPath(storedName);

        using (var sourceStream = new FileStream(sourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        using (var destStream = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await sourceStream.CopyToAsync(destStream);
        }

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
        EnsureFoldersExist();
        var list = new System.Collections.Generic.List<Notebook>(notebooks);
        string json = JsonSerializer.Serialize(list, JsonOptions);
        string tmpPath = LibraryFilePath + ".tmp";
        await File.WriteAllTextAsync(tmpPath, json);

        // Atomic-ish replace so a crash mid-write never corrupts the real file.
        if (File.Exists(LibraryFilePath))
            File.Replace(tmpPath, LibraryFilePath, null);
        else
            File.Move(tmpPath, LibraryFilePath);
    }

    public static async Task<ObservableCollection<Notebook>> LoadLibraryAsync()
    {
        EnsureFoldersExist();
        if (!File.Exists(LibraryFilePath))
            return new ObservableCollection<Notebook>();

        string json = await File.ReadAllTextAsync(LibraryFilePath);
        if (string.IsNullOrWhiteSpace(json))
            return new ObservableCollection<Notebook>();

        try
        {
            var list = JsonSerializer.Deserialize<System.Collections.Generic.List<Notebook>>(json, JsonOptions);
            return list is null ? new ObservableCollection<Notebook>() : new ObservableCollection<Notebook>(list);
        }
        catch
        {
            // Corrupt file: back it up rather than losing data silently.
            string backupPath = LibraryFilePath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}.bak";
            File.Copy(LibraryFilePath, backupPath, overwrite: true);
            return new ObservableCollection<Notebook>();
        }
    }
}
