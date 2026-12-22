using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickSuggest.Core;

public readonly record struct CatalogEntry(
    string Id,
    string BaseCode,
    string DisplayName,
    string Category,
    bool IsDialect,
    bool IsRtl,
    string PrimaryUrl,
    string? FallbackUrl,
    string SourceLabel,
    bool ScaleDialectCounts = false);

/// <summary>
/// Curated open-source catalog of World Languages & Arabic Dialects (54 datasets total)
/// with Arabic & its regional dialects at the top, followed by world languages from
/// hermitdave/FrequencyWords and drelhaj/Arabic-Dialects.
/// Downloads, sanitizes, and installs directly into %APPDATA%\QuickSuggest\dictionaries\.
/// </summary>
public static class LanguageCatalog
{
    private const string RepoRawBase = "https://raw.githubusercontent.com/IMajedI/QuickSuggest/main/dictionaries";
    private const string FreqBase = "https://raw.githubusercontent.com/hermitdave/FrequencyWords/master/content/2018";
    private const string DialectBase = "https://huggingface.co/datasets/drelhaj/Arabic-Dialects/resolve/main/dialects-frequency-lists/Dialects%20Tokens%20WITH%20Frequency%20Count";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly Regex QuadRepeat = new(@"(.)\1{3,}", RegexOptions.Compiled);

