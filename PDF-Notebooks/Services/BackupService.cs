using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PDF_Notebooks.Models;

namespace PDF_Notebooks.Services;

/// <summary>
/// Creates and restores zip backups of the user data: library index, settings,
/// PDF packages and ink. Automatic backups are kept in AppData\Backups.
/// </summary>
public static class BackupService
{
    private const string BackupsDirName = "Backups";
    private const string InfoEntryName = "backup.json";
    private const int MaxAutoBackups = 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly SemaphoreSlim BackupLock = new(1, 1);

    public static string BackupsFolderPath { get; } = Path.Combine(StorageService.AppDataFolderPath, BackupsDirName);

    private sealed class BackupInfo
    {
        public int Version { get; set; } = 1;
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Creates an automatic backup when data changed since the newest automatic
    /// backup, or always when <paramref name="force"/> is true.
    /// Returns the new backup path, or null when nothing was created.
    /// </summary>
    public static async Task<string?> EnsureAutoBackupAsync(bool force = false)
    {
        try
        {
            Directory.CreateDirectory(BackupsFolderPath);
            if (!force)
            {
                DateTime lastBackupUtc = GetNewestAutoBackupWriteTimeUtc();
                if (lastBackupUtc != DateTime.MinValue && !HasDataChangedSince(lastBackupUtc))
                    return null;
            }

            string path = Path.Combine(BackupsFolderPath, $"auto-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            if (File.Exists(path))
                path = Path.Combine(BackupsFolderPath, $"auto-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");

            await CreateBackupAsync(path).ConfigureAwait(false);
            PruneAutoBackups();
            return path;
        }
        catch
        {
            // A failed automatic backup must not break the app.
            return null;
        }
    }

    /// <summary>Automatic backup files, newest first.</summary>
    public static IReadOnlyList<string> GetAutomaticBackups()
    {
        try
        {
            if (!Directory.Exists(BackupsFolderPath)) return Array.Empty<string>();
            return Directory.GetFiles(BackupsFolderPath, "auto-*.zip")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Writes one backup zip with every user data file.</summary>
    public static async Task CreateBackupAsync(string destinationZipPath)
    {
        await BackupLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await CreateBackupCoreAsync(destinationZipPath).ConfigureAwait(false);
        }
        finally
        {
            BackupLock.Release();
        }
    }

    private static async Task CreateBackupCoreAsync(string destinationZipPath)
    {
        string? directory = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tmpPath = destinationZipPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var info = new BackupInfo();
                var infoEntry = zip.CreateEntry(InfoEntryName, CompressionLevel.Optimal);
                await using (var infoStream = infoEntry.Open())
                    await JsonSerializer.SerializeAsync(infoStream, info, JsonOptions).ConfigureAwait(false);

                await AddFileAsync(zip, StorageService.LibraryFilePath, "library.json").ConfigureAwait(false);
                await AddFileAsync(zip, SettingsService.SettingsFilePath, "settings.json").ConfigureAwait(false);
                await AddDirectoryAsync(zip, StorageService.PdfsFolderPath, "Pdfs").ConfigureAwait(false);
                await AddDirectoryAsync(zip, StorageService.InkFolderPath, "Ink").ConfigureAwait(false);
            }

            File.Move(tmpPath, destinationZipPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmpPath);
        }
    }

