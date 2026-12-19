using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using PDF_Notebooks.Models;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace PDF_Notebooks.Views;

/// <summary>
/// Renders PDF pages continuously using the built-in Windows.Data.Pdf API
/// (no external PDF library dependency required).
/// </summary>
public sealed partial class PdfViewerControl : UserControl
{
    private PdfDocument? _document;
    private PdfItem? _currentItem;
    private readonly List<Image> _pageImages = new();
    private readonly List<double> _pageOffsets = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _notesSaveTimer;
    private int _currentPageIndex; // zero-based
    private int _renderVersion;
    private bool _isRenderingPages;
    private bool _renderRequested;
    private bool _isUpdatingNotesBox;
    private bool _notesDirty;
    private double _zoom = 1.0;

    public int DefaultZoomPercent { get; set; } = 100;
    public bool RememberLastPage { get; set; } = true;

    public event EventHandler<int>? PageChanged; // reports 1-based page number
    public event EventHandler<bool>? ListsVisibilityChanged;
    public event EventHandler? ShowNotebooksRequested;
    public event EventHandler? ShowSectionsRequested;
    public event EventHandler? NotesSaveRequested;
    public event EventHandler? SettingsRequested;

    public PdfViewerControl()
    {
        InitializeComponent();
        _notesSaveTimer = DispatcherQueue.CreateTimer();
        _notesSaveTimer.Interval = TimeSpan.FromMilliseconds(500);
        _notesSaveTimer.IsRepeating = false;
        _notesSaveTimer.Tick += (_, _) => FlushNotesSave();
    }

    public bool IsListsOpen => ListsToggleButton.IsChecked == true;

    public void SetListsOpen(bool isOpen)
    {
        ListsToggleButton.IsChecked = isOpen;
    }

