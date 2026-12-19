using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using PDF_Notebooks.Models;
using PDF_Notebooks.Services;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using InkPath = Microsoft.UI.Xaml.Shapes.Path;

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
    private readonly List<Canvas> _pageCanvases = new();
    private readonly List<double> _pageOffsets = new();
    private readonly List<double> _pagePointWidths = new();
    private readonly List<double> _pagePointHeights = new();
    private readonly Dictionary<int, List<InkStroke>> _inkByPage = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _notesSaveTimer;
    private int _currentPageIndex; // zero-based
    private int _renderVersion;
    private bool _isRenderingPages;
    private bool _renderRequested;
    private bool _isUpdatingNotesBox;
    private bool _notesDirty;
    private double _zoom = 1.0;
    private const double EraserRadiusPx = 14.0;
    private double _inkThicknessPx = 2.5;
    private bool _isSyncingPenSize;
    private const double MaxRenderSide = 3200;
    private const double PageRenderScale = 2.5;
    private bool _isRebuilding;
    private bool _rebuildRequested;
    private InkTool _inkTool;
    private string _inkColor = "#1A1A1A";
    private Canvas? _activeCanvas;
    private InkPath? _activePath;
    private InkStroke? _activeStroke;
    private int _activePageIndex = -1;
    private readonly List<PencilPreset> _pencilPresets = new();
    private readonly List<ToggleButton> _pencilButtons = new();
    private bool _isSyncingInkToolbar;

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

        LoadPencilPresets();
        BuildPencilButtons();
        PencilColorPicker.Color = Microsoft.UI.ColorHelper.FromArgb(255, 209, 52, 56);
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
        InkToolbarToggleButton.IsEnabled = false;
        SetInkToolbarVisible(false);

        int loadVersion = ++_renderVersion;
        _document = null;
        _currentItem = item;
        LoadingRing.IsActive = true;
        EmptyState.Visibility = Visibility.Collapsed;
        PageScrollViewer.Visibility = Visibility.Visible;
        PagesPanel.Children.Clear();
        _pageImages.Clear();
        _pageCanvases.Clear();
        _pageOffsets.Clear();
        _pagePointWidths.Clear();
        _pagePointHeights.Clear();
        _inkByPage.Clear();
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
            LoadInkForItem(item);
            InkToolbarToggleButton.IsEnabled = true;
            SetInkToolbarVisible(true);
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
        _pageCanvases.Clear();
        _pageOffsets.Clear();
        _pagePointWidths.Clear();
        _pagePointHeights.Clear();
        _inkByPage.Clear();
        InkToolbarToggleButton.IsEnabled = false;
        SetInkToolbarVisible(false);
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
        _pageCanvases.Clear();
        InkToolbarToggleButton.IsEnabled = false;
        SetInkToolbarVisible(false);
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

        // Only one rebuild at a time. A zoom change that arrives during a rebuild
        // asks for one more rebuild after it, instead of starting a second one.
        if (_isRebuilding)
        {
            _rebuildRequested = true;
            return;
        }

        _isRebuilding = true;
        try
        {
            do
            {
                _rebuildRequested = false;
                await RenderDocumentCoreAsync();
            }
            while (_rebuildRequested && _document is not null);
        }
        finally
        {
            _isRebuilding = false;
        }
    }

    private async Task RenderDocumentCoreAsync()
    {
        if (_document is null) return;

        ++_renderVersion;
        int pageCount = (int)_document.PageCount;
        if (pageCount == 0)
        {
            ShowError(_currentItem?.Title ?? string.Empty, "This PDF has no pages.");
            return;
        }

        // Keep the reader on the same part of the same page after zoom.
        int anchorIndex = Math.Clamp(_currentPageIndex, 0, pageCount - 1);
        double anchorFraction = 0;
        if (anchorIndex < _pageOffsets.Count && anchorIndex < _pageImages.Count)
        {
            double anchorHeight = _pageImages[anchorIndex].Height;
            if (anchorHeight > 0)
            {
                anchorFraction = Math.Clamp(
                    (PageScrollViewer.VerticalOffset - _pageOffsets[anchorIndex]) / anchorHeight, 0, 1);
            }
        }

        _currentPageIndex = Math.Clamp(_currentPageIndex, 0, pageCount - 1);
        PagesPanel.Children.Clear();
        _pageImages.Clear();
        _pageCanvases.Clear();
        _pageOffsets.Clear();
        _pagePointWidths.Clear();
        _pagePointHeights.Clear();

        double pageOffset = 0;
        for (int i = 0; i < pageCount; i++)
        {
            using PdfPage page = _document.GetPage((uint)i);
            double pageWidth = page.Size.Width * _zoom;
            double pageHeight = page.Size.Height * _zoom;

            var image = new Image
            {
                Width = pageWidth,
                Height = pageHeight,
                Stretch = Stretch.Fill
            };

            var canvas = new InkSurface
            {
                Width = pageWidth,
                Height = pageHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                IsHitTestVisible = false
            };
            canvas.PointerPressed += PageCanvas_PointerPressed;
            canvas.PointerMoved += PageCanvas_PointerMoved;
            canvas.PointerReleased += PageCanvas_PointerReleased;
            canvas.PointerCanceled += PageCanvas_PointerCanceled;
            canvas.PointerCaptureLost += PageCanvas_PointerCaptureLost;

            var host = new Grid
            {
                Width = pageWidth,
                Height = pageHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            host.Children.Add(image);
            host.Children.Add(canvas);

            _pageOffsets.Add(pageOffset);
            _pagePointWidths.Add(page.Size.Width);
            _pagePointHeights.Add(page.Size.Height);
            _pageImages.Add(image);
            _pageCanvases.Add(canvas);
            PagesPanel.Children.Add(host);
            pageOffset += pageHeight + PagesPanel.Spacing;
        }

        RedrawAllInk();
        UpdateInkHitTest();

        UpdateToolbarPageDisplay(pageCount);
        PagesPanel.UpdateLayout();
        PageScrollViewer.UpdateLayout();

        double targetOffset = _pageOffsets[anchorIndex] + anchorFraction * _pageImages[anchorIndex].Height;
        PageScrollViewer.ChangeView(null, targetOffset, null, true);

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

                    // Cap the bitmap size. A big page at high zoom can ask for a bitmap
                    // so large that memory runs out, and the page goes black.
                    double pixelWidth = Math.Max(1, page.Size.Width * PageRenderScale);
                    double pixelHeight = Math.Max(1, page.Size.Height * PageRenderScale);
                    double longestSide = Math.Max(pixelWidth, pixelHeight);
                    if (longestSide > MaxRenderSide)
                    {
                        double scale = MaxRenderSide / longestSide;
                        pixelWidth *= scale;
                        pixelHeight *= scale;
                    }

                    var options = new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, pixelWidth),
                        DestinationHeight = (uint)Math.Max(1, pixelHeight),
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

    private void ZoomSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _zoom = e.NewValue / 100.0;
        if (ZoomText != null)
            ZoomText.Text = $"{(int)e.NewValue}%";

        // The page bitmaps keep their size. A zoom step only resizes the page
        // boxes and moves the scroll position, so the change is instant.
        ApplyZoomLayout();
    }

    private void ApplyZoomLayout()
    {
        if (_document is null || _pageImages.Count == 0 || _pagePointHeights.Count != _pageImages.Count)
            return;

        int anchorIndex = Math.Clamp(_currentPageIndex, 0, _pageImages.Count - 1);
        double anchorFraction = 0;
        double oldHeight = _pageImages[anchorIndex].Height;
        if (oldHeight > 0)
        {
            anchorFraction = Math.Clamp(
                (PageScrollViewer.VerticalOffset - _pageOffsets[anchorIndex]) / oldHeight, 0, 1);
        }

        double offset = 0;
        for (int i = 0; i < _pageImages.Count; i++)
        {
            double width = _pagePointWidths[i] * _zoom;
            double height = _pagePointHeights[i] * _zoom;

            _pageImages[i].Width = width;
            _pageImages[i].Height = height;
            _pageCanvases[i].Width = width;
            _pageCanvases[i].Height = height;
            if (PagesPanel.Children[i] is FrameworkElement host)
            {
                host.Width = width;
                host.Height = height;
            }

            _pageOffsets[i] = offset;
            offset += height + PagesPanel.Spacing;
        }

        RedrawAllInk();
        UpdateInkHitTest();
        PagesPanel.UpdateLayout();
        PageScrollViewer.UpdateLayout();

        double newHeight = _pageImages[anchorIndex].Height;
        PageScrollViewer.ChangeView(null, _pageOffsets[anchorIndex] + anchorFraction * newHeight, null, true);
        UpdatePageIndicator();
    }

    // ---------- Pencil and eraser annotation ----------

    private void PencilButton_Click(object sender, RoutedEventArgs e) => SelectInkToolButton(sender);

    private void EraserButton_Click(object sender, RoutedEventArgs e) => SelectInkToolButton(sender);

    private void SelectInkToolButton(object sender)
    {
        if (sender is not ToggleButton button) return;

        if (button.IsChecked == true)
        {
            foreach (var other in GetInkToolButtons())
            {
                if (!ReferenceEquals(other, button))
                    other.IsChecked = false;
            }
        }

        RefreshInkTool();
    }

    private IEnumerable<ToggleButton> GetInkToolButtons()
    {
        foreach (var pencil in _pencilButtons)
            yield return pencil;
        yield return EraserButton;
    }

    private void RefreshInkTool()
    {
        _inkTool = InkTool.None;
        PencilPreset? selected = null;
        foreach (var pencil in _pencilButtons)
        {
            if (pencil.IsChecked == true && pencil.Tag is PencilPreset preset)
            {
                selected = preset;
                break;
            }
        }

        if (selected is not null)
        {
            _inkTool = InkTool.Pencil;
            _inkColor = selected.Color;
            _inkThicknessPx = Math.Clamp(selected.Thickness, 1, 12);

            _isSyncingPenSize = true;
            PenSizeSlider.Value = _inkThicknessPx;
            _isSyncingPenSize = false;
        }

        if (_inkTool == InkTool.None && EraserButton.IsChecked == true)
            _inkTool = InkTool.Eraser;

        PenSizeSlider.IsEnabled = _inkTool == InkTool.Pencil;
        UpdateInkHitTest();
    }

    private void LoadPencilPresets()
    {
        _pencilPresets.Clear();
        _pencilPresets.AddRange(StorageService.LoadPencils());
        if (_pencilPresets.Count == 0)
        {
            _pencilPresets.AddRange(new[]
            {
                new PencilPreset { Color = "#1A1A1A", Thickness = 2.5 },
                new PencilPreset { Color = "#D13438", Thickness = 2.5 },
                new PencilPreset { Color = "#0078D4", Thickness = 2.5 },
                new PencilPreset { Color = "#107C10", Thickness = 2.5 },
            });
        }
    }

    private void BuildPencilButtons()
    {
        PencilsPanel.Children.Clear();
        _pencilButtons.Clear();

        foreach (PencilPreset preset in _pencilPresets)
        {
            var button = new ToggleButton
            {
                Tag = preset,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(10),
                Content = new FontIcon { Glyph = "\uE70F", FontSize = 14, Foreground = BrushFromHex(preset.Color) }
            };
            ToolTipService.SetToolTip(button, PencilTooltip(preset));
            AutomationProperties.SetName(button, PencilTooltip(preset));
            button.Click += PencilButton_Click;

            PencilsPanel.Children.Add(button);
            _pencilButtons.Add(button);
        }
    }

    private static string PencilTooltip(PencilPreset preset) =>
        $"Pencil {preset.Color}, {preset.Thickness:0.#} px";

    private void AddPencilButton_Click(object sender, RoutedEventArgs e)
    {
        var color = PencilColorPicker.Color;
        string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        double thickness = Math.Clamp(NewPencilSizeSlider.Value, 1, 12);

        PencilPreset? target = null;
        foreach (var preset in _pencilPresets)
        {
            if (string.Equals(preset.Color, hex, StringComparison.OrdinalIgnoreCase))
            {
                target = preset;
                break;
            }
        }

        if (target is null)
        {
            target = new PencilPreset { Color = hex, Thickness = thickness };
            _pencilPresets.Add(target);
            BuildPencilButtons();
        }
        else
        {
            target.Thickness = thickness;
        }

        SavePencilPresets();

        foreach (var pencil in _pencilButtons)
            pencil.IsChecked = ReferenceEquals(pencil.Tag, target);

        RefreshInkTool();
        SetInkToolbarVisible(true);

        if (sender is Button button)
            button.Flyout?.Hide();
    }

    private void PenSizeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_isSyncingPenSize) return;

        _inkThicknessPx = Math.Clamp(e.NewValue, 1, 12);

        foreach (var pencil in _pencilButtons)
        {
            if (pencil.IsChecked == true && pencil.Tag is PencilPreset preset)
            {
                preset.Thickness = _inkThicknessPx;
                ToolTipService.SetToolTip(pencil, PencilTooltip(preset));
                SavePencilPresets();
                break;
            }
        }
    }

    private void SavePencilPresets()
    {
        try
        {
            StorageService.SavePencils(_pencilPresets);
        }
        catch
        {
            // A failed preset save must not block drawing.
        }
    }

    private void InkToolbarToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        SetInkToolbarVisible(InkToolbarToggleButton.IsChecked == true);
    }

    private void HideInkToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        SetInkToolbarVisible(false);
    }

    private void SetInkToolbarVisible(bool visible)
    {
        if (_isSyncingInkToolbar) return;

        _isSyncingInkToolbar = true;
        InkToolbarToggleButton.IsChecked = visible;
        _isSyncingInkToolbar = false;

        InkToolbar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        if (!visible)
        {
            foreach (var tool in GetInkToolButtons())
                tool.IsChecked = false;
            RefreshInkTool();
        }
    }

    private void UpdateInkHitTest()
    {
        bool active = _document is not null && _inkTool != InkTool.None;
        foreach (var canvas in _pageCanvases)
        {
            canvas.IsHitTestVisible = active;
            if (canvas is InkSurface surface)
                surface.ShowPenCursor = active;
        }
    }

    private void PageCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Canvas canvas || _inkTool == InkTool.None) return;

        var pointerPoint = e.GetCurrentPoint(canvas);
        if (!pointerPoint.Properties.IsLeftButtonPressed) return;

        int pageIndex = _pageCanvases.IndexOf(canvas);
        if (pageIndex < 0) return;

        _activeCanvas = canvas;
        _activePageIndex = pageIndex;
        canvas.CapturePointer(e.Pointer);

        if (_inkTool == InkTool.Eraser)
        {
            EraseInkAt(canvas, pageIndex, pointerPoint.Position);
            e.Handled = true;
            return;
        }

        double width = Math.Max(1, canvas.ActualWidth);
        double height = Math.Max(1, canvas.ActualHeight);
        var stroke = new InkStroke
        {
            Color = _inkColor,
            Thickness = _inkThicknessPx / width
        };
        AddPoint(stroke, pointerPoint.Position, width, height);

        if (!_inkByPage.TryGetValue(pageIndex, out var strokes))
        {
            strokes = new List<InkStroke>();
            _inkByPage[pageIndex] = strokes;
        }
        strokes.Add(stroke);

        _activeStroke = stroke;
        _activePath = AddStrokePath(canvas, stroke);
        UpdateStrokePath(_activePath, stroke, width, height);
        e.Handled = true;
    }

    private void PageCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Canvas canvas || !ReferenceEquals(canvas, _activeCanvas)) return;

        var position = e.GetCurrentPoint(canvas).Position;

        if (_inkTool == InkTool.Eraser)
        {
            if (_activePageIndex < 0) return;
            EraseInkAt(canvas, _activePageIndex, position);
            e.Handled = true;
            return;
        }

        if (_activeStroke is null || _activePath is null) return;

        double width = Math.Max(1, canvas.ActualWidth);
        double height = Math.Max(1, canvas.ActualHeight);

        foreach (var intermediate in e.GetIntermediatePoints(canvas))
        {
            if (IsNewInkPoint(_activeStroke, intermediate.Position, width, height))
                AddPoint(_activeStroke, intermediate.Position, width, height);
        }

        if (IsNewInkPoint(_activeStroke, position, width, height))
            AddPoint(_activeStroke, position, width, height);

        UpdateStrokePath(_activePath, _activeStroke, width, height);
        e.Handled = true;
    }

    private void PageCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Canvas canvas || !ReferenceEquals(canvas, _activeCanvas)) return;
        canvas.ReleasePointerCapture(e.Pointer);
        FinishInkStroke();
        e.Handled = true;
    }

    private void PageCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e) => FinishInkStroke();

    private void PageCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => FinishInkStroke();

    private void FinishInkStroke()
    {
        if (_activeStroke is not null)
            SaveInk();

        _activeStroke = null;
        _activePath = null;
        _activeCanvas = null;
        _activePageIndex = -1;
    }

    private static bool IsNewInkPoint(InkStroke stroke, Windows.Foundation.Point position, double width, double height)
    {
        int last = stroke.X.Count - 1;
        if (last < 0) return true;

        double dx = (position.X / width - stroke.X[last]) * width;
        double dy = (position.Y / height - stroke.Y[last]) * height;
        return Math.Abs(dx) >= 0.75 || Math.Abs(dy) >= 0.75;
    }

    private static void AddPoint(InkStroke stroke, Windows.Foundation.Point position, double width, double height)
    {
        stroke.X.Add(Math.Clamp(position.X / width, 0, 1));
        stroke.Y.Add(Math.Clamp(position.Y / height, 0, 1));
    }

    private static SolidColorBrush BrushFromHex(string hex)
    {
        string value = hex.TrimStart('#');
        if (value.Length == 6
            && byte.TryParse(value.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(value.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(value.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, r, g, b));
        }

        return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 26, 26, 26));
    }

    private static double InkCanvasWidth(Canvas canvas)
    {
        if (!double.IsNaN(canvas.Width) && canvas.Width > 0) return canvas.Width;
        return Math.Max(1, canvas.ActualWidth);
    }

    private static double InkCanvasHeight(Canvas canvas)
    {
        if (!double.IsNaN(canvas.Height) && canvas.Height > 0) return canvas.Height;
        return Math.Max(1, canvas.ActualHeight);
    }

    private static InkPath AddStrokePath(Canvas canvas, InkStroke stroke)
    {
        double width = InkCanvasWidth(canvas);
        var path = new InkPath
        {
            Stroke = BrushFromHex(stroke.Color),
            StrokeThickness = Math.Max(1.0, stroke.Thickness * width),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        canvas.Children.Add(path);
        return path;
    }

    private static void UpdateStrokePath(InkPath path, InkStroke stroke, double width, double height)
    {
        int count = stroke.X.Count;
        if (count == 0)
        {
            path.Data = null;
            return;
        }

        var points = new Windows.Foundation.Point[count];
        for (int i = 0; i < count; i++)
            points[i] = new Windows.Foundation.Point(stroke.X[i] * width, stroke.Y[i] * height);

        var figure = new PathFigure { StartPoint = points[0], IsClosed = false, IsFilled = false };

        if (count == 1)
        {
            figure.Segments.Add(new LineSegment
            {
                Point = new Windows.Foundation.Point(points[0].X + 0.1, points[0].Y)
            });
        }
        else
        {
            // Catmull-Rom curve through every point. This gives one smooth line
            // with no corners between the sampled mouse points.
            for (int i = 0; i < count - 1; i++)
            {
                var p0 = i == 0 ? points[0] : points[i - 1];
                var p1 = points[i];
                var p2 = points[i + 1];
                var p3 = i + 2 < count ? points[i + 2] : points[count - 1];

                var control1 = new Windows.Foundation.Point(
                    p1.X + (p2.X - p0.X) / 6.0,
                    p1.Y + (p2.Y - p0.Y) / 6.0);
                var control2 = new Windows.Foundation.Point(
                    p2.X - (p3.X - p1.X) / 6.0,
                    p2.Y - (p3.Y - p1.Y) / 6.0);

                figure.Segments.Add(new BezierSegment
                {
                    Point1 = control1,
                    Point2 = control2,
                    Point3 = p2
                });
            }
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        path.Data = geometry;
    }

    private void RedrawAllInk()
    {
        for (int i = 0; i < _pageCanvases.Count; i++)
            RedrawPageInk(i);
    }

    private void RedrawPageInk(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= _pageCanvases.Count) return;

        var canvas = _pageCanvases[pageIndex];
        canvas.Children.Clear();

        if (!_inkByPage.TryGetValue(pageIndex, out var strokes)) return;

        double width = InkCanvasWidth(canvas);
        double height = InkCanvasHeight(canvas);
        foreach (var stroke in strokes)
        {
            var path = AddStrokePath(canvas, stroke);
            UpdateStrokePath(path, stroke, width, height);
        }
    }

    private void EraseInkAt(Canvas canvas, int pageIndex, Windows.Foundation.Point position)
    {
        if (!_inkByPage.TryGetValue(pageIndex, out var strokes) || strokes.Count == 0) return;

        double width = Math.Max(1, canvas.ActualWidth);
        double height = Math.Max(1, canvas.ActualHeight);
        double x = position.X / width;
        double y = position.Y / height;
        double radiusX = EraserRadiusPx / width;
        double radiusY = EraserRadiusPx / height;

        int removed = strokes.RemoveAll(stroke => StrokeHit(stroke, x, y, radiusX, radiusY));
        if (removed == 0) return;

        if (strokes.Count == 0)
            _inkByPage.Remove(pageIndex);

        RedrawPageInk(pageIndex);
        SaveInk();
    }

    private static bool StrokeHit(InkStroke stroke, double x, double y, double radiusX, double radiusY)
    {
        double extra = stroke.Thickness * 0.75;
        for (int i = 0; i < stroke.X.Count; i++)
        {
            if (Math.Abs(stroke.X[i] - x) <= radiusX + extra && Math.Abs(stroke.Y[i] - y) <= radiusY + extra)
                return true;
        }
        return false;
    }

    private void LoadInkForItem(PdfItem item)
    {
        _inkByPage.Clear();
        try
        {
            string? json = StorageService.LoadInkFile(item.Id);
            if (string.IsNullOrWhiteSpace(json)) return;

            var file = JsonSerializer.Deserialize<InkPageFile>(json);
            if (file?.Pages is null) return;

            foreach (var pair in file.Pages)
            {
                if (pair.Value is { Count: > 0 })
                    _inkByPage[pair.Key] = pair.Value;
            }
        }
        catch
        {
            // Unreadable ink file: start with no strokes instead of failing the viewer.
            _inkByPage.Clear();
        }
    }

    private void SaveInk()
    {
        if (_currentItem is null) return;

        try
        {
            var file = new InkPageFile();
            foreach (var pair in _inkByPage)
            {
                if (pair.Value.Count > 0)
                    file.Pages[pair.Key] = pair.Value;
            }

            StorageService.SaveInkFile(_currentItem.Id, JsonSerializer.Serialize(file));
        }
        catch
        {
            // Best effort: a failed ink save must not break reading the PDF.
        }
    }
}

internal enum InkTool
{
    None,
    Pencil,
    Eraser
}

public sealed class InkStroke
{
    public string Color { get; set; } = "#1A1A1A";

    /// <summary>Line width as a fraction of the page width, so zoom does not change it.</summary>
    public double Thickness { get; set; } = 0.004;

    public List<double> X { get; set; } = new();
    public List<double> Y { get; set; } = new();
}

public sealed class InkPageFile
{
    public Dictionary<int, List<InkStroke>> Pages { get; set; } = new();
}

/// <summary>
/// Page ink overlay that can show a drawing cursor. UIElement.ProtectedCursor
/// is protected, so a small Canvas subclass is needed to set it.
/// </summary>
internal sealed class InkSurface : Canvas
{
    private static readonly InputSystemCursor DrawingCursor =
        InputSystemCursor.Create(InputSystemCursorShape.Cross);

    private bool _showDrawingCursor;

    public bool ShowPenCursor
    {
        get => _showDrawingCursor;
        set
        {
            if (_showDrawingCursor == value) return;
            _showDrawingCursor = value;
            ProtectedCursor = value ? DrawingCursor : null;
        }
    }
}
