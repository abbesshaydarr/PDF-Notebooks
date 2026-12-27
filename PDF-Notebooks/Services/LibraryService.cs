using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using PDF_Notebooks.Models;

namespace PDF_Notebooks.Services;

/// <summary>
/// Single source of truth for the in-memory Notebook/Section/Pdf tree.
/// Every mutating method persists the index (library.json) afterwards.
/// PDF file copying is delegated to StorageService.
/// </summary>
public class LibraryService
{
    public ObservableCollection<Notebook> Notebooks { get; private set; } = new();

    public async Task InitializeAsync()
    {
        Notebooks = await StorageService.LoadLibraryAsync();
    }

    private Task SaveAsync() => StorageService.SaveLibraryAsync(Notebooks);

    // ---------- Notebooks ----------

    public async Task<Notebook> CreateNotebookAsync(string name, string colorHex)
    {
        var nb = new Notebook { Name = string.IsNullOrWhiteSpace(name) ? "New Notebook" : name.Trim(), ColorTag = colorHex };
        Notebooks.Add(nb);
        await SaveAsync();
        return nb;
    }

    public async Task RenameNotebookAsync(Notebook notebook, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        notebook.Name = newName.Trim();
        notebook.ModifiedUtc = DateTimeOffset.UtcNow;
        await SaveAsync();
    }

    public async Task UpdateNotebookColorAsync(Notebook notebook, string colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex)) return;
        notebook.ColorTag = colorHex;
        notebook.ModifiedUtc = DateTimeOffset.UtcNow;
        await SaveAsync();
    }

    public async Task DeleteNotebookAsync(Notebook notebook)
    {
        // Delete every physical pdf copy that belongs to this notebook first.
        foreach (var section in notebook.Sections)
            foreach (var pdf in section.Pdfs)
            {
                StorageService.DeletePdfFile(pdf.StoredFileName);
                StorageService.DeleteInkFile(pdf.Id);
                PdfSearchService.DeleteIndex(pdf.Id);
            }

        Notebooks.Remove(notebook);
        await SaveAsync();
    }

    // ---------- Sections ----------
    // Sections live only inside a Notebook's in-memory/JSON list — never as folders.

    public async Task<Section> CreateSectionAsync(Notebook notebook, string name)
    {
        var section = new Section { Name = string.IsNullOrWhiteSpace(name) ? "New Section" : name.Trim() };
        notebook.Sections.Add(section);
        notebook.ModifiedUtc = DateTimeOffset.UtcNow;
        await SaveAsync();
        return section;
    }

    public async Task RenameSectionAsync(Section section, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        section.Name = newName.Trim();
        await SaveAsync();
    }

    public async Task UpdateSectionIconAsync(Section section, string iconGlyph)
    {
        if (string.IsNullOrWhiteSpace(iconGlyph)) return;
        section.Icon = iconGlyph;
        await SaveAsync();
    }

    public async Task DeleteSectionAsync(Notebook notebook, Section section)
    {
        foreach (var pdf in section.Pdfs)
        {
            StorageService.DeletePdfFile(pdf.StoredFileName);
            StorageService.DeleteInkFile(pdf.Id);
            PdfSearchService.DeleteIndex(pdf.Id);
        }

        notebook.Sections.Remove(section);
        await SaveAsync();
    }

    public async Task MoveSectionAsync(Notebook fromNotebook, Notebook toNotebook, Section section)
    {
        if (ReferenceEquals(fromNotebook, toNotebook)) return;
        fromNotebook.Sections.Remove(section);
        toNotebook.Sections.Add(section);
        await SaveAsync();
    }

    // ---------- Pdfs ----------

    /// <summary>
    /// Imports a PDF by COPYING it into the app's managed storage folder.
    /// The original file at sourceFullPath is left untouched and is never
    /// referenced again after this call returns.
    /// </summary>
    public async Task<PdfItem> AddPdfToSectionAsync(Section section, string sourceFullPath, NoteboxCanvas? canvas = null)
    {
        var fileInfo = new System.IO.FileInfo(sourceFullPath);
        string storedName = await StorageService.CopyPdfIntoStorageAsync(sourceFullPath, canvas);

        var item = new PdfItem
        {
            Title = System.IO.Path.GetFileNameWithoutExtension(sourceFullPath),
            OriginalFileName = System.IO.Path.GetFileName(sourceFullPath),
            StoredFileName = storedName,
            SizeBytes = fileInfo.Exists ? fileInfo.Length : 0,
        };

        section.Pdfs.Add(item);
        await SaveAsync();
        return item;
    }

    public async Task RenamePdfAsync(PdfItem pdf, string newTitle)
    {
        if (string.IsNullOrWhiteSpace(newTitle)) return;
        pdf.Title = newTitle.Trim();
        await SaveAsync();
    }

    public async Task DeletePdfAsync(Section section, PdfItem pdf)
    {
        StorageService.DeletePdfFile(pdf.StoredFileName);
        StorageService.DeleteInkFile(pdf.Id);
        PdfSearchService.DeleteIndex(pdf.Id);
        section.Pdfs.Remove(pdf);
        await SaveAsync();
    }

    public async Task MovePdfAsync(Section fromSection, Section toSection, PdfItem pdf)
    {
        if (ReferenceEquals(fromSection, toSection)) return;
        fromSection.Pdfs.Remove(pdf);
        toSection.Pdfs.Add(pdf);
        await SaveAsync();
    }

    public async Task UpdatePdfLastPageAsync(PdfItem pdf, int page)
    {
        pdf.LastPageViewed = page;
        await SaveAsync();
    }

    public async Task SaveNowAsync() => await SaveAsync();
}
