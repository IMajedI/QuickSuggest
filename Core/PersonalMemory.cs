using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace QuickSuggest.Core;

/// <summary>
/// Category-agnostic personal memory with adaptive Frecency + Dormant Fallback + Personal Fuzzy Matching:
/// - Tracks Uses, Explicit Accepts, Ignores, and LastUsed timestamp per entry
/// - Words/tokens you stop using decay smoothly into a low-priority "dormant" state rather than disappearing forever:
///   * On short prefixes (e.g. "qui"), common dictionary words win and dormant words stay out of your way.
///   * On specific prefixes or typos where dictionaries struggle (e.g. "quiksugge" -> "QuickSuggest"),
///     specificity + prefix-fuzzy matching smoothly resurrects the dormant word!
/// - Rejects stutter/repeated-word combos (e.g. "hello hello", "ich ich")
/// - Smart @ email domain and web TLD autocomplete
/// - Encrypted at rest with Windows DPAPI (CurrentUser) + user-only NTFS ACL
/// </summary>
public sealed class PersonalMemory
{
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("QuickSuggest.PersonalMemory.v1");

    private static readonly string[] EmailDomains =
    {
        "gmail.com",
        "outlook.com",
        "icloud.com",
        "gmx.de",
        "web.de",
        "yahoo.com",
        "hotmail.com",
        "proton.me",
        "protonmail.com",
        "t-online.de",
        "live.com",
        "posteo.de"
    };

    private static readonly string[] WebTlds =
    {
        "com", "de", "org", "net", "io", "dev", "ai", "app"
    };

    private sealed class MemoryEntry
    {
        public string Canonical { get; set; }
        public long Uses { get; set; }
        public long Accepts { get; set; }
        public long Ignores { get; set; }
        public long LastUsedUnix { get; set; }

        public MemoryEntry(string canonical, long uses, long accepts, long ignores, long lastUsedUnix)
        {
            Canonical = canonical;
            Uses = uses;
            Accepts = accepts;
            Ignores = ignores;
            LastUsedUnix = lastUsedUnix;
        }
    }

    private readonly Dictionary<string, MemoryEntry> _tokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MemoryEntry> _phrases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly bool _persist;
    private volatile bool _ramOnly;
    private int _unsavedChanges;

    private readonly List<string> _contextTokens = new(4);

    public PersonalMemory(bool persist = true)
    {
        _persist = persist;
    }

    public void SetRamOnly(bool ramOnly)
    {
        _ramOnly = ramOnly;
        if (ramOnly && _persist)
            DeleteDiskFiles();
    }

