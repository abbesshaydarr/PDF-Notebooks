using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PDF_Notebooks.Models;
using PDF_Notebooks.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace PDF_Notebooks.Views;

public sealed partial class MainWindow : Window
{
    public ObservableCollection<Notebook> Notebooks => App.Library.Notebooks;

    /// <summary>Sections belonging to whichever notebook is currently selected.</summary>
    public ObservableCollection<Section> CurrentSections { get; } = new();

    /// <summary>Matching PDFs across all notebooks when the search box is active.</summary>
    public ObservableCollection<SearchResultItem> SearchResults { get; } = new();

    private Notebook? _selectedNotebook;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoBackupTimer;
    private PdfItem? _draggedPdf;
    private Section? _draggedFromSection;
    private Section? _draggedSection;
    private double _notebooksWidth = 260;
    private double _sectionsWidth = 320;
    private bool _dockedNotebooksVisible = true;
    private bool _dockedSectionsVisible = true;

    public MainWindow()
    {
        InitializeComponent();
        Title = "PDF-Notebooks";
        try
        {
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (!System.IO.File.Exists(iconPath))
            {
                // Packaged MSIX: the exe runs from a subfolder, and Assets sits at the package root.
                string installedLocation = Windows.ApplicationModel.Package.Current.InstalledLocation.Path;
                iconPath = System.IO.Path.Combine(installedLocation, "Assets", "app.ico");
            }
            if (System.IO.File.Exists(iconPath))
                AppWindow.SetIcon(iconPath);
        }
        catch
        {
            // Window icon is optional; ignore if it cannot be set (for example when unpackaged).
        }
        Viewer.PageChanged += Viewer_PageChanged;
        Viewer.ListsVisibilityChanged += (_, isOpen) =>
        {
            if (App.Settings.Current.UseFloatingSidebars)
                FloatingListsOverlay.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        };
        Viewer.ShowNotebooksRequested += (_, _) => SetDockedNotebooksVisible(true);
        Viewer.ShowSectionsRequested += (_, _) => SetDockedSectionsVisible(true);
        Viewer.NotesSaveRequested += async (_, _) => await App.Library.SaveNowAsync();
        Viewer.SettingsRequested += (_, _) => OpenSettings();
        SettingsView.ExportRequested += async (_, _) =>
        {
            SettingsView.Visibility = Visibility.Collapsed;
            await Viewer.ExportCurrentPdfAsync();
        };
        SettingsView.RestoreBackupRequested += async (_, backupPath) => await RestoreBackupAsync(backupPath);
        App.Settings.SettingsChanged += (_, _) => ApplySettings();
        CurrentSections.CollectionChanged += (_, _) => UpdateEmptySectionsHint();
        Closed += (_, _) => Viewer.FlushNotesSave();
        RootGrid.ActualThemeChanged += (_, _) => ApplyTitleBarTheme(RootGrid.ActualTheme == ElementTheme.Dark);
        ApplySettings();
        _ = InitializeAsync();
    }