    private static async Task AddFileAsync(ZipArchive zip, string sourcePath, string entryName, bool compress = true)
    {
        if (!File.Exists(sourcePath)) return;

        try
        {
            var entry = zip.CreateEntry(entryName.Replace('\\', '/'),
                compress ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
            await using var output = entry.Open();
            await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
            await input.CopyToAsync(output).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A file that is busy or already gone is not worth failing the backup.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task AddDirectoryAsync(ZipArchive zip, string sourceFolder, string entryFolder)
    {
        if (!Directory.Exists(sourceFolder)) return;

        foreach (string file in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;

            string relative = Path.GetRelativePath(sourceFolder, file).Replace('\\', '/');
            string entryName = entryFolder + "/" + relative;
            bool alreadyCompressed =
                file.EndsWith(NoteboxService.FileExtension, StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            await AddFileAsync(zip, file, entryName, compress: !alreadyCompressed).ConfigureAwait(false);
        }
    }

    private static bool HasDataChangedSince(DateTime sinceUtc)
    {
        try
        {
            if (File.Exists(StorageService.LibraryFilePath)
                && File.GetLastWriteTimeUtc(StorageService.LibraryFilePath) > sinceUtc)
                return true;
            if (File.Exists(SettingsService.SettingsFilePath)
                && File.GetLastWriteTimeUtc(SettingsService.SettingsFilePath) > sinceUtc)
                return true;
            return NewestWriteTimeUtc(StorageService.PdfsFolderPath) > sinceUtc
                || NewestWriteTimeUtc(StorageService.InkFolderPath) > sinceUtc;
        }
        catch
        {
            return true;
        }
    }

    private static DateTime NewestWriteTimeUtc(string folder)
    {
        if (!Directory.Exists(folder)) return DateTime.MinValue;

        DateTime newest = DateTime.MinValue;
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                DateTime written = File.GetLastWriteTimeUtc(file);
                if (written > newest) newest = written;
            }
        }
        catch
        {
            return DateTime.UtcNow;
        }
        return newest;
    }

    private static DateTime GetNewestAutoBackupWriteTimeUtc()
    {
        DateTime newest = DateTime.MinValue;
        foreach (string backup in GetAutomaticBackups())
        {
            DateTime written = File.GetLastWriteTimeUtc(backup);
            if (written > newest) newest = written;
        }
        return newest;
    }

    private static void PruneAutoBackups()
    {
        var backups = GetAutomaticBackups();
        for (int i = MaxAutoBackups; i < backups.Count; i++)
            TryDeleteFile(backups[i]);
    }

    /// <summary>
    /// Replaces the current app data with the contents of a backup zip. A safety
    /// automatic backup of the current data is made first.
    /// </summary>
    public static async Task RestoreBackupAsync(string backupZipPath)
    {
        if (!File.Exists(backupZipPath))
            throw new FileNotFoundException("The backup file was not found.", backupZipPath);

        // Keep a safety copy of the current data before replacing anything.
        await EnsureAutoBackupAsync(force: true).ConfigureAwait(false);

        await BackupLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string stagingFolder = Path.Combine(StorageService.AppDataFolderPath, ".restore-" + Guid.NewGuid().ToString("N"));
            string stagingFull = Path.GetFullPath(stagingFolder);
            Directory.CreateDirectory(stagingFolder);
            try
            {
                using (var stream = new FileStream(backupZipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        if (entry.FullName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;

                        string relative = entry.FullName
                            .Replace('/', Path.DirectorySeparatorChar)
                            .Replace('\\', Path.DirectorySeparatorChar);
                        string destPath = Path.GetFullPath(Path.Combine(stagingFull, relative));
                        if (!destPath.StartsWith(stagingFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The backup file contains an invalid path.");

                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        entry.ExtractToFile(destPath, overwrite: true);
                    }
                }

                string stagedLibrary = Path.Combine(stagingFolder, "library.json");
                if (!File.Exists(stagedLibrary))
                    throw new InvalidDataException("The backup file does not contain a library index.");

                string libraryJson = await File.ReadAllTextAsync(stagedLibrary).ConfigureAwait(false);
                try
                {
                    var parsed = JsonSerializer.Deserialize<List<Notebook>>(libraryJson, JsonOptions);
                    if (parsed is null)
                        throw new InvalidDataException("The backup library index is empty.");
                }
                catch (JsonException)
                {
                    throw new InvalidDataException("The backup library index cannot be read.");
                }

                StorageService.EnsureFoldersExist();

                ReplaceFolder(Path.Combine(stagingFolder, "Pdfs"), StorageService.PdfsFolderPath);
                ReplaceFolder(Path.Combine(stagingFolder, "Ink"), StorageService.InkFolderPath);
                // Search text is cached from the PDFs, so clear it and let it rebuild.
                ReplaceFolder(null, StorageService.SearchIndexFolderPath);

                CopyFileAtomic(stagedLibrary, StorageService.LibraryFilePath);
                TryDeleteFile(StorageService.LibraryBackupFilePath);

                string stagedSettings = Path.Combine(stagingFolder, "settings.json");
                if (File.Exists(stagedSettings))
                    CopyFileAtomic(stagedSettings, SettingsService.SettingsFilePath);
            }
            finally
            {
                TryDeleteDirectory(stagingFolder);
            }
        }
        finally
        {
            BackupLock.Release();
        }
    }

    private static void ReplaceFolder(string? sourceFolder, string targetFolder)
    {
        Directory.CreateDirectory(targetFolder);
        foreach (string existing in Directory.EnumerateFileSystemEntries(targetFolder))
        {
            try
            {
                if (Directory.Exists(existing))
                    Directory.Delete(existing, recursive: true);
                else
                    File.Delete(existing);
            }
            catch
            {
                // Keep going; the copy below overwrites matching files.
            }
        }

        if (sourceFolder is null || !Directory.Exists(sourceFolder)) return;

        foreach (string sourceFile in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceFolder, sourceFile);
            string dest = Path.Combine(targetFolder, relative);
            CopyFileAtomic(sourceFile, dest);
        }
    }

    private static void CopyFileAtomic(string sourcePath, string destPath)
    {
        string? directory = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tmpPath = destPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(sourcePath, tmpPath, overwrite: true);
            File.Move(tmpPath, destPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmpPath);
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
            // Leftover temp files are harmless.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // A leftover staging folder is ignored next time.
        }
    }
}
