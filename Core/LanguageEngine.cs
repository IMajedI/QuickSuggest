using System.IO;
using System.Text;

namespace QuickSuggest.Core;

public enum ScriptFamily
{
    Latin,
    Arabic,
    Cyrillic,
    Hebrew,
    Greek,
    Armenian,
    Georgian,
    Devanagari,
    Bengali,
    Other
}

public readonly record struct DatasetDescriptor(
    string Id,
    string BaseLangCode,
    string DisplayName,
    string FilePath,
    ScriptFamily Script,
    bool IsDialectSupplement,
    int WordCount);

public readonly record struct SuggestionItem(string Text, string LangCode, double Score);

public readonly record struct SuggestionResult(IReadOnlyList<SuggestionItem> Items, bool IsRtl);

/// <summary>
/// Fast offline multi-language & multi-dialect prediction + typo correction engine.
/// Automatically discovers any .txt wordlist dataset in the bundled dictionaries/ folder
/// AND %APPDATA%\QuickSuggest\dictionaries\ (e.g. de.txt, en.txt, ar.txt, ar_syrian.txt, fr.txt, es.txt, tr.txt).
/// </summary>
public sealed class LanguageEngine
{
    private sealed class LanguageIndex
    {
        public string BaseCode { get; }
        public ScriptFamily Script { get; }
        public global::SymSpell SymSpell { get; }
        public Dictionary<string, List<(string Display, long Count)>> DisplayForms { get; } = new(StringComparer.Ordinal);
        public (string Key, string Display, long Count)[] SortedPrefixKeys { get; set; } = Array.Empty<(string, string, long)>();
        public double MaxLogFreq { get; set; } = 1.0;

        public LanguageIndex(string baseCode, ScriptFamily script)
        {
            BaseCode = baseCode;
            Script = script;
            SymSpell = new global::SymSpell(initialCapacity: 65000, maxDictionaryEditDistance: 2, prefixLength: 7);
        }
    }

