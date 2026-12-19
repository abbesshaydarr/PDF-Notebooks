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
}
