using Microsoft.UI.Xaml;
using PDF_Notebooks.Models;
using PDF_Notebooks.Services;
using PDF_Notebooks.Views;

namespace PDF_Notebooks;

public partial class App : Application
{
    public static LibraryService Library { get; } = new();
    public static SettingsService Settings { get; } = new();
    public static Window? MainAppWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Resources.TryGetValue("AppSettings", out object? obj) && obj is AppSettings settings)
        {
            Settings.Attach(settings);
        }
        Settings.Load();

        var window = new MainWindow();
        MainAppWindow = window;
        window.Activate();
    }
}
