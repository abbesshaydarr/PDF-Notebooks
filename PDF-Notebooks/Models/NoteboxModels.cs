using System.Collections.Generic;

namespace PDF_Notebooks.Models;

/// <summary>
/// Manifest stored as manifest.json inside a .notebox package. A .notebox
/// package is a zip file that holds the original PDF bytes (document.pdf)
/// plus this manifest. The manifest keeps the page order, per-page size
/// overrides, and canvas positions. The source PDF never changes, so pages
/// can be reordered or resized, and pages can be rendered again at any zoom
/// level to stay sharp.
/// </summary>
public sealed class NoteboxManifest
{
    public int Version { get; set; } = 1;

    /// <summary>Name of the PDF entry inside the package.</summary>
    public string SourceFileName { get; set; } = "document.pdf";

    /// <summary>Pages in display order. SourcePageIndex links each page to the PDF.</summary>
    public List<NoteboxPage> Pages { get; set; } = new();

    /// <summary>Blank canvas around the PDF pages. Off means standard page flow.</summary>
    public NoteboxCanvas Canvas { get; set; } = new();

    /// <summary>True locks the pages so their positions cannot be edited.</summary>
    public bool PagesLocked { get; set; }
}

/// <summary>
/// Canvas settings for one PDF. In canvas mode the pages sit on a white
/// blank sheet and you can draw on the blank area too.
/// IsInfinite = true uses a very large sheet that you can pan around.
/// IsInfinite = false uses an exact Width x Height sheet in PDF points.
/// </summary>
public sealed class NoteboxCanvas
{
    /// <summary>True draws a blank canvas around the PDF pages.</summary>
    public bool Enabled { get; set; }

    /// <summary>True for an unbounded-style canvas. False uses Width and Height.</summary>
    public bool IsInfinite { get; set; } = true;

    /// <summary>Canvas width in PDF points (1/72 inch). Used when IsInfinite is false.</summary>
    public double Width { get; set; } = 1600;

    /// <summary>Canvas height in PDF points (1/72 inch). Used when IsInfinite is false.</summary>
    public double Height { get; set; } = 1200;

    /// <summary>Canvas background pattern: "Dots", "Grid", "Lines", or "None".</summary>
    public string Background { get; set; } = "Dots";
}

public sealed class NoteboxPage
{
    /// <summary>Zero-based page index in the source PDF.</summary>
    public int SourcePageIndex { get; set; }

    /// <summary>Page width in PDF points (1/72 inch). Null keeps the source width.</summary>
    public double? Width { get; set; }

    /// <summary>Page height in PDF points (1/72 inch). Null keeps the source height.</summary>
    public double? Height { get; set; }

    /// <summary>X position on the future infinite canvas, in points.</summary>
    public double CanvasX { get; set; }

    /// <summary>Y position on the future infinite canvas, in points.</summary>
    public double CanvasY { get; set; }
}
