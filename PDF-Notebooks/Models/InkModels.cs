using System.Collections.Generic;

namespace PDF_Notebooks.Models;

internal enum InkTool
{
    None,
    Pencil,
    Highlighter,
    Eraser,
    Hand
}

internal enum InkActionKind
{
    AddStroke,
    EraseStrokes
}

internal sealed class InkUndoAction
{
    public InkActionKind Kind { get; init; }
    public int PageIndex { get; init; }
    public InkStroke? Stroke { get; init; }
    public List<(int Index, InkStroke Stroke)> Removed { get; init; } = new();
}

public sealed class InkStroke
{
    public string Color { get; set; } = "#1A1A1A";

    /// <summary>Line width as a fraction of the page width, so zoom does not change it.</summary>
    public double Thickness { get; set; } = 0.004;

    /// <summary>True draws a semi-transparent marker stroke with flat caps.</summary>
    public bool IsHighlighter { get; set; }

    public List<double> X { get; set; } = new();
    public List<double> Y { get; set; } = new();
}

public sealed class InkPageFile
{
    public Dictionary<int, List<InkStroke>> Pages { get; set; } = new();
}