    public void ConfigureSidebarButtons(bool useFloatingMode, bool notebooksVisible, bool sectionsVisible)
    {
        ListsToggleButton.Visibility = useFloatingMode ? Visibility.Visible : Visibility.Collapsed;
        ShowNotebooksButton.Visibility = !useFloatingMode && !notebooksVisible ? Visibility.Visible : Visibility.Collapsed;
        ShowSectionsButton.Visibility = !useFloatingMode && !sectionsVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ApplyDefaultZoom(int zoomPercent)
    {
        DefaultZoomPercent = Math.Clamp(zoomPercent, 50, 250);
        if (_document is null)
            ZoomSlider.Value = DefaultZoomPercent;
    }

    public void UpdateTitle(string title)
    {
        PdfTitleText.Text = title;
    }

    public async Task LoadAsync(PdfItem item, string fullPath)
    {
        FlushNotesSave();

        int loadVersion = ++_renderVersion;
        _document = null;
        _currentItem = item;
        LoadingRing.IsActive = true;
        EmptyState.Visibility = Visibility.Collapsed;
        PageScrollViewer.Visibility = Visibility.Visible;
        PagesPanel.Children.Clear();
        _pageImages.Clear();
        _pageOffsets.Clear();
        SetNavigationEnabled(false);
        LoadNotesForItem(item);

        try
        {
            ZoomSlider.Value = Math.Clamp(DefaultZoomPercent, 50, 250);
            _zoom = ZoomSlider.Value / 100.0;

            var file = await StorageFile.GetFileFromPathAsync(fullPath);
            if (loadVersion != _renderVersion) return;

            var document = await PdfDocument.LoadFromFileAsync(file);
            if (loadVersion != _renderVersion) return;

            _document = document;
            item.PageCount = (int)_document.PageCount;
            _currentPageIndex = _document.PageCount == 0 || !RememberLastPage
                ? 0
                : Math.Clamp(item.LastPageViewed - 1, 0, (int)_document.PageCount - 1);
            PdfTitleText.Text = item.Title;

            await RenderDocumentAsync();
        }
        catch (FileNotFoundException)
        {
            if (loadVersion == _renderVersion)
                ShowError(item.Title, "This PDF file could not be found in app storage.");
        }
        catch (Exception ex)
        {
            if (loadVersion == _renderVersion)
                ShowError(item.Title, $"Could not open this PDF ({ex.Message}).");
        }
        finally
        {
            if (loadVersion == _renderVersion)
                LoadingRing.IsActive = false;
        }
    }

    public void Clear()
    {
        FlushNotesSave();
        _renderVersion++;
        _document = null;
        _currentItem = null;
        _currentPageIndex = 0;
        LoadingRing.IsActive = false;
        PageScrollViewer.Visibility = Visibility.Collapsed;
        EmptyStateIcon.Glyph = "\uEA90";
        EmptyStateText.Text = "Select a PDF to view it here";
        EmptyState.Visibility = Visibility.Visible;
        PdfTitleText.Text = string.Empty;
        PageNumberBox.Text = string.Empty;
        PageTotalText.Text = "of 0";
        SetNavigationEnabled(false);
        LoadNotesForItem(null);
        PagesPanel.Children.Clear();
        _pageImages.Clear();
        _pageOffsets.Clear();
    }

    private void LoadNotesForItem(PdfItem? item)
    {
        _isUpdatingNotesBox = true;
        try
        {
            if (item is null)
            {
                NotesTextBox.Text = string.Empty;
                NotesTextBox.IsEnabled = false;
                NotesToggleButton.IsEnabled = false;
                NotesStatusText.Text = string.Empty;
                UpdateNotesPaneVisibility(false);
            }
            else
            {
                NotesTextBox.Text = item.Notes ?? string.Empty;
                NotesTextBox.IsEnabled = true;
                NotesToggleButton.IsEnabled = true;
                NotesStatusText.Text = string.IsNullOrEmpty(item.Notes) ? string.Empty : "Saved";
                UpdateNotesPaneVisibility(NotesToggleButton.IsChecked == true);
            }
        }
        finally
        {
            _isUpdatingNotesBox = false;
        }
    }

    private void UpdateNotesPaneVisibility(bool visible)
    {
        NotesColumn.Width = visible ? new GridLength(280) : new GridLength(0);
        NotesPane.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string title, string message)
    {
        _document = null;
        PageScrollViewer.Visibility = Visibility.Collapsed;
        EmptyStateIcon.Glyph = "\uE783";
        EmptyStateText.Text = message;
        EmptyState.Visibility = Visibility.Visible;
        PdfTitleText.Text = title;
        PageNumberBox.Text = string.Empty;
        PageTotalText.Text = "of 0";
        SetNavigationEnabled(false);
    }

    private void SetNavigationEnabled(bool enabled)
    {
        int pageCount = _document is null ? 0 : (int)_document.PageCount;
        PrevPageButton.IsEnabled = enabled && _currentPageIndex > 0;
        NextPageButton.IsEnabled = enabled && _currentPageIndex < pageCount - 1;
        PageNumberBox.IsEnabled = enabled && pageCount > 0;
        FitWidthButton.IsEnabled = enabled && pageCount > 0;
    }

    private async Task RenderDocumentAsync()
    {
        if (_document is null) return;

        ++_renderVersion;
        int pageCount = (int)_document.PageCount;
        if (pageCount == 0)
        {
            ShowError(_currentItem?.Title ?? string.Empty, "This PDF has no pages.");
            return;
        }

        _currentPageIndex = Math.Clamp(_currentPageIndex, 0, pageCount - 1);
        PagesPanel.Children.Clear();
        _pageImages.Clear();
        _pageOffsets.Clear();

        double pageOffset = 0;
        for (int i = 0; i < pageCount; i++)
        {
            using PdfPage page = _document.GetPage((uint)i);
            var image = new Image
            {
                Width = page.Size.Width * _zoom,
                Height = page.Size.Height * _zoom,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _pageOffsets.Add(pageOffset);
            _pageImages.Add(image);
            PagesPanel.Children.Add(image);
            pageOffset += image.Height + PagesPanel.Spacing;
        }

        UpdateToolbarPageDisplay(pageCount);
        PagesPanel.UpdateLayout();
        PageScrollViewer.UpdateLayout();
        PageScrollViewer.ChangeView(null, _pageOffsets[_currentPageIndex], null, true);

        UpdatePageIndicator();
        await RenderVisiblePagesAsync();
    }

    private void UpdateToolbarPageDisplay(int pageCount)
    {
        PageNumberBox.Text = (_currentPageIndex + 1).ToString();
        PageTotalText.Text = $"of {pageCount}";
        SetNavigationEnabled(true);
    }

    private void NavigateToPage(int oneBasedPage)
    {
        if (_document is null || _document.PageCount == 0 || _pageOffsets.Count == 0) return;

        int targetIndex = Math.Clamp(oneBasedPage - 1, 0, (int)_document.PageCount - 1);
        _currentPageIndex = targetIndex;
        UpdateToolbarPageDisplay((int)_document.PageCount);
        PageScrollViewer.ChangeView(null, _pageOffsets[targetIndex], null, false);
        PageChanged?.Invoke(this, _currentPageIndex + 1);
    }

    private void ListsToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        ListsVisibilityChanged?.Invoke(this, ListsToggleButton.IsChecked == true);
    }

    private void ShowNotebooksButton_Click(object sender, RoutedEventArgs e)
    {
        ShowNotebooksRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ShowSectionsButton_Click(object sender, RoutedEventArgs e)
    {
        ShowSectionsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void NotesToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        UpdateNotesPaneVisibility(_currentItem != null && NotesToggleButton.IsChecked == true);
    }

    private void NotesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingNotesBox || _currentItem is null) return;
        _currentItem.Notes = NotesTextBox.Text;
        _notesDirty = true;
        NotesStatusText.Text = "Saving...";
        _notesSaveTimer.Stop();
        _notesSaveTimer.Start();
    }

