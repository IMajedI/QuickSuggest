using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace QuickSuggest.Core;

public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Dataset IDs (filenames without .txt, e.g. "de", "en", "ar", "ar_syrian", "fr")
    /// that the user has explicitly disabled. All discovered datasets are enabled by default.
    /// </summary>
    public HashSet<string> DisabledDatasets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool AutoPauseInGames { get; set; } = true;
    public bool OnlyInTextFields { get; set; } = true;
    public bool EnablePersonalLearning { get; set; } = true;
    public bool LearnFromPaste { get; set; } = true;
    public bool RamOnlyPersonalMemory { get; set; } = false;
    public bool PredictNextWord { get; set; } = true;
    public bool AddSpaceAfterAccept { get; set; } = true;
    public bool TabCyclesSuggestions { get; set; } = true;
    public bool CtrlNumberSelects { get; set; } = true;
    public bool ArrowKeysSelect { get; set; } = true;
    public int MaxSuggestions { get; set; } = 4;

    public static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "QuickSuggest");

    public static string UserDictionariesDir => Path.Combine(AppDataDir, "dictionaries");
    public static string ExcludedAppsPath => Path.Combine(AppDataDir, "excluded_apps.txt");
    private static readonly string SettingsPath = Path.Combine(AppDataDir, "settings.json");
    public static string PersonalDictPath => Path.Combine(AppDataDir, "personal.dat");
    public static string PersonalPhrasesPath => Path.Combine(AppDataDir, "phrases.dat");
    public static string LegacyPersonalTxtPath => Path.Combine(AppDataDir, "personal.txt");
    public static string LegacyPhrasesTxtPath => Path.Combine(AppDataDir, "phrases.txt");

    public bool IsDatasetEnabled(string datasetId)
        => !DisabledDatasets.Contains(datasetId);

    public void SetDatasetEnabled(string datasetId, bool enabled)
    {
        if (enabled)
            DisabledDatasets.Remove(datasetId);
        else
            DisabledDatasets.Add(datasetId);
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                {
                    loaded.DisabledDatasets = new HashSet<string>(
                        loaded.DisabledDatasets ?? Enumerable.Empty<string>(),
                        StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "QuickSuggest";

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(RunValueName) != null;
        }
        catch { return false; }
    }

    public static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return;
            if (enable)
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue(RunValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunValueName, false);
            }
        }
        catch { }
    }
}
