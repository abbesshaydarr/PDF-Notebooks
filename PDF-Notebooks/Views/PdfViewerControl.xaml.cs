using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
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
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;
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
    private NoteboxManifest _manifest = new();
    private List<NoteboxPage> Pages => _manifest.Pages;
    private string? _packagePath;
    private IRandomAccessStream? _sourceStream;
    private bool _resetScrollToCurrentPage;
    private readonly List<CanvasBitmap?> _pageBitmaps = new();
    private readonly List<Canvas> _pageCanvases = new();
    private readonly List<double> _pageOffsets = new();
    private readonly List<double> _pagePointWidths = new();
    private readonly List<double> _pagePointHeights = new();
    private readonly List<double> _pageLefts = new();
    private InkSurface? _canvasInkSurface;
    private double _canvasWorldLeft;
    private double _canvasWorldTop;
    private double _canvasWorldWidth;
    private double _canvasWorldHeight;
    private double _canvasPage0X;
    private double _canvasPage0Y;
    private const double InfiniteCanvasPoints = 20000;
    private const double CanvasPageGapPoints = 24;
    private const int CanvasPageIndex = -1;
    private readonly List<double> _pageRenderedScales = new();
    private readonly Dictionary<int, List<InkStroke>> _inkByPage = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _notesSaveTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _renderTimer;
    private bool _scrollInProgress;
    private bool _pageChangedPending;
    private double _wheelScrollStep = 480; // screen points per wheel notch (linear, no acceleration)
    private double? _wheelTargetX;
    private double? _wheelTargetY;
    private long _wheelLastTick;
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
    private const double MaxRenderSide = 8192;
    private const double ResolutionOversample = 2.0;
    private const double PagePadding = 20.0;
    private const double PageSpacing = 16.0;
    private double _contentWidth;
    private double _contentHeight;
    private bool _isRebuilding;
    private bool _rebuildRequested;
    private InkTool _inkTool;
    private string _inkColor = "#1A1A1A";
    private string _highlighterColor = "#FACC15";
    private double _highlighterThicknessPx = 18.0;
    private readonly HashSet<InkSurface> _hoveredSurfaces = new();
    private Windows.Foundation.Point? _lastCursorPos;
    private Canvas? _activeCanvas;
    private InkPath? _activePath;
    private InkStroke? _activeStroke;
    private int _activePageIndex = -1;
    private readonly List<PencilPreset> _pencilPresets = new();
    private readonly List<ToggleButton> _pencilButtons = new();
    private bool _isSyncingInkToolbar;
    private PathFigure? _activeFigure;
    private readonly List<Windows.Foundation.Point> _activeDipPoints = new();
    private int _activeEmittedSegments;
    private bool _activeIsDot;
    private double _activeEmaX;
    private double _activeEmaY;
    private bool _scrollManipulationSuppressed;
    private ScrollingScrollMode _savedHorizontalScrollMode = ScrollingScrollMode.Auto;
    private ScrollingScrollMode _savedVerticalScrollMode = ScrollingScrollMode.Enabled;
    private bool _isPanning;
    private Pointer? _panPointer;
    private double _panStartHorizontal;
    private double _panStartVertical;
    private Windows.Foundation.Point _panStartPoint;
    private bool _isDraggingPage;
    private bool _isUpdatingLockButton;
    private Pointer? _dragPagePointer;
    private int _dragDisplayIndex = -1;
    private Windows.Foundation.Point _dragStartPointer;
    private double _dragStartCanvasX;
    private double _dragStartCanvasY;
    private Flyout? _pencilEditFlyout;
    private ColorPicker? _editPencilColorPicker;
    private Slider? _editPencilSizeSlider;
    private PencilPreset? _editPencilPreset;
    private readonly List<InkUndoAction> _undoStack = new();
    private readonly List<InkUndoAction> _redoStack = new();
    private readonly List<(int Index, InkStroke Stroke)> _pendingErase = new();

    /// <summary>Weight of each new raw sample when smoothing a stroke (0 = frozen, 1 = raw).</summary>
    private const double InkSmoothingAlpha = 0.5;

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

        _renderTimer = DispatcherQueue.CreateTimer();
        _renderTimer.Interval = TimeSpan.FromMilliseconds(50);
        _renderTimer.IsRepeating = false;
        _renderTimer.Tick += async (_, _) => await RunScheduledPageRenderAsync();

        LoadPencilPresets();
        BuildPencilButtons();
        PencilColorPicker.Color = Microsoft.UI.ColorHelper.FromArgb(255, 209, 52, 56);

        AddHandler(KeyDownEvent, new KeyEventHandler(Root_KeyDown), true);
        // ScrollView handles PointerWheelChanged internally and marks it handled,
        // so subscribe with handledEventsToo to enforce linear custom scroll speed.
        PageScrollViewer.AddHandler(
            PointerWheelChangedEvent,
            new PointerEventHandler(PageScrollViewer_PointerWheelChanged),
            true);
        PageScrollViewer.AddHandler(
            PointerMovedEvent,
            new PointerEventHandler(PageScrollViewer_CursorMoved),
            true);

        Unloaded += (_, _) => CleanupForClose();

        // Middle mouse button (wheel button) drags the page like a hand tool.
        PageScrollViewer.PointerPressed += PageScrollViewer_PanPressed;
        PageScrollViewer.PointerMoved += PageScrollViewer_PanMoved;
        PageScrollViewer.PointerReleased += PageScrollViewer_PanReleased;
        PageScrollViewer.PointerCanceled += PageScrollViewer_PanCanceled;
        PageScrollViewer.PointerCaptureLost += PageScrollViewer_PanCaptureLost;
        PageCanvas.PointerPressed += PageCanvas_PanPressed;
        PageCanvas.PointerMoved += PageCanvas_PanMoved;
        PageCanvas.PointerReleased += PageCanvas_PanReleased;
        PageCanvas.PointerCanceled += PageCanvas_PanCanceled;
        PageCanvas.PointerCaptureLost += PageCanvas_PanCaptureLost;
        PageCanvas.RightTapped += PageCanvas_RightTapped;

        // Left-button drag moves a page on the canvas (canvas mode only).
        PageCanvas.PointerPressed += PageCanvas_DragPagePressed;
        PageCanvas.PointerMoved += PageCanvas_DragPageMoved;
        PageCanvas.PointerReleased += PageCanvas_DragPageReleased;
        PageCanvas.PointerCanceled += PageCanvas_DragPageCanceled;
        PageCanvas.PointerCaptureLost += PageCanvas_DragPageCaptureLost;
    }

    /// <summary>
    /// Releases Win2D and PDF resources when the window closes, so nothing
    /// renders or touches the XAML tree after the window is gone.
    /// </summary>
    private void CleanupForClose()
    {
        try
        {
            _notesSaveTimer.Stop();
            _renderTimer.Stop();
            _renderVersion++;
            _scrollInProgress = false;
            _isRebuilding = false;
            _rebuildRequested = false;
            ClearPageSurface();
            _sourceStream?.Dispose();
            _sourceStream = null;
            _document = null;
            PageCanvas.RemoveFromVisualTree();
        }
        catch
        {
            // The window is already closing; a cleanup failure must not crash the app.
        }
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

    public void ApplyScrollStep(int stepPx)
    {
        _wheelScrollStep = Math.Clamp(stepPx, 120, 1200);
        _wheelTargetX = null;
        _wheelTargetY = null;
    }

    public void UpdateTitle(string title)
    {
        PdfTitleText.Text = title;
    }

    public async Task LoadAsync(PdfItem item, string fullPath)
    {
        FinishInkStroke();
        _undoStack.Clear();
        _redoStack.Clear();
        UpdateUndoRedoButtons();
        FlushNotesSave();
        _renderTimer.Stop();
        _scrollInProgress = false;
        InkToolbarToggleButton.IsEnabled = false;
        SetInkToolbarVisible(false);

        int loadVersion = ++_renderVersion;
        _document = null;
        _currentItem = item;
        LoadingRing.IsActive = true;
        EmptyState.Visibility = Visibility.Collapsed;
        PageScrollViewer.Visibility = Visibility.Visible;
        ClearPageSurface();
        _inkByPage.Clear();
        SetNavigationEnabled(false);
        LoadNotesForItem(item);

        try
        {
            ZoomSlider.Value = Math.Clamp(DefaultZoomPercent, 50, 250);
            _zoom = ZoomSlider.Value / 100.0;

            _manifest = new NoteboxManifest();
            _packagePath = null;
            _sourceStream?.Dispose();
            _sourceStream = null;
            _resetScrollToCurrentPage = true;
            _canvasWorldLeft = _canvasWorldTop = _canvasWorldWidth = _canvasWorldHeight = 0;
            _canvasPage0X = _canvasPage0Y = 0;

            PdfDocument document;
            if (fullPath.EndsWith(NoteboxService.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                var package = await NoteboxService.ReadPackageAsync(fullPath);
                if (loadVersion != _renderVersion) return;

                _manifest = package.Manifest;
                _packagePath = fullPath;
                _sourceStream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(_sourceStream))
                {
                    writer.WriteBytes(package.PdfBytes);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                    writer.DetachStream();
                }
                _sourceStream.Seek(0);
                document = await PdfDocument.LoadFromStreamAsync(_sourceStream);
            }
            else
            {
                var file = await StorageFile.GetFileFromPathAsync(fullPath);
                if (loadVersion != _renderVersion) return;
                document = await PdfDocument.LoadFromFileAsync(file);
            }
            if (loadVersion != _renderVersion) return;

            _document = document;
            UpdateLockUi();
            bool manifestChanged = SyncPagesWithDocument((int)document.PageCount);
            LoadInkForItem(item);
            InkToolbarToggleButton.IsEnabled = true;
            SetInkToolbarVisible(true);
            item.PageCount = (int)_document.PageCount;
            _currentPageIndex = _document.PageCount == 0 || !RememberLastPage
                ? 0
                : Math.Clamp(item.LastPageViewed - 1, 0, Pages.Count - 1);
            PdfTitleText.Text = item.Title;

            if (manifestChanged)
                await SaveManifestAsync();

            await RenderDocumentAsync();

            // When another PDF opens, show the whole current page (fit) instead of
            // leaving the view in a blank part of the canvas.
            if (ReferenceEquals(_document, document) && _manifest.Canvas.Enabled)
                FitCurrentPageToView();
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
        FinishInkStroke();
        _undoStack.Clear();
        _redoStack.Clear();
        UpdateUndoRedoButtons();
        FlushNotesSave();
        _renderTimer.Stop();
        _scrollInProgress = false;
        _renderVersion++;
        _document = null;
        _currentItem = null;
        _manifest = new NoteboxManifest();
        UpdateLockUi();
        _packagePath = null;
        _sourceStream?.Dispose();
        _sourceStream = null;
        _canvasWorldLeft = _canvasWorldTop = _canvasWorldWidth = _canvasWorldHeight = 0;
        _canvasPage0X = _canvasPage0Y = 0;
        _canvasInkSurface = null;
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
        ClearPageSurface();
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
        PageLayoutButton.IsEnabled = enabled && pageCount > 0;
        CanvasButton.IsEnabled = enabled && pageCount > 0;
        PagesLockButton.IsEnabled = enabled && pageCount > 0;
        UpdateLockUi();
    }

    /// <summary>
    /// Makes the manifest page list match the PDF page count. Pages keep their
    /// size overrides and canvas positions when their source page still exists.
    /// </summary>
    private bool SyncPagesWithDocument(int sourcePageCount)
    {
        bool valid = Pages.Count == sourcePageCount;
        if (valid)
        {
            var seen = new HashSet<int>();
            foreach (var page in Pages)
            {
                if (page.SourcePageIndex < 0 || page.SourcePageIndex >= sourcePageCount || !seen.Add(page.SourcePageIndex))
                {
                    valid = false;
                    break;
                }
            }
        }
        if (valid) return false;

        var bySource = new Dictionary<int, NoteboxPage>();
        foreach (var page in Pages)
        {
            if (page.SourcePageIndex >= 0 && page.SourcePageIndex < sourcePageCount)
                bySource.TryAdd(page.SourcePageIndex, page);
        }

        var rebuilt = new List<NoteboxPage>(sourcePageCount);
        for (int i = 0; i < sourcePageCount; i++)
        {
            if (bySource.TryGetValue(i, out var existing))
                rebuilt.Add(existing);
            else
                rebuilt.Add(new NoteboxPage { SourcePageIndex = i });
        }

        _manifest.Pages = rebuilt;
        return true;
    }

    /// <summary>Returns the source PDF page index for a page in display order.</summary>
    private int SourcePageFor(int displayIndex) =>
        displayIndex >= 0 && displayIndex < Pages.Count ? Pages[displayIndex].SourcePageIndex : displayIndex;

    private async Task SaveManifestAsync()
    {
        if (_packagePath is null) return;
        try
        {
            await NoteboxService.SaveManifestAsync(_packagePath, _manifest);
        }
        catch
        {
            // Page edits stay in memory if the package cannot be written.
        }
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
        int pageCount = Pages.Count;
        if (pageCount == 0)
        {
            ShowError(_currentItem?.Title ?? string.Empty, "This PDF has no pages.");
            return;
        }

        // Keep the reader on the same part of the same page after zoom.
        int anchorIndex = Math.Clamp(_currentPageIndex, 0, pageCount - 1);
        double anchorFraction = 0;
        if (_resetScrollToCurrentPage)
        {
            _resetScrollToCurrentPage = false;
        }
        else if (anchorIndex < _pageOffsets.Count && anchorIndex < _pagePointHeights.Count)
        {
            double anchorHeight = PageDisplayHeight(anchorIndex);
            if (anchorHeight > 0)
            {
                anchorFraction = Math.Clamp(
                    (PageScrollViewer.VerticalOffset - _pageOffsets[anchorIndex]) / anchorHeight, 0, 1);
            }
        }

        _currentPageIndex = Math.Clamp(_currentPageIndex, 0, pageCount - 1);
        ClearPageSurface();

        // Read the effective page sizes first so the canvas layout can use them.
        var pageWidths = new double[pageCount];
        var pageHeights = new double[pageCount];
        for (int i = 0; i < pageCount; i++)
        {
            NoteboxPage pageInfo = Pages[i];
            using PdfPage page = _document.GetPage((uint)pageInfo.SourcePageIndex);
            pageWidths[i] = Math.Max(1, pageInfo.Width ?? page.Size.Width);
            pageHeights[i] = Math.Max(1, pageInfo.Height ?? page.Size.Height);
        }

        bool canvasMode = _manifest.Canvas.Enabled;
        double oldLeft = _canvasWorldLeft;
        double oldTop = _canvasWorldTop;
        double oldWidth = _canvasWorldWidth;
        double oldHeight = _canvasWorldHeight;
        double oldPage0X = _canvasPage0X;
        double oldPage0Y = _canvasPage0Y;

        if (canvasMode)
        {
            ApplyCanvasLayout(pageWidths, pageHeights);
            RemapCanvasInkToNewLayout(oldLeft, oldTop, oldWidth, oldHeight, oldPage0X, oldPage0Y);
        }

        if (canvasMode)
        {
            _canvasInkSurface = CreateInkSurface();
            InkOverlay.Children.Add(_canvasInkSurface);
        }

        for (int i = 0; i < pageCount; i++)
        {
            var canvas = CreateInkSurface();
            _pageOffsets.Add(0);
            _pageLefts.Add(0);
            _pagePointWidths.Add(pageWidths[i]);
            _pagePointHeights.Add(pageHeights[i]);
            _pageCanvases.Add(canvas);
            _pageBitmaps.Add(null);
            _pageRenderedScales.Add(0);
            InkOverlay.Children.Add(canvas);
        }

        UpdatePageSurfaceLayout();
        PageCanvas.Invalidate();
        RedrawAllInk();
        UpdateInkHitTest();

        UpdateToolbarPageDisplay(pageCount);
        PagesPanel.UpdateLayout();
        PageScrollViewer.UpdateLayout();

        double targetOffset = _pageOffsets[anchorIndex] + anchorFraction * PageDisplayHeight(anchorIndex);
        double targetX = canvasMode ? CenterPageX(anchorIndex) : PageScrollViewer.HorizontalOffset;
        ScrollToOffset(targetX, targetOffset);

        UpdatePageIndicator();
        await RunScheduledPageRenderAsync();
    }

        private double PageDisplayWidth(int index) => _pagePointWidths[index] * _zoom;

    private double PageDisplayHeight(int index) => _pagePointHeights[index] * _zoom;

    private double PageLeft(int index) =>
        index >= 0 && index < _pageLefts.Count ? _pageLefts[index] : 0;

    private double PageTop(int index) =>
        index >= 0 && index < _pageOffsets.Count ? _pageOffsets[index] : 0;

    private InkSurface CreateInkSurface()
    {
        var canvas = new InkSurface
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsHitTestVisible = false
        };
        canvas.PointerPressed += PageCanvas_PointerPressed;
        canvas.PointerMoved += PageCanvas_PointerMoved;
        canvas.PointerReleased += PageCanvas_PointerReleased;
        canvas.PointerCanceled += PageCanvas_PointerCanceled;
        canvas.PointerCaptureLost += PageCanvas_PointerCaptureLost;
        canvas.RightTapped += PageCanvas_RightTapped;
        canvas.PointerEntered += InkSurface_PointerEntered;
        canvas.PointerExited += InkSurface_PointerExited;
        return canvas;
    }

    private void ApplyCanvasLayout(double[] pageWidths, double[] pageHeights)
    {
        var cfg = _manifest.Canvas;
        double stackWidth = 0;
        double stackHeight = 0;
        for (int i = 0; i < pageWidths.Length; i++)
        {
            stackWidth = Math.Max(stackWidth, pageWidths[i]);
            stackHeight += pageHeights[i] + (i > 0 ? CanvasPageGapPoints : 0);
        }

        double sheetWidth;
        double sheetHeight;
        if (cfg.IsInfinite)
        {
            sheetWidth = Math.Max(InfiniteCanvasPoints, stackWidth + 2000);
            sheetHeight = Math.Max(InfiniteCanvasPoints, stackHeight + 2000);
        }
        else
        {
            sheetWidth = Math.Clamp(cfg.Width, 100, 100000);
            sheetHeight = Math.Clamp(cfg.Height, 100, 100000);
        }

        _canvasWorldLeft = 0;
        _canvasWorldTop = 0;
        _canvasWorldWidth = sheetWidth;
        _canvasWorldHeight = sheetHeight;

        // Saved page positions are kept. Only pages with no saved position yet
        // get the default centered stack layout, and every page is clamped to
        // the canvas so it cannot be moved out of view.
        bool hasSavedLayout = false;
        for (int i = 0; i < Pages.Count && i < pageWidths.Length; i++)
        {
            if (Pages[i].CanvasX != 0 || Pages[i].CanvasY != 0)
            {
                hasSavedLayout = true;
                break;
            }
        }

        if (!hasSavedLayout)
        {
            double contentLeft = Math.Max(0, (sheetWidth - stackWidth) / 2.0);
            double contentTop = Math.Max(0, (sheetHeight - stackHeight) / 2.0);
            double y = contentTop;
            for (int i = 0; i < Pages.Count && i < pageWidths.Length; i++)
            {
                Pages[i].CanvasX = contentLeft + (stackWidth - pageWidths[i]) / 2.0;
                Pages[i].CanvasY = y;
                y += pageHeights[i] + CanvasPageGapPoints;
            }
        }
        else
        {
            for (int i = 0; i < Pages.Count && i < pageWidths.Length; i++)
            {
                double maxX = Math.Max(0, sheetWidth - pageWidths[i]);
                double maxY = Math.Max(0, sheetHeight - pageHeights[i]);
                Pages[i].CanvasX = Math.Clamp(Pages[i].CanvasX, 0, maxX);
                Pages[i].CanvasY = Math.Clamp(Pages[i].CanvasY, 0, maxY);
            }
        }

        _canvasPage0X = Pages.Count > 0 ? Pages[0].CanvasX : 0;
        _canvasPage0Y = Pages.Count > 0 ? Pages[0].CanvasY : 0;
    }

    private void RemapCanvasInkToNewLayout(
        double oldLeft, double oldTop, double oldWidth, double oldHeight,
        double oldPage0X, double oldPage0Y)
    {
        if (oldWidth <= 0 || oldHeight <= 0) return;
        if (!_inkByPage.TryGetValue(CanvasPageIndex, out var strokes) || strokes.Count == 0) return;
        if (Pages.Count == 0) return;

        double newWidth = _canvasWorldWidth;
        double newHeight = _canvasWorldHeight;
        double newPage0X = Pages[0].CanvasX;
        double newPage0Y = Pages[0].CanvasY;

        foreach (var stroke in strokes)
        {
            for (int i = 0; i < stroke.X.Count; i++)
            {
                double worldX = oldLeft + stroke.X[i] * oldWidth - oldPage0X + newPage0X;
                double worldY = oldTop + stroke.Y[i] * oldHeight - oldPage0Y + newPage0Y;
                stroke.X[i] = (worldX - _canvasWorldLeft) / newWidth;
                stroke.Y[i] = (worldY - _canvasWorldTop) / newHeight;
            }
            stroke.Thickness = stroke.Thickness * oldWidth / newWidth;
        }
    }

    private void ClearPageSurface()
    {
        foreach (var bitmap in _pageBitmaps)
            bitmap?.Dispose();

        _pageBitmaps.Clear();
        InkOverlay.Children.Clear();
        _canvasInkSurface = null;
        _pageCanvases.Clear();
        _hoveredSurfaces.Clear();
        HideToolCursorOverlay();
        _pageOffsets.Clear();
        _pageLefts.Clear();
        _pagePointWidths.Clear();
        _pagePointHeights.Clear();
        _pageRenderedScales.Clear();
        _contentWidth = 0;
        _contentHeight = 0;
        PagesPanel.Width = 0;
        PagesPanel.Height = 0;
        PageCanvas.Width = 0;
        PageCanvas.Height = 0;
        InkOverlay.Width = 0;
        InkOverlay.Height = 0;
    }

    private void UpdatePageSurfaceLayout()
    {
        int count = _pageCanvases.Count;
        if (_manifest.Canvas.Enabled)
        {
            _contentWidth = Math.Max(1, _canvasWorldWidth * _zoom);
            _contentHeight = Math.Max(1, _canvasWorldHeight * _zoom);
        }
        else
        {
            double maxWidth = 0;
            for (int i = 0; i < count; i++)
                maxWidth = Math.Max(maxWidth, PageDisplayWidth(i));

            _contentWidth = maxWidth + PagePadding * 2;
            _contentHeight = PagePadding * 2;
            double offset = PagePadding;
            for (int i = 0; i < count; i++)
            {
                while (_pageOffsets.Count <= i) _pageOffsets.Add(0);
                _pageOffsets[i] = offset;
                offset += _pagePointHeights[i] * _zoom + PageSpacing;
            }
            if (count > 0)
                _contentHeight = offset - PageSpacing + PagePadding;
        }

        PagesPanel.Width = _contentWidth;
        PagesPanel.Height = _contentHeight;
        PageCanvas.Width = _contentWidth;
        PageCanvas.Height = _contentHeight;
        InkOverlay.Width = _contentWidth;
        InkOverlay.Height = _contentHeight;

        if (_canvasInkSurface is not null)
        {
            _canvasInkSurface.Width = _contentWidth;
            _canvasInkSurface.Height = _contentHeight;
            Canvas.SetLeft(_canvasInkSurface, 0);
            Canvas.SetTop(_canvasInkSurface, 0);
        }

        for (int i = 0; i < count; i++)
        {
            while (_pageLefts.Count <= i) _pageLefts.Add(0);
            if (_manifest.Canvas.Enabled && i < Pages.Count)
            {
                _pageOffsets[i] = Pages[i].CanvasY * _zoom;
                _pageLefts[i] = Pages[i].CanvasX * _zoom;
            }
            else if (i < _pagePointWidths.Count)
            {
                _pageLefts[i] = Math.Max(0, (_contentWidth - PageDisplayWidth(i)) / 2.0);
            }

            var canvas = _pageCanvases[i];
            canvas.Width = PageDisplayWidth(i);
            canvas.Height = PageDisplayHeight(i);
            Canvas.SetLeft(canvas, PageLeft(i));
            Canvas.SetTop(canvas, PageTop(i));
        }
    }

    private void PageCanvas_RegionsInvalidated(CanvasVirtualControl sender, CanvasRegionsInvalidatedEventArgs args)
    {
        if (_pageOffsets.Count == 0) return;

        bool canvasMode = _manifest.Canvas.Enabled;
        foreach (var region in args.InvalidatedRegions)
        {
            using var ds = sender.CreateDrawingSession(region);
            if (canvasMode)
            {
                ds.FillRectangle(new Windows.Foundation.Rect(0, 0, _contentWidth, _contentHeight), Microsoft.UI.Colors.White);
                DrawCanvasBackground(ds, region);
                if (!_manifest.Canvas.IsInfinite)
                {
                    ds.DrawRectangle(
                        new Windows.Foundation.Rect(0.5, 0.5, Math.Max(1, _contentWidth - 1), Math.Max(1, _contentHeight - 1)),
                        Windows.UI.Color.FromArgb(90, 128, 128, 128),
                        1f);
                }
            }
            for (int i = 0; i < _pageOffsets.Count; i++)
            {
                double left = PageLeft(i);
                double width = PageDisplayWidth(i);
                double top = PageTop(i);
                double height = PageDisplayHeight(i);
                if (top + height < region.Top || top > region.Bottom ||
                    left + width < region.Left || left > region.Right)
                    continue;

                if (canvasMode)
                {
                    // Subtle drop shadow + hairline border so white PDF margins
                    // stand out clearly against the infinite canvas.
                    ds.FillRectangle(
                        new Windows.Foundation.Rect(left + 4, top + 6, width, height),
                        Windows.UI.Color.FromArgb(24, 0, 0, 0));
                    ds.DrawRectangle(
                        new Windows.Foundation.Rect(left - 0.5, top - 0.5, width + 1, height + 1),
                        Windows.UI.Color.FromArgb(65, 110, 110, 110),
                        1f);
                }

                CanvasBitmap? bitmap = i < _pageBitmaps.Count ? _pageBitmaps[i] : null;
                if (bitmap is null) continue;

                ds.DrawImage(bitmap, new Windows.Foundation.Rect(left, top, width, height));
            }
        }
    }

    private void DrawCanvasBackground(CanvasDrawingSession ds, Windows.Foundation.Rect region)
    {
        string pattern = _manifest.Canvas.Background;
        if (string.Equals(pattern, "None", StringComparison.OrdinalIgnoreCase))
            return;

        // 24 PDF-point spacing scales naturally with zoom. Skip drawing if too dense.
        double spacing = 24.0 * _zoom;
        if (spacing < 8.0) return;

        double startX = Math.Floor(region.Left / spacing) * spacing;
        double startY = Math.Floor(region.Top / spacing) * spacing;

        if (string.Equals(pattern, "Grid", StringComparison.OrdinalIgnoreCase))
        {
            var lineColor = Windows.UI.Color.FromArgb(28, 90, 100, 120);
            for (double x = startX; x <= region.Right; x += spacing)
                ds.DrawLine((float)x, (float)region.Top, (float)x, (float)region.Bottom, lineColor, 1f);
            for (double y = startY; y <= region.Bottom; y += spacing)
                ds.DrawLine((float)region.Left, (float)y, (float)region.Right, (float)y, lineColor, 1f);
        }
        else if (string.Equals(pattern, "Lines", StringComparison.OrdinalIgnoreCase))
        {
            var lineColor = Windows.UI.Color.FromArgb(32, 90, 100, 120);
            for (double y = startY; y <= region.Bottom; y += spacing)
                ds.DrawLine((float)region.Left, (float)y, (float)region.Right, (float)y, lineColor, 1f);
        }
        else
        {
            // Default: subtle dot grid.
            var dotColor = Windows.UI.Color.FromArgb(52, 110, 120, 140);
            float radius = Math.Clamp((float)(1.2 * _zoom), 0.9f, 2.0f);
            for (double y = startY; y <= region.Bottom; y += spacing)
            {
                for (double x = startX; x <= region.Right; x += spacing)
                    ds.FillCircle((float)x, (float)y, radius, dotColor);
            }
        }
    }

    private void UpdateToolbarPageDisplay(int pageCount)
    {
        PageNumberBox.Text = (_currentPageIndex + 1).ToString();
        PageTotalText.Text = $"of {pageCount}";
        SetNavigationEnabled(true);
    }

    /// <summary>Shows the display page that holds the given source PDF page.</summary>
    public void NavigateToSourcePage(int sourcePageIndex)
    {
        if (_document is null || Pages.Count == 0) return;

        int displayIndex = Pages.FindIndex(p => p.SourcePageIndex == sourcePageIndex);
        if (displayIndex < 0) displayIndex = sourcePageIndex;
        if (displayIndex < 0 || displayIndex >= Pages.Count) return;

        NavigateToPage(displayIndex + 1);
        if (_manifest.Canvas.Enabled)
            CenterPageInView(displayIndex);
    }

    private void NavigateToPage(int oneBasedPage)
    {
        if (_document is null || _document.PageCount == 0 || _pageOffsets.Count == 0) return;

        int targetIndex = Math.Clamp(oneBasedPage - 1, 0, (int)_document.PageCount - 1);
        _currentPageIndex = targetIndex;
        UpdateToolbarPageDisplay((int)_document.PageCount);
        double targetX = _manifest.Canvas.Enabled ? CenterPageX(targetIndex) : PageScrollViewer.HorizontalOffset;
        ScrollToOffset(targetX, _pageOffsets[targetIndex]);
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

    private void FitWidthButton_Click(object sender, RoutedEventArgs e) => FitCurrentPageToView();

    private void FitCurrentPageToView()
    {
        if (_document is null || _document.PageCount == 0) return;
        if (_pageOffsets.Count == 0 || _pagePointWidths.Count == 0 || _pagePointHeights.Count == 0) return;

        int index = Math.Clamp(_currentPageIndex, 0, _pagePointHeights.Count - 1);
        double pageWidth = _pagePointWidths[index];
        double pageHeight = _pagePointHeights[index];
        double viewportWidth = PageScrollViewer.ViewportWidth;
        double viewportHeight = PageScrollViewer.ViewportHeight;
        if (pageWidth <= 0 || pageHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0) return;

        // Fit the whole current page into the view: use the smaller of the width
        // and height scales, so no part of the page is cut off.
        const double margin = 16;
        double availableWidth = Math.Max(100, viewportWidth - margin * 2);
        double availableHeight = Math.Max(100, viewportHeight - margin * 2);
        double fitPercent = Math.Min(availableWidth / pageWidth, availableHeight / pageHeight) * 100.0;
        double targetZoomPercent = Math.Clamp(Math.Floor(fitPercent), ZoomSlider.Minimum, ZoomSlider.Maximum);

        _currentPageIndex = index;
        ZoomSlider.Value = targetZoomPercent;

        // Put the current page in the view. The zoom change keeps the old scroll
        // position, which can leave the page outside the view on the canvas.
        CenterPageInView(index);

        // The scroll area size can update after the zoom layout. Center again on
        // the next UI pass so the page is not clamped to a blank canvas corner.
        var document = _document;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ReferenceEquals(_document, document) && index < _pageOffsets.Count)
                CenterPageInView(index);
        });
    }

    private void CenterPageInView(int index)
    {
        if (index < 0 || index >= _pageOffsets.Count) return;

        double viewportWidth = PageScrollViewer.ViewportWidth;
        double viewportHeight = PageScrollViewer.ViewportHeight;
        bool canvasMode = _manifest.Canvas.Enabled;

        double targetX = canvasMode
            ? PageLeft(index) + (PageDisplayWidth(index) - viewportWidth) / 2.0
            : 0;
        double targetY = canvasMode
            ? _pageOffsets[index] + (PageDisplayHeight(index) - viewportHeight) / 2.0
            : _pageOffsets[index];

        double maxX = Math.Max(0, _contentWidth - viewportWidth);
        double maxY = Math.Max(0, _contentHeight - viewportHeight);
        ScrollToOffset(Math.Clamp(targetX, 0, maxX), Math.Clamp(targetY, 0, maxY));
    }

    private void PageScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(PageScrollViewer).Properties;
        int delta = properties.MouseWheelDelta;
        if (delta == 0) return;

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (ctrlState.HasFlag(CoreVirtualKeyStates.Down))
        {
            double zoomStep = delta > 0 ? 10 : -10;
            ZoomSlider.Value = Math.Clamp(ZoomSlider.Value + zoomStep, ZoomSlider.Minimum, ZoomSlider.Maximum);
            e.Handled = true;
            return;
        }

        if (_document is null) return;

        // One wheel notch always moves the same distance. There is no acceleration
        // and no scroll animation, so the view moves at a constant, faster speed.
        double distance = (delta / 120.0) * _wheelScrollStep;

        var shiftState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        bool horizontal = properties.IsHorizontalMouseWheel || shiftState.HasFlag(CoreVirtualKeyStates.Down);

        long now = Environment.TickCount64;
        if (_wheelTargetX is null || _wheelTargetY is null || now - _wheelLastTick > 400)
        {
            _wheelTargetX = PageScrollViewer.HorizontalOffset;
            _wheelTargetY = PageScrollViewer.VerticalOffset;
        }
        _wheelLastTick = now;

        if (horizontal)
        {
            double maxX = Math.Max(0, _contentWidth - PageScrollViewer.ViewportWidth);
            _wheelTargetX = Math.Clamp(_wheelTargetX.Value - distance, 0, maxX);
        }
        else
        {
            double maxY = Math.Max(0, _contentHeight - PageScrollViewer.ViewportHeight);
            _wheelTargetY = Math.Clamp(_wheelTargetY.Value - distance, 0, maxY);
        }

        PageScrollViewer.ScrollTo(
            _wheelTargetX.Value,
            _wheelTargetY.Value,
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        e.Handled = true;
    }

    private void ScrollToVerticalOffset(double offset)
    {
        _wheelTargetX = null;
        _wheelTargetY = null;
        PageScrollViewer.ScrollTo(
            PageScrollViewer.HorizontalOffset,
            offset,
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    private void ScrollToOffset(double horizontalOffset, double verticalOffset)
    {
        _wheelTargetX = null;
        _wheelTargetY = null;
        PageScrollViewer.ScrollTo(
            Math.Max(0, horizontalOffset),
            Math.Max(0, verticalOffset),
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    private double CenterPageX(int index)
    {
        if (index < 0 || index >= _pageLefts.Count) return 0;
        double x = PageLeft(index) + PageDisplayWidth(index) / 2.0 - PageScrollViewer.ViewportWidth / 2.0;
        return Math.Clamp(x, 0, Math.Max(0, _contentWidth - PageScrollViewer.ViewportWidth));
    }

    private void PageScrollViewer_ViewChanged(ScrollView sender, object args)
    {
        UpdatePageIndicator();

        // Rendering page bitmaps while the view is moving makes scrolling stutter.
        // Every view change restarts the timer, so pages render after scrolling stops.
        _scrollInProgress = true;
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private async Task RunScheduledPageRenderAsync()
    {
        _renderTimer.Stop();
        _scrollInProgress = false;

        if (_pageChangedPending)
        {
            _pageChangedPending = false;
            PageChanged?.Invoke(this, _currentPageIndex + 1);
        }

        try
        {
            await RenderVisiblePagesAsync();
        }
        catch
        {
            // A failed page render must not break scrolling.
        }
    }

    private async Task RenderVisiblePagesAsync()
    {
        if (_document is null || _pageOffsets.Count == 0) return;
        if (_scrollInProgress)
        {
            _renderRequested = true;
            return;
        }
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

                // Render page bitmaps at 2x display scale for sharp text and vectors,
                // capped safely by MaxRenderSide so memory stays bounded.
                double displayScale = XamlRoot?.RasterizationScale ?? 1.0;
                double renderScale = Math.Max(0.5, _zoom * displayScale * ResolutionOversample);

                while (renderVersion == _renderVersion && _document is not null)
                {
                    (int firstVisible, int lastVisible) = GetVisiblePageRange();
                    int firstCached = Math.Max(0, firstVisible - 1);
                    int lastCached = Math.Min(_pageOffsets.Count - 1, lastVisible + 1);

                    for (int i = 0; i < _pageBitmaps.Count; i++)
                    {
                        if (i < firstCached || i > lastCached)
                        {
                            _pageBitmaps[i]?.Dispose();
                            _pageBitmaps[i] = null;
                            _pageRenderedScales[i] = 0;
                        }
                    }

                    int pageIndex = FindUnrenderedPage(firstVisible, lastVisible, renderScale);
                    if (pageIndex < 0 && firstCached < firstVisible)
                        pageIndex = FindUnrenderedPage(firstCached, firstVisible - 1, renderScale);
                    if (pageIndex < 0 && lastVisible < lastCached)
                        pageIndex = FindUnrenderedPage(lastVisible + 1, lastCached, renderScale);
                    if (pageIndex < 0) break;

                    // Render the source page at the size it is shown on screen, so
                    // every zoom level gets a fresh bitmap at full quality.
                    using PdfPage page = _document.GetPage((uint)SourcePageFor(pageIndex));

                    // Cap the bitmap size. A big page at high zoom can ask for a bitmap
                    // so large that memory runs out, and the page goes black.
                    double pixelWidth = Math.Max(1, _pagePointWidths[pageIndex] * renderScale);
                    double pixelHeight = Math.Max(1, _pagePointHeights[pageIndex] * renderScale);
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

                    stream.Seek(0);
                    var bitmap = await CanvasBitmap.LoadAsync(PageCanvas, stream);
                    if (renderVersion != _renderVersion)
                    {
                        bitmap.Dispose();
                        break;
                    }

                    _pageBitmaps[pageIndex]?.Dispose();
                    _pageBitmaps[pageIndex] = bitmap;
                    _pageRenderedScales[pageIndex] = renderScale;
                    PageCanvas.Invalidate();

                    // Stop rendering more pages when the user starts scrolling.
                    // The settled scroll event asks for the remaining pages.
                    if (_scrollInProgress)
                    {
                        _renderRequested = true;
                        break;
                    }
                }
            }
            while (_renderRequested && !_scrollInProgress);
        }
        finally
        {
            _isRenderingPages = false;
            if (_document is not null && _pageOffsets.Count > 0)
                LoadingRing.IsActive = false;
        }
    }

    private (int First, int Last) GetVisiblePageRange()
    {
        double viewportTop = PageScrollViewer.VerticalOffset;
        double viewportBottom = viewportTop + PageScrollViewer.ViewportHeight;
        int first = _pageOffsets.Count - 1;

        for (int i = 0; i < _pageOffsets.Count; i++)
        {
            if (_pageOffsets[i] + PageDisplayHeight(i) >= viewportTop)
            {
                first = i;
                break;
            }
        }

        int last = first;
        for (int i = first + 1; i < _pageOffsets.Count && _pageOffsets[i] <= viewportBottom; i++)
            last = i;

        return (first, last);
    }

    private int FindUnrenderedPage(int first, int last, double renderScale)
    {
        for (int i = first; i <= last; i++)
        {
            if (_pageBitmaps[i] is null)
                return i;

            // A zoom step changes the on-screen size, so render the page again
            // when the stored bitmap is off by more than 10%.
            if (Math.Abs(_pageRenderedScales[i] - renderScale) > renderScale * 0.1)
                return i;
        }

        return -1;
    }

    private void UpdatePageIndicator()
    {
        if (_document is null || _pageOffsets.Count == 0) return;

        int visiblePageIndex = 0;
        if (_manifest.Canvas.Enabled)
        {
            // On a canvas the view can show blank space above or below the pages.
            // Use the page nearest to the middle of the view as the current page.
            double viewCenter = PageScrollViewer.VerticalOffset + PageScrollViewer.ViewportHeight / 2.0;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < _pageOffsets.Count; i++)
            {
                double pageCenter = _pageOffsets[i] + PageDisplayHeight(i) / 2.0;
                double distance = Math.Abs(pageCenter - viewCenter);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    visiblePageIndex = i;
                }
            }
        }
        else
        {
            double offset = PageScrollViewer.VerticalOffset;
            for (int i = 1; i < _pageOffsets.Count; i++)
            {
                if (offset < _pageOffsets[i]) break;
                visiblePageIndex = i;
            }
        }

        if (visiblePageIndex == _currentPageIndex) return;
        _currentPageIndex = visiblePageIndex;
        UpdateToolbarPageDisplay((int)_document.PageCount);

        // During a scroll, save the last page once the scroll stops, not on
        // every page the view passes.
        if (_scrollInProgress)
            _pageChangedPending = true;
        else
            PageChanged?.Invoke(this, _currentPageIndex + 1);
    }

    private void ZoomSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _zoom = e.NewValue / 100.0;
        if (ZoomText != null)
            ZoomText.Text = $"{(int)e.NewValue}%";

        // A zoom step resizes the page boxes and moves the scroll position at
        // once. The page bitmaps are rendered again at the new size after the
        // zoom stops (see ApplyZoomLayout).
        ApplyZoomLayout();
    }

    private void ApplyZoomLayout()
    {
        if (_document is null || _pageOffsets.Count == 0 || _pagePointHeights.Count != _pageOffsets.Count)
            return;

        // A live stroke is anchored to the old page size; end it before resizing.
        FinishInkStroke();

        int anchorIndex = Math.Clamp(_currentPageIndex, 0, _pageOffsets.Count - 1);
        double anchorFraction = 0;
        double oldHeight = PageDisplayHeight(anchorIndex);
        if (oldHeight > 0)
        {
            anchorFraction = Math.Clamp(
                (PageScrollViewer.VerticalOffset - _pageOffsets[anchorIndex]) / oldHeight, 0, 1);
        }

        double anchorXFraction = 0.5;
        if (_manifest.Canvas.Enabled && anchorIndex < _pageLefts.Count)
        {
            double oldWidth = PageDisplayWidth(anchorIndex);
            if (oldWidth > 0)
            {
                double centerX = PageScrollViewer.HorizontalOffset + PageScrollViewer.ViewportWidth / 2.0;
                anchorXFraction = Math.Clamp((centerX - PageLeft(anchorIndex)) / oldWidth, 0, 1);
            }
        }

        UpdatePageSurfaceLayout();
        PageCanvas.Invalidate();
        RedrawAllInk();
        UpdateInkHitTest();
        PagesPanel.UpdateLayout();
        PageScrollViewer.UpdateLayout();

        double newHeight = PageDisplayHeight(anchorIndex);
        double newX = _manifest.Canvas.Enabled
            ? PageLeft(anchorIndex) + anchorXFraction * PageDisplayWidth(anchorIndex) - PageScrollViewer.ViewportWidth / 2.0
            : 0;
        double maxX = Math.Max(0, _contentWidth - PageScrollViewer.ViewportWidth);
        ScrollToOffset(Math.Clamp(newX, 0, maxX), _pageOffsets[anchorIndex] + anchorFraction * newHeight);
        UpdatePageIndicator();

        // Render the visible pages again at the new on-screen size, once the
        // zoom slider or wheel has stopped moving.
        _renderTimer.Stop();
        if (!_scrollInProgress)
            _renderTimer.Start();
    }

    // ---------- Pencil and eraser annotation ----------

    private void PencilButton_Click(object sender, RoutedEventArgs e) => SelectInkToolButton(sender);

    private void HighlighterButton_Click(object sender, RoutedEventArgs e) => SelectInkToolButton(sender);

    private void HighlighterColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string hex) return;
        _highlighterColor = hex;
        HighlighterIcon.Foreground = InkGeometry.BrushFromHex(hex);
        HighlighterButton.IsChecked = true;
        SelectInkToolButton(HighlighterButton);
    }

    private void EraserButton_Click(object sender, RoutedEventArgs e) => SelectInkToolButton(sender);

    private void HandPanButton_Click(object sender, RoutedEventArgs e) => SelectInkToolButton(sender);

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
        yield return HighlighterButton;
        yield return EraserButton;
        yield return HandPanButton;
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

        if (_inkTool == InkTool.None && HighlighterButton.IsChecked == true)
        {
            _inkTool = InkTool.Highlighter;
            _inkColor = _highlighterColor;
            _inkThicknessPx = _highlighterThicknessPx;

            _isSyncingPenSize = true;
            PenSizeSlider.Value = Math.Clamp(_highlighterThicknessPx / 3.0, 1, 12);
            _isSyncingPenSize = false;
        }

        if (_inkTool == InkTool.None && EraserButton.IsChecked == true)
            _inkTool = InkTool.Eraser;

        if (_inkTool == InkTool.None && HandPanButton.IsChecked == true)
            _inkTool = InkTool.Hand;

        PenSizeSlider.IsEnabled = _inkTool is InkTool.Pencil or InkTool.Highlighter;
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
                Content = new FontIcon { Glyph = "\uE70F", FontSize = 14, Foreground = InkGeometry.BrushFromHex(preset.Color) }
            };
            ToolTipService.SetToolTip(button, PencilTooltip(preset));
            AutomationProperties.SetName(button, PencilTooltip(preset));
            button.Click += PencilButton_Click;
            button.RightTapped += PencilButton_RightTapped;

            PencilsPanel.Children.Add(button);
            _pencilButtons.Add(button);
        }
    }

    private static string PencilTooltip(PencilPreset preset) =>
        $"Pencil {preset.Color}, {preset.Thickness:0.#} px. Right-click to edit or delete.";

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

    // ---------- Right-click pencil editing ----------

    private void PencilButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not PencilPreset preset) return;

        OpenPencilEditor(button, preset);
        e.Handled = true;
    }

    private void OpenPencilEditor(ToggleButton button, PencilPreset preset)
    {
        EnsurePencilEditFlyout();
        if (_pencilEditFlyout is null || _editPencilColorPicker is null || _editPencilSizeSlider is null) return;

        _editPencilPreset = preset;
        _editPencilColorPicker.Color = InkGeometry.ColorFromHex(preset.Color);
        _editPencilSizeSlider.Value = Math.Clamp(preset.Thickness, 1, 12);

        _pencilEditFlyout.ShowAt(button);
    }

    private void EnsurePencilEditFlyout()
    {
        if (_pencilEditFlyout is not null) return;

        _editPencilColorPicker = new ColorPicker
        {
            IsAlphaEnabled = false,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true
        };

        _editPencilSizeSlider = new Slider
        {
            Minimum = 1,
            Maximum = 12,
            StepFrequency = 0.5
        };

        var deleteButton = new Button { Content = "Delete" };
        deleteButton.Click += PencilEditDeleteButton_Click;

        var saveButton = new Button { Content = "Save" };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? accentStyle)
            && accentStyle is Style accent)
        {
            saveButton.Style = accent;
        }
        saveButton.Click += PencilEditSaveButton_Click;

        var buttonsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttonsRow.Children.Add(deleteButton);
        buttonsRow.Children.Add(saveButton);

        var panel = new StackPanel { Spacing = 10, Width = 280 };
        panel.Children.Add(new TextBlock { Text = "Edit pencil", FontWeight = SemiBoldWeight });
        panel.Children.Add(new TextBlock { Text = "Pencil color", FontWeight = SemiBoldWeight });
        panel.Children.Add(_editPencilColorPicker);
        panel.Children.Add(new TextBlock { Text = "Pencil size", FontWeight = SemiBoldWeight });
        panel.Children.Add(_editPencilSizeSlider);
        panel.Children.Add(buttonsRow);

        _pencilEditFlyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Top };
    }

    private static Windows.UI.Text.FontWeight SemiBoldWeight => new() { Weight = 600 };

    private void PencilEditSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editPencilPreset is null || _editPencilColorPicker is null || _editPencilSizeSlider is null) return;

        Windows.UI.Color color = _editPencilColorPicker.Color;
        _editPencilPreset.Color = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _editPencilPreset.Thickness = Math.Clamp(_editPencilSizeSlider.Value, 1, 12);

        PencilPreset? selected = GetSelectedPencilPreset();
        BuildPencilButtons();
        RestorePencilSelection(selected);
        SavePencilPresets();
        RefreshInkTool();

        _pencilEditFlyout?.Hide();
    }

    private void PencilEditDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editPencilPreset is null) return;

        PencilPreset preset = _editPencilPreset;
        PencilPreset? selected = GetSelectedPencilPreset();
        if (ReferenceEquals(selected, preset))
            selected = null;

        _pencilPresets.Remove(preset);
        BuildPencilButtons();
        RestorePencilSelection(selected);
        SavePencilPresets();
        RefreshInkTool();

        _pencilEditFlyout?.Hide();
    }

    private PencilPreset? GetSelectedPencilPreset()
    {
        foreach (var pencil in _pencilButtons)
        {
            if (pencil.IsChecked == true && pencil.Tag is PencilPreset preset)
                return preset;
        }

        return null;
    }

    private void RestorePencilSelection(PencilPreset? selected)
    {
        if (selected is null) return;

        foreach (var pencil in _pencilButtons)
            pencil.IsChecked = ReferenceEquals(pencil.Tag, selected);
    }

    private void PenSizeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_isSyncingPenSize) return;

        if (_inkTool == InkTool.Highlighter)
        {
            _highlighterThicknessPx = Math.Clamp(e.NewValue * 3.0, 6, 36);
            _inkThicknessPx = _highlighterThicknessPx;
            return;
        }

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
        bool hitTest = _document is not null;
        foreach (var canvas in _pageCanvases)
        {
            canvas.IsHitTestVisible = hitTest;
            if (canvas is InkSurface surface)
                surface.SetFallbackCursor(_document is not null ? _inkTool : InkTool.None, _isPanning);
        }

        if (_canvasInkSurface is not null)
        {
            _canvasInkSurface.IsHitTestVisible = hitTest;
            _canvasInkSurface.SetFallbackCursor(_document is not null ? _inkTool : InkTool.None, _isPanning);
        }

        SyncToolCursor();
    }

    private void InkSurface_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not InkSurface surface) return;
        _hoveredSurfaces.Add(surface);
        _lastCursorPos = e.GetCurrentPoint(ToolCursorOverlay).Position;
        SyncToolCursor();
    }

    private void InkSurface_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not InkSurface surface) return;
        _hoveredSurfaces.Remove(surface);
        SyncToolCursor();
    }

    private void PageScrollViewer_CursorMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_document is null || (!_isPanning && _inkTool == InkTool.None)) return;
        _lastCursorPos = e.GetCurrentPoint(ToolCursorOverlay).Position;
        if (_hoveredSurfaces.Count > 0 || _isPanning)
            PositionActiveCursorIcon(_lastCursorPos.Value);
    }

    private void HideToolCursorOverlay()
    {
        ToolCursorOverlay.Visibility = Visibility.Collapsed;
        PencilCursorIcon.Visibility = Visibility.Collapsed;
        HighlighterCursorIcon.Visibility = Visibility.Collapsed;
        EraserCursorIcon.Visibility = Visibility.Collapsed;
        HandOpenCursorIcon.Visibility = Visibility.Collapsed;
        HandGrabCursorIcon.Visibility = Visibility.Collapsed;
    }

    private void SyncToolCursor()
    {
        bool show = _document is not null && (_hoveredSurfaces.Count > 0 || _isPanning) && (_isPanning || _inkTool != InkTool.None);
        if (!show)
        {
            HideToolCursorOverlay();
            return;
        }

        PencilCursorIcon.Visibility = Visibility.Collapsed;
        HighlighterCursorIcon.Visibility = Visibility.Collapsed;
        EraserCursorIcon.Visibility = Visibility.Collapsed;
        HandOpenCursorIcon.Visibility = Visibility.Collapsed;
        HandGrabCursorIcon.Visibility = Visibility.Collapsed;

        if (_isPanning)
        {
            HandGrabCursorIcon.Visibility = Visibility.Visible;
        }
        else
        {
            switch (_inkTool)
            {
                case InkTool.Pencil:
                    var penBrush = InkGeometry.BrushFromHex(_inkColor);
                    PencilCursorBody.Fill = penBrush;
                    PencilCursorTip.Fill = penBrush;
                    PencilCursorIcon.Visibility = Visibility.Visible;
                    break;
                case InkTool.Highlighter:
                    var hlBrush = InkGeometry.BrushFromHex(_highlighterColor);
                    HighlighterCursorTip.Fill = hlBrush;
                    HighlighterCursorBand.Fill = hlBrush;
                    HighlighterCursorIcon.Visibility = Visibility.Visible;
                    break;
                case InkTool.Eraser:
                    EraserCursorIcon.Visibility = Visibility.Visible;
                    break;
                case InkTool.Hand:
                    HandOpenCursorIcon.Visibility = Visibility.Visible;
                    break;
            }
        }

        ToolCursorOverlay.Visibility = Visibility.Visible;
        if (_lastCursorPos.HasValue)
            PositionActiveCursorIcon(_lastCursorPos.Value);
    }

    private void PositionActiveCursorIcon(Windows.Foundation.Point pos)
    {
        double offsetX;
        double offsetY;
        Canvas activeIcon;

        if (_isPanning)
        {
            activeIcon = HandGrabCursorIcon;
            offsetX = 12;
            offsetY = 12;
        }
        else
        {
            switch (_inkTool)
            {
                case InkTool.Pencil:
                    activeIcon = PencilCursorIcon;
                    offsetX = 0; // slight offset so it sits right beside the pinpoint cross
                    offsetY = 28;
                    break;
                case InkTool.Highlighter:
                    activeIcon = HighlighterCursorIcon;
                    offsetX = 0;
                    offsetY = 28;
                    break;
                case InkTool.Eraser:
                    activeIcon = EraserCursorIcon;
                    offsetX = 0;
                    offsetY = 28;
                    break;
                case InkTool.Hand:
                    activeIcon = HandOpenCursorIcon;
                    offsetX = 12;
                    offsetY = 12;
                    break;
                default:
                    return;
            }
        }

        Canvas.SetLeft(activeIcon, pos.X - offsetX);
        Canvas.SetTop(activeIcon, pos.Y - offsetY);
    }

    private void PageCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Canvas canvas) return;

        var pointerPoint = e.GetCurrentPoint(canvas);
        var globalPoint = e.GetCurrentPoint(PageCanvas).Position;

        // Middle mouse button pans the page instead of drawing or dragging.
        if (pointerPoint.Properties.IsMiddleButtonPressed)
        {
            if (_document is null) return;
            if (_activeCanvas is not null) return;
            StartPan(e);
            e.Handled = true;
            return;
        }

        // Hand pan tool: left drag pans smoothly over pages and blank canvas.
        if (_inkTool == InkTool.Hand)
        {
            if (_document is null) return;
            if (!pointerPoint.Properties.IsLeftButtonPressed &&
                e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
                return;
            StartPan(e);
            e.Handled = true;
            return;
        }

        // When no ink tool is active, left button drags the page on the canvas.
        if (_inkTool == InkTool.None)
        {
            if (!_manifest.Canvas.Enabled) return;
            if (_manifest.PagesLocked) return;
            if (!pointerPoint.Properties.IsLeftButtonPressed) return;
            int idx = PageDisplayIndexAt(globalPoint);
            if (idx < 0) return;
            _isDraggingPage = true;
            _dragDisplayIndex = idx;
            _dragPagePointer = e.Pointer;
            _dragStartPointer = globalPoint;
            _dragStartCanvasX = Pages[idx].CanvasX;
            _dragStartCanvasY = Pages[idx].CanvasY;
            _currentPageIndex = idx;
            canvas.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }

        if (!pointerPoint.Properties.IsLeftButtonPressed) return;

        int pageIndex;
        if (ReferenceEquals(canvas, _canvasInkSurface))
        {
            pageIndex = CanvasPageIndex;
        }
        else
        {
            int displayIndex = _pageCanvases.IndexOf(canvas);
            if (displayIndex < 0) return;
            pageIndex = SourcePageFor(displayIndex);
        }

        // Pen and touch drags are normally claimed by the ScrollViewer for
        // panning, which cancels the stroke after a few pixels. Disable
        // scrolling for the gesture so the ink canvas keeps the pointer.
        if (e.Pointer.PointerDeviceType is Microsoft.UI.Input.PointerDeviceType.Pen or Microsoft.UI.Input.PointerDeviceType.Touch)
            SuppressScrollManipulation();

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
            Thickness = _inkThicknessPx / width,
            IsHighlighter = _inkTool == InkTool.Highlighter
        };
        AddPoint(stroke, pointerPoint.Position, width, height);

        if (!_inkByPage.TryGetValue(pageIndex, out var strokes))
        {
            strokes = new List<InkStroke>();
            _inkByPage[pageIndex] = strokes;
        }
        strokes.Add(stroke);

        _activeStroke = stroke;
        _activePath = InkGeometry.AddStrokePath(canvas, stroke);
        BeginLiveStroke(pointerPoint.Position);
        e.Handled = true;
    }

    private void PageCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingPage && e.Pointer == _dragPagePointer)
        {
            var pos = e.GetCurrentPoint(PageCanvas).Position;
            double dx = (pos.X - _dragStartPointer.X) / _zoom;
            double dy = (pos.Y - _dragStartPointer.Y) / _zoom;
            double maxX = Math.Max(0, _canvasWorldWidth - PageDisplayWidth(_dragDisplayIndex) / _zoom);
            double maxY = Math.Max(0, _canvasWorldHeight - PageDisplayHeight(_dragDisplayIndex) / _zoom);
            Pages[_dragDisplayIndex].CanvasX = Math.Clamp(_dragStartCanvasX + dx, 0, maxX);
            Pages[_dragDisplayIndex].CanvasY = Math.Clamp(_dragStartCanvasY + dy, 0, maxY);

            UpdatePageSurfaceLayout();
            PageCanvas.Invalidate();
            e.Handled = true;
            return;
        }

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
                AddSmoothedInkPoint(intermediate.Position, width, height);
        }

        if (IsNewInkPoint(_activeStroke, position, width, height))
            AddSmoothedInkPoint(position, width, height);

        e.Handled = true;
    }

    private void PageCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingPage && e.Pointer == _dragPagePointer)
        {
            _isDraggingPage = false;
            _dragPagePointer = null;
            try { if (sender is Canvas c) c.ReleasePointerCapture(e.Pointer); } catch { }
            _ = SaveManifestAsync();
            e.Handled = true;
            return;
        }

        if (sender is not Canvas canvas || !ReferenceEquals(canvas, _activeCanvas)) return;

        // Smoothing makes the stored points trail the pen slightly. Add the
        // exact release position so the stroke ends where the pen was lifted.
        if (_inkTool is InkTool.Pencil or InkTool.Highlighter && _activeStroke is not null)
        {
            double width = Math.Max(1, canvas.ActualWidth);
            double height = Math.Max(1, canvas.ActualHeight);
            var releasePoint = e.GetCurrentPoint(canvas).Position;
            if (IsNewInkPoint(_activeStroke, releasePoint, width, height))
                AddFinalInkPoint(releasePoint, width, height);
        }

        canvas.ReleasePointerCapture(e.Pointer);
        FinishInkStroke();
        e.Handled = true;
    }

    private void PageCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingPage && e.Pointer == _dragPagePointer)
        {
            _isDraggingPage = false;
            _dragPagePointer = null;
            return;
        }
        FinishInkStroke();
    }

    private void PageCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingPage && e.Pointer == _dragPagePointer)
        {
            _isDraggingPage = false;
            _dragPagePointer = null;
            return;
        }
        FinishInkStroke();
    }

    private void FinishInkStroke()
    {
        int actionPageIndex = _activePageIndex;
        InkStroke? finishedStroke = _activeStroke;

        if (finishedStroke is not null)
        {
            // Rebuild once from the stored points so the finished geometry
            // exactly matches what a page redraw produces later.
            if (_activePath is not null && _activeCanvas is not null)
            {
                InkGeometry.UpdateStrokePath(_activePath, finishedStroke,
                    InkGeometry.InkCanvasWidth(_activeCanvas), InkGeometry.InkCanvasHeight(_activeCanvas));
            }
            SaveInk();
        }

        if (finishedStroke is not null && (actionPageIndex >= 0 || actionPageIndex == CanvasPageIndex))
        {
            PushUndo(new InkUndoAction
            {
                Kind = InkActionKind.AddStroke,
                PageIndex = actionPageIndex,
                Stroke = finishedStroke
            });
        }
        else if (_pendingErase.Count > 0 && (actionPageIndex >= 0 || actionPageIndex == CanvasPageIndex))
        {
            PushUndo(new InkUndoAction
            {
                Kind = InkActionKind.EraseStrokes,
                PageIndex = actionPageIndex,
                Removed = new List<(int, InkStroke)>(_pendingErase)
            });
        }

        _pendingErase.Clear();
        _activeStroke = null;
        _activePath = null;
        _activeFigure = null;
        _activeDipPoints.Clear();
        _activeEmittedSegments = 0;
        _activeIsDot = false;
        _activeCanvas = null;
        _activePageIndex = -1;
        RestoreScrollManipulation();
    }

    /// <summary>
    /// Turns off ScrollViewer panning while a pen or touch stroke is active, so
    /// direct manipulation cannot steal the pointer mid-stroke.
    /// </summary>
    private void SuppressScrollManipulation()
    {
        if (_scrollManipulationSuppressed) return;

        _scrollManipulationSuppressed = true;
        _savedHorizontalScrollMode = PageScrollViewer.HorizontalScrollMode;
        _savedVerticalScrollMode = PageScrollViewer.VerticalScrollMode;
        PageScrollViewer.HorizontalScrollMode = ScrollingScrollMode.Disabled;
        PageScrollViewer.VerticalScrollMode = ScrollingScrollMode.Disabled;
    }

    private void RestoreScrollManipulation()
    {
        if (!_scrollManipulationSuppressed) return;

        _scrollManipulationSuppressed = false;
        PageScrollViewer.HorizontalScrollMode = _savedHorizontalScrollMode;
        PageScrollViewer.VerticalScrollMode = _savedVerticalScrollMode;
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

    /// <summary>
    /// Smooths one raw sample with an exponential average and appends it to the
    /// active stroke. The smoothed point is what gets stored, so the live line
    /// and the saved/redrawn line are always identical.
    /// </summary>
    private void AddSmoothedInkPoint(Windows.Foundation.Point raw, double width, double height)
    {
        if (_activeStroke is null) return;

        _activeEmaX += (raw.X - _activeEmaX) * InkSmoothingAlpha;
        _activeEmaY += (raw.Y - _activeEmaY) * InkSmoothingAlpha;

        var smoothed = new Windows.Foundation.Point(
            Math.Clamp(_activeEmaX, 0, width),
            Math.Clamp(_activeEmaY, 0, height));

        AddPoint(_activeStroke, smoothed, width, height);
        AppendLivePoint(smoothed);
    }

    /// <summary>Stores the exact release position without smoothing, so the stroke ends at the pen tip.</summary>
    private void AddFinalInkPoint(Windows.Foundation.Point raw, double width, double height)
    {
        if (_activeStroke is null) return;

        var final = new Windows.Foundation.Point(
            Math.Clamp(raw.X, 0, width),
            Math.Clamp(raw.Y, 0, height));

        AddPoint(_activeStroke, final, width, height);
        AppendLivePoint(final);
    }

    /// <summary>Prepares the live path for streaming: one figure whose segments grow as points arrive.</summary>
    private void BeginLiveStroke(Windows.Foundation.Point start)
    {
        if (_activePath is null) return;

        _activeDipPoints.Clear();
        _activeDipPoints.Add(start);
        _activeEmittedSegments = 0;
        _activeIsDot = true;
        _activeEmaX = start.X;
        _activeEmaY = start.Y;

        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        // A one-point stroke is a dot; draw it immediately so pen taps show up.
        figure.Segments.Add(new LineSegment
        {
            Point = new Windows.Foundation.Point(start.X + 0.1, start.Y)
        });
        _activeFigure = figure;

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        _activePath.Data = geometry;
    }

    /// <summary>
    /// Appends one smoothed point and emits the Catmull-Rom segments that become
    /// final when it arrives. This keeps live drawing O(1) per pointer event,
    /// so long strokes never lag behind the pen.
    /// </summary>
    private void AppendLivePoint(Windows.Foundation.Point point)
    {
        if (_activeFigure is null) return;

        _activeDipPoints.Add(point);

        // A segment needs the point after its end to compute its control
        // points, so the visible tip trails the pen by one sample.
        int emittable = _activeDipPoints.Count - 2;
        while (_activeEmittedSegments < emittable)
        {
            if (_activeIsDot)
            {
                _activeFigure.Segments.Clear();
                _activeIsDot = false;
            }

            int i = _activeEmittedSegments;
            var p0 = i == 0 ? _activeDipPoints[0] : _activeDipPoints[i - 1];
            _activeFigure.Segments.Add(InkGeometry.CreateCatmullRomSegment(
                p0, _activeDipPoints[i], _activeDipPoints[i + 1], _activeDipPoints[i + 2]));
            _activeEmittedSegments++;
        }
    }

    private void RedrawAllInk()
    {
        for (int i = 0; i < _pageCanvases.Count; i++)
            RedrawPageInk(i);
        RedrawCanvasInk();
    }

    /// <summary>Draws the ink of the source page shown at a display position.</summary>
    private void RedrawPageInk(int displayIndex)
    {
        if (displayIndex < 0 || displayIndex >= _pageCanvases.Count) return;

        var canvas = _pageCanvases[displayIndex];
        canvas.Children.Clear();

        // Ink is stored by source page index, so it follows the page when pages move.
        int sourceIndex = SourcePageFor(displayIndex);
        if (!_inkByPage.TryGetValue(sourceIndex, out var strokes)) return;

        double width = InkGeometry.InkCanvasWidth(canvas);
        double height = InkGeometry.InkCanvasHeight(canvas);
        foreach (var stroke in strokes)
        {
            var path = InkGeometry.AddStrokePath(canvas, stroke);
            InkGeometry.UpdateStrokePath(path, stroke, width, height);
        }
    }

    private void RedrawInkForSourcePage(int sourceIndex)
    {
        if (sourceIndex == CanvasPageIndex)
        {
            RedrawCanvasInk();
            return;
        }

        for (int i = 0; i < _pageCanvases.Count; i++)
        {
            if (SourcePageFor(i) == sourceIndex)
                RedrawPageInk(i);
        }
    }

    private void RedrawCanvasInk()
    {
        if (_canvasInkSurface is null) return;

        _canvasInkSurface.Children.Clear();
        if (!_inkByPage.TryGetValue(CanvasPageIndex, out var strokes)) return;

        double width = InkGeometry.InkCanvasWidth(_canvasInkSurface);
        double height = InkGeometry.InkCanvasHeight(_canvasInkSurface);
        foreach (var stroke in strokes)
        {
            var path = InkGeometry.AddStrokePath(_canvasInkSurface, stroke);
            InkGeometry.UpdateStrokePath(path, stroke, width, height);
        }
    }

    // ---------- Page order and page size ----------

    private async void MovePageUp_Click(object sender, RoutedEventArgs e) => await MoveCurrentPageAsync(-1);

    private async void MovePageDown_Click(object sender, RoutedEventArgs e) => await MoveCurrentPageAsync(1);

    private async Task MoveCurrentPageAsync(int delta)
    {
        if (_document is null || Pages.Count == 0) return;
        FinishInkStroke();

        int from = Math.Clamp(_currentPageIndex, 0, Pages.Count - 1);
        int to = from + delta;
        if (to < 0 || to >= Pages.Count) return;

        // Swap the two pages in the manifest. The source PDF stays unchanged.
        (Pages[from], Pages[to]) = (Pages[to], Pages[from]);
        _currentPageIndex = to;
        _resetScrollToCurrentPage = true;

        await SaveManifestAsync();
        await RenderDocumentAsync();
        PageChanged?.Invoke(this, _currentPageIndex + 1);
    }

    private async void PageSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        await EditPageSizeAsync(Math.Clamp(_currentPageIndex, 0, Pages.Count - 1));
    }

    private async Task EditPageSizeAsync(int index)
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        index = Math.Clamp(index, 0, Pages.Count - 1);
        FinishInkStroke();

        NoteboxPage pageInfo = Pages[index];

        using PdfPage sourcePage = _document.GetPage((uint)pageInfo.SourcePageIndex);
        double originalWidth = sourcePage.Size.Width;
        double originalHeight = sourcePage.Size.Height;
        double currentWidth = pageInfo.Width ?? originalWidth;
        double currentHeight = pageInfo.Height ?? originalHeight;

        var widthBox = new NumberBox
        {
            Header = "Width (points)",
            Minimum = 36,
            Maximum = 10000,
            Value = Math.Round(currentWidth, 1),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var heightBox = new NumberBox
        {
            Header = "Height (points)",
            Minimum = 36,
            Maximum = 10000,
            Value = Math.Round(currentHeight, 1),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 260 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Page {index + 1} original size: {originalWidth:0.#} x {originalHeight:0.#} points",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7
        });
        panel.Children.Add(widthBox);
        panel.Children.Add(heightBox);

        var dialog = new ContentDialog
        {
            Title = "Edit page size",
            Content = panel,
            PrimaryButtonText = "Apply",
            SecondaryButtonText = "Reset to original",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None) return;

        if (result == ContentDialogResult.Secondary)
        {
            pageInfo.Width = null;
            pageInfo.Height = null;
        }
        else
        {
            double width = double.IsNaN(widthBox.Value) ? currentWidth : Math.Clamp(widthBox.Value, 36, 10000);
            double height = double.IsNaN(heightBox.Value) ? currentHeight : Math.Clamp(heightBox.Value, 36, 10000);
            pageInfo.Width = width;
            pageInfo.Height = height;
        }

        _currentPageIndex = index;
        _resetScrollToCurrentPage = true;

        await SaveManifestAsync();
        await RenderDocumentAsync();
    }

    private async void CanvasSettingsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        FinishInkStroke();

        var cfg = _manifest.Canvas;
        bool currentlyFixed = cfg.Enabled && !cfg.IsInfinite;

        var infinite = new RadioButton { Content = "Infinite canvas (blank canvas around the pages)" };
        var fixedSize = new RadioButton { Content = "Fixed size canvas (blank canvas with an exact size)" };

        var widthBox = new NumberBox
        {
            Header = "Canvas width (points)",
            Minimum = 100,
            Maximum = 100000,
            Value = Math.Clamp(cfg.Enabled && !cfg.IsInfinite ? cfg.Width : App.Settings.Current.CanvasWidth, 100, 100000),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            IsEnabled = currentlyFixed
        };
        var heightBox = new NumberBox
        {
            Header = "Canvas height (points)",
            Minimum = 100,
            Maximum = 100000,
            Value = Math.Clamp(cfg.Enabled && !cfg.IsInfinite ? cfg.Height : App.Settings.Current.CanvasHeight, 100, 100000),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            IsEnabled = currentlyFixed
        };

        void SyncFixedBoxes()
        {
            bool isFixed = fixedSize.IsChecked == true;
            widthBox.IsEnabled = isFixed;
            heightBox.IsEnabled = isFixed;
        }
        infinite.Checked += (_, _) => SyncFixedBoxes();
        fixedSize.Checked += (_, _) => SyncFixedBoxes();

        if (cfg.Enabled && !cfg.IsInfinite)
            fixedSize.IsChecked = true;
        else
            infinite.IsChecked = true;

        var panel = new StackPanel { Spacing = 10, MinWidth = 300 };
        panel.Children.Add(new TextBlock
        {
            Text = "Choose how large the blank canvas around the pages should be.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7
        });
        panel.Children.Add(infinite);
        panel.Children.Add(fixedSize);
        panel.Children.Add(widthBox);
        panel.Children.Add(heightBox);

        var dialog = new ContentDialog
        {
            Title = "Canvas size",
            Content = panel,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        if (fixedSize.IsChecked == true)
        {
            double width = double.IsNaN(widthBox.Value) ? cfg.Width : Math.Clamp(widthBox.Value, 100, 100000);
            double height = double.IsNaN(heightBox.Value) ? cfg.Height : Math.Clamp(heightBox.Value, 100, 100000);
            _manifest.Canvas = new NoteboxCanvas { Enabled = true, IsInfinite = false, Width = width, Height = height, Background = cfg.Background };
        }
        else
        {
            _manifest.Canvas = new NoteboxCanvas { Enabled = true, IsInfinite = true, Background = cfg.Background };
        }

        _resetScrollToCurrentPage = true;
        await SaveManifestAsync();
        await RenderDocumentAsync();
    }

    private async void CanvasBackgroundMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || sender is not MenuFlyoutItem item || item.Tag is not string pattern) return;
        _manifest.Canvas.Background = pattern;
        if (!_manifest.Canvas.Enabled)
        {
            _manifest.Canvas.Enabled = true;
            _manifest.Canvas.IsInfinite = true;
            await SaveManifestAsync();
            await RenderDocumentAsync();
            return;
        }
        await SaveManifestAsync();
        PageCanvas.Invalidate();
    }

    private void CenterOnCurrentPageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _pageOffsets.Count == 0) return;
        CenterPageInView(_currentPageIndex);
    }

    private async void ResetCanvasLayoutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || !_manifest.Canvas.Enabled) return;
        foreach (var page in Pages)
        {
            page.CanvasX = 0;
            page.CanvasY = 0;
        }
        await SaveManifestAsync();
        await RenderDocumentAsync();
    }

    private async void StandardCanvasMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        FinishInkStroke();

        var dialog = new ContentDialog
        {
            Title = "Use standard PDF",
            Content = "Turn off the blank canvas and show the pages like a normal PDF reader? Canvas ink will no longer be shown.",
            PrimaryButtonText = "Turn off canvas",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        _manifest.Canvas = new NoteboxCanvas { Enabled = false };
        _resetScrollToCurrentPage = true;
        await SaveManifestAsync();
        await RenderDocumentAsync();
    }

    private void StartPan(PointerRoutedEventArgs e)
    {
        if (_document is null) return;
        if (_activeCanvas is not null) return;
        _isPanning = true;
        _panPointer = e.Pointer;
        _panStartHorizontal = PageScrollViewer.HorizontalOffset;
        _panStartVertical = PageScrollViewer.VerticalOffset;
        _panStartPoint = e.GetCurrentPoint(PageScrollViewer).Position;
        try { PageScrollViewer.CapturePointer(e.Pointer); } catch { }
        SyncToolCursor();
    }

    private void UpdatePan(PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer != _panPointer) return;
        var pos = e.GetCurrentPoint(PageScrollViewer).Position;
        double dx = pos.X - _panStartPoint.X;
        double dy = pos.Y - _panStartPoint.Y;
        ScrollToOffset(_panStartHorizontal - dx, _panStartVertical - dy);
    }

    private void EndPan(Pointer pointer)
    {
        if (pointer != _panPointer) return;
        _isPanning = false;
        _panPointer = null;
        try { PageScrollViewer.ReleasePointerCapture(pointer); } catch { }
        SyncToolCursor();
    }

    private void PageScrollViewer_PanPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(PageScrollViewer);
        if (!pt.Properties.IsMiddleButtonPressed) return;
        StartPan(e);
        e.Handled = true;
    }

    private void PageScrollViewer_PanMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer != _panPointer) return;
        UpdatePan(e);
        e.Handled = true;
    }

    private void PageScrollViewer_PanReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer != _panPointer) return;
        EndPan(e.Pointer);
        e.Handled = true;
    }

    private void PageScrollViewer_PanCanceled(object sender, PointerRoutedEventArgs e)
    {
        EndPan(e.Pointer);
    }

    private void PageScrollViewer_PanCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        EndPan(e.Pointer);
    }

    private void PageCanvas_PanPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(PageCanvas);
        if (!pt.Properties.IsMiddleButtonPressed) return;
        StartPan(e);
        e.Handled = true;
    }

    private void PageCanvas_PanMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer != _panPointer) return;
        UpdatePan(e);
        e.Handled = true;
    }

    private void PageCanvas_PanReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer != _panPointer) return;
        EndPan(e.Pointer);
        e.Handled = true;
    }

    private void PageCanvas_PanCanceled(object sender, PointerRoutedEventArgs e)
    {
        EndPan(e.Pointer);
    }

    private void PageCanvas_PanCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        EndPan(e.Pointer);
    }

    private void ShowPageContextMenu(FrameworkElement target, int displayIndex, Windows.Foundation.Point position)
    {
        // Right-click is the default way to edit a page: size, position, order, and lock.
        var flyout = new MenuFlyout();

        var sizeItem = new MenuFlyoutItem { Text = "Edit page size..." };
        sizeItem.Click += (_, _) => _ = EditPageSizeAsync(displayIndex);
        flyout.Items.Add(sizeItem);

        if (_manifest.Canvas.Enabled)
        {
            var posItem = new MenuFlyoutItem
            {
                Text = "Edit page position...",
                IsEnabled = !_manifest.PagesLocked
            };
            posItem.Click += (_, _) => _ = EditPagePositionAsync(displayIndex);
            flyout.Items.Add(posItem);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var upItem = new MenuFlyoutItem
        {
            Text = "Move page up",
            IsEnabled = displayIndex > 0
        };
        upItem.Click += (_, _) =>
        {
            _currentPageIndex = displayIndex;
            _ = MoveCurrentPageAsync(-1);
        };
        flyout.Items.Add(upItem);

        var downItem = new MenuFlyoutItem
        {
            Text = "Move page down",
            IsEnabled = displayIndex < Pages.Count - 1
        };
        downItem.Click += (_, _) =>
        {
            _currentPageIndex = displayIndex;
            _ = MoveCurrentPageAsync(1);
        };
        flyout.Items.Add(downItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var lockItem = new MenuFlyoutItem
        {
            Text = _manifest.PagesLocked ? "Unlock page positions" : "Lock page positions"
        };
        lockItem.Click += (_, _) => SetPagesLocked(!_manifest.PagesLocked);
        flyout.Items.Add(lockItem);

        flyout.Items.Add(new MenuFlyoutSeparator());
        var exportItem = new MenuFlyoutItem { Text = "Export as PDF with annotations..." };
        exportItem.Click += (_, _) => _ = ExportAnnotatedPdfAsync();
        flyout.Items.Add(exportItem);

        try { flyout.ShowAt(target, position); }
        catch { flyout.ShowAt(target); }
    }

    private async void ExportPdfMenuItem_Click(object sender, RoutedEventArgs e) => await ExportAnnotatedPdfAsync();

    public async Task ExportCurrentPdfAsync()
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null)
        {
            if (XamlRoot is not null)
            {
                var info = new ContentDialog
                {
                    Title = "Export as PDF",
                    Content = "Open a PDF first, then export it.",
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot
                };
                await info.ShowAsync();
            }
            return;
        }

        await ExportAnnotatedPdfAsync();
    }

    private async Task ExportAnnotatedPdfAsync()
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        FinishInkStroke();

        string message = $"Export all {Pages.Count} pages with their ink annotations to a PDF file?";
        if (_manifest.Canvas.Enabled)
            message += " Ink drawn on the blank canvas is included.";

        var confirm = new ContentDialog
        {
            Title = "Export as PDF with annotations",
            Content = message,
            PrimaryButtonText = "Export",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = BuildExportFileName()
        };
        picker.FileTypeChoices.Add("PDF document", new List<string> { ".pdf" });
        if (App.MainAppWindow is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainAppWindow));

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null || _document is null) return;

        LoadingRing.IsActive = true;
        try
        {
            byte[] pdfBytes = await BuildAnnotatedPdfAsync();
            await FileIO.WriteBytesAsync(file, pdfBytes);
        }
        catch (Exception ex)
        {
            LoadingRing.IsActive = false;
            var error = new ContentDialog
            {
                Title = "Export failed",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await error.ShowAsync();
            return;
        }
        LoadingRing.IsActive = false;

        var done = new ContentDialog
        {
            Title = "PDF exported",
            Content = $"Saved to:\n{file.Path}",
            CloseButtonText = "OK",
            XamlRoot = XamlRoot
        };
        await done.ShowAsync();
    }

    private string BuildExportFileName()
    {
        string title = string.IsNullOrWhiteSpace(_currentItem?.Title) ? "document" : _currentItem.Title.Trim();
        foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
            title = title.Replace(invalid, '_');
        return title + " (annotated)";
    }

    private async Task<byte[]> BuildAnnotatedPdfAsync()
    {
        if (_document is null) throw new InvalidOperationException("No PDF is open.");

        const double exportDpi = 1200.0;
        const double maxSide = 16384.0;
        const double maxPagePoints = 12000.0;
        double baseScale = exportDpi / 72.0;
        var exportPages = new List<PdfExportPage>(Pages.Count);

        // Effective page sizes in points, used for both the page images and for
        // placing ink from the blank canvas near the page it belongs to.
        var pageWidths = new double[Pages.Count];
        var pageHeights = new double[Pages.Count];
        for (int i = 0; i < Pages.Count; i++)
        {
            NoteboxPage info = Pages[i];
            using PdfPage source = _document.GetPage((uint)info.SourcePageIndex);
            pageWidths[i] = Math.Max(1, info.Width ?? source.Size.Width);
            pageHeights[i] = Math.Max(1, info.Height ?? source.Size.Height);
        }

        // Ink drawn on the blank canvas is stored in canvas coordinates. Attach
        // each stroke to the nearest page so the exported page shows it too.
        var canvasStrokesByPage = new Dictionary<int, List<InkStroke>>();
        if (_manifest.Canvas.Enabled
            && _canvasWorldWidth > 0
            && _canvasWorldHeight > 0
            && _inkByPage.TryGetValue(CanvasPageIndex, out var canvasStrokes)
            && canvasStrokes.Count > 0)
        {
            foreach (InkStroke stroke in canvasStrokes)
            {
                if (stroke.X.Count == 0) continue;
                GetWorldStrokeBounds(stroke, _canvasWorldWidth, _canvasWorldHeight,
                    out double minX, out double minY, out double maxX, out double maxY);
                double pad = Math.Max(1.0, stroke.Thickness * _canvasWorldWidth) / 2.0 + 6.0;

                int bestPage = 0;
                double bestDistance = double.MaxValue;
                for (int p = 0; p < Pages.Count; p++)
                {
                    double pageLeft = Pages[p].CanvasX;
                    double pageTop = Pages[p].CanvasY;
                    double pageRight = pageLeft + pageWidths[p];
                    double pageBottom = pageTop + pageHeights[p];
                    double dx = maxX + pad < pageLeft ? pageLeft - (maxX + pad)
                        : minX - pad > pageRight ? (minX - pad) - pageRight
                        : 0;
                    double dy = maxY + pad < pageTop ? pageTop - (maxY + pad)
                        : minY - pad > pageBottom ? (minY - pad) - pageBottom
                        : 0;
                    double distance = dx * dx + dy * dy;
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestPage = p;
                    }
                }

                if (!canvasStrokesByPage.TryGetValue(bestPage, out var list))
                {
                    list = new List<InkStroke>();
                    canvasStrokesByPage[bestPage] = list;
                }
                list.Add(stroke);
            }
        }

        for (int i = 0; i < Pages.Count; i++)
        {
            if (_document is null) throw new InvalidOperationException("The PDF was closed.");
            NoteboxPage pageInfo = Pages[i];
            using PdfPage sourcePage = _document.GetPage((uint)pageInfo.SourcePageIndex);

            double widthPoints = pageWidths[i];
            double heightPoints = pageHeights[i];

            // Page bounds in page-relative points. Extra blank canvas ink near
            // this page adds a white margin around the page instead of getting cut off.
            double boundsMinX = 0;
            double boundsMinY = 0;
            double boundsMaxX = widthPoints;
            double boundsMaxY = heightPoints;

            canvasStrokesByPage.TryGetValue(i, out var attachedCanvasStrokes);
            if (attachedCanvasStrokes is not null)
            {
                double pageCanvasX = pageInfo.CanvasX;
                double pageCanvasY = pageInfo.CanvasY;
                foreach (InkStroke stroke in attachedCanvasStrokes)
                {
                    GetWorldStrokeBounds(stroke, _canvasWorldWidth, _canvasWorldHeight,
                        out double minX, out double minY, out double maxX, out double maxY);
                    double pad = Math.Max(1.0, stroke.Thickness * _canvasWorldWidth) / 2.0 + 6.0;
                    boundsMinX = Math.Min(boundsMinX, minX - pad - pageCanvasX);
                    boundsMinY = Math.Min(boundsMinY, minY - pad - pageCanvasY);
                    boundsMaxX = Math.Max(boundsMaxX, maxX + pad - pageCanvasX);
                    boundsMaxY = Math.Max(boundsMaxY, maxY + pad - pageCanvasY);
                }

                // Keep the PDF page inside the usual PDF page size limit.
                double marginX = Math.Max(0, (maxPagePoints - widthPoints) / 2.0);
                double marginY = Math.Max(0, (maxPagePoints - heightPoints) / 2.0);
                boundsMinX = Math.Max(boundsMinX, -marginX);
                boundsMaxX = Math.Min(boundsMaxX, widthPoints + marginX);
                boundsMinY = Math.Max(boundsMinY, -marginY);
                boundsMaxY = Math.Min(boundsMaxY, heightPoints + marginY);
            }

            double exportWidthPoints = Math.Max(1, boundsMaxX - boundsMinX);
            double exportHeightPoints = Math.Max(1, boundsMaxY - boundsMinY);

            double pixelWidth = exportWidthPoints * baseScale;
            double pixelHeight = exportHeightPoints * baseScale;
            double longest = Math.Max(pixelWidth, pixelHeight);
            if (longest > maxSide)
            {
                double shrink = maxSide / longest;
                pixelWidth *= shrink;
                pixelHeight *= shrink;
            }

            uint width = (uint)Math.Max(1, Math.Round(pixelWidth));
            uint height = (uint)Math.Max(1, Math.Round(pixelHeight));
            double scaleX = width / exportWidthPoints;
            double scaleY = height / exportHeightPoints;

            uint pagePixelWidth = (uint)Math.Max(1, Math.Round(widthPoints * scaleX));
            uint pagePixelHeight = (uint)Math.Max(1, Math.Round(heightPoints * scaleY));
            float pageOffsetX = (float)(-boundsMinX * scaleX);
            float pageOffsetY = (float)(-boundsMinY * scaleY);
            float pageWidthPx = (float)(widthPoints * scaleX);
            float pageHeightPx = (float)(heightPoints * scaleY);

            byte[] jpegBytes = Array.Empty<byte>();
            bool rendered = false;
            uint pageRenderWidth = pagePixelWidth;
            uint pageRenderHeight = pagePixelHeight;
            while (!rendered)
            {
                try
                {
                    var options = new PdfPageRenderOptions
                    {
                        DestinationWidth = pageRenderWidth,
                        DestinationHeight = pageRenderHeight
                    };
                    using var pageStream = new InMemoryRandomAccessStream();
                    await sourcePage.RenderToStreamAsync(pageStream, options);
                    pageStream.Seek(0);

                    using var pageBitmap = await CanvasBitmap.LoadAsync(PageCanvas, pageStream);
                    using var target = new CanvasRenderTarget(PageCanvas, width, height, 96);
                    using (CanvasDrawingSession ds = target.CreateDrawingSession())
                    {
                        ds.Clear(Microsoft.UI.Colors.White);
                        ds.DrawImage(pageBitmap, new Windows.Foundation.Rect(pageOffsetX, pageOffsetY, pageWidthPx, pageHeightPx));

                        using var strokeStyle = new CanvasStrokeStyle
                        {
                            StartCap = CanvasCapStyle.Round,
                            EndCap = CanvasCapStyle.Round,
                            LineJoin = CanvasLineJoin.Round
                        };

                        if (_inkByPage.TryGetValue(pageInfo.SourcePageIndex, out var strokes))
                        {
                            DrawPageInkForExport(target, ds, strokes,
                                pageOffsetX, pageOffsetY, pageWidthPx, pageHeightPx, strokeStyle);
                        }

                        if (attachedCanvasStrokes is not null)
                        {
                            DrawCanvasInkForExport(target, ds, attachedCanvasStrokes,
                                pageInfo.CanvasX, pageInfo.CanvasY, boundsMinX, boundsMinY,
                                scaleX, scaleY, _canvasWorldWidth, _canvasWorldHeight, strokeStyle);
                        }
                    }

                    using var jpegStream = new InMemoryRandomAccessStream();
                    await target.SaveAsync(jpegStream, CanvasBitmapFileFormat.Jpeg, 0.99f);
                    jpegStream.Seek(0);

                    byte[] bytes = new byte[(int)jpegStream.Size];
                    using (var reader = new DataReader(jpegStream.GetInputStreamAt(0)))
                    {
                        await reader.LoadAsync((uint)bytes.Length);
                        reader.ReadBytes(bytes);
                    }
                    jpegBytes = bytes;
                    rendered = true;
                }
                catch when (pageRenderWidth > 512 && pageRenderHeight > 512)
                {
                    // Very high resolutions can fail on some machines; retry smaller.
                    pageRenderWidth /= 2;
                    pageRenderHeight /= 2;
                }
            }

            exportPages.Add(new PdfExportPage(exportWidthPoints, exportHeightPoints, (int)width, (int)height, jpegBytes));
        }

        return PdfExportService.CreatePdf(exportPages);
    }

    private static void GetWorldStrokeBounds(
        InkStroke stroke, double worldWidth, double worldHeight,
        out double minX, out double minY, out double maxX, out double maxY)
    {
        minX = double.MaxValue;
        minY = double.MaxValue;
        maxX = double.MinValue;
        maxY = double.MinValue;
        for (int i = 0; i < stroke.X.Count; i++)
        {
            double x = Math.Clamp(stroke.X[i], 0, 1) * worldWidth;
            double y = Math.Clamp(stroke.Y[i], 0, 1) * worldHeight;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        if (minX == double.MaxValue)
            minX = minY = maxX = maxY = 0;
    }

    private static void DrawPageInkForExport(
        CanvasRenderTarget resourceCreator,
        CanvasDrawingSession ds,
        List<InkStroke> strokes,
        float offsetX,
        float offsetY,
        float pageWidth,
        float pageHeight,
        CanvasStrokeStyle strokeStyle)
    {
        foreach (InkStroke stroke in strokes)
        {
            if (stroke.X.Count == 0) continue;
            var points = new Vector2[stroke.X.Count];
            for (int i = 0; i < stroke.X.Count; i++)
            {
                points[i] = new Vector2(
                    offsetX + (float)Math.Clamp(stroke.X[i], 0, 1) * pageWidth,
                    offsetY + (float)Math.Clamp(stroke.Y[i], 0, 1) * pageHeight);
            }

            float thickness = Math.Max(1f, (float)(stroke.Thickness * pageWidth));
            Windows.UI.Color color = InkGeometry.ColorFromHex(stroke.Color);
            if (stroke.IsHighlighter) color.A = InkGeometry.HighlighterAlpha;
            DrawSmoothStrokeForExport(resourceCreator, ds, points, color, thickness, strokeStyle, stroke.IsHighlighter);
        }
    }

    private static void DrawCanvasInkForExport(
        CanvasRenderTarget resourceCreator,
        CanvasDrawingSession ds,
        List<InkStroke> strokes,
        double pageCanvasX,
        double pageCanvasY,
        double boundsMinX,
        double boundsMinY,
        double scaleX,
        double scaleY,
        double worldWidth,
        double worldHeight,
        CanvasStrokeStyle strokeStyle)
    {
        foreach (InkStroke stroke in strokes)
        {
            if (stroke.X.Count == 0) continue;
            var points = new Vector2[stroke.X.Count];
            for (int i = 0; i < stroke.X.Count; i++)
            {
                double worldX = Math.Clamp(stroke.X[i], 0, 1) * worldWidth;
                double worldY = Math.Clamp(stroke.Y[i], 0, 1) * worldHeight;
                double relX = worldX - pageCanvasX;
                double relY = worldY - pageCanvasY;
                points[i] = new Vector2(
                    (float)((relX - boundsMinX) * scaleX),
                    (float)((relY - boundsMinY) * scaleY));
            }

            float thickness = Math.Max(1f, (float)(stroke.Thickness * worldWidth * scaleX));
            Windows.UI.Color color = InkGeometry.ColorFromHex(stroke.Color);
            if (stroke.IsHighlighter) color.A = InkGeometry.HighlighterAlpha;
            DrawSmoothStrokeForExport(resourceCreator, ds, points, color, thickness, strokeStyle, stroke.IsHighlighter);
        }
    }

    private static void DrawSmoothStrokeForExport(
        CanvasRenderTarget resourceCreator,
        CanvasDrawingSession ds,
        Vector2[] points,
        Windows.UI.Color color,
        float thickness,
        CanvasStrokeStyle strokeStyle,
        bool isHighlighter = false)
    {
        if (points.Length == 0) return;

        using var builder = new CanvasPathBuilder(resourceCreator);
        builder.BeginFigure(points[0].X, points[0].Y);
        if (points.Length == 1)
        {
            builder.AddLine(points[0].X + 0.1f, points[0].Y);
        }
        else
        {
            // Same Catmull-Rom curve as the on-screen ink.
            for (int i = 0; i < points.Length - 1; i++)
            {
                Vector2 p0 = i == 0 ? points[0] : points[i - 1];
                Vector2 p3 = i + 2 < points.Length ? points[i + 2] : points[points.Length - 1];
                Vector2 c1 = points[i] + (points[i + 1] - p0) / 6f;
                Vector2 c2 = points[i + 1] - (p3 - points[i]) / 6f;
                builder.AddCubicBezier(c1, c2, points[i + 1]);
            }
        }
        builder.EndFigure(CanvasFigureLoop.Open);

        using var geometry = CanvasGeometry.CreatePath(builder);
        if (isHighlighter)
        {
            using var highlighterStyle = new CanvasStrokeStyle
            {
                StartCap = CanvasCapStyle.Flat,
                EndCap = CanvasCapStyle.Flat,
                LineJoin = CanvasLineJoin.Round
            };
            ds.DrawGeometry(geometry, color, thickness, highlighterStyle);
        }
        else
        {
            ds.DrawGeometry(geometry, color, thickness, strokeStyle);
        }
    }

    private void PagesLockButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingLockButton) return;
        SetPagesLocked(PagesLockButton.IsChecked == true);
    }

    private void SetPagesLocked(bool locked)
    {
        _manifest.PagesLocked = locked;
        if (locked)
        {
            _isDraggingPage = false;
            _dragPagePointer = null;
        }
        UpdateLockUi();
        if (_document is not null)
            _ = SaveManifestAsync();
    }

    private void UpdateLockUi()
    {
        bool locked = _manifest.PagesLocked;
        _isUpdatingLockButton = true;
        PagesLockButton.IsChecked = locked;
        _isUpdatingLockButton = false;

        LockButtonIcon.Glyph = locked ? "\uE72E" : "\uE785";
        LockButtonText.Text = locked ? "Locked" : "Lock";
        string tip = locked ? "Unlock page positions" : "Lock page positions";
        ToolTipService.SetToolTip(PagesLockButton, tip);
        AutomationProperties.SetName(PagesLockButton, tip);
        PagePositionFlyoutItem.IsEnabled = !locked && _document is not null && _manifest.Canvas.Enabled;
    }

    private int PageDisplayIndexAt(Windows.Foundation.Point position)
    {
        for (int i = _pageCanvases.Count - 1; i >= 0; i--)
        {
            double left = PageLeft(i);
            double top = PageTop(i);
            double right = left + PageDisplayWidth(i);
            double bottom = top + PageDisplayHeight(i);
            if (position.X >= left && position.X <= right && position.Y >= top && position.Y <= bottom)
                return i;
        }
        return -1;
    }

    private async void PagePositionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        await EditPagePositionAsync(Math.Clamp(_currentPageIndex, 0, Pages.Count - 1));
    }

    private async Task EditPagePositionAsync(int index)
    {
        if (_document is null || Pages.Count == 0 || XamlRoot is null) return;
        if (!_manifest.Canvas.Enabled) return;
        if (_manifest.PagesLocked) return;
        index = Math.Clamp(index, 0, Pages.Count - 1);
        FinishInkStroke();

        NoteboxPage pageInfo = Pages[index];
        double maxX = Math.Max(0, _canvasWorldWidth - _pagePointWidths[index]);
        double maxY = Math.Max(0, _canvasWorldHeight - _pagePointHeights[index]);

        var xBox = new NumberBox
        {
            Header = "X position (points)",
            Minimum = 0,
            Maximum = Math.Max(1, Math.Round(maxX)),
            Value = Math.Round(Math.Clamp(pageInfo.CanvasX, 0, maxX), 1),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var yBox = new NumberBox
        {
            Header = "Y position (points)",
            Minimum = 0,
            Maximum = Math.Max(1, Math.Round(maxY)),
            Value = Math.Round(Math.Clamp(pageInfo.CanvasY, 0, maxY), 1),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 260 };
        panel.Children.Add(xBox);
        panel.Children.Add(yBox);

        var dialog = new ContentDialog
        {
            Title = $"Page {index + 1} position",
            Content = panel,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        double x = double.IsNaN(xBox.Value) ? pageInfo.CanvasX : Math.Clamp(xBox.Value, 0, maxX);
        double y = double.IsNaN(yBox.Value) ? pageInfo.CanvasY : Math.Clamp(yBox.Value, 0, maxY);
        pageInfo.CanvasX = x;
        pageInfo.CanvasY = y;

        _currentPageIndex = index;
        _resetScrollToCurrentPage = true;
        await SaveManifestAsync();
        await RenderDocumentAsync();
    }

    private void PageCanvas_DragPagePressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(PageCanvas).Position;
        var props = e.GetCurrentPoint(PageCanvas).Properties;

        if (!_manifest.Canvas.Enabled) return;
        if (_manifest.PagesLocked) return;
        if (_inkTool != InkTool.None) return;
        if (!props.IsLeftButtonPressed) return;

        int dragIdx = PageDisplayIndexAt(pt);
        if (dragIdx < 0) return;

        _isDraggingPage = true;
        _dragDisplayIndex = dragIdx;
        _dragPagePointer = e.Pointer;
        _dragStartPointer = pt;
        _dragStartCanvasX = Pages[dragIdx].CanvasX;
        _dragStartCanvasY = Pages[dragIdx].CanvasY;
        _currentPageIndex = dragIdx;
        PageCanvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void PageCanvas_DragPageMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingPage || e.Pointer != _dragPagePointer) return;

        var pos = e.GetCurrentPoint(PageCanvas).Position;
        double dx = (pos.X - _dragStartPointer.X) / _zoom;
        double dy = (pos.Y - _dragStartPointer.Y) / _zoom;
        double maxX = Math.Max(0, _canvasWorldWidth - PageDisplayWidth(_dragDisplayIndex) / _zoom);
        double maxY = Math.Max(0, _canvasWorldHeight - PageDisplayHeight(_dragDisplayIndex) / _zoom);
        Pages[_dragDisplayIndex].CanvasX = Math.Clamp(_dragStartCanvasX + dx, 0, maxX);
        Pages[_dragDisplayIndex].CanvasY = Math.Clamp(_dragStartCanvasY + dy, 0, maxY);

        UpdatePageSurfaceLayout();
        PageCanvas.Invalidate();
        e.Handled = true;
    }

    private void PageCanvas_DragPageReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer != _dragPagePointer) return;
        _isDraggingPage = false;
        _dragPagePointer = null;
        try { PageCanvas.ReleasePointerCapture(e.Pointer); } catch { }
        _ = SaveManifestAsync();
        e.Handled = true;
    }

    private void PageCanvas_DragPageCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer != _dragPagePointer) return;
        _isDraggingPage = false;
        _dragPagePointer = null;
    }

    private void PageCanvas_DragPageCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer != _dragPagePointer) return;
        _isDraggingPage = false;
        _dragPagePointer = null;
    }

    private void PageCanvas_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement target) return;
        Windows.Foundation.Point localPos = e.GetPosition(target);
        Windows.Foundation.Point globalPos = (ReferenceEquals(sender, PageCanvas)) ? localPos : e.GetPosition(PageCanvas);
        int idx = PageDisplayIndexAt(globalPos);
        if (idx < 0) return;
        _currentPageIndex = idx;
        ShowPageContextMenu(target, idx, localPos);
        e.Handled = true;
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

        int removed = 0;
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            if (!InkGeometry.StrokeHit(strokes[i], x, y, radiusX, radiusY)) continue;
            _pendingErase.Add((i, strokes[i]));
            strokes.RemoveAt(i);
            removed++;
        }
        if (removed == 0) return;

        if (strokes.Count == 0)
            _inkByPage.Remove(pageIndex);

        RedrawInkForSourcePage(pageIndex);
        SaveInk();
    }

    // ---------- Ink undo and redo ----------

    private void UndoButton_Click(object sender, RoutedEventArgs e) => UndoInk();

    private void RedoButton_Click(object sender, RoutedEventArgs e) => RedoInk();

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (!ctrlState.HasFlag(CoreVirtualKeyStates.Down)) return;

        // Leave keyboard shortcuts to text boxes while typing (they keep their own undo).
        if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox)
            return;

        // Zoom shortcuts: Ctrl+= (or numpad +), Ctrl+- (or numpad -), Ctrl+0.
        int keyCode = (int)e.Key;
        if (e.Key == VirtualKey.Add || keyCode == 187)
        {
            ZoomSlider.Value = Math.Clamp(ZoomSlider.Value + 10, ZoomSlider.Minimum, ZoomSlider.Maximum);
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Subtract || keyCode == 189)
        {
            ZoomSlider.Value = Math.Clamp(ZoomSlider.Value - 10, ZoomSlider.Minimum, ZoomSlider.Maximum);
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Number0)
        {
            ZoomSlider.Value = 100;
            e.Handled = true;
            return;
        }

        if (e.Key != VirtualKey.Z && e.Key != VirtualKey.Y) return;

        bool shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (e.Key == VirtualKey.Y || shiftDown)
            RedoInk();
        else
            UndoInk();
        e.Handled = true;
    }

    private void UndoInk()
    {
        FinishInkStroke();
        if (_undoStack.Count == 0) return;

        InkUndoAction action = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        ApplyInkAction(action, undo: true);
        _redoStack.Add(action);
        UpdateUndoRedoButtons();
        SaveInk();
    }

    private void RedoInk()
    {
        FinishInkStroke();
        if (_redoStack.Count == 0) return;

        InkUndoAction action = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        ApplyInkAction(action, undo: false);
        _undoStack.Add(action);
        UpdateUndoRedoButtons();
        SaveInk();
    }

    private void PushUndo(InkUndoAction action)
    {
        _undoStack.Add(action);
        _redoStack.Clear();
        UpdateUndoRedoButtons();
    }

    private void ApplyInkAction(InkUndoAction action, bool undo)
    {
        int pageIndex = action.PageIndex;
        if (!_inkByPage.TryGetValue(pageIndex, out var strokes))
        {
            strokes = new List<InkStroke>();
            _inkByPage[pageIndex] = strokes;
        }

        if (action.Kind == InkActionKind.AddStroke && action.Stroke is not null)
        {
            if (undo)
                strokes.Remove(action.Stroke);
            else
                strokes.Add(action.Stroke);
        }
        else if (action.Kind == InkActionKind.EraseStrokes)
        {
            if (undo)
            {
                // Removed strokes were recorded from the end of the list, so
                // insert them back in reverse order to restore their positions.
                for (int i = action.Removed.Count - 1; i >= 0; i--)
                {
                    var (index, stroke) = action.Removed[i];
                    strokes.Insert(Math.Clamp(index, 0, strokes.Count), stroke);
                }
            }
            else
            {
                foreach (var (_, stroke) in action.Removed)
                    strokes.Remove(stroke);
            }
        }

        if (strokes.Count == 0)
            _inkByPage.Remove(pageIndex);

        RedrawInkForSourcePage(pageIndex);
    }

    private void UpdateUndoRedoButtons()
    {
        UndoButton.IsEnabled = _undoStack.Count > 0;
        RedoButton.IsEnabled = _redoStack.Count > 0;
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
