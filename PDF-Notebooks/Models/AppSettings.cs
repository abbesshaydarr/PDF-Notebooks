using CommunityToolkit.Mvvm.ComponentModel;

namespace PDF_Notebooks.Models;

/// <summary>
/// Persisted application preferences. Exposed as an ObservableObject so XAML
/// bindings (such as ShowPdfFileSize) update immediately on change.
/// </summary>
public class AppSettings : ObservableObject
{
    private bool _useFloatingSidebars = true;
    private string _theme = "Dark";
    private int _defaultZoomPercent = 100;
    private bool _rememberLastPage = true;
    private bool _showPdfFileSize = true;
    private string _canvasMode = "Infinite";
    private double _canvasWidth = 1600;
    private double _canvasHeight = 1200;
    private int _scrollStepPx = 480;

    public bool UseFloatingSidebars
    {
        get => _useFloatingSidebars;
        set => SetProperty(ref _useFloatingSidebars, value);
    }

    public string Theme
    {
        get => _theme;
        set => SetProperty(ref _theme, value);
    }

    public int DefaultZoomPercent
    {
        get => _defaultZoomPercent;
        set => SetProperty(ref _defaultZoomPercent, value);
    }

    public bool RememberLastPage
    {
        get => _rememberLastPage;
        set => SetProperty(ref _rememberLastPage, value);
    }

    public bool ShowPdfFileSize
    {
        get => _showPdfFileSize;
        set => SetProperty(ref _showPdfFileSize, value);
    }

    /// <summary>Canvas used for new imports: "Standard", "Infinite", or "Fixed".</summary>
    public string CanvasMode
    {
        get => _canvasMode;
        set => SetProperty(ref _canvasMode, value);
    }

    /// <summary>Fixed canvas width in PDF points.</summary>
    public double CanvasWidth
    {
        get => _canvasWidth;
        set => SetProperty(ref _canvasWidth, value);
    }

    /// <summary>Fixed canvas height in PDF points.</summary>
    public double CanvasHeight
    {
        get => _canvasHeight;
        set => SetProperty(ref _canvasHeight, value);
    }

    /// <summary>Fixed distance in screen points per mouse wheel notch (no acceleration).</summary>
    public int ScrollStepPx
    {
        get => _scrollStepPx;
        set => SetProperty(ref _scrollStepPx, value);
    }
}
