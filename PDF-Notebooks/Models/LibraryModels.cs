using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PDF_Notebooks.Models;

/// <summary>
/// Top-level container. A user can create many Notebooks.
/// Each Notebook holds many Sections (Sections are NOT folders on disk —
/// they are a logical grouping stored only in the index/metadata file).
/// </summary>
public class Notebook : ObservableObject
{
    private string _name = "New Notebook";
    private string _colorTag = "#4F8EF7";
    private DateTimeOffset _modifiedUtc = DateTimeOffset.UtcNow;
    private ObservableCollection<Section> _sections = new();

    public Notebook()
    {
        HookSections(_sections);
    }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string ColorTag
    {
        get => _colorTag;
        set => SetProperty(ref _colorTag, value);
    }

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset ModifiedUtc
    {
        get => _modifiedUtc;
        set => SetProperty(ref _modifiedUtc, value);
    }

    public ObservableCollection<Section> Sections
    {
        get => _sections;
        set
        {
            if (ReferenceEquals(_sections, value)) return;
            UnhookSections(_sections);
            _sections = value ?? new ObservableCollection<Section>();
            HookSections(_sections);
            OnPropertyChanged();
            OnPropertyChanged(nameof(PdfCount));
        }
    }

    [JsonIgnore]
    public int PdfCount
    {
        get
        {
            int count = 0;
            foreach (var s in _sections) count += s.Pdfs.Count;
            return count;
        }
    }

    private void HookSections(ObservableCollection<Section> sections)
    {
        sections.CollectionChanged += Sections_CollectionChanged;
        foreach (var section in sections)
            section.Pdfs.CollectionChanged += SectionPdfs_CollectionChanged;
    }

    private void UnhookSections(ObservableCollection<Section> sections)
    {
        sections.CollectionChanged -= Sections_CollectionChanged;
        foreach (var section in sections)
            section.Pdfs.CollectionChanged -= SectionPdfs_CollectionChanged;
    }

    private void Sections_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (Section oldSection in e.OldItems)
                oldSection.Pdfs.CollectionChanged -= SectionPdfs_CollectionChanged;
        }
        if (e.NewItems != null)
        {
            foreach (Section newSection in e.NewItems)
                newSection.Pdfs.CollectionChanged += SectionPdfs_CollectionChanged;
        }
        OnPropertyChanged(nameof(PdfCount));
    }

    private void SectionPdfs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(PdfCount));
    }
}

/// <summary>
/// A Section is a purely logical/virtual grouping inside a Notebook.
/// It has no corresponding folder on disk — it exists only as an entry
/// in the notebook's JSON index. All actual PDF files for every section
/// in every notebook physically live together in the app's single
/// PDFs storage folder; the Section/Notebook hierarchy is reconstructed
/// entirely from the index at load time.
/// </summary>
public class Section : ObservableObject
{
    private string _name = "New Section";
    private string _icon = "\uE8A5"; // Segoe Fluent icon glyph (document/folder-like)
    private ObservableCollection<PdfItem> _pdfs = new();

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, value);
    }

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public ObservableCollection<PdfItem> Pdfs
    {
        get => _pdfs;
        set => SetProperty(ref _pdfs, value ?? new ObservableCollection<PdfItem>());
    }
}

/// <summary>
/// A single PDF entry. StoredFileName is the name of the COPIED file inside
/// the app's private Pdfs storage folder — the app never references or
/// depends on the original source path after import. OriginalFileName is
/// kept only for display/metadata purposes.
/// </summary>
public class PdfItem : ObservableObject
{
    private string _title = "Untitled.pdf";
    private int _pageCount;
    private int _lastPageViewed = 1;
    private string _notes = string.Empty;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string OriginalFileName { get; set; } = string.Empty;

    /// <summary>
    /// File name only (no path) of the physically copied PDF inside the
    /// app's managed storage folder (Storage.PdfsFolderPath). Resolved to a
    /// full path at runtime via Storage.GetPdfFullPath(StoredFileName).
    /// </summary>
    public string StoredFileName { get; set; } = string.Empty;

    public long SizeBytes { get; set; }
    public DateTimeOffset AddedUtc { get; set; } = DateTimeOffset.UtcNow;

    public int PageCount
    {
        get => _pageCount;
        set => SetProperty(ref _pageCount, value);
    }

    public int LastPageViewed
    {
        get => _lastPageViewed;
        set => SetProperty(ref _lastPageViewed, value);
    }

    public string Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value);
    }
}