    public void Load(bool ramOnly = false)
    {
        _ramOnly = ramOnly;
        if (!_persist || _ramOnly)
            return;

        bool needsRewrite = false;
        lock (_lock)
        {
            LoadEncryptedMap(AppSettings.PersonalDictPath, _tokens, isPhraseMap: false, ref needsRewrite);
            LoadEncryptedMap(AppSettings.PersonalPhrasesPath, _phrases, isPhraseMap: true, ref needsRewrite);

            if (File.Exists(AppSettings.LegacyPersonalTxtPath))
            {
                LoadPlainTextMap(AppSettings.LegacyPersonalTxtPath, _tokens, isPhraseMap: false);
                TryDeleteFile(AppSettings.LegacyPersonalTxtPath);
                needsRewrite = true;
            }
            if (File.Exists(AppSettings.LegacyPhrasesTxtPath))
            {
                LoadPlainTextMap(AppSettings.LegacyPhrasesTxtPath, _phrases, isPhraseMap: true);
                TryDeleteFile(AppSettings.LegacyPhrasesTxtPath);
                needsRewrite = true;
            }
        }

        if (needsRewrite)
            Save();
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            _tokens.Clear();
            _phrases.Clear();
            _blocked.Clear();
            _contextTokens.Clear();
            _unsavedChanges = 0;
        }
        if (_persist)
            DeleteDiskFiles();
    }

    public void ClearContext()
    {
        lock (_lock)
        {
            _contextTokens.Clear();
        }
    }

    public bool IsBlocked(string text)
    {
        lock (_lock)
        {
            return _blocked.Contains(text);
        }
    }

    /// <summary>
    /// Manually forgets/blocks a suggestion when the user explicitly right-clicks a pill.
    /// </summary>
    public void ForgetSuggestion(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_lock)
        {
            _tokens.Remove(text);
            _phrases.Remove(text);
            _blocked.Add(text);
        }
        Save();
    }

    /// <summary>
    /// Gentle negative feedback: demotes ignored suggestions smoothly instead of deleting them forever,
    /// so unwanted suggestions drop below dictionary words on short prefixes while staying recoverable if specifically typed.
    /// </summary>
    public void RecordIgnoredSuggestions(IEnumerable<string> shownTexts, int weight = 1)
    {
        bool shouldSave = false;
        lock (_lock)
        {
            foreach (string text in shownTexts)
            {
                if (_tokens.TryGetValue(text, out var tEntry))
                {
                    tEntry.Ignores = Math.Min(100, tEntry.Ignores + weight);
                    _unsavedChanges++;
                }
                if (_phrases.TryGetValue(text, out var pEntry))
                {
                    pEntry.Ignores = Math.Min(100, pEntry.Ignores + weight);
                    _unsavedChanges++;
                }
            }

            if (_unsavedChanges >= 6)
            {
                _unsavedChanges = 0;
                shouldSave = true;
            }
        }

        if (shouldSave)
            Save();
    }

    /// <summary>
    /// Positive feedback: boosts a token/phrase and wakes it back up from dormant state when selected.
    /// </summary>
    public void RecordExplicitAccept(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        lock (_lock)
        {
            _blocked.Remove(text);
            if (text.Contains(' '))
            {
                if (!IsStutterPhrase(text))
                    TouchEntry(_phrases, text, now, addUses: 1, addAccepts: 1);
            }
            else if (!PrivacyGuard.IsSensitiveToken(text))
            {
                TouchEntry(_tokens, text, now, addUses: 1, addAccepts: 1);
            }
        }

        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string p in parts)
            ObserveToken(p, endedSentence: false);
    }

    /// <summary>
    /// Universal token & n-gram observer (category-free):
    /// Any alphanumeric token (including 1-char tokens like "2", "B", "D" in "Musterstraße 2", "Plan B", "Vitamin D")
    /// can form 2- and 3-token combos, while only meaningful tokens (>= 2 chars with letters or 3+ digits)
    /// are indexed as standalone suggestions. Stutter repeats ("hello hello") are always filtered out.
    /// </summary>
    public void ObserveToken(string rawToken, bool endedSentence, long? customUnixTime = null)
    {
        string token = CleanEdgePunctuation(rawToken);
        if (token.Length == 0 || token.Length > 64)
        {
            if (endedSentence) ClearContext();
            return;
        }

        if (PrivacyGuard.IsSensitiveToken(token))
        {
            ClearContext();
            return;
        }

        bool hasLetterOrDigit = token.Any(char.IsLetterOrDigit);
        if (!hasLetterOrDigit)
        {
            if (endedSentence) ClearContext();
            return;
        }

        bool hasLetter = token.Any(char.IsLetter);
        int digitCount = token.Count(char.IsDigit);
        bool allowStandaloneToken = token.Length >= 2 && (hasLetter || digitCount >= 3);

        long now = customUnixTime ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool shouldSave = false;

        lock (_lock)
        {
            if (allowStandaloneToken && !_blocked.Contains(token))
                TouchEntry(_tokens, token, now, addUses: 1, addAccepts: 0);

            if (_contextTokens.Count >= 1)
            {
                string prev1 = _contextTokens[^1];
                if (!AreWordsSame(prev1, token))
                {
                    string bigram = $"{prev1} {token}";
                    if (bigram.Length <= 80 && !_blocked.Contains(bigram) && !IsStutterPhrase(bigram))
                        TouchEntry(_phrases, bigram, now, addUses: 1, addAccepts: 0);

                    if (_contextTokens.Count >= 2)
                    {
                        string prev2 = _contextTokens[^2];
                        string trigram = $"{prev2} {prev1} {token}";
                        if (trigram.Length <= 100 && !_blocked.Contains(trigram) && !IsStutterPhrase(trigram))
                            TouchEntry(_phrases, trigram, now, addUses: 1, addAccepts: 0);
                    }
                }
            }

            if (endedSentence)
            {
                _contextTokens.Clear();
            }
            else
            {
                if (_contextTokens.Count == 0 || !AreWordsSame(_contextTokens[^1], token))
                {
                    _contextTokens.Add(token);
                    if (_contextTokens.Count > 3)
                        _contextTokens.RemoveAt(0);
                }
            }

            _unsavedChanges++;
            if (_unsavedChanges >= 3)
            {
                _unsavedChanges = 0;
                shouldSave = true;
            }
        }

        if (shouldSave)
            Save();
    }

    /// <summary>
    /// Category-free smart paste learner:
    /// When the user pastes a short, clean single token or 2-4 token chunk (e.g. email, phone number,
    /// name, address, handle, short phrase) into an editable text field, learns it automatically
    /// with intentional-reuse weight while rejecting multi-line text, long paragraphs, code syntax,
    /// and clipboard passwords/secrets.
    /// </summary>
    public bool ObservePastedText(string rawPastedText)
    {
        if (string.IsNullOrWhiteSpace(rawPastedText))
            return false;

        // Reject multi-line pastes (paragraphs, chat logs, code blocks)
        if (rawPastedText.IndexOfAny(new[] { '\r', '\n', '\t' }) >= 0)
            return false;

        string trimmed = rawPastedText.Trim();
        if (trimmed.Length < 2 || trimmed.Length > 72)
            return false;

        // Reject code/query-string syntax noise
        if (trimmed.IndexOfAny(new[] { '{', '}', ';', '<', '>', '=', '\\', '`', '$', '|', '^', '~', '*', '?' }) >= 0)
            return false;

        // Reject long URLs with paths/schemes (short domain/email tokens are fine)
        if (trimmed.Contains("://", StringComparison.Ordinal))
            return false;

        string[] rawTokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (rawTokens.Length == 0 || rawTokens.Length > 4)
            return false;

        var cleanedTokens = new List<string>(rawTokens.Length);
        foreach (string rt in rawTokens)
        {
            string ct = CleanEdgePunctuation(rt);
            if (ct.Length == 0 || !ct.Any(char.IsLetterOrDigit))
                return false;
            if (PrivacyGuard.IsLikelyClipboardPassword(ct))
                return false;
            cleanedTokens.Add(ct);
        }

        // Also check the combined compact string (catches spaced credit cards like "4532 0151 1283 0366")
        string compactDigits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (!trimmed.StartsWith('+') && !trimmed.StartsWith('0') &&
            trimmed.All(c => char.IsDigit(c) || c is ' ' or '-') &&
            compactDigits.Length is >= 13 and <= 19 &&
            PrivacyGuard.IsSensitiveToken(compactDigits))
        {
            return false;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_lock)
        {
            if (cleanedTokens.Count == 1)
            {
                string tok = cleanedTokens[0];
                bool hasLetter = tok.Any(char.IsLetter);
                int digitCount = tok.Count(char.IsDigit);
                if (tok.Length < 2 || (!hasLetter && digitCount < 3))
                    return false;

                if (!_blocked.Contains(tok))
                {
                    // Intentional paste gives +2 uses so single pasted unique tokens surface right away
                    // (still subject to Typo Quarantine & Frecency/Ignore decay!)
                    TouchEntry(_tokens, tok, now, addUses: 2, addAccepts: 0);
                }

                // Also connect with any previous context token if user pasted mid-sentence
                if (_contextTokens.Count >= 1 && !AreWordsSame(_contextTokens[^1], tok))
                {
                    string bigram = $"{_contextTokens[^1]} {tok}";
                    if (bigram.Length <= 80 && !_blocked.Contains(bigram) && !IsStutterPhrase(bigram))
                        TouchEntry(_phrases, bigram, now, addUses: 1, addAccepts: 0);
                }

                if (_contextTokens.Count == 0 || !AreWordsSame(_contextTokens[^1], tok))
                {
                    _contextTokens.Add(tok);
                    if (_contextTokens.Count > 3)
                        _contextTokens.RemoveAt(0);
                }
            }
            else
            {
                string fullPhrase = string.Join(' ', cleanedTokens);
                if (IsStutterPhrase(fullPhrase) || _blocked.Contains(fullPhrase))
                    return false;

                // Record constituent standalone tokens
                foreach (string tok in cleanedTokens)
                {
                    bool hasLetter = tok.Any(char.IsLetter);
                    int digitCount = tok.Count(char.IsDigit);
                    if (tok.Length >= 2 && (hasLetter || digitCount >= 3) && !_blocked.Contains(tok))
                        TouchEntry(_tokens, tok, now, addUses: 1, addAccepts: 0);
                }

                // Record the exact pasted multi-token unit with intentional paste weight (+2 uses)
                TouchEntry(_phrases, fullPhrase, now, addUses: 2, addAccepts: 0);

                // Keep context synced with end of pasted phrase
                _contextTokens.Clear();
                foreach (string tok in cleanedTokens.TakeLast(3))
                    _contextTokens.Add(tok);
            }
        }

        Save();
        return true;
    }

    /// <summary>
    /// Unified statistical ranking (category-free) combining:
    /// - Rarity / Information Content (IDF) of the token
    /// - Conditional Stickiness P(combo | firstWord) = comboUses / firstWordUses
    /// - Frecency (Frequency × 14-day recency decay with dormant fallback)
    /// - Acceptance / Ignore CTR confidence
    /// - Prefix Specificity + Fuzzy Typo Matching (works on both single tokens and multi-token combos!)
    /// </summary>
    public List<SuggestionItem> QueryPrefix(
        string rawInput,
        bool isArabicInput,
        Func<string, double>? getWordRarity = null,
        Func<string, bool>? isLikelyTypo = null,
        long? customNowUnix = null)
    {
        var results = new List<SuggestionItem>();
        if (string.IsNullOrWhiteSpace(rawInput) || rawInput.Length < 2)
            return results;

        string normInput = isArabicInput
            ? LanguageEngine.NormalizeArabic(rawInput)
            : rawInput.ToLowerInvariant();

        bool inputHasSpecial = ContainsSpecialTokenChar(rawInput);
        long now = customNowUnix ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        Dictionary<string, MemoryEntry> tokenMapSnap;
        List<MemoryEntry> phraseSnap;
        HashSet<string> blockedSnap;
        lock (_lock)
        {
            tokenMapSnap = _tokens.ToDictionary(
                kv => kv.Key,
                kv => new MemoryEntry(kv.Value.Canonical, kv.Value.Uses, kv.Value.Accepts, kv.Value.Ignores, kv.Value.LastUsedUnix),
                StringComparer.OrdinalIgnoreCase);
            phraseSnap = _phrases.Values
                .Select(e => new MemoryEntry(e.Canonical, e.Uses, e.Accepts, e.Ignores, e.LastUsedUnix))
                .ToList();
            blockedSnap = new HashSet<string>(_blocked, StringComparer.OrdinalIgnoreCase);
        }

        // 1. Personal tokens — exact prefix OR fuzzy prefix/typo match
        foreach (var entry in tokenMapSnap.Values)
        {
            string text = entry.Canonical;
            if (blockedSnap.Contains(text)) continue;

            if (rawInput.Contains('@') && !text.Contains('@')) continue;

            bool textIsAr = LanguageEngine.ContainsArabic(text);
            if (textIsAr != isArabicInput) continue;

            double rarity = getWordRarity != null ? getWordRarity(text) : 0.7;
            bool isSpecial = ContainsSpecialTokenChar(text);
            bool isHighInfo = isSpecial || rarity >= 0.65 || (!textIsAr && text.Length >= 3 && char.IsUpper(text[0]));

            // Typo Quarantine: unknown all-lowercase words that are 1-2 edits from a common dictionary word
            // (e.g. "langues" -> "languages", "complate" -> "complete") must be explicitly accepted or typed 6+ times
            // before surfacing as personal suggestions — keeping real names, emails, phones, and slang untouched!
            bool quarantinedTypo = isLikelyTypo != null && entry.Accepts == 0 && isLikelyTypo(text);
            if (quarantinedTypo && entry.Uses < 6)
                continue;

            int minUses = isHighInfo ? 1 : 2;
            if (entry.Uses + entry.Accepts < minUses) continue;

            string normText = textIsAr ? LanguageEngine.NormalizeArabic(text) : text.ToLowerInvariant();
            if (string.Equals(text, rawInput, StringComparison.Ordinal))
                continue;

            int editDist;
            if (normText.StartsWith(normInput, StringComparison.Ordinal))
            {
                editDist = 0;
            }
            else if (normInput.Length >= 4 && normText.Length >= 4)
            {
                int maxAllowed = normInput.Length >= 6 ? 2 : 1;
                editDist = ComputePrefixFuzzyDistance(normInput, normText, maxAllowed);
                if (editDist > maxAllowed)
                    continue;
            }
            else
            {
                continue;
            }

            double coverage = Math.Min(1.0, (double)normInput.Length / Math.Max(1, normText.Length));
            double baseScore = inputHasSpecial || isSpecial
                ? 152.0
                : (quarantinedTypo ? 98.0 : 112.0 + rarity * 24.0);
            double score = ComputeAdaptiveScore(entry, baseScore, coverage, editDist, now);

            string lang = textIsAr ? "ar" : "en";
            results.Add(new SuggestionItem(text, lang, score));
        }

        // 2. Universal multi-token combos ranked by Rarity (IDF) × Stickiness P(phrase | w1) × Frecency
        //    Works identically for addresses, names, phone numbers, commands ("git commit"), "Plan B", "Vitamin D",
        //    "Mit freundlichen Grüßen", "كيفك شو أخبارك", etc. — zero hard-coded categories!
        if (rawInput.Length >= 3 && !rawInput.Contains('@'))
        {
            foreach (var entry in phraseSnap)
            {
                string phrase = entry.Canonical;
                if (blockedSnap.Contains(phrase) || IsStutterPhrase(phrase)) continue;

                bool phraseIsAr = LanguageEngine.ContainsArabic(phrase);
                if (phraseIsAr != isArabicInput) continue;

                int firstSpace = phrase.IndexOf(' ');
                if (firstSpace <= 0) continue;
                string firstWord = phrase.Substring(0, firstSpace);

                // Don't surface combos containing a quarantined typo unless heavily used (6+) or explicitly accepted
                if (isLikelyTypo != null && entry.Accepts == 0 && entry.Uses < 6)
                {
                    bool hasTypoWord = false;
                    foreach (string w in phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (isLikelyTypo(w)) { hasTypoWord = true; break; }
                    }
                    if (hasTypoWord) continue;
                }

                // Compute domain-agnostic Rarity (IDF) of the anchor word + Stickiness P(phrase | firstWord)
                double rarity = getWordRarity != null ? getWordRarity(firstWord) : 0.7;
                double firstWordTotal = tokenMapSnap.TryGetValue(firstWord, out var w1Entry)
                    ? Math.Max(1.0, w1Entry.Uses + w1Entry.Accepts)
                    : Math.Max(1.0, entry.Uses + entry.Accepts);

                double phraseEvidence = entry.Uses + entry.Accepts * 1.5;
                // Smoothed conditional probability P(phrase | firstWord) in (0, 1]
                double stickiness = Math.Min(1.0, phraseEvidence / (firstWordTotal + 0.5));

                // Evidence gate driven purely by information content (rarity) + usage count:
                // - High-information anchor words (rarity >= 0.65, e.g. unique names, streets, codes, rare nouns)
                //   qualify from 1 strong sticky occurrence (and still decay cleanly if ignored!).
                // - Common glue/everyday words (rarity < 0.65, e.g. "ich", "the", "Plan", "Mit", "git", "كيفك")
                //   require 2+ uses so random one-off sentences never spam!
                int minEvidence = rarity >= 0.65 ? 1 : 2;
                if (entry.Uses + entry.Accepts < minEvidence) continue;

                // For very common glue words ("ich", "der", "the" -> rarity < 0.25), also require real stickiness or 3+ uses
                if (rarity < 0.25 && entry.Uses + entry.Accepts < 3 && stickiness < 0.35)
                    continue;

                string normPhrase = phraseIsAr ? LanguageEngine.NormalizeArabic(phrase) : phrase.ToLowerInvariant();
                string normFirst = phraseIsAr ? LanguageEngine.NormalizeArabic(firstWord) : firstWord.ToLowerInvariant();

                int editDist;
                if (normPhrase.StartsWith(normInput, StringComparison.Ordinal))
                {
                    editDist = 0;
                }
                else if (normInput.Length >= 4 && normFirst.Length >= 4)
                {
                    int maxAllowed = normInput.Length >= 6 ? 2 : 1;
                    editDist = ComputePrefixFuzzyDistance(normInput, normFirst, maxAllowed);
                    if (editDist > maxAllowed)
                        continue;
                }
                else
                {
                    continue;
                }

                double coverage = Math.Min(1.0, (double)normInput.Length / Math.Max(1, normFirst.Length));
                // Cohesion bonus naturally elevates sticky combos ("Plan B", "git commit", "Musterstraße 2", "Alex Miller")
                double baseScore = 108.0 + rarity * 18.0 + stickiness * 22.0;
                double score = ComputeAdaptiveScore(entry, baseScore, coverage, editDist, now);

                string lang = phraseIsAr ? "ar" : "en";
                results.Add(new SuggestionItem(phrase, lang, score));
            }
        }

        // 3. Smart @ email domain and web TLD autocomplete
        if (!isArabicInput)
        {
            AddSmartEmailCompletions(rawInput, blockedSnap, results);
            AddSmartWebDomainCompletions(rawInput, blockedSnap, results);
        }

        return results;
    }

    /// <summary>
    /// Predicts frequent next words / phrase continuations right after Space using the same
    /// unified Rarity × Stickiness × Frecency algorithm.
    /// </summary>
    public SuggestionResult PredictNextAfterSpace(
        int maxSuggestions,
        Func<string, double>? getWordRarity = null,
        Func<string, bool>? isLikelyTypo = null,
        long? customNowUnix = null)
    {
        List<string> ctx;
        Dictionary<string, MemoryEntry> tokenMapSnap;
        List<MemoryEntry> phraseSnap;
        HashSet<string> blockedSnap;
        lock (_lock)
        {
            if (_contextTokens.Count == 0 || _phrases.Count == 0)
                return new SuggestionResult(Array.Empty<SuggestionItem>(), false);
            ctx = new List<string>(_contextTokens);
            tokenMapSnap = _tokens.ToDictionary(
                kv => kv.Key,
                kv => new MemoryEntry(kv.Value.Canonical, kv.Value.Uses, kv.Value.Accepts, kv.Value.Ignores, kv.Value.LastUsedUnix),
                StringComparer.OrdinalIgnoreCase);
            phraseSnap = _phrases.Values
                .Select(e => new MemoryEntry(e.Canonical, e.Uses, e.Accepts, e.Ignores, e.LastUsedUnix))
                .ToList();
            blockedSnap = new HashSet<string>(_blocked, StringComparer.OrdinalIgnoreCase);
        }

        string last1 = ctx[^1];
        double last1Rarity = getWordRarity != null ? getWordRarity(last1) : 0.7;
        double last1Total = tokenMapSnap.TryGetValue(last1, out var l1Entry)
            ? Math.Max(1.0, l1Entry.Uses + l1Entry.Accepts)
            : 1.0;

        string? last2 = ctx.Count >= 2 ? $"{ctx[^2]} {ctx[^1]}" : null;
        bool isAr = LanguageEngine.ContainsArabic(last1);
        long now = customNowUnix ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        string normLast1 = (isAr ? LanguageEngine.NormalizeArabic(last1) : last1.ToLowerInvariant()) + " ";
        string? normLast2 = last2 != null
            ? (isAr ? LanguageEngine.NormalizeArabic(last2) : last2.ToLowerInvariant()) + " "
            : null;

        var candidates = new Dictionary<string, SuggestionItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in phraseSnap)
        {
            string phrase = entry.Canonical;
            if (blockedSnap.Contains(phrase) || IsStutterPhrase(phrase)) continue;

            // Keep uninvited post-Space popups clean: ignore 1-offs that user already dismissed 3+ times
            if (entry.Accepts == 0 && entry.Uses <= 1 && entry.Ignores >= 3) continue;

            bool phraseIsAr = LanguageEngine.ContainsArabic(phrase);
            if (phraseIsAr != isAr) continue;

            int minRequired = last1Rarity >= 0.65 ? 1 : 2;
            if (entry.Uses + entry.Accepts < minRequired) continue;

            string normPhrase = phraseIsAr ? LanguageEngine.NormalizeArabic(phrase) : phrase.ToLowerInvariant();
            string? continuation = null;
            double contextBonus = 0;

            if (normLast2 != null && normPhrase.StartsWith(normLast2, StringComparison.Ordinal))
            {
                continuation = ExtractContinuation(phrase, skipWords: 2);
                contextBonus = 22.0;
            }
            else if (normPhrase.StartsWith(normLast1, StringComparison.Ordinal))
            {
                continuation = ExtractContinuation(phrase, skipWords: 1);
                contextBonus = 10.0;
            }

            if (string.IsNullOrWhiteSpace(continuation))
                continue;
            if (blockedSnap.Contains(continuation) || AreWordsSame(last1, continuation))
                continue;

            // Keep quarantined typos out of post-Space next-word suggestions
            if (isLikelyTypo != null && entry.Accepts == 0 && entry.Uses < 6 &&
                continuation.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(isLikelyTypo))
                continue;

            double stickiness = Math.Min(1.0, (entry.Uses + entry.Accepts * 1.5) / (last1Total + 0.5));
            double score = ComputeAdaptiveScore(entry, 96.0 + contextBonus + stickiness * 20.0, coverage: 0.45, editDistance: 0, now);
            if (score < 72.0) continue;

            string lang = phraseIsAr ? "ar" : "en";
            if (!candidates.TryGetValue(continuation, out var existing) || score > existing.Score)
                candidates[continuation] = new SuggestionItem(continuation, lang, score);
        }

        var top = candidates.Values
            .OrderByDescending(x => x.Score)
            .Take(maxSuggestions)
            .ToList();

        return new SuggestionResult(top, isAr);
    }

    /// <summary>
    /// Adaptive Frecency + Dormant Fallback + Specificity scoring:
    /// - Recency decays smoothly over weeks (14-day half-life) down to a dormant floor (0.12),
    ///   so unused words naturally yield to everyday dictionary words on short prefixes ("qui" -> "quick").
    /// - Specificity smoothly rescues dormant words as you type more of them ("quicksug" / "quiksugge"),
    ///   making them resurface exactly when standard dictionaries struggle!
    /// - Explicit accepts reinforce strongly (2.5x); ignores gently demote without permanently erasing.
    /// </summary>
    private static double ComputeAdaptiveScore(
        MemoryEntry entry,
        double baseScore,
        double coverage,
        int editDistance,
        long nowUnix)
    {
        double daysAgo = Math.Max(0.0, (nowUnix - entry.LastUsedUnix) / 86400.0);
        // Smooth decay: 1.0 today -> ~0.56 after 14 days -> ~0.34 after 28 days -> ~0.16 after 60 days -> floor 0.12
        double recency = 0.12 + 0.88 * Math.Pow(0.5, daysAgo / 14.0);

        double positives = entry.Uses + entry.Accepts * 2.5;
        double ctrConfidence = (positives + 1.0) / (positives + entry.Ignores * 1.6 + 1.0);
        double freqBoost = Math.Min(42.0, Math.Log2(positives + 1.0) * 14.0);

        // High coverage (typing >= 55% of the word, or fuzzy-matching a unique long word like "quiksugge")
        // lifts dormant entries back up so they shine when normal dictionaries have nothing!
        double specificityLift = coverage > 0.45 ? (coverage - 0.45) * 95.0 : 0.0;
        double recencyFactor = Math.Min(1.0, (0.48 + 0.52 * recency) + (coverage > 0.55 ? (coverage - 0.55) * 0.65 : 0.0));
        double ctrFactor = 0.38 + 0.62 * ctrConfidence;
        double editPenalty = editDistance * 10.0;

        return (baseScore + freqBoost) * ctrFactor * recencyFactor + specificityLift - editPenalty;
    }

    /// <summary>
    /// Fast Damerau-Levenshtein fuzzy matcher that checks both full-word typos ("quiksugest" -> "QuickSuggest")
    /// and mid-word prefix typos ("quiksugge" -> prefix "quicksugge" of "QuickSuggest"!).
    /// Returns edit distance (0..maxDist) or maxDist + 1 if not a match.
    /// </summary>
    private static int ComputePrefixFuzzyDistance(string input, string candidate, int maxDist)
    {
        // Fast reject: require first letter OR second letter to match (prevents wild false positives)
        if (input[0] != candidate[0] && (candidate.Length < 2 || input[0] != candidate[1]))
            return maxDist + 1;

        int best = maxDist + 1;

        // Compare against prefix lengths around input.Length (inputLen - 1, inputLen, inputLen + 1, and full word)
        int minSlice = Math.Max(4, input.Length - maxDist);
        int maxSlice = Math.Min(candidate.Length, input.Length + maxDist);

        for (int sliceLen = minSlice; sliceLen <= maxSlice; sliceLen++)
        {
            int d = DamerauLevenshteinBounded(input, candidate.AsSpan(0, sliceLen), maxDist);
            if (d < best)
            {
                best = d;
                if (best <= 1) break;
            }
        }

        // Also check full candidate if within length bounds
        if (best > 1 && Math.Abs(candidate.Length - input.Length) <= maxDist)
        {
            int dFull = DamerauLevenshteinBounded(input, candidate.AsSpan(), maxDist);
            if (dFull < best) best = dFull;
        }

        return best;
    }

    private static int DamerauLevenshteinBounded(string s, ReadOnlySpan<char> t, int maxDist)
    {
        int n = s.Length;
        int m = t.Length;
        if (Math.Abs(n - m) > maxDist) return maxDist + 1;

        Span<int> prev2 = stackalloc int[m + 1];
        Span<int> prev1 = stackalloc int[m + 1];
        Span<int> curr = stackalloc int[m + 1];

        for (int j = 0; j <= m; j++) prev1[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            int rowMin = curr[0];
            char sc = s[i - 1];

            for (int j = 1; j <= m; j++)
            {
                int cost = sc == t[j - 1] ? 0 : 1;
                int del = prev1[j] + 1;
                int ins = curr[j - 1] + 1;
                int sub = prev1[j - 1] + cost;
                int val = Math.Min(Math.Min(del, ins), sub);

                // Adjacent transposition (e.g. "installeirn" / "quiksugge")
                if (i > 1 && j > 1 && sc == t[j - 2] && s[i - 2] == t[j - 1])
                    val = Math.Min(val, prev2[j - 2] + 1);

                curr[j] = val;
                if (val < rowMin) rowMin = val;
            }

            if (rowMin > maxDist)
                return maxDist + 1;

            prev1.CopyTo(prev2);
            curr.CopyTo(prev1);
        }

        return prev1[m];
    }

    public static bool IsStutterPhrase(string phrase)
    {
        string[] words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2) return false;
        for (int i = 1; i < words.Length; i++)
        {
            if (AreWordsSame(words[i - 1], words[i]))
                return true;
        }
        return false;
    }

    private static bool AreWordsSame(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        if (LanguageEngine.ContainsArabic(a) && LanguageEngine.ContainsArabic(b))
            return string.Equals(LanguageEngine.NormalizeArabic(a), LanguageEngine.NormalizeArabic(b), StringComparison.Ordinal);
        return false;
    }

    private static void TouchEntry(Dictionary<string, MemoryEntry> map, string text, long nowUnix, long addUses, long addAccepts)
    {
        if (map.TryGetValue(text, out var existing))
        {
            existing.Uses += addUses;
            existing.Accepts += addAccepts;
            existing.LastUsedUnix = nowUnix;
            existing.Canonical = text;
            // Re-using or accepting a dormant/previously ignored word wakes it right back up!
            if (addAccepts > 0 && existing.Ignores > 0)
                existing.Ignores = Math.Max(0, existing.Ignores - 3);
            else if (addUses > 0 && existing.Ignores > 0)
                existing.Ignores = Math.Max(0, existing.Ignores - 1);
        }
        else
        {
            map[text] = new MemoryEntry(text, addUses, addAccepts, ignores: 0, nowUnix);
        }
    }

    private static void AddSmartEmailCompletions(string rawInput, HashSet<string> blocked, List<SuggestionItem> results)
    {
        int atIdx = rawInput.IndexOf('@');
        if (atIdx < 1 || rawInput.IndexOf('@', atIdx + 1) >= 0)
            return;

        string localPart = rawInput.Substring(0, atIdx);
        string domainPrefix = rawInput.Substring(atIdx + 1).ToLowerInvariant();
        if (localPart.Any(char.IsWhiteSpace))
            return;

        double rank = 148.0;
        foreach (string domain in EmailDomains)
        {
            if (domainPrefix.Length == 0 || domain.StartsWith(domainPrefix, StringComparison.Ordinal))
            {
                string fullEmail = $"{localPart}@{domain}";
                if (!blocked.Contains(fullEmail) && !string.Equals(fullEmail, rawInput, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new SuggestionItem(fullEmail, "en", rank));
                    rank -= 2.0;
                }
            }
        }
    }

    private static void AddSmartWebDomainCompletions(string rawInput, HashSet<string> blocked, List<SuggestionItem> results)
    {
        if (rawInput.Contains('@') || rawInput.Contains(' '))
            return;

        int lastDot = rawInput.LastIndexOf('.');
        if (lastDot < 2)
            return;

        bool startsWithWww = rawInput.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
        string afterDot = rawInput.Substring(lastDot + 1).ToLowerInvariant();

        if (afterDot.Length == 0 && !startsWithWww)
            return;
        if (afterDot.Length > 4 || !afterDot.All(char.IsLetter))
            return;
        if (startsWithWww && lastDot <= 3)
            return;

        string hostPrefix = rawInput.Substring(0, lastDot);
        double rank = 135.0;
        foreach (string tld in WebTlds)
        {
            if (afterDot.Length == 0 || tld.StartsWith(afterDot, StringComparison.Ordinal))
            {
                string fullDomain = $"{hostPrefix}.{tld}";
                if (!blocked.Contains(fullDomain) && !string.Equals(fullDomain, rawInput, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new SuggestionItem(fullDomain, "en", rank));
                    rank -= 2.0;
                }
            }
        }
    }

    public void Save()
    {
        if (!_persist || _ramOnly) return;
        try
        {
            PrivacyGuard.RestrictDirectoryToCurrentUser(AppSettings.AppDataDir);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            List<string> tokenLines;
            List<string> phraseLines;
            lock (_lock)
            {
                // Keep up to 10,000 learned tokens (including dormant ones!) — never hard-delete old words
                tokenLines = _tokens.Values
                    .OrderByDescending(e => ComputeAdaptiveScore(e, 100.0, 0.5, 0, now))
                    .Take(10000)
                    .Select(FormatEntryLine)
                    .ToList();

                foreach (string b in _blocked.Take(1000))
                    tokenLines.Add($"!BLOCK\t{b}");

                phraseLines = _phrases.Values
                    .Where(e => !IsStutterPhrase(e.Canonical))
                    .OrderByDescending(e => ComputeAdaptiveScore(e, 100.0, 0.5, 0, now))
                    .Take(10000)
                    .Select(FormatEntryLine)
                    .ToList();
            }

            WriteEncryptedLines(AppSettings.PersonalDictPath, tokenLines);
            WriteEncryptedLines(AppSettings.PersonalPhrasesPath, phraseLines);
        }
        catch { }
    }

    private static string FormatEntryLine(MemoryEntry e)
        => $"{e.Canonical}\t{e.Uses}\t{e.Accepts}\t{e.Ignores}\t{e.LastUsedUnix}";

    public static byte[] EncryptLines(IEnumerable<string> lines)
    {
        string joined = string.Join('\n', lines);
        byte[] plain = Encoding.UTF8.GetBytes(joined);
        return ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
    }

    public static string[] DecryptLines(byte[] encrypted)
    {
        byte[] plain = ProtectedData.Unprotect(encrypted, DpapiEntropy, DataProtectionScope.CurrentUser);
        string text = Encoding.UTF8.GetString(plain);
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static void WriteEncryptedLines(string path, IEnumerable<string> lines)
    {
        byte[] encrypted = EncryptLines(lines);
        File.WriteAllBytes(path, encrypted);
    }

    private void LoadEncryptedMap(string path, Dictionary<string, MemoryEntry> map, bool isPhraseMap, ref bool cleanedAny)
    {
        try
        {
            if (!File.Exists(path)) return;
            byte[] encrypted = File.ReadAllBytes(path);
            if (encrypted.Length == 0) return;

            foreach (string line in DecryptLines(encrypted))
            {
                if (!ParseLineIntoMap(line, map, isPhraseMap))
                    cleanedAny = true;
            }
        }
        catch { }
    }

    private void LoadPlainTextMap(string path, Dictionary<string, MemoryEntry> map, bool isPhraseMap)
    {
        try
        {
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadLines(path, Encoding.UTF8))
                ParseLineIntoMap(line, map, isPhraseMap);
        }
        catch { }
    }

    private bool ParseLineIntoMap(string line, Dictionary<string, MemoryEntry> map, bool isPhraseMap)
    {
        if (line.StartsWith("!BLOCK\t", StringComparison.Ordinal))
        {
            string b = line.Substring(7).Trim();
            if (b.Length > 0) _blocked.Add(b);
            return true;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string[] parts = line.Split('\t');
        if (parts.Length >= 5 &&
            long.TryParse(parts[1], out long uses) &&
            long.TryParse(parts[2], out long accepts) &&
            long.TryParse(parts[3], out long ignores) &&
            long.TryParse(parts[4], out long lastUsed))
        {
            string text = parts[0].Trim();
            if (text.Length == 0 || PrivacyGuard.IsSensitiveToken(text)) return false;
            if (isPhraseMap && IsStutterPhrase(text)) return false;
            map[text] = new MemoryEntry(text, Math.Max(1, uses), Math.Max(0, accepts), Math.Max(0, ignores), lastUsed);
            return true;
        }

        int sep = line.LastIndexOf('\t');
        if (sep <= 0) sep = line.LastIndexOf(' ');
        if (sep <= 0 || sep >= line.Length - 1) return false;

        string legacyText = line.Substring(0, sep).Trim();
        if (legacyText.Length == 0 || PrivacyGuard.IsSensitiveToken(legacyText)) return false;
        if (isPhraseMap && IsStutterPhrase(legacyText)) return false;

        if (long.TryParse(line.AsSpan(sep + 1), out long c) && c > 0)
        {
            map[legacyText] = new MemoryEntry(legacyText, c, accepts: 0, ignores: 0, now);
            return true;
        }
        return false;
    }

    private static void DeleteDiskFiles()
    {
        TryDeleteFile(AppSettings.PersonalDictPath);
        TryDeleteFile(AppSettings.PersonalPhrasesPath);
        TryDeleteFile(AppSettings.LegacyPersonalTxtPath);
        TryDeleteFile(AppSettings.LegacyPhrasesTxtPath);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string ExtractContinuation(string phrase, int skipWords)
    {
        string[] parts = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= skipWords) return string.Empty;
        return string.Join(' ', parts.Skip(skipWords));
    }

    public static bool ContainsSpecialTokenChar(string s)
    {
        foreach (char c in s)
        {
            if (char.IsDigit(c) || c is '@' or '.' or '+' or '_' or '-')
                return true;
        }
        return false;
    }

    public static string CleanEdgePunctuation(string s)
    {
        return s.Trim().TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '"', '\'').TrimStart('(', '[', '{', '"');
    }
}
