using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PDF_Notebooks.Services;
using Windows.System;

namespace PDF_Notebooks.Views;

public sealed partial class SettingsPage : UserControl
{
    private bool _isLoading;

    public event EventHandler? BackRequested;

    public SettingsPage()
    {
        InitializeComponent();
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

            SelectComboByTag(ThemeComboBox, s.Theme);
            SelectComboByTag(DefaultZoomComboBox, s.DefaultZoomPercent.ToString());

            StoragePathText.Text = StorageService.AppDataFolderPath;
            int nbCount = App.Library.Notebooks.Count;
            int pdfCount = App.Library.Notebooks.Sum(n => n.PdfCount);
            LibrarySummaryText.Text = $"{nbCount} {(nbCount == 1 ? "notebook" : "notebooks")}, {pdfCount} {(pdfCount == 1 ? "PDF" : "PDFs")} stored";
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
}