    private static readonly Dictionary<string, string> KnownLanguageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de"] = "Deutsch",
        ["en"] = "English",
        ["ar"] = "العربية",
        ["fr"] = "Français",
        ["es"] = "Español",
        ["it"] = "Italiano",
        ["pt"] = "Português",
        ["nl"] = "Nederlands",
        ["tr"] = "Türkçe",
        ["pl"] = "Polski",
        ["ru"] = "Русский",
        ["uk"] = "Українська",
        ["fa"] = "فارسی",
        ["ur"] = "اردو",
        ["he"] = "עברית",
        ["el"] = "Ελληνικά",
        ["sv"] = "Svenska",
        ["no"] = "Norsk",
        ["da"] = "Dansk",
        ["fi"] = "Suomi",
        ["cs"] = "Čeština",
        ["sk"] = "Slovenčina",
        ["sl"] = "Slovenščina",
        ["ro"] = "Română",
        ["hu"] = "Magyar",
        ["bg"] = "Български",
        ["hr"] = "Hrvatski",
        ["sr"] = "Српски",
        ["bs"] = "Bosanski",
        ["sq"] = "Shqip",
        ["id"] = "Bahasa Indonesia",
        ["ms"] = "Bahasa Melayu",
        ["vi"] = "Tiếng Việt",
        ["tl"] = "Tagalog",
        ["hi"] = "हिन्दी",
        ["bn"] = "বাংলা",
        ["ca"] = "Català",
        ["eu"] = "Euskara",
        ["gl"] = "Galego",
        ["et"] = "Eesti",
        ["lv"] = "Latviešu",
        ["lt"] = "Lietuvių",
        ["is"] = "Íslenska",
        ["ka"] = "ქართული",
        ["hy"] = "Հայերեն",
        ["kk"] = "Қазақша",
        ["mk"] = "Македонски",
        ["af"] = "Afrikaans",
        ["eo"] = "Esperanto"
    };

    // Maps Windows PRIMARYLANGID (from GetKeyboardLayout) to base language code
    private static readonly Dictionary<int, string> WindowsLangIdMap = new()
    {
        [0x01] = "ar", [0x05] = "cs", [0x06] = "da", [0x07] = "de",
        [0x08] = "el", [0x09] = "en", [0x0A] = "es", [0x0B] = "fi",
        [0x0C] = "fr", [0x0D] = "he", [0x0E] = "hu", [0x10] = "it",
        [0x13] = "nl", [0x14] = "no", [0x15] = "pl", [0x16] = "pt",
        [0x18] = "ro", [0x19] = "ru", [0x1D] = "sv", [0x1F] = "tr",
        [0x20] = "ur", [0x22] = "uk", [0x29] = "fa"
    };

    private readonly object _indexLock = new();
    private Dictionary<string, LanguageIndex> _indices = new(StringComparer.OrdinalIgnoreCase);
    private List<DatasetDescriptor> _discoveredDatasets = new();

    private readonly PersonalMemory _personal = new();
    private readonly Queue<string> _recentLatinLangs = new();

    private string _bundledDir = string.Empty;
    private string _userDir = string.Empty;

    public bool IsLoaded { get; private set; }
    public PersonalMemory Personal => _personal;

    public IReadOnlyList<DatasetDescriptor> DiscoveredDatasets
    {
        get
        {
            lock (_indexLock)
                return _discoveredDatasets.ToList();
        }
    }

    public bool IsUserDataset(DatasetDescriptor ds)
    {
        if (string.IsNullOrEmpty(_userDir)) return false;
        string fullUser = Path.GetFullPath(_userDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullFile = Path.GetFullPath(ds.FilePath);
        return fullFile.StartsWith(fullUser, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Imports a .txt wordlist file into the user datasets folder (%APPDATA%\QuickSuggest\dictionaries\)
    /// under the specified dataset ID (e.g. "fr", "es", "ar_egyptian") and hot-reloads immediately.
    /// </summary>
    public bool ImportDataset(string sourceFilePath, string datasetId, AppSettings settings, out string error)
    {
        error = string.Empty;
        try
        {
            string cleanId = SanitizeDatasetId(datasetId);
            if (string.IsNullOrEmpty(cleanId))
            {
                error = "Invalid dataset ID. Use letters, numbers, underscores, or hyphens (e.g. fr, es, ar_egyptian).";
                return false;
            }
            if (!File.Exists(sourceFilePath))
            {
                error = "Selected file does not exist.";
                return false;
            }

            Directory.CreateDirectory(_userDir);
            string destPath = Path.Combine(_userDir, cleanId + ".txt");
            File.Copy(sourceFilePath, destPath, overwrite: true);
            settings.SetDatasetEnabled(cleanId, true);
            settings.Save();
            ReloadDatasets(settings);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Removes an installed language or dialect dataset file from disk and hot-reloads.
    /// </summary>
    public bool RemoveDataset(DatasetDescriptor ds, AppSettings settings, out string error)
    {
        error = string.Empty;
        try
        {
            if (File.Exists(ds.FilePath))
                File.Delete(ds.FilePath);

            // Also remove a bundled copy with the same ID if a user override was deleted?
            // Keep it predictable: only delete the exact file represented by ds.FilePath.
            settings.DisabledDatasets.Remove(ds.Id);
            settings.Save();
            ReloadDatasets(settings);
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not delete '{ds.FilePath}': {ex.Message}";
            return false;
        }
    }

    public static string SuggestDatasetIdFromFilename(string filePath)
    {
        string raw = Path.GetFileNameWithoutExtension(filePath).Trim().ToLowerInvariant();
        // Clean common FrequencyWords suffixes like "fr_50k", "es_full", "tr_50k" -> "fr", "es", "tr"
        foreach (string suffix in new[] { "_50k", "_full", "_100k", "_80k", "-100k", "-50k" })
        {
            if (raw.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && raw.Length > suffix.Length)
            {
                raw = raw.Substring(0, raw.Length - suffix.Length);
                break;
            }
        }
        return SanitizeDatasetId(raw);
    }

    public static string SanitizeDatasetId(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '_' or '-')
                sb.Append(c);
            else if (c == ' ')
                sb.Append('_');
        }
        return sb.ToString().Trim('_', '-');
    }

    public void LoadDictionaries(string bundledDir, AppSettings settings, string? userDir = null, bool ramOnlyPersonal = false)
    {
        _bundledDir = bundledDir;
        _userDir = userDir ?? AppSettings.UserDictionariesDir;

        ReloadDatasets(settings);
        _personal.Load(ramOnlyPersonal);
        IsLoaded = true;
    }

    /// <summary>
    /// Hot-reloads all discovered language and dialect datasets (both bundled and user-added)
    /// honoring which datasets are currently enabled in settings.
    /// </summary>
    public void ReloadDatasets(AppSettings settings)
    {
        var filesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void ScanFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (string file in Directory.GetFiles(dir, "*.txt"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(id) || id.StartsWith('_')) continue;
                // User folder overrides bundled file with same ID if present
                filesById[id] = file;
            }
        }

        ScanFolder(_bundledDir);
        ScanFolder(_userDir);

        var descriptors = new List<DatasetDescriptor>();
        var groupedEnabledFiles = new Dictionary<string, List<(string Id, string FilePath, ScriptFamily Script)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in filesById.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            string id = kv.Key;
            string path = kv.Value;

            int us = id.IndexOf('_');
            string baseCode = (us > 0 ? id.Substring(0, us) : id).ToLowerInvariant();
            bool isDialect = us > 0;
            string displayName = BuildDisplayName(id, baseCode, isDialect);
            (ScriptFamily script, int approxCount) = PeekDatasetInfo(path);

            descriptors.Add(new DatasetDescriptor(id, baseCode, displayName, path, script, isDialect, approxCount));

            if (settings.IsDatasetEnabled(id))
            {
                if (!groupedEnabledFiles.TryGetValue(baseCode, out var list))
                {
                    list = new List<(string, string, ScriptFamily)>();
                    groupedEnabledFiles[baseCode] = list;
                }
                list.Add((id, path, script));
            }
        }

        // Build fresh SymSpell + prefix indices per base language code
        var newIndices = new Dictionary<string, LanguageIndex>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in groupedEnabledFiles)
        {
            string baseCode = kv.Key;
            var entries = kv.Value
                .OrderBy(e => e.Id.Contains('_') ? 1 : 0) // base file first, dialect supplements next
                .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ScriptFamily script = entries[0].Script;
            var idx = BuildLanguageIndex(baseCode, script, entries.Select(e => e.FilePath));
            newIndices[baseCode] = idx;
        }

        lock (_indexLock)
        {
            _discoveredDatasets = descriptors;
            _indices = newIndices;
        }
    }

    private static LanguageIndex BuildLanguageIndex(string baseCode, ScriptFamily script, IEnumerable<string> filePaths)
    {
        var idx = new LanguageIndex(baseCode, script);
        long maxCount = 1;
        var aggregatedCounts = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (string filePath in filePaths)
        {
            if (!File.Exists(filePath)) continue;

            // Detect raw small-count dialect dumps (e.g. direct installer downloads of Arabic dialect frequency lists)
            // so their counts scale naturally alongside large MSA/FrequencyWords corpora.
            bool isSupplementFile = Path.GetFileNameWithoutExtension(filePath).Contains('_');
            long fileScale = 1;
            if (isSupplementFile)
            {
                long fileMax = 0;
                int probe = 0;
                foreach (string probeLine in File.ReadLines(filePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(probeLine) || probeLine.StartsWith('#')) continue;
                    int s = probeLine.IndexOfAny(new[] { ' ', '\t' });
                    if (s > 0 && long.TryParse(probeLine.AsSpan(s + 1).Trim(), out long pc) && pc > fileMax)
                        fileMax = pc;
                    if (++probe >= 200) break;
                }
                if (fileMax > 0 && fileMax < 10_000)
                    fileScale = 600;
            }

            foreach (string line in File.ReadLines(filePath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;

                int sep = line.IndexOfAny(new[] { ' ', '\t' });
                string display;
                long count;
                if (sep > 0 && sep < line.Length - 1)
                {
                    display = line.Substring(0, sep).Trim();
                    if (!long.TryParse(line.AsSpan(sep + 1).Trim(), out count) || count <= 0)
                        count = 1000;
                }
                else
                {
                    display = line.Trim();
                    count = 1000;
                }

                if (fileScale > 1)
                {
                    if (count < 2) continue;
                    count = Math.Min(900_000, count * fileScale);
                }

                if (display.Length == 0) continue;
                display = display.Replace("\u0640", "");
                if (display.Length < 2 && script == ScriptFamily.Arabic) continue;
                if (!display.Any(char.IsLetter)) continue;

                string key = NormalizeKey(display, script);
                if (key.Length == 0) continue;

                if (count > maxCount) maxCount = count;

                if (!idx.DisplayForms.TryGetValue(key, out var forms))
                {
                    forms = new List<(string Display, long Count)>(2);
                    idx.DisplayForms[key] = forms;
                }

                int existingIdx = -1;
                for (int i = 0; i < forms.Count; i++)
                {
                    if (forms[i].Display == display) { existingIdx = i; break; }
                }

                if (existingIdx >= 0)
                {
                    if (count > forms[existingIdx].Count)
                        forms[existingIdx] = (display, count);
                }
                else if (forms.Count < 4)
                {
                    forms.Add((display, count));
                }

                forms.Sort((a, b) => b.Count.CompareTo(a.Count));

                long combined = aggregatedCounts.TryGetValue(key, out long prev) ? Math.Max(prev, count) : count;
                aggregatedCounts[key] = combined;
                if (combined > maxCount) maxCount = combined;
            }
        }

        idx.MaxLogFreq = Math.Log10(maxCount + 1.0);

        var prefixList = new List<(string Key, string Display, long Count)>(aggregatedCounts.Count);
        foreach (var kv in aggregatedCounts)
        {
            idx.SymSpell.CreateDictionaryEntry(kv.Key, kv.Value);
            var bestForm = idx.DisplayForms[kv.Key][0];
            prefixList.Add((kv.Key, bestForm.Display, kv.Value));
        }

        prefixList.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        idx.SortedPrefixKeys = prefixList.ToArray();
        return idx;
    }

    public SuggestionResult Suggest(string rawInput, AppSettings settings, int activeKeyboardPrimaryLangId, long? customNowUnix = null)
    {
        if (!IsLoaded || string.IsNullOrWhiteSpace(rawInput) || rawInput.Length > 60)
            return new SuggestionResult(Array.Empty<SuggestionItem>(), false);

        ScriptFamily inputScript = DetectScript(rawInput);
        bool isRtl = IsRtlScript(inputScript);
        bool isArabicScript = inputScript == ScriptFamily.Arabic;

        // Special tokens (emails, phone numbers, handles, domains): search personal memory + smart email/domain completions
        if (PersonalMemory.ContainsSpecialTokenChar(rawInput))
        {
            var specialHits = _personal.QueryPrefix(rawInput, isArabicScript, GetWordRarity, IsLikelyTypoOfCommonWord, customNowUnix);
            if (!settings.EnablePersonalLearning)
            {
                // Keep stateless smart email/domain completions (e.g. "alex@" -> "alex@gmail.com") even if learning is paused
                specialHits = specialHits.Where(x => rawInput.Contains('@') || rawInput.Contains('.')).ToList();
            }

            var dedupedSpecial = new Dictionary<string, SuggestionItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in specialHits)
            {
                if (!dedupedSpecial.TryGetValue(item.Text, out var ex) || item.Score > ex.Score)
                    dedupedSpecial[item.Text] = item;
            }

            var topSpecial = dedupedSpecial.Values
                .Where(x => !_personal.IsBlocked(x.Text))
                .OrderByDescending(x => x.Score)
                .Take(settings.MaxSuggestions)
                .ToList();

            return new SuggestionResult(topSpecial, isRtl);
        }

        List<LanguageIndex> matchingIndices;
        lock (_indexLock)
        {
            matchingIndices = _indices.Values
                .Where(idx => idx.Script == inputScript && idx.SortedPrefixKeys.Length > 0)
                .ToList();
        }

        bool knownInAnyMatchingLang = matchingIndices.Any(idx => IsStrongExactWord(idx, rawInput));
        var candidates = new Dictionary<string, SuggestionItem>(StringComparer.Ordinal);

        foreach (var idx in matchingIndices)
        {
            double bias = inputScript == ScriptFamily.Latin
                ? ComputeLatinBias(idx.BaseCode, activeKeyboardPrimaryLangId)
                : 0.0;
            QueryLanguageIndex(idx, rawInput, bias, knownInAnyMatchingLang, candidates);
        }

        if (settings.EnablePersonalLearning)
        {
            foreach (var p in _personal.QueryPrefix(rawInput, isArabicScript, GetWordRarity, IsLikelyTypoOfCommonWord, customNowUnix))
                AddOrUpdate(candidates, p.Text, p.LangCode, p.Score);
        }

        var deduped = new Dictionary<string, SuggestionItem>(
            inputScript == ScriptFamily.Latin ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var item in candidates.Values)
        {
            if (!deduped.TryGetValue(item.Text, out var existing) || item.Score > existing.Score)
                deduped[item.Text] = item;
        }

        var top = deduped.Values
            .Where(x => !_personal.IsBlocked(x.Text))
            .OrderByDescending(x => x.Score)
            .Take(settings.MaxSuggestions)
            .ToList();

        return new SuggestionResult(top, isRtl);
    }

    public SuggestionResult PredictNextAfterSpace(AppSettings settings)
    {
        if (!IsLoaded || !settings.EnablePersonalLearning || !settings.PredictNextWord)
            return new SuggestionResult(Array.Empty<SuggestionItem>(), false);

        return _personal.PredictNextAfterSpace(settings.MaxSuggestions, GetWordRarity, IsLikelyTypoOfCommonWord);
    }

    /// <summary>
    /// Detects whether an unknown lowercase word is likely an accidental typo of a common
    /// dictionary word (e.g. "langues" -> "languages", "complate" -> "complete", "passirt" -> "passiert").
    /// Leaves capitalized names/brands, emails/phones/IDs, short slang (&lt;4 chars),
    /// existing dictionary/dialect words, and unrelated custom terms completely untouched.
    /// </summary>
    public bool IsLikelyTypoOfCommonWord(string token)
    {
        if (!IsLoaded || string.IsNullOrWhiteSpace(token) || token.Length < 4 || token.Length > 32)
            return false;

        if (PersonalMemory.ContainsSpecialTokenChar(token))
            return false;

        ScriptFamily script = DetectScript(token);
        if (script == ScriptFamily.Other)
            return false;

        // Preserve capitalized names, German nouns, and brand/product terms
        if (script is ScriptFamily.Latin or ScriptFamily.Cyrillic or ScriptFamily.Greek && token.Any(char.IsUpper))
            return false;

        string norm = NormalizeKey(token, script);
        lock (_indexLock)
        {
            // If it already exists in ANY enabled language or dialect dataset (e.g. ar_syrian.txt or fr.txt), never quarantine
            foreach (var idx in _indices.Values)
            {
                if (idx.Script != script) continue;
                if (idx.DisplayForms.ContainsKey(norm))
                    return false;
            }

            int maxDist = (script != ScriptFamily.Arabic && norm.Length >= 6) ? 2 : 1;

            foreach (var idx in _indices.Values)
            {
                if (idx.Script != script) continue;
                var hits = idx.SymSpell.Lookup(norm, global::SymSpell.Verbosity.Closest, maxDist);
                foreach (var hit in hits)
                {
                    if (hit.distance == 0) continue;
                    if (hit.distance == 2 && hit.term[0] != norm[0]) continue;
                    if (!idx.DisplayForms.TryGetValue(hit.term, out var forms) || forms.Count == 0)
                        continue;

                    double normFreq = Math.Log10(forms[0].Count + 1.0) / idx.MaxLogFreq;
                    if (normFreq >= 0.48)
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Computes domain-agnostic Inverse Document Frequency / rarity in [0.0 .. 1.0]:
    /// 0.0 = ultra-common glue word ("the", "ich", "في"),
    /// ~0.4-0.6 = ordinary vocabulary ("Plan", "Vitamin", "git"),
    /// 1.0 = rare/personal/unique token ("Musterstraße", "QuickSuggest", "0176").
    /// </summary>
    public double GetWordRarity(string word)
    {
        if (string.IsNullOrWhiteSpace(word) || PersonalMemory.ContainsSpecialTokenChar(word))
            return 1.0;

        ScriptFamily script = DetectScript(word);
        double maxNormFreq = 0.0;

        lock (_indexLock)
        {
            foreach (var idx in _indices.Values)
            {
                if (idx.Script != script) continue;
                double f = GetNormalizedFreq(idx, word);
                if (f > maxNormFreq) maxNormFreq = f;
            }
        }

        return Math.Clamp(1.0 - maxNormFreq, 0.0, 1.0);
    }

    private static double GetNormalizedFreq(LanguageIndex idx, string word)
    {
        string norm = NormalizeKey(word, idx.Script);
        if (!idx.DisplayForms.TryGetValue(norm, out var forms) || forms.Count == 0)
            return 0.0;
        return Math.Log10(forms[0].Count + 1.0) / idx.MaxLogFreq;
    }

    private static bool IsStrongExactWord(LanguageIndex idx, string rawInput)
    {
        string norm = NormalizeKey(rawInput, idx.Script);
        if (!idx.DisplayForms.TryGetValue(norm, out var forms) || forms.Count == 0)
            return false;

        double logFreq = Math.Log10(forms[0].Count + 1.0) / idx.MaxLogFreq;
        double minThreshold = norm.Length <= 2 ? 0.68 : 0.42;
        return logFreq >= minThreshold;
    }

    private static void QueryLanguageIndex(
        LanguageIndex idx,
        string rawInput,
        double langBias,
        bool isKnownInAnyEnabledLang,
        Dictionary<string, SuggestionItem> output)
    {
        string normInput = NormalizeKey(rawInput, idx.Script);
        if (normInput.Length == 0) return;

        bool isExactInThisLang = idx.DisplayForms.ContainsKey(normInput);

        // 1. Exact normalized match (German noun casing e.g. haus -> Haus; Arabic hamza/teh-marbuta e.g. انا -> أنا)
        if (isExactInThisLang)
        {
            foreach (var (display, count) in idx.DisplayForms[normInput])
            {
                string finalWord = ApplyUserCasing(rawInput, display, idx.Script);
                double logFreq = Math.Log10(count + 1.0) / idx.MaxLogFreq;
                bool improvesSpelling = !string.Equals(finalWord, rawInput, StringComparison.Ordinal);
                double score = (improvesSpelling ? 132.0 : 72.0) + logFreq * 32.0 + langBias;
                AddOrUpdate(output, finalWord, idx.BaseCode, score);
            }
        }

        // 2. Prefix completions via binary search on sorted keys
        int start = LowerBound(idx.SortedPrefixKeys, normInput);
        int scanned = 0;
        var topPrefixes = new List<(string Key, string Display, double Score)>(16);

        for (int i = start; i < idx.SortedPrefixKeys.Length && scanned < 250; i++)
        {
            var entry = idx.SortedPrefixKeys[i];
            if (!entry.Key.StartsWith(normInput, StringComparison.Ordinal))
                break;

            scanned++;
            if (entry.Key.Length == normInput.Length)
                continue;

            double logFreq = Math.Log10(entry.Count + 1.0) / idx.MaxLogFreq;
            int extraLen = entry.Key.Length - normInput.Length;
            double lenPenalty = extraLen > 7 ? (extraLen - 7) * 1.4 : 0.0;
            double score = 104.0 + logFreq * 46.0 - lenPenalty + langBias;
            topPrefixes.Add((entry.Key, entry.Display, score));
        }

        foreach (var pref in topPrefixes.OrderByDescending(p => p.Score).Take(6))
        {
            string finalWord = ApplyUserCasing(rawInput, pref.Display, idx.Script);
            AddOrUpdate(output, finalWord, idx.BaseCode, pref.Score);

            if (idx.Script == ScriptFamily.Arabic && idx.DisplayForms.TryGetValue(pref.Key, out var altForms) && altForms.Count > 1)
            {
                var alt = altForms[1];
                if (alt.Count >= 500_000)
                {
                    double altLogFreq = Math.Log10(alt.Count + 1.0) / idx.MaxLogFreq;
                    AddOrUpdate(output, alt.Display, idx.BaseCode, 102.0 + altLogFreq * 46.0 + langBias);
                }
            }
        }

        // 3. SymSpell fuzzy typo correction
        int maxDist = normInput.Length >= 4 ? 2 : 1;
        if (normInput.Length >= 2)
        {
            var verbosity = (normInput.Length <= 4 || !isKnownInAnyEnabledLang)
                ? global::SymSpell.Verbosity.All
                : global::SymSpell.Verbosity.Closest;

            var fuzzyHits = idx.SymSpell.Lookup(normInput, verbosity, maxDist);

            int added = 0;
            foreach (var hit in fuzzyHits)
            {
                if (hit.distance == 0) continue;
                if (normInput.Length == 2 && hit.term.Length <= 2) continue;
                if (!idx.DisplayForms.TryGetValue(hit.term, out var forms) || forms.Count == 0)
                    continue;

                var best = forms[0];
                double logFreq = Math.Log10(best.Count + 1.0) / idx.MaxLogFreq;

                double baseScore = hit.distance == 1
                    ? (isKnownInAnyEnabledLang ? 54.0 : 98.0)
                    : (isKnownInAnyEnabledLang ? 30.0 : 78.0);

                double shorterPenalty = (hit.term.Length < normInput.Length && normInput.Length <= 4) ? -28.0 : 0.0;
                double firstCharBonus = hit.term[0] == normInput[0] ? 6.0 : 0.0;
                double score = baseScore + logFreq * 46.0 + firstCharBonus + shorterPenalty + langBias;

                string finalWord = ApplyUserCasing(rawInput, best.Display, idx.Script);
                AddOrUpdate(output, finalWord, idx.BaseCode, score);

                if (++added >= 10) break;
            }
        }
    }

    public void ObserveCompletedToken(string token, bool endedSentence, bool allowLearning)
    {
        if (!IsLoaded || string.IsNullOrWhiteSpace(token))
            return;

        string cleaned = PersonalMemory.CleanEdgePunctuation(token);
        if (cleaned.Length >= 2 && DetectScript(cleaned) == ScriptFamily.Latin && !PersonalMemory.ContainsSpecialTokenChar(cleaned))
        {
            string? bestLang = null;
            double bestFreq = 0;
            double secondFreq = 0;

            lock (_indexLock)
            {
                foreach (var idx in _indices.Values)
                {
                    if (idx.Script != ScriptFamily.Latin) continue;
                    double f = GetNormalizedFreq(idx, cleaned);
                    if (f > bestFreq)
                    {
                        secondFreq = bestFreq;
                        bestFreq = f;
                        bestLang = idx.BaseCode;
                    }
                    else if (f > secondFreq)
                    {
                        secondFreq = f;
                    }
                }
            }

            if (bestLang != null && bestFreq > secondFreq + 0.12)
                RecordRecentLatinLang(bestLang);
        }

        if (allowLearning)
            _personal.ObserveToken(token, endedSentence);
        else if (endedSentence)
            _personal.ClearContext();
    }

    public bool ObservePastedText(string pastedText, bool allowLearning)
    {
        if (!IsLoaded || !allowLearning || string.IsNullOrWhiteSpace(pastedText))
            return false;
        return _personal.ObservePastedText(pastedText);
    }

    public void RecordAcceptedSuggestion(string text, string langCode, bool allowLearning)
    {
        if (!string.IsNullOrEmpty(langCode) && DetectScript(text) == ScriptFamily.Latin)
            RecordRecentLatinLang(langCode);

        if (allowLearning)
            _personal.RecordExplicitAccept(text);
    }

    public void RecordIgnoredSuggestions(IEnumerable<string> shownTexts, int weight = 1)
        => _personal.RecordIgnoredSuggestions(shownTexts, weight);

    public void ForgetSuggestion(string text)
        => _personal.ForgetSuggestion(text);

    public void ClearPhraseContext() => _personal.ClearContext();

    public void SavePersonalDictionary() => _personal.Save();

    private void RecordRecentLatinLang(string langCode)
    {
        lock (_recentLatinLangs)
        {
            _recentLatinLangs.Enqueue(langCode);
            while (_recentLatinLangs.Count > 4)
                _recentLatinLangs.Dequeue();
        }
    }

    private double ComputeLatinBias(string baseCode, int activePrimaryLangId)
    {
        double bias = 0.0;

        if (WindowsLangIdMap.TryGetValue(activePrimaryLangId, out string? activeCode) &&
            string.Equals(activeCode, baseCode, StringComparison.OrdinalIgnoreCase))
        {
            bias += 4.0;
        }

        int matches = 0;
        int total;
        lock (_recentLatinLangs)
        {
            total = _recentLatinLangs.Count;
            foreach (var l in _recentLatinLangs)
            {
                if (string.Equals(l, baseCode, StringComparison.OrdinalIgnoreCase))
                    matches++;
            }
        }
        if (total > 0)
            bias += ((double)matches / total) * 16.0;

        return bias;
    }

    private static (ScriptFamily Script, int ApproxCount) PeekDatasetInfo(string filePath)
    {
        ScriptFamily detected = ScriptFamily.Latin;
        int count = 0;
        bool scriptFound = false;
        try
        {
            foreach (string line in File.ReadLines(filePath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
                count++;
                if (!scriptFound)
                {
                    int sep = line.IndexOfAny(new[] { ' ', '\t' });
                    string w = sep > 0 ? line.Substring(0, sep) : line;
                    var s = DetectScript(w);
                    if (s != ScriptFamily.Other)
                    {
                        detected = s;
                        scriptFound = true;
                    }
                }
            }
        }
        catch { }
        return (detected, count);
    }

    private static string BuildDisplayName(string id, string baseCode, bool isDialect)
    {
        string baseLabel = KnownLanguageNames.TryGetValue(baseCode, out string? pretty)
            ? pretty
            : baseCode.ToUpperInvariant();

        if (!isDialect)
            return $"{baseLabel} ({baseCode})";

        string suffix = id.Substring(baseCode.Length + 1).Replace('_', ' ').Replace('-', ' ');
        if (suffix.Length > 0)
            suffix = char.ToUpperInvariant(suffix[0]) + suffix.Substring(1);
        return $"{baseLabel} — {suffix} ({id})";
    }

    private static void AddOrUpdate(Dictionary<string, SuggestionItem> map, string word, string langCode, double score)
    {
        if (!map.TryGetValue(word, out var existing) || score > existing.Score)
            map[word] = new SuggestionItem(word, langCode, score);
    }

    private static int LowerBound((string Key, string Display, long Count)[] arr, string target)
    {
        int lo = 0, hi = arr.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (string.CompareOrdinal(arr[mid].Key, target) < 0)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    public static ScriptFamily DetectScript(string text)
    {
        foreach (char c in text)
        {
            if ((c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F'))
                return ScriptFamily.Arabic;
            if (c >= '\u0590' && c <= '\u05FF')
                return ScriptFamily.Hebrew;
            if (c >= '\u0400' && c <= '\u04FF')
                return ScriptFamily.Cyrillic;
            if (c >= '\u0370' && c <= '\u03FF')
                return ScriptFamily.Greek;
            if (c >= '\u0530' && c <= '\u058F')
                return ScriptFamily.Armenian;
            if (c >= '\u10A0' && c <= '\u10FF')
                return ScriptFamily.Georgian;
            if (c >= '\u0900' && c <= '\u097F')
                return ScriptFamily.Devanagari;
            if (c >= '\u0980' && c <= '\u09FF')
                return ScriptFamily.Bengali;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '\u00C0' && c <= '\u024F') || (c >= '\u1E00' && c <= '\u1EFF'))
                return ScriptFamily.Latin;
        }
        return ScriptFamily.Other;
    }

    public static bool IsRtlScript(ScriptFamily script)
        => script is ScriptFamily.Arabic or ScriptFamily.Hebrew;

    public static bool ContainsArabic(string text)
        => DetectScript(text) == ScriptFamily.Arabic;

    public static string NormalizeKey(string text, ScriptFamily script)
    {
        if (script == ScriptFamily.Arabic)
            return NormalizeArabic(text);
        return text.ToLowerInvariant();
    }

    public static string NormalizeArabic(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if ((c >= '\u064B' && c <= '\u065F') || c == '\u0670' || c == '\u0640')
                continue;

            sb.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                _ => c
            });
        }
        return sb.ToString();
    }

    private static string ApplyUserCasing(string rawInput, string dictionaryWord, ScriptFamily script)
    {
        if (script is ScriptFamily.Arabic or ScriptFamily.Hebrew || rawInput.Length == 0 || dictionaryWord.Length == 0)
            return dictionaryWord;

        if (rawInput.Length >= 2 && rawInput.All(c => !char.IsLetter(c) || char.IsUpper(c)))
            return dictionaryWord.ToUpperInvariant();

        if (char.IsUpper(rawInput[0]) && char.IsLower(dictionaryWord[0]))
            return char.ToUpperInvariant(dictionaryWord[0]) + dictionaryWord.Substring(1);

        return dictionaryWord;
    }
}