    private void NotesTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        FlushNotesSave();
    }

    public void FlushNotesSave()
    {
        _notesSaveTimer.Stop();
        if (!_notesDirty) return;
        _notesDirty = false;
        NotesStatusText.Text = "Saved";
        NotesSaveRequested?.Invoke(this, EventArgs.Empty);
    }

    private void PrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateToPage(_currentPageIndex);
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateToPage(_currentPageIndex + 2);
    }

    private void PageNumberBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitPageJump();
            e.Handled = true;
        }
    }

    private void PageNumberBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitPageJump();
    }

    private void CommitPageJump()
    {
        if (_document is null || _document.PageCount == 0) return;

        if (int.TryParse(PageNumberBox.Text.Trim(), out int requestedPage))
        {
            int clamped = Math.Clamp(requestedPage, 1, (int)_document.PageCount);
            if (clamped != _currentPageIndex + 1)
                NavigateToPage(clamped);
            else
                PageNumberBox.Text = clamped.ToString();
        }
        else
        {
            PageNumberBox.Text = (_currentPageIndex + 1).ToString();
        }
    }

    private void FitWidthButton_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _document.PageCount == 0) return;

        double availableWidth = Math.Max(200, PageScrollViewer.ViewportWidth - 48);
        using PdfPage page = _document.GetPage((uint)_currentPageIndex);
        if (page.Size.Width <= 0) return;

        double targetZoomPercent = Math.Clamp((availableWidth / page.Size.Width) * 100.0, ZoomSlider.Minimum, ZoomSlider.Maximum);
        ZoomSlider.Value = Math.Round(targetZoomPercent);
    }

    private void PageScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (!ctrlState.HasFlag(CoreVirtualKeyStates.Down)) return;

        int delta = e.GetCurrentPoint(PageScrollViewer).Properties.MouseWheelDelta;
        double step = delta > 0 ? 10 : -10;
        ZoomSlider.Value = Math.Clamp(ZoomSlider.Value + step, ZoomSlider.Minimum, ZoomSlider.Maximum);
        e.Handled = true;
    }

    private async void PageScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdatePageIndicator();
        await RenderVisiblePagesAsync();
    }

    private async Task RenderVisiblePagesAsync()
    {
        if (_document is null || _pageImages.Count == 0) return;
        if (_isRenderingPages)
        {
            _renderRequested = true;
            return;
        }

        _isRenderingPages = true;
        try
        {
            do
            {
                _renderRequested = false;
                int renderVersion = _renderVersion;

                while (renderVersion == _renderVersion && _document is not null)
                {
                    (int firstVisible, int lastVisible) = GetVisiblePageRange();
                    int firstCached = Math.Max(0, firstVisible - 1);
                    int lastCached = Math.Min(_pageImages.Count - 1, lastVisible + 1);

                    for (int i = 0; i < _pageImages.Count; i++)
                    {
                        if (i < firstCached || i > lastCached)
                            _pageImages[i].Source = null;
                    }

                    int pageIndex = FindUnrenderedPage(firstVisible, lastVisible);
                    if (pageIndex < 0 && firstCached < firstVisible)
                        pageIndex = FindUnrenderedPage(firstCached, firstVisible - 1);
                    if (pageIndex < 0 && lastVisible < lastCached)
                        pageIndex = FindUnrenderedPage(lastVisible + 1, lastCached);
                    if (pageIndex < 0) break;

                    using PdfPage page = _document.GetPage((uint)pageIndex);
                    var options = new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, page.Size.Width * _zoom * 1.5),
                        DestinationHeight = (uint)Math.Max(1, page.Size.Height * _zoom * 1.5),
                    };

                    using var stream = new InMemoryRandomAccessStream();
                    await page.RenderToStreamAsync(stream, options);
                    if (renderVersion != _renderVersion) break;

                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);
                    if (renderVersion != _renderVersion) break;
                    _pageImages[pageIndex].Source = bitmap;
                }
            }
            while (_renderRequested);
        }
        finally
        {
            _isRenderingPages = false;
            if (_document is not null && _pageImages.Count > 0)
                LoadingRing.IsActive = false;
        }
    }

    private (int First, int Last) GetVisiblePageRange()
    {
        double viewportTop = PageScrollViewer.VerticalOffset;
        double viewportBottom = viewportTop + PageScrollViewer.ViewportHeight;
        int first = _pageImages.Count - 1;

        for (int i = 0; i < _pageImages.Count; i++)
        {
            if (_pageOffsets[i] + _pageImages[i].Height >= viewportTop)
            {
                first = i;
                break;
            }
        }

        int last = first;
        for (int i = first + 1; i < _pageImages.Count && _pageOffsets[i] <= viewportBottom; i++)
            last = i;

        return (first, last);
    }

    private int FindUnrenderedPage(int first, int last)
    {
        for (int i = first; i <= last; i++)
        {
            if (_pageImages[i].Source is null)
                return i;
        }

        return -1;
    }

    private void UpdatePageIndicator()
    {
        if (_document is null || _pageOffsets.Count == 0) return;

        int visiblePageIndex = 0;
        double offset = PageScrollViewer.VerticalOffset;
        for (int i = 1; i < _pageOffsets.Count; i++)
        {
            if (offset < _pageOffsets[i]) break;
            visiblePageIndex = i;
        }

        if (visiblePageIndex == _currentPageIndex) return;
        _currentPageIndex = visiblePageIndex;
        UpdateToolbarPageDisplay((int)_document.PageCount);
        PageChanged?.Invoke(this, _currentPageIndex + 1);
    }

    private async void ZoomSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _zoom = e.NewValue / 100.0;
        if (ZoomText != null)
            ZoomText.Text = $"{(int)e.NewValue}%";
        if (_document != null)
        {
            LoadingRing.IsActive = true;
            await RenderDocumentAsync();
        }
    }
}
