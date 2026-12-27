using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PDF_Notebooks.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace PDF_Notebooks.Views;

public sealed partial class SettingsPage : UserControl
{
    private bool _isLoading;

    public event EventHandler? BackRequested;
    public event EventHandler? ExportRequested;
    public event EventHandler<string>? RestoreBackupRequested;

    public SettingsPage()
    {
        _isLoading = true;
        try
        {
            InitializeComponent();
        }
        finally
        {
            _isLoading = false;
        }
        RefreshFromSettings();
    }

    public void RefreshFromSettings()
    {
        _isLoading = true;
        try
        {
            var s = App.Settings.Current;
            FloatingSidebarsToggle.IsOn = s.UseFloatingSidebars;
            ShowFileSizeToggle.IsOn = s.ShowPdfFileSize;
            RememberLastPageToggle.IsOn = s.RememberLastPage;
            ScrollSpeedSlider.Value = Math.Clamp(s.ScrollStepPx, 120, 1200);
            ScrollSpeedText.Text = $"{Math.Clamp(s.ScrollStepPx, 120, 1200)} px";

            SelectComboByTag(ThemeComboBox, s.Theme);
            SelectComboByTag(DefaultZoomComboBox, s.DefaultZoomPercent.ToString());
            SelectComboByTag(CanvasModeComboBox, s.CanvasMode);
            CanvasWidthBox.Value = s.CanvasWidth;
            CanvasHeightBox.Value = s.CanvasHeight;
            bool isFixed = s.CanvasMode == "Fixed";
            CanvasWidthBox.IsEnabled = isFixed;
            CanvasHeightBox.IsEnabled = isFixed;

            StoragePathText.Text = StorageService.AppDataFolderPath;
            int nbCount = App.Library.Notebooks.Count;
            int pdfCount = App.Library.Notebooks.Sum(n => n.PdfCount);
            LibrarySummaryText.Text = $"{nbCount} {(nbCount == 1 ? "notebook" : "notebooks")}, {pdfCount} {(pdfCount == 1 ? "PDF" : "PDFs")} stored";

            var backups = BackupService.GetAutomaticBackups();
            if (backups.Count > 0 && File.Exists(backups[0]))
            {
                BackupStatusText.Text = $"Automatic backups kept: {backups.Count}. Latest: {File.GetLastWriteTime(backups[0]):g}.";
                RestoreLatestButton.IsEnabled = true;
            }
            else
            {
                BackupStatusText.Text = "No automatic backups yet.";
                RestoreLatestButton.IsEnabled = false;
            }
        }
        finally
        {
            _isLoading = false;
        }
    }

    private static void SelectComboByTag(ComboBox comboBox, string tag)
    {
        foreach (var obj in comboBox.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }
        if (comboBox.Items.Count > 0)
            comboBox.SelectedIndex = 0;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ExportPdfButton_Click(object sender, RoutedEventArgs e)
    {
        ExportRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void FloatingSidebarsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        App.Settings.Current.UseFloatingSidebars = FloatingSidebarsToggle.IsOn;
        await App.Settings.SaveAsync();
    }

    private async void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (ThemeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string theme)
        {
            App.Settings.Current.Theme = theme;
            await App.Settings.SaveAsync();
        }
    }

    private async void ShowFileSizeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        App.Settings.Current.ShowPdfFileSize = ShowFileSizeToggle.IsOn;
        await App.Settings.SaveAsync();
    }

    private async void DefaultZoomComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (DefaultZoomComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string zoomText &&
            int.TryParse(zoomText, out int zoom))
        {
            App.Settings.Current.DefaultZoomPercent = zoom;
            await App.Settings.SaveAsync();
        }
    }

    private async void RememberLastPageToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        App.Settings.Current.RememberLastPage = RememberLastPageToggle.IsOn;
        await App.Settings.SaveAsync();
    }

    private async void ScrollSpeedSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int step = (int)Math.Clamp(Math.Round(e.NewValue / 60.0) * 60, 120, 1200);
        if (ScrollSpeedText is not null)
            ScrollSpeedText.Text = $"{step} px";
        if (_isLoading || !IsLoaded) return;
        App.Settings.Current.ScrollStepPx = step;
        await App.Settings.SaveAsync();
    }

    private async void CanvasModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (CanvasModeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            App.Settings.Current.CanvasMode = mode;
            bool isFixed = mode == "Fixed";
            CanvasWidthBox.IsEnabled = isFixed;
            CanvasHeightBox.IsEnabled = isFixed;
            await App.Settings.SaveAsync();
        }
    }

    private async void CanvasSizeBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading) return;
        if (!double.IsNaN(CanvasWidthBox.Value))
            App.Settings.Current.CanvasWidth = Math.Clamp(CanvasWidthBox.Value, 100, 100000);
        if (!double.IsNaN(CanvasHeightBox.Value))
            App.Settings.Current.CanvasHeight = Math.Clamp(CanvasHeightBox.Value, 100, 100000);
        await App.Settings.SaveAsync();
    }

    private async void OpenStorageButton_Click(object sender, RoutedEventArgs e)
    {
        StorageService.EnsureFoldersExist();
        await Launcher.LaunchFolderPathAsync(StorageService.AppDataFolderPath);
    }

    private async void ResetSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ResetToDefaults();
        RefreshFromSettings();
        await App.Settings.SaveAsync();
    }

    private async void BackupNowButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = $"pdf-notebooks-backup-{DateTime.Now:yyyyMMdd-HHmmss}"
        };
        picker.FileTypeChoices.Add("Backup zip", new List<string> { ".zip" });
        if (App.MainAppWindow is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainAppWindow));

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null) return;

        BackupNowButton.IsEnabled = false;
        try
        {
            await BackupService.CreateBackupAsync(file.Path);
            await ShowMessageAsync("Backup created", $"Saved to:\n{file.Path}");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Backup failed", ex.Message);
        }
        finally
        {
            BackupNowButton.IsEnabled = true;
            RefreshFromSettings();
        }
    }

    private async void RestoreFileButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".zip");
        if (App.MainAppWindow is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainAppWindow));

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null) return;

        await ConfirmAndRestoreAsync(file.Path);
    }

    private async void RestoreLatestButton_Click(object sender, RoutedEventArgs e)
    {
        var backups = BackupService.GetAutomaticBackups();
        if (backups.Count == 0)
        {
            RefreshFromSettings();
            return;
        }
        await ConfirmAndRestoreAsync(backups[0]);
    }

    private async Task ConfirmAndRestoreAsync(string backupPath)
    {
        var dialog = new ContentDialog
        {
            Title = "Restore backup?",
            Content = "All current notebooks, notes, ink and PDFs are replaced by the backup. A safety backup of the current data is saved first.",
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        RestoreBackupRequested?.Invoke(this, backupPath);
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }
}