    private void UpdateEmptySectionsHint()
    {
        EmptySectionsHint.Visibility = _selectedNotebook != null && CurrentSections.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async Task InitializeAsync()
    {
        await App.Library.InitializeAsync();
        // Notebooks binds directly via x:Bind on an ObservableCollection reference,
        // but x:Bind captured the collection instance at construction time of the
        // XAML page; since InitializeAsync may replace the reference, refresh here.
        NotebooksListView.ItemsSource = Notebooks;

        if (Notebooks.Count == 0)
        {
            await App.Library.CreateNotebookAsync("My First Notebook", "#4F8EF7");
        }

        if (Notebooks.Count > 0)
        {
            NotebooksListView.SelectedIndex = 0;
        }

        RefreshFilterOptions();

        // Keep automatic backups and refresh them while the app stays open.
        _ = BackupService.EnsureAutoBackupAsync();
        _autoBackupTimer = DispatcherQueue.CreateTimer();
        _autoBackupTimer.Interval = TimeSpan.FromMinutes(10);
        _autoBackupTimer.Tick += async (_, _) => await BackupService.EnsureAutoBackupAsync();
        _autoBackupTimer.Start();
    }

    private async Task RestoreBackupAsync(string backupPath)
    {
        SettingsView.Visibility = Visibility.Collapsed;
        try
        {
            Viewer.FlushNotesSave();
            Viewer.Clear();
            _viewingPdf = null;
            await BackupService.RestoreBackupAsync(backupPath);

            App.Settings.Load();
            await App.Library.InitializeAsync();
            NotebooksListView.ItemsSource = App.Library.Notebooks;
            NotebooksListView.SelectedItem = null;
            if (Notebooks.Count == 0)
                await App.Library.CreateNotebookAsync("My First Notebook", "#4F8EF7");
            if (Notebooks.Count > 0)
                NotebooksListView.SelectedIndex = 0;

            RefreshFilterOptions();
            ApplySettings();
            await ShowRestoreDialogAsync("Restore complete",
                "The backup was restored. Your notebooks, notes, ink and PDFs are back.");
        }
        catch (Exception ex)
        {
            await ShowRestoreDialogAsync("Restore failed", ex.Message);
        }
    }

    private async Task ShowRestoreDialogAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = RootGrid.XamlRoot
        };
        await dialog.ShowAsync();
    }

    // ---------------------------------------------------------------------
    // Notebook selection -> refresh Sections pane
    // ---------------------------------------------------------------------

    private void NotebooksListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedNotebook = NotebooksListView.SelectedItem as Notebook;
        CurrentSections.Clear();

        if (_selectedNotebook != null)
        {
            foreach (var section in _selectedNotebook.Sections)
                CurrentSections.Add(section);

            CurrentNotebookTitle.Text = _selectedNotebook.Name;
            AddSectionButton.IsEnabled = true;
        }
        else
        {
            CurrentNotebookTitle.Text = "Select a notebook";
            AddSectionButton.IsEnabled = false;
        }

        _viewingPdf = null;
        Viewer.Clear();
        UpdateEmptySectionsHint();
    }

    private void OpenSettings()
    {
        SettingsView.RefreshFromSettings();
        SettingsView.Visibility = Visibility.Visible;
    }

    private void SettingsView_BackRequested(object? sender, EventArgs e)
    {
        SettingsView.Visibility = Visibility.Collapsed;
    }

    private void ApplySettings()
    {
        var s = App.Settings.Current;

        var theme = s.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        RootGrid.RequestedTheme = theme;

        bool isDark = theme == ElementTheme.Dark
            || (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
        ApplyTitleBarTheme(isDark);

        Viewer.RememberLastPage = s.RememberLastPage;
        Viewer.ApplyDefaultZoom(s.DefaultZoomPercent);
        ApplyLayoutMode(s.UseFloatingSidebars);
    }

    /// <summary>
    /// Paints the system title bar with the same colors as the app, so the bar
    /// does not stay light while the app is dark.
    /// </summary>
    private void ApplyTitleBarTheme(bool dark)
    {
        try
        {
            if (!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported()) return;

            var titleBar = AppWindow.TitleBar;
            var background = dark
                ? Windows.UI.Color.FromArgb(255, 30, 31, 34)
                : Windows.UI.Color.FromArgb(255, 245, 246, 248);
            var foreground = dark
                ? Windows.UI.Color.FromArgb(255, 255, 255, 255)
                : Windows.UI.Color.FromArgb(255, 30, 31, 34);
            var inactiveForeground = dark
                ? Windows.UI.Color.FromArgb(255, 170, 172, 176)
                : Windows.UI.Color.FromArgb(255, 96, 100, 106);
            var hover = dark
                ? Windows.UI.Color.FromArgb(255, 61, 64, 71)
                : Windows.UI.Color.FromArgb(255, 226, 229, 234);
            var pressed = dark
                ? Windows.UI.Color.FromArgb(255, 74, 77, 85)
                : Windows.UI.Color.FromArgb(255, 213, 216, 222);

            titleBar.BackgroundColor = background;
            titleBar.InactiveBackgroundColor = background;
            titleBar.ForegroundColor = foreground;
            titleBar.InactiveForegroundColor = inactiveForeground;
            // Match the button area to the title bar. A transparent button background
            // is drawn white on some Windows builds, which hides the white glyphs.
            titleBar.ButtonBackgroundColor = background;
            titleBar.ButtonInactiveBackgroundColor = background;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = inactiveForeground;
            titleBar.ButtonHoverBackgroundColor = hover;
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonPressedBackgroundColor = pressed;
            titleBar.ButtonPressedForegroundColor = foreground;
        }
        catch
        {
            // Title bar color is optional; Windows 10 does not support it.
        }
    }

    private void ApplyLayoutMode(bool useFloating)
    {
        if (useFloating)
        {
            DockedNotebooksColumn.Width = new GridLength(0);
            DockedSectionsColumn.Width = new GridLength(0);
            Grid.SetColumn(Viewer, 0);
            Grid.SetColumnSpan(Viewer, 3);

            Grid.SetColumn(FloatingListsOverlay, 0);
            Grid.SetColumnSpan(FloatingListsOverlay, 3);
            FloatingListsOverlay.HorizontalAlignment = HorizontalAlignment.Left;
            FloatingListsOverlay.VerticalAlignment = VerticalAlignment.Top;
            FloatingListsOverlay.Margin = new Thickness(12, 52, 12, 12);
            FloatingListsOverlay.Visibility = Viewer.IsListsOpen ? Visibility.Visible : Visibility.Collapsed;

            NotebooksColumn.Width = new GridLength(_notebooksWidth);
            SectionsColumn.Width = new GridLength(_sectionsWidth);
            NotebooksPane.Visibility = Visibility.Visible;
            SectionsPane.Visibility = Visibility.Visible;

            NotebooksPane.VerticalAlignment = VerticalAlignment.Top;
            SectionsPane.VerticalAlignment = VerticalAlignment.Top;
            UpdateFloatingMaxHeights(RootGrid.ActualHeight);

            NotebooksPane.CornerRadius = new CornerRadius(10);
            SectionsPane.CornerRadius = new CornerRadius(10);
            NotebooksPane.BorderThickness = new Thickness(1);
            SectionsPane.BorderThickness = new Thickness(1);
            SectionsPane.Margin = new Thickness(8, 0, 0, 0);
            NotebooksPane.Translation = new Vector3(0, 0, 24);
            SectionsPane.Translation = new Vector3(0, 0, 24);

            CollapseNotebooksButton.Visibility = Visibility.Collapsed;
            CollapseSectionsButton.Visibility = Visibility.Collapsed;
            HideListsButton.Visibility = Visibility.Visible;
            Viewer.ConfigureSidebarButtons(true, true, true);
        }
        else
        {
            Grid.SetColumn(Viewer, 2);
            Grid.SetColumnSpan(Viewer, 1);

            Grid.SetColumn(FloatingListsOverlay, 0);
            Grid.SetColumnSpan(FloatingListsOverlay, 2);
            FloatingListsOverlay.HorizontalAlignment = HorizontalAlignment.Stretch;
            FloatingListsOverlay.VerticalAlignment = VerticalAlignment.Stretch;
            FloatingListsOverlay.Margin = new Thickness(0);
            FloatingListsOverlay.Visibility = Visibility.Visible;

            NotebooksPane.VerticalAlignment = VerticalAlignment.Stretch;
            SectionsPane.VerticalAlignment = VerticalAlignment.Stretch;
            NotebooksPane.MaxHeight = double.PositiveInfinity;
            SectionsPane.MaxHeight = double.PositiveInfinity;

            NotebooksPane.CornerRadius = new CornerRadius(0);
            SectionsPane.CornerRadius = new CornerRadius(0);
            NotebooksPane.BorderThickness = new Thickness(0);
            SectionsPane.BorderThickness = new Thickness(0);
            SectionsPane.Margin = new Thickness(0);
            NotebooksPane.Translation = Vector3.Zero;
            SectionsPane.Translation = Vector3.Zero;

            CollapseNotebooksButton.Visibility = Visibility.Visible;
            CollapseSectionsButton.Visibility = Visibility.Visible;
            HideListsButton.Visibility = Visibility.Collapsed;
            ApplyDockedVisibility();
        }
    }

    private void ApplyDockedVisibility()
    {
        DockedNotebooksColumn.Width = _dockedNotebooksVisible ? new GridLength(_notebooksWidth) : new GridLength(0);
        NotebooksColumn.Width = _dockedNotebooksVisible ? new GridLength(_notebooksWidth) : new GridLength(0);
        NotebooksPane.Visibility = _dockedNotebooksVisible ? Visibility.Visible : Visibility.Collapsed;

        DockedSectionsColumn.Width = _dockedSectionsVisible ? new GridLength(_sectionsWidth) : new GridLength(0);
        SectionsColumn.Width = _dockedSectionsVisible ? new GridLength(_sectionsWidth) : new GridLength(0);
        SectionsPane.Visibility = _dockedSectionsVisible ? Visibility.Visible : Visibility.Collapsed;

        Viewer.ConfigureSidebarButtons(false, _dockedNotebooksVisible, _dockedSectionsVisible);
    }

    private void SetDockedNotebooksVisible(bool visible)
    {
        _dockedNotebooksVisible = visible;
        if (!App.Settings.Current.UseFloatingSidebars)
            ApplyDockedVisibility();
    }

    private void SetDockedSectionsVisible(bool visible)
    {
        _dockedSectionsVisible = visible;
        if (!App.Settings.Current.UseFloatingSidebars)
            ApplyDockedVisibility();
    }

    private void HideListsButton_Click(object sender, RoutedEventArgs e)
    {
        Viewer.SetListsOpen(false);
    }

    private void CollapseNotebooksButton_Click(object sender, RoutedEventArgs e)
    {
        SetDockedNotebooksVisible(false);
    }

    private void CollapseSectionsButton_Click(object sender, RoutedEventArgs e)
    {
        SetDockedSectionsVisible(false);
    }

    private void NotebooksSplitter_DragDelta(object? sender, double delta)
    {
        _notebooksWidth = Math.Clamp(_notebooksWidth + delta, 180, 480);
        NotebooksColumn.Width = new GridLength(_notebooksWidth);
        if (!App.Settings.Current.UseFloatingSidebars && _dockedNotebooksVisible)
            DockedNotebooksColumn.Width = new GridLength(_notebooksWidth);
    }

    private void SectionsSplitter_DragDelta(object? sender, double delta)
    {
        _sectionsWidth = Math.Clamp(_sectionsWidth + delta, 220, 600);
        SectionsColumn.Width = new GridLength(_sectionsWidth);
        if (!App.Settings.Current.UseFloatingSidebars && _dockedSectionsVisible)
            DockedSectionsColumn.Width = new GridLength(_sectionsWidth);
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (App.Settings.Current.UseFloatingSidebars)
            UpdateFloatingMaxHeights(e.NewSize.Height);
    }

    private void UpdateFloatingMaxHeights(double rootHeight)
    {
        double available = rootHeight > 0 ? rootHeight - 64 : 520;
        double maxHeight = Math.Max(220, available);
        NotebooksPane.MaxHeight = maxHeight;
        SectionsPane.MaxHeight = maxHeight;
    }

    // ---------------------------------------------------------------------
    // Notebook CRUD
    // ---------------------------------------------------------------------

    private async void AddNotebookButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new RenameDialog("New Notebook", "Notebook name", "New Notebook") { XamlRoot = Content.XamlRoot };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        string[] palette = { "#4F8EF7", "#E05B4E", "#38A169", "#D69E2E", "#9F7AEA", "#38B2AC" };
        string color = palette[Notebooks.Count % palette.Length];

        var nb = await App.Library.CreateNotebookAsync(dialog.ResultText, color);
        NotebooksListView.SelectedItem = nb;
    }

    private async void RenameNotebook_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextNotebook(sender) is not Notebook nb) return;
        var dialog = new RenameDialog("Rename Notebook", "Notebook name", nb.Name) { XamlRoot = Content.XamlRoot };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        await App.Library.RenameNotebookAsync(nb, dialog.ResultText);
        if (ReferenceEquals(nb, _selectedNotebook)) CurrentNotebookTitle.Text = nb.Name;
        QueueSearch();
    }

    private async void NotebookColor_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextNotebook(sender) is not Notebook nb) return;
        if (sender is MenuFlyoutItem item && item.Tag is string hex)
            await App.Library.UpdateNotebookColorAsync(nb, hex);
    }

    private async void DeleteNotebook_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextNotebook(sender) is not Notebook nb) return;

        var confirm = new ContentDialog
        {
            Title = "Delete notebook?",
            Content = $"\"{nb.Name}\" and all {nb.PdfCount} PDF(s) inside it will be permanently deleted.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        bool wasSelected = ReferenceEquals(nb, _selectedNotebook);
        await App.Library.DeleteNotebookAsync(nb);

        if (wasSelected)
        {
            NotebooksListView.SelectedItem = Notebooks.FirstOrDefault();
        }
    }

    private Notebook? GetContextNotebook(object sender)
    {
        // Context menu items don't carry Tag automatically from the ListView item;
        // use the currently selected notebook in the list as the target, which
        // matches since right-click also selects the item by default ListView behavior.
        return NotebooksListView.SelectedItem as Notebook;
    }

    // Right-tap selects the item first so the context menu target is correct.
    private void NotebookItem_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is Notebook nb)
        {
            NotebooksListView.SelectedItem = nb;
        }
    }

    // ---------------------------------------------------------------------
    // Section CRUD  (Sections are virtual — no folder is ever created)
    // ---------------------------------------------------------------------

    private async void AddSectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedNotebook is null) return;
        var dialog = new RenameDialog("New Section", "Section name", "New Section") { XamlRoot = Content.XamlRoot };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        var section = await App.Library.CreateSectionAsync(_selectedNotebook, dialog.ResultText);
        CurrentSections.Add(section);
    }

    private static readonly (string Label, string Glyph)[] SectionIconChoices =
    {
        ("Document", "\uE8A5"),
        ("Folder", "\uE8B7"),
        ("Book", "\uE82D"),
        ("Library", "\uE8F1"),
        ("Star", "\uE734"),
        ("Bookmark", "\uE8A4"),
        ("Tag", "\uE8EC"),
        ("Code", "\uE943"),
    };

    private void SectionHeader_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Section s)
        {
            var flyout = new MenuFlyout();

            var rename = new MenuFlyoutItem { Text = "Rename section", Icon = new FontIcon { Glyph = "\uE70F" } };
            rename.Click += async (_, _) => await RenameSectionAsync(s);
            flyout.Items.Add(rename);

            var iconMenu = new MenuFlyoutSubItem { Text = "Change icon", Icon = new FontIcon { Glyph = "\uE771" } };
            foreach (var (label, glyph) in SectionIconChoices)
            {
                var option = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
                option.Click += async (_, _) => await App.Library.UpdateSectionIconAsync(s, glyph);
                iconMenu.Items.Add(option);
            }
            flyout.Items.Add(iconMenu);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var delete = new MenuFlyoutItem { Text = "Delete section", Icon = new FontIcon { Glyph = "\uE74D" } };
            delete.Click += async (_, _) => await DeleteSectionAsync(s);
            flyout.Items.Add(delete);

            flyout.ShowAt(fe, e.GetPosition(fe));
            e.Handled = true;
        }
    }

    private async Task RenameSectionAsync(Section section)
    {
        var dialog = new RenameDialog("Rename Section", "Section name", section.Name) { XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await App.Library.RenameSectionAsync(section, dialog.ResultText);
    }

    private async Task DeleteSectionAsync(Section section)
    {
        if (_selectedNotebook is null) return;

        var confirm = new ContentDialog
        {
            Title = "Delete section?",
            Content = $"\"{section.Name}\" and its {section.Pdfs.Count} PDF(s) will be permanently deleted.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        await App.Library.DeleteSectionAsync(_selectedNotebook, section);
        CurrentSections.Remove(section);
    }

    // ---------------------------------------------------------------------
    // PDF import (COPY, never bind/reference original path)
    // ---------------------------------------------------------------------

    private async void AddPdfToSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not Section section) return;

        var picker = new FileOpenPicker();
        var hwnd = WindowNative.GetWindowHandle(this);
        InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add(".pdf");
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        // Ask how the imported PDF should look: standard pages, or pages on a
        // blank canvas (infinite or fixed size).
        NoteboxCanvas? canvas = await AskImportCanvasAsync(files.Count);
        if (canvas is null) return;

        foreach (var file in files)
        {
            // AddPdfToSectionAsync physically COPIES the bytes into the app's own
            // Pdfs storage folder and only ever stores a generated file name
            // afterwards — the original path (file.Path) is used once, here,
            // purely as the copy source, and then discarded.
            await App.Library.AddPdfToSectionAsync(section, file.Path, CloneCanvas(canvas));
        }
    }

    private static NoteboxCanvas CloneCanvas(NoteboxCanvas canvas) => new()
    {
        Enabled = canvas.Enabled,
        IsInfinite = canvas.IsInfinite,
        Width = canvas.Width,
        Height = canvas.Height
    };

    /// <summary>Canvas settings from the app-wide defaults in Settings.</summary>
    private static NoteboxCanvas CreateCanvasFromSettings()
    {
        var s = App.Settings.Current;
        return s.CanvasMode switch
        {
            "Standard" => new NoteboxCanvas { Enabled = false },
            "Fixed" => new NoteboxCanvas { Enabled = true, IsInfinite = false, Width = s.CanvasWidth, Height = s.CanvasHeight },
            _ => new NoteboxCanvas { Enabled = true, IsInfinite = true }
        };
    }

    /// <summary>Asks for the canvas choice during import. Returns null when cancelled.</summary>
    private async Task<NoteboxCanvas?> AskImportCanvasAsync(int fileCount)
    {
        var s = App.Settings.Current;
        var standard = new RadioButton { Content = "Standard PDF (pages flow like a normal reader)" };
        var infinite = new RadioButton { Content = "Infinite canvas (blank canvas around the pages)" };
        var fixedSize = new RadioButton { Content = "Fixed size canvas (blank canvas with an exact size)" };

        var widthBox = new NumberBox
        {
            Header = "Canvas width (points)",
            Minimum = 100,
            Maximum = 100000,
            Value = Math.Clamp(s.CanvasWidth, 100, 100000),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            IsEnabled = false
        };
        var heightBox = new NumberBox
        {
            Header = "Canvas height (points)",
            Minimum = 100,
            Maximum = 100000,
            Value = Math.Clamp(s.CanvasHeight, 100, 100000),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            IsEnabled = false
        };

        void SyncFixedBoxes()
        {
            bool isFixed = fixedSize.IsChecked == true;
            widthBox.IsEnabled = isFixed;
            heightBox.IsEnabled = isFixed;
        }
        standard.Checked += (_, _) => SyncFixedBoxes();
        infinite.Checked += (_, _) => SyncFixedBoxes();
        fixedSize.Checked += (_, _) => SyncFixedBoxes();

        switch (s.CanvasMode)
        {
            case "Standard": standard.IsChecked = true; break;
            case "Fixed": fixedSize.IsChecked = true; break;
            default: infinite.IsChecked = true; break;
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = fileCount == 1 ? "How should this PDF open?" : $"How should these {fileCount} PDFs open?",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(standard);
        panel.Children.Add(infinite);
        panel.Children.Add(fixedSize);
        panel.Children.Add(widthBox);
        panel.Children.Add(heightBox);

        var dialog = new ContentDialog
        {
            Title = "Import PDF",
            Content = panel,
            PrimaryButtonText = "Import",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;

        if (standard.IsChecked == true)
            return new NoteboxCanvas { Enabled = false };

        if (fixedSize.IsChecked == true)
        {
            double width = double.IsNaN(widthBox.Value) ? s.CanvasWidth : Math.Clamp(widthBox.Value, 100, 100000);
            double height = double.IsNaN(heightBox.Value) ? s.CanvasHeight : Math.Clamp(heightBox.Value, 100, 100000);
            return new NoteboxCanvas { Enabled = true, IsInfinite = false, Width = width, Height = height };
        }

        return new NoteboxCanvas { Enabled = true, IsInfinite = true };
    }

    // ---------------------------------------------------------------------
    // Library full-text search with notebook, section, and scope filters
    // ---------------------------------------------------------------------

    private CancellationTokenSource? _searchCts;
    private bool _isUpdatingFilters;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => QueueSearch();

    private void SearchToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        bool isOpen = SearchToggleButton.IsChecked == true;
        SearchPanel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        if (isOpen)
        {
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
        }
        else
        {
            CloseSearch();
        }
    }

    private void CloseSearch()
    {
        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty; // clears results and shows the sections list again
        SearchResults.Clear();
        SearchResultsPanel.Visibility = Visibility.Collapsed;
        SectionsScrollViewer.Visibility = Visibility.Visible;
        NoSearchResultsText.Visibility = Visibility.Collapsed;
        SearchStatusText.Text = string.Empty;
    }

    private void OpenOrFocusSearch()
    {
        // The search box lives in the sections pane, so make sure that pane is visible.
        if (App.Settings.Current.UseFloatingSidebars)
        {
            if (!Viewer.IsListsOpen) Viewer.SetListsOpen(true);
        }
        else if (!_dockedSectionsVisible)
        {
            SetDockedSectionsVisible(true);
        }

        SearchToggleButton.IsChecked = true;
        SearchPanel.Visibility = Visibility.Visible;
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            SearchToggleButton.IsChecked = false;
            e.Handled = true;
        }
    }

    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (SettingsView.Visibility == Visibility.Visible) return;
        OpenOrFocusSearch();
    }

    private void ListsAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (SettingsView.Visibility == Visibility.Visible) return;
        if (App.Settings.Current.UseFloatingSidebars)
        {
            Viewer.SetListsOpen(!Viewer.IsListsOpen);
        }
        else
        {
            bool makeVisible = !(_dockedNotebooksVisible && _dockedSectionsVisible);
            _dockedNotebooksVisible = makeVisible;
            _dockedSectionsVisible = makeVisible;
            ApplyDockedVisibility();
        }
    }

    private async void ExportAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (SettingsView.Visibility == Visibility.Visible) return;
        await Viewer.ExportCurrentPdfAsync();
    }

    private async void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (SettingsView.Visibility == Visibility.Visible) return;
        try
        {
            Viewer.FlushNotesSave();
            await App.Library.SaveNowAsync();
            string? backup = await BackupService.EnsureAutoBackupAsync();
            await ShowRestoreDialogAsync("Saved",
                backup is null ? "Your library is saved." : "Your library is saved and a backup copy was made.");
        }
        catch (Exception ex)
        {
            await ShowRestoreDialogAsync("Save failed", ex.Message);
        }
    }

    private void SearchFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingFilters) return;
        if (ReferenceEquals(sender, NotebookFilterComboBox))
            RefreshFilterOptions();
        QueueSearch();
    }

    private void QueueSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = RunSearchAsync(cts.Token);
    }

    private void RefreshFilterOptions()
    {
        _isUpdatingFilters = true;
        try
        {
            string selectedNbId = (NotebookFilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            string selectedSectionId = (SectionFilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

            NotebookFilterComboBox.Items.Clear();
            NotebookFilterComboBox.Items.Add(new ComboBoxItem { Content = "All notebooks", Tag = string.Empty });
            foreach (var nb in Notebooks)
                NotebookFilterComboBox.Items.Add(new ComboBoxItem { Content = nb.Name, Tag = nb.Id });
            NotebookFilterComboBox.SelectedIndex = 0;
            if (selectedNbId.Length > 0)
            {
                for (int i = 1; i < NotebookFilterComboBox.Items.Count; i++)
                {
                    if (NotebookFilterComboBox.Items[i] is ComboBoxItem item &&
                        item.Tag is string id && id == selectedNbId)
                    {
                        NotebookFilterComboBox.SelectedIndex = i;
                        break;
                    }
                }
            }

            string currentNbId = (NotebookFilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            Notebook? nbFilter = currentNbId.Length == 0 ? null : Notebooks.FirstOrDefault(n => n.Id == currentNbId);

            SectionFilterComboBox.Items.Clear();
            SectionFilterComboBox.Items.Add(new ComboBoxItem { Content = "All sections", Tag = string.Empty });
            IEnumerable<Notebook> notebooksToShow = nbFilter != null ? new[] { nbFilter } : Notebooks;
            foreach (var nb in notebooksToShow)
                foreach (var section in nb.Sections)
                    SectionFilterComboBox.Items.Add(new ComboBoxItem { Content = section.Name, Tag = section.Id });
            SectionFilterComboBox.SelectedIndex = 0;
            if (selectedSectionId.Length > 0)
            {
                for (int i = 1; i < SectionFilterComboBox.Items.Count; i++)
                {
                    if (SectionFilterComboBox.Items[i] is ComboBoxItem item &&
                        item.Tag is string id && id == selectedSectionId)
                    {
                        SectionFilterComboBox.SelectedIndex = i;
                        break;
                    }
                }
            }

            if (ScopeFilterComboBox.SelectedIndex < 0)
                ScopeFilterComboBox.SelectedIndex = 0;
        }
        finally
        {
            _isUpdatingFilters = false;
        }
    }

    private async Task RunSearchAsync(CancellationToken token)
    {
        string rawQuery = SearchBox.Text.Trim();
        if (rawQuery.Length == 0)
        {
            SearchResults.Clear();
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            SectionsScrollViewer.Visibility = Visibility.Visible;
            NoSearchResultsText.Visibility = Visibility.Collapsed;
            SearchStatusText.Text = string.Empty;
            return;
        }

        RefreshFilterOptions();
        SectionsScrollViewer.Visibility = Visibility.Collapsed;
        SearchResultsPanel.Visibility = Visibility.Visible;
        SearchStatusText.Text = "Searching...";

        try
        {
            await Task.Delay(250, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        string[] terms = rawQuery.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return;

        string scope = (ScopeFilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        string notebookFilterId = (NotebookFilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        string sectionFilterId = (SectionFilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        bool searchText = scope != "info";
        bool searchInfo = scope != "text";

        var candidates = new List<(Notebook Nb, Section Section, PdfItem Pdf)>();
        foreach (var nb in Notebooks)
        {
            if (notebookFilterId.Length > 0 && nb.Id != notebookFilterId) continue;
            foreach (var section in nb.Sections)
            {
                if (sectionFilterId.Length > 0 && section.Id != sectionFilterId) continue;
                foreach (var pdf in section.Pdfs)
                    candidates.Add((nb, section, pdf));
            }
        }

        const int maxResults = 200;
        bool truncated = false;
        bool extractionFailed = false;
        var results = new List<SearchResultItem>();

        try
        {
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (results.Count >= maxResults) { truncated = true; break; }

                bool metadataMatch = searchInfo && MatchesAll(BuildMetadataText(candidate), terms);
                IReadOnlyList<string> pages = Array.Empty<string>();
                if (searchText)
                {
                    try
                    {
                        pages = await PdfSearchService.GetPageTextsAsync(candidate.Pdf, token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        extractionFailed = true;
                    }
                }

                bool addedPageHit = false;
                Dictionary<int, int>? sourceToDisplayPage = null;
                for (int sourcePage = 0; searchText && sourcePage < pages.Count; sourcePage++)
                {
                    token.ThrowIfCancellationRequested();
                    if (results.Count >= maxResults) { truncated = true; break; }

                    string pageText = pages[sourcePage];
                    if (!MatchesAll(pageText, terms)) continue;

                    addedPageHit = true;
                    sourceToDisplayPage ??= await LoadSourceToDisplayPageMapAsync(candidate.Pdf);
                    int displayPage = sourceToDisplayPage.TryGetValue(sourcePage, out int mapped)
                        ? mapped
                        : sourcePage + 1;
                    string term = terms.FirstOrDefault(t => ContainsIgnoreCase(pageText, t)) ?? terms[0];
                    results.Add(new SearchResultItem
                    {
                        Notebook = candidate.Nb,
                        Section = candidate.Section,
                        Pdf = candidate.Pdf,
                        SourcePageIndex = sourcePage,
                        PageLabel = $"Page {displayPage}",
                        Snippet = BuildSnippet(pageText, term)
                    });
                }

                if (results.Count >= maxResults) { truncated = true; break; }

                if (searchInfo && metadataMatch && !addedPageHit)
                {
                    string term = terms.FirstOrDefault(t => ContainsIgnoreCase(candidate.Pdf.Notes, t)) ?? terms[0];
                    results.Add(new SearchResultItem
                    {
                        Notebook = candidate.Nb,
                        Section = candidate.Section,
                        Pdf = candidate.Pdf,
                        SourcePageIndex = null,
                        PageLabel = "Title / notes",
                        Snippet = string.IsNullOrEmpty(candidate.Pdf.Notes)
                            ? "Matches title, file name, notebook, or section"
                            : BuildSnippet(PdfSearchService.NormalizeWhitespace(candidate.Pdf.Notes), term)
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested) return;

        SearchResults.Clear();
        foreach (var result in results)
            SearchResults.Add(result);

        NoSearchResultsText.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        string status = results.Count == 0 ? "No matches" : $"{results.Count}{(truncated ? "+" : "")} matches";
        if (extractionFailed) status += " · some PDFs could not be read";
        SearchStatusText.Text = status;
    }

    private static string BuildMetadataText((Notebook Nb, Section Section, PdfItem Pdf) candidate) =>
        $"{candidate.Nb.Name}\n{candidate.Section.Name}\n{candidate.Pdf.Title}\n{candidate.Pdf.OriginalFileName}\n{candidate.Pdf.Notes ?? string.Empty}";

    private static bool MatchesAll(string? text, string[] terms)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (string term in terms)
            if (!ContainsIgnoreCase(text, term)) return false;
        return true;
    }

    private static bool ContainsIgnoreCase(string? source, string query) =>
        !string.IsNullOrEmpty(source) && source.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string BuildSnippet(string text, string term)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return text.Length <= 160 ? text : text[..160].TrimEnd() + "…";

        int start = Math.Max(0, index - 55);
        int end = Math.Min(text.Length, index + term.Length + 95);
        if (start > 0)
        {
            int space = text.IndexOf(' ', start);
            if (space >= 0 && space < index) start = space + 1;
        }
        if (end < text.Length)
        {
            int space = text.LastIndexOf(' ', end);
            if (space > index + term.Length) end = space;
        }
        string snippet = text[start..end].Trim();
        return (start > 0 ? "…" : string.Empty) + snippet + (end < text.Length ? "…" : string.Empty);
    }

    private static async Task<Dictionary<int, int>> LoadSourceToDisplayPageMapAsync(PdfItem pdf)
    {
        var map = new Dictionary<int, int>();
        string path = StorageService.GetPdfFullPath(pdf.StoredFileName);
        if (!path.EndsWith(NoteboxService.FileExtension, StringComparison.OrdinalIgnoreCase))
            return map;
        try
        {
            NoteboxManifest manifest = await NoteboxService.ReadManifestAsync(path);
            for (int i = 0; i < manifest.Pages.Count; i++)
                map[manifest.Pages[i].SourcePageIndex] = i + 1;
        }
        catch
        {
            // Fall back to source page order.
        }
        return map;
    }

    private async void SearchResultsListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SearchResultItem result) return;

        if (!ReferenceEquals(_selectedNotebook, result.Notebook))
            NotebooksListView.SelectedItem = result.Notebook;

        if (!ReferenceEquals(_viewingPdf, result.Pdf))
            await OpenPdfAsync(result.Pdf);

        if (result.SourcePageIndex is int sourcePage)
            Viewer.NavigateToSourcePage(sourcePage);
    }

    // ---------------------------------------------------------------------
    // PDF row interactions: open in viewer, rename, delete, drag to move
    // ---------------------------------------------------------------------

    private async void PdfRow_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PdfItem pdf) return;
        await OpenPdfAsync(pdf);
    }

    private async Task OpenPdfAsync(PdfItem pdf)
    {
        // Older library entries point to a bare .pdf file. Convert them to a
        // .notebox package the first time they open.
        if (!pdf.StoredFileName.EndsWith(NoteboxService.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string converted = await NoteboxService.ConvertLegacyPdfAsync(pdf.StoredFileName);
                if (!string.Equals(converted, pdf.StoredFileName, StringComparison.Ordinal))
                {
                    pdf.StoredFileName = converted;
                    await App.Library.SaveNowAsync();
                }
            }
            catch
            {
                // If conversion fails, the viewer can still try to open the old file.
            }
        }

        string fullPath = StorageService.GetPdfFullPath(pdf.StoredFileName);
        int previousPageCount = pdf.PageCount;
        _viewingPdf = pdf;
        await Viewer.LoadAsync(pdf, fullPath);
        if (pdf.PageCount != previousPageCount)
            await App.Library.SaveNowAsync();
    }

    private PdfItem? _viewingPdf;

    private async void Viewer_PageChanged(object? sender, int page)
    {
        if (_viewingPdf != null)
            await App.Library.UpdatePdfLastPageAsync(_viewingPdf, page);
    }

    private void PdfRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PdfItem pdf) return;
        var ownerSection = FindSectionContaining(pdf);
        if (ownerSection is null) return;

        var flyout = new MenuFlyout();

        var rename = new MenuFlyoutItem { Text = "Rename", Icon = new FontIcon { Glyph = "\uE70F" } };
        rename.Click += async (_, _) =>
        {
            var dialog = new RenameDialog("Rename PDF", "Title", pdf.Title) { XamlRoot = Content.XamlRoot };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await App.Library.RenamePdfAsync(pdf, dialog.ResultText);
                if (ReferenceEquals(_viewingPdf, pdf))
                    Viewer.UpdateTitle(pdf.Title);
            }
        };
        flyout.Items.Add(rename);

        var delete = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
        delete.Click += async (_, _) =>
        {
            var confirm = new ContentDialog
            {
                Title = "Delete PDF?",
                Content = $"\"{pdf.Title}\" will be permanently deleted from the library.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            await App.Library.DeletePdfAsync(ownerSection, pdf);
            if (ReferenceEquals(_viewingPdf, pdf))
            {
                Viewer.Clear();
                _viewingPdf = null;
            }
        };
        flyout.Items.Add(delete);

        flyout.ShowAt(fe, e.GetPosition(fe));
        e.Handled = true;
    }

    private Section? FindSectionContaining(PdfItem pdf)
    {
        foreach (var section in CurrentSections)
            if (section.Pdfs.Contains(pdf))
                return section;
        return null;
    }

    // --- Drag-and-drop: move PDFs between sections/notebooks, move sections between notebooks, or drop .pdf files from Explorer ---

    private void PdfRow_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PdfItem pdf) return;
        _draggedSection = null;
        _draggedPdf = pdf;
        _draggedFromSection = FindSectionContaining(pdf);
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void SectionHeader_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not Section section) return;
        _draggedPdf = null;
        _draggedFromSection = null;
        _draggedSection = section;
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void Drag_DropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        _draggedPdf = null;
        _draggedFromSection = null;
        _draggedSection = null;
    }

    private void SectionHeader_DragOver(object sender, DragEventArgs e)
    {
        if (_draggedPdf != null)
        {
            e.AcceptedOperation = DataPackageOperation.Move;
        }
        else if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void SectionHeader_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        Section? targetSection = FindAncestorSectionTag(fe);
        if (targetSection is null) return;

        if (_draggedPdf != null && _draggedFromSection != null)
        {
            await App.Library.MovePdfAsync(_draggedFromSection, targetSection, _draggedPdf);
            _draggedPdf = null;
            _draggedFromSection = null;
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var item in items)
            {
                if (item is StorageFile file &&
                    string.Equals(System.IO.Path.GetExtension(file.Path), ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    await App.Library.AddPdfToSectionAsync(targetSection, file.Path, CreateCanvasFromSettings());
                }
            }
        }
    }

    private static Section? FindAncestorSectionTag(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is FrameworkElement fe && fe.Tag is Section s) return s;
            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void NotebookItem_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not Notebook targetNotebook)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        if (ReferenceEquals(targetNotebook, _selectedNotebook) || (_draggedSection is null && _draggedPdf is null))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Move;
    }

    private async void NotebookItem_Drop(object sender, DragEventArgs e)
    {
        if (_selectedNotebook is null) return;
        if (sender is not FrameworkElement fe || fe.DataContext is not Notebook targetNotebook) return;
        if (ReferenceEquals(targetNotebook, _selectedNotebook)) return;

        if (_draggedSection != null)
        {
            var section = _draggedSection;
            _draggedSection = null;
            await App.Library.MoveSectionAsync(_selectedNotebook, targetNotebook, section);
            CurrentSections.Remove(section);
            return;
        }

        if (_draggedPdf != null && _draggedFromSection != null)
        {
            var pdf = _draggedPdf;
            var fromSection = _draggedFromSection;
            _draggedPdf = null;
            _draggedFromSection = null;

            var targetSection = targetNotebook.Sections.FirstOrDefault()
                ?? await App.Library.CreateSectionAsync(targetNotebook, "General");

            await App.Library.MovePdfAsync(fromSection, targetSection, pdf);
        }
    }
}

public sealed class SearchResultItem
{
    public Notebook Notebook { get; set; } = null!;
    public Section Section { get; set; } = null!;
    public PdfItem Pdf { get; set; } = null!;
    public int? SourcePageIndex { get; set; }
    public string PageLabel { get; set; } = "Title / notes";
    public string Snippet { get; set; } = string.Empty;
    public string MetaText => $"{Notebook.Name}  ›  {Section.Name}  ·  {PageLabel}";
}
