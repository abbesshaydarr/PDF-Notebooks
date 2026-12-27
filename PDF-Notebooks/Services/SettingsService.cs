using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using PDF_Notebooks.Models;

namespace PDF_Notebooks.Services;

/// <summary>
/// Loads and persists AppSettings to &lt;AppDir&gt;\AppData\settings.json.
/// </summary>
public class SettingsService
{
    private const string SettingsFileName = "settings.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string SettingsFilePath { get; } = Path.Combine(StorageService.AppDataFolderPath, SettingsFileName);

    private static readonly System.Threading.SemaphoreSlim SaveLock = new(1, 1);

    public AppSettings Current { get; private set; } = new();

    public event EventHandler? SettingsChanged;

    public void Attach(AppSettings instance)
    {
        Current = instance;
    }

    public void Load()
    {
        StorageService.EnsureFoldersExist();
        if (!File.Exists(SettingsFilePath)) return;

        try
        {
            string json = File.ReadAllText(SettingsFilePath);
            if (string.IsNullOrWhiteSpace(json)) return;
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null) return;

            ApplyValues(loaded);
        }
        catch
        {
            // Fall back to defaults if settings.json is unreadable.
        }
    }

    public void ResetToDefaults()
    {
        ApplyValues(new AppSettings());
    }

    private void ApplyValues(AppSettings source)
    {
        Current.UseFloatingSidebars = source.UseFloatingSidebars;
        Current.Theme = source.Theme is "Light" or "Dark" or "System" ? source.Theme : "Dark";
        Current.DefaultZoomPercent = Math.Clamp(source.DefaultZoomPercent, 50, 250);
        Current.RememberLastPage = source.RememberLastPage;
        Current.ShowPdfFileSize = source.ShowPdfFileSize;
        Current.CanvasMode = source.CanvasMode is "Standard" or "Infinite" or "Fixed" ? source.CanvasMode : "Infinite";
        Current.CanvasWidth = Math.Clamp(source.CanvasWidth, 100, 100000);
        Current.CanvasHeight = Math.Clamp(source.CanvasHeight, 100, 100000);
        Current.ScrollStepPx = Math.Clamp(source.ScrollStepPx, 120, 1200);
    }

    public async Task SaveAsync()
    {
        string json = JsonSerializer.Serialize(Current, JsonOptions);

        await SaveLock.WaitAsync();
        try
        {
            StorageService.EnsureFoldersExist();
            string tmpPath = SettingsFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(tmpPath, json);

            try
            {
                if (File.Exists(SettingsFilePath))
                    File.Replace(tmpPath, SettingsFilePath, null);
                else
                    File.Move(tmpPath, SettingsFilePath);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath)) File.Delete(tmpPath);
                }
                catch
                {
                    // A leftover temp file is harmless.
                }
            }
        }
        finally
        {
            SaveLock.Release();
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }
}