    static LanguageCatalog()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("QuickSuggest/1.2");
    }

    public static IReadOnlyList<CatalogEntry> Entries { get; } = BuildCatalog();

    private static List<CatalogEntry> BuildCatalog()
    {
        var list = new List<CatalogEntry>
        {
            // === Arabic & Dialects (Top Section) ===
            new("ar", "ar", "العربية — Arabic (Standard / MSA)", "Arabic & Dialects", false, true,
                $"{RepoRawBase}/ar.txt", $"{FreqBase}/ar/ar_50k.txt", "FrequencyWords (cleaned)"),
            new("ar_syrian", "ar", "العربية — Syrian / Levantine (شامي / سوري)", "Arabic & Dialects", true, true,
                $"{RepoRawBase}/ar_syrian.txt", $"{DialectBase}/all-LAV_FreqList.txt", "Curated Syrian + Arabic-Dialects", ScaleDialectCounts: false),
            new("ar_egyptian", "ar", "العربية — Egyptian (مصري)", "Arabic & Dialects", true, true,
                $"{DialectBase}/all-EGY_FreqList.txt", null, "drelhaj/Arabic-Dialects (EGY)", ScaleDialectCounts: true),
            new("ar_gulf", "ar", "العربية — Gulf / Khaleeji (خليجي)", "Arabic & Dialects", true, true,
                $"{DialectBase}/all-GLF_FreqList.txt", null, "drelhaj/Arabic-Dialects (GLF)", ScaleDialectCounts: true),
            new("ar_maghrebi", "ar", "العربية — Maghrebi / North African (مغاربي)", "Arabic & Dialects", true, true,
                $"{DialectBase}/all-NOR_FreqList.txt", null, "drelhaj/Arabic-Dialects (NOR)", ScaleDialectCounts: true),

            // === Popular World Languages (QuickSuggest cleaned high-quality versions for EN & DE) ===
            new("en", "en", "English", "World Languages", false, false,
                $"{RepoRawBase}/en.txt", $"{FreqBase}/en/en_50k.txt", "FrequencyWords + SymSpell"),
            new("de", "de", "Deutsch — German", "World Languages", false, false,
                $"{RepoRawBase}/de.txt", $"{FreqBase}/de/de_50k.txt", "FrequencyWords + Wiktionary Casing"),
        };

        // === World Languages from hermitdave/FrequencyWords (2018) ===
        var world = new (string Id, string BaseCode, string Name, bool IsDialect, bool IsRtl)[]
        {
            ("af", "af", "Afrikaans", false, false),
            ("sq", "sq", "Shqip — Albanian", false, false),
            ("hy", "hy", "Հայերեն — Armenian", false, false),
            ("eu", "eu", "Euskara — Basque", false, false),
            ("bn", "bn", "বাংলা — Bengali", false, false),
            ("bs", "bs", "Bosanski — Bosnian", false, false),
            ("bg", "bg", "Български — Bulgarian", false, false),
            ("ca", "ca", "Català — Catalan", false, false),
            ("hr", "hr", "Hrvatski — Croatian", false, false),
            ("cs", "cs", "Čeština — Czech", false, false),
            ("da", "da", "Dansk — Danish", false, false),
            ("nl", "nl", "Nederlands — Dutch", false, false),
            ("eo", "eo", "Esperanto", false, false),
            ("et", "et", "Eesti — Estonian", false, false),
            ("fi", "fi", "Suomi — Finnish", false, false),
            ("fr", "fr", "Français — French", false, false),
            ("gl", "gl", "Galego — Galician", false, false),
            ("ka", "ka", "ქართული — Georgian", false, false),
            ("el", "el", "Ελληνικά — Greek", false, false),
            ("he", "he", "עברית — Hebrew", false, true),
            ("hi", "hi", "हिन्दी — Hindi", false, false),
            ("hu", "hu", "Magyar — Hungarian", false, false),
            ("is", "is", "Íslenska — Icelandic", false, false),
            ("id", "id", "Bahasa Indonesia — Indonesian", false, false),
            ("it", "it", "Italiano — Italian", false, false),
            ("kk", "kk", "Қазақша — Kazakh", false, false),
            ("lv", "lv", "Latviešu — Latvian", false, false),
            ("lt", "lt", "Lietuvių — Lithuanian", false, false),
            ("mk", "mk", "Македонски — Macedonian", false, false),
            ("ms", "ms", "Bahasa Melayu — Malay", false, false),
            ("no", "no", "Norsk — Norwegian", false, false),
            ("fa", "fa", "فارسی — Persian / Farsi", false, true),
            ("pl", "pl", "Polski — Polish", false, false),
            ("pt", "pt", "Português — Portuguese (EU)", false, false),
            ("pt_br", "pt", "Português — Portuguese (Brazilian)", true, false),
            ("ro", "ro", "Română — Romanian", false, false),
            ("ru", "ru", "Русский — Russian", false, false),
            ("sr", "sr", "Српски — Serbian", false, false),
            ("sk", "sk", "Slovenčina — Slovak", false, false),
            ("sl", "sl", "Slovenščina — Slovenian", false, false),
            ("es", "es", "Español — Spanish", false, false),
            ("sv", "sv", "Svenska — Swedish", false, false),
            ("tl", "tl", "Tagalog / Filipino", false, false),
            ("tr", "tr", "Türkçe — Turkish", false, false),
            ("uk", "uk", "Українська — Ukrainian", false, false),
            ("ur", "ur", "اردو — Urdu", false, true),
            ("vi", "vi", "Tiếng Việt — Vietnamese", false, false),
        };

        foreach (var w in world)
        {
            list.Add(new CatalogEntry(
                w.Id,
                w.BaseCode,
                w.Name,
                "World Languages",
                w.IsDialect,
                w.IsRtl,
                $"{FreqBase}/{w.Id}/{w.Id}_50k.txt",
                $"{FreqBase}/{w.Id}/{w.Id}_full.txt",
                "hermitdave/FrequencyWords"));
        }

        return list;
    }

    public static async Task<(bool Ok, int WordCount, string Error)> DownloadAndInstallAsync(
        CatalogEntry entry,
        AppSettings settings,
        LanguageEngine engine,
        CancellationToken ct = default)
    {
        try
        {
            string? rawText = await TryDownloadTextAsync(entry.PrimaryUrl, ct);
            if (rawText == null && !string.IsNullOrEmpty(entry.FallbackUrl))
                rawText = await TryDownloadTextAsync(entry.FallbackUrl, ct);

            if (string.IsNullOrWhiteSpace(rawText))
                return (false, 0, "Could not download dataset (check internet connection or try again).");

            var cleaned = SanitizeDownloadedWordlist(rawText, entry.ScaleDialectCounts);
            if (cleaned.Count == 0)
                return (false, 0, "Downloaded dataset contained no valid words.");

            Directory.CreateDirectory(AppSettings.UserDictionariesDir);
            string destPath = Path.Combine(AppSettings.UserDictionariesDir, entry.Id + ".txt");
            await File.WriteAllLinesAsync(destPath, cleaned, new UTF8Encoding(false), ct);

            settings.SetDatasetEnabled(entry.Id, true);
            settings.Save();
            engine.ReloadDatasets(settings);

            return (true, cleaned.Count, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, 0, ex.Message);
        }
    }

    private static async Task<string?> TryDownloadTextAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    private static List<string> SanitizeDownloadedWordlist(string rawText, bool scaleDialectCounts)
    {
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        using var reader = new StringReader(rawText);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            int sep = line.IndexOfAny(new[] { '\t', ' ' });
            string word;
            long count;
            if (sep > 0 && sep < line.Length - 1)
            {
                word = line.Substring(0, sep).Trim().Replace("\u0640", "");
                if (!long.TryParse(line.AsSpan(sep + 1).Trim(), out count) || count <= 0)
                    continue;
            }
            else
            {
                word = line.Trim().Replace("\u0640", "");
                count = 1000;
            }

            if (word.Length < 2 || word.Length > 40) continue;
            if (!word.Any(char.IsLetter)) continue;
            if (QuadRepeat.IsMatch(word)) continue;

            // Filter low-count corpus noise for dialect dumps & scale counts so they rank smoothly beside MSA
            if (scaleDialectCounts)
            {
                if (count < 2) continue;
                count = Math.Min(900_000, count * 600);
            }

            if (!map.TryGetValue(word, out long prev) || count > prev)
                map[word] = count;
        }

        return map
            .OrderByDescending(kv => kv.Value)
            .Take(65000)
            .Select(kv => $"{kv.Key} {kv.Value}")
            .ToList();
    }
}
