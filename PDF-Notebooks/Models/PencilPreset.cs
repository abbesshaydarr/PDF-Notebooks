namespace PDF_Notebooks.Models;

/// <summary>A saved pencil: one color and one line width.</summary>
public sealed class PencilPreset
{
    public string Color { get; set; } = "#1A1A1A";

    /// <summary>Line width in pixels at 100% zoom.</summary>
    public double Thickness { get; set; } = 2.5;
}
