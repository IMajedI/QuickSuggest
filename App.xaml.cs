using System.IO;
using System.Windows;
using QuickSuggest.Core;
using QuickSuggest.UI;

namespace QuickSuggest;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private AppSettings _settings = null!;
    private LanguageEngine _engine = null!;
    private TextInjector _injector = null!;
    private CaretLocator _caretLocator = null!;
    private InputTracker _tracker = null!;
    private SuggestionWindow _popup = null!;
    private TrayManager _tray = null!;
    private LanguageManagerWindow? _langManager;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Global\QuickSuggest_SingleInstance_v1", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        if (e.Args.Contains("--test", StringComparer.OrdinalIgnoreCase))
        {
            RunSelfTest();
            Shutdown();
            return;
        }

        _settings = AppSettings.Load();
        _engine = new LanguageEngine();
        _injector = new TextInjector();
        _caretLocator = new CaretLocator();

        string dictDir = FindDictionariesDirectory();

        _popup = new SuggestionWindow();
        _popup.EnsureHandleCreated();

        _tracker = new InputTracker(_settings, _engine, _injector, _caretLocator, Dispatcher);
        _tracker.SetPopupWindowHandle(_popup.Handle);

        _popup.SuggestionClicked += idx => _tracker.AcceptSuggestionFromClick(idx);
        _popup.SuggestionRightClicked += idx => _tracker.ForgetSuggestionFromRightClick(idx);

        _tracker.SuggestionsUpdated += (items, isRtl, selIdx, anchor) =>
        {
            Dispatcher.BeginInvoke(() => _popup.ShowSuggestions(items, isRtl, selIdx, anchor));
        };

        _tracker.SelectionIndexChanged += selIdx =>
        {
            Dispatcher.BeginInvoke(() => _popup.UpdateSelection(selIdx));
        };

        _tracker.HideRequested += () =>
        {
            Dispatcher.BeginInvoke(() => _popup.HidePopup());
        };

        _tray = new TrayManager(
            _settings,
            _engine,
            dictDir,
            onStateChanged: () => _tracker.ResetState(),
            onClearPersonal: () => _engine.Personal.ClearAll(),
            onRamOnlyChanged: ramOnly => _engine.Personal.SetRamOnly(ramOnly),
            onReloadDictionaries: () =>
            {
                _tracker.ResetState();
                Task.Run(() =>
                {
                    _engine.ReloadDatasets(_settings);
                    Dispatcher.BeginInvoke(() =>
                    {
                        _tray.RefreshLanguageMenu();
                        _langManager?.RenderList();
                        int enabledCount = _engine.DiscoveredDatasets.Count(d => _settings.IsDatasetEnabled(d.Id));
                        _tray.ShowBalloon("Dictionaries Reloaded", $"{enabledCount} dataset(s) active.");
                    });
                });
            },
            onManageLanguages: () => Dispatcher.BeginInvoke(OpenLanguageManager),
            onExit: () =>
            {
                _engine.SavePersonalDictionary();
                Shutdown();
            });

        _tracker.TogglePauseRequested += () =>
        {
            Dispatcher.BeginInvoke(() => _tray.ToggleEnabled());
        };

        Task.Run(() =>
        {
            PrivacyGuard.EnsureExcludedAppsFileExists();
            _engine.LoadDictionaries(dictDir, _settings, ramOnlyPersonal: _settings.RamOnlyPersonalMemory);
            Dispatcher.BeginInvoke(() =>
            {
                _tray.RefreshLanguageMenu();
                _tracker.Start();
                int activeDatasets = _engine.DiscoveredDatasets.Count(d => _settings.IsDatasetEnabled(d.Id));
                _tray.ShowBalloon(
                    "QuickSuggest is running",
                    $"{activeDatasets} language/dialect datasets loaded • Tab or Ctrl+1..4 to pick • Right-click pill to forget.");
            });
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _langManager?.Close();
        _tracker?.Dispose();
        _tray?.Dispose();
        _engine?.SavePersonalDictionary();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void OpenLanguageManager()
    {
        if (_langManager != null && _langManager.IsLoaded)
        {
            _langManager.RenderList();
            if (_langManager.WindowState == WindowState.Minimized)
                _langManager.WindowState = WindowState.Normal;
            _langManager.Activate();
            return;
        }

        _langManager = new LanguageManagerWindow(
            _settings,
            _engine,
            onDatasetsChanged: () =>
            {
                _tracker.ResetState();
                _tray.RefreshLanguageMenu();
            });
        _langManager.Closed += (_, _) => _langManager = null;
        _langManager.Show();
        _langManager.Activate();
    }

    private static string FindDictionariesDirectory()
    {
        string nextToExe = Path.Combine(AppContext.BaseDirectory, "dictionaries");
        if (Directory.Exists(nextToExe))
            return nextToExe;

        string fallback = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "dictionaries"));
        return Directory.Exists(fallback) ? fallback : nextToExe;
    }

    private void RunSelfTest()
    {
        string dictDir = FindDictionariesDirectory();
        var settings = new AppSettings();
        var engine = new LanguageEngine();
        engine.LoadDictionaries(dictDir, settings, ramOnlyPersonal: true);

        var probes = new (string Input, int LangId)[]
        {
            ("ch", 0x07),
            ("passirt", 0x07),
            ("installeirn", 0x07),
            ("haus", 0x07),
            ("languge", 0x09),
            ("shouldet", 0x09),
            ("amung", 0x09),
            ("انا", 0x01),
            ("المانيا", 0x01),
            ("مرح", 0x01),
            ("شكر", 0x01),
            ("بد", 0x01),
            ("شلو", 0x01),
            ("قدي", 0x01),
            ("مني", 0x01),
            ("هل", 0x01),
            ("مبا", 0x01),
            ("عنج", 0x01),
            ("مصا", 0x01),
            ("ابع", 0x01),
            ("تؤب", 0x01),
            ("مزب", 0x01),
            ("كيف", 0x01)
        };

        var lines = new List<string>
        {
            $"[DATASETS] {string.Join(", ", engine.DiscoveredDatasets.Select(d => $"{d.Id}({d.Script}:{d.WordCount})"))}"
        };

        foreach (var (input, langId) in probes)
        {
            var res = engine.Suggest(input, settings, langId);
            string joined = string.Join(" | ", res.Items.Select(x => $"{x.Text}({x.LangCode})"));
            lines.Add($"{input} [RTL={res.IsRtl}] => {joined}");
        }

        // Test unified domain-agnostic Rarity × Stickiness × Frecency algorithm with neutral sample data
        var mem = new PersonalMemory(persist: false);

        // 1. Stutter guard: repeated consecutive words are never saved
        mem.ObserveToken("Alex", endedSentence: false);
        mem.ObserveToken("Alex", endedSentence: true);

        // 2. Sample name + surname
        mem.ObserveToken("Alex", endedSentence: false);
        mem.ObserveToken("Miller", endedSentence: true);
        mem.RecordExplicitAccept("Alex Miller");
        mem.ClearContext();

        // 3. One-off accidental combo ignored 3x -> stays out of next-word popups
        mem.ObserveToken("Alex", endedSentence: false);
        mem.ObserveToken("TypoMistake", endedSentence: true);
        mem.RecordIgnoredSuggestions(new[] { "Alex TypoMistake", "TypoMistake" }, weight: 3);

        mem.ObserveToken("Alex", endedSentence: false);
        var namePrefix = mem.QueryPrefix("ale", isArabicInput: false, engine.GetWordRarity, engine.IsLikelyTypoOfCommonWord);
        var nextAfterName = mem.PredictNextAfterSpace(4, engine.GetWordRarity, engine.IsLikelyTypoOfCommonWord);
        var emailAuto = mem.QueryPrefix("alex@", isArabicInput: false, engine.GetWordRarity, engine.IsLikelyTypoOfCommonWord);

        bool stutterBlocked = !namePrefix.Any(x => x.Text.Equals("Alex Alex", StringComparison.OrdinalIgnoreCase))
            && !nextAfterName.Items.Any(x => x.Text.Equals("Alex", StringComparison.OrdinalIgnoreCase));
        bool typoFaded = !nextAfterName.Items.Any(x => x.Text.Contains("TypoMistake"));

        mem.ForgetSuggestion("Alex Miller");
        bool forgetWorked = !mem.QueryPrefix("ale", isArabicInput: false, engine.GetWordRarity, engine.IsLikelyTypoOfCommonWord)
            .Any(x => x.Text == "Alex Miller");

        // 4. Dormant 60-day decay + diverse category-free combos
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long sixtyDaysAgo = nowUnix - (60L * 86400L);
        var testEngine = new LanguageEngine();
        testEngine.LoadDictionaries(dictDir, settings, ramOnlyPersonal: true);
        for (int i = 0; i < 3; i++)
            testEngine.Personal.ObserveToken("QuickSuggest", endedSentence: true, customUnixTime: sixtyDaysAgo);

        testEngine.Personal.ObserveToken("Musterstraße", endedSentence: false, customUnixTime: nowUnix);
        testEngine.Personal.ObserveToken("2", endedSentence: true, customUnixTime: nowUnix);

        for (int i = 0; i < 2; i++)
        {
            testEngine.Personal.ObserveToken("Vitamin", endedSentence: false, customUnixTime: nowUnix);
            testEngine.Personal.ObserveToken("D", endedSentence: true, customUnixTime: nowUnix);
        }
        for (int i = 0; i < 2; i++)
        {
            testEngine.Personal.ObserveToken("git", endedSentence: false, customUnixTime: nowUnix);
            testEngine.Personal.ObserveToken("commit", endedSentence: true, customUnixTime: nowUnix);
        }
        testEngine.Personal.ObserveToken("ich", endedSentence: false, customUnixTime: nowUnix);
        testEngine.Personal.ObserveToken("gehe", endedSentence: true, customUnixTime: nowUnix);

        var shortQui = testEngine.Suggest("qui", settings, 0x09, nowUnix);
        var typoQuiksugge = testEngine.Suggest("quiksugge", settings, 0x09, nowUnix);
        var addrPrefix = testEngine.Suggest("Muste", settings, 0x07, nowUnix);
        var addrTypo = testEngine.Suggest("Musterstrase", settings, 0x07, nowUnix);
        var vitaminPrefix = testEngine.Suggest("Vitam", settings, 0x07, nowUnix);
        var gitPrefix = testEngine.Suggest("git", settings, 0x09, nowUnix);
        var ichPrefix = testEngine.Suggest("ich", settings, 0x07, nowUnix);

        bool hiddenOnShortPrefix = !shortQui.Items.Any(x => x.Text == "QuickSuggest");
        bool resurrectedOnTypo = typoQuiksugge.Items.Count > 0 && typoQuiksugge.Items[0].Text == "QuickSuggest";
        bool noCommonSpam = !ichPrefix.Items.Any(x => x.Text == "ich gehe");

        // e) Typo Quarantine tests: repeated typos ("langues", "complate", "passirt") must NOT pollute suggestions,
        //    while intentional custom lowercase slang typed 6+ times ("kinda") and capitalized names/emails stay intact!
        for (int i = 0; i < 3; i++)
        {
            testEngine.Personal.ObserveToken("langues", endedSentence: true, customUnixTime: nowUnix);
            testEngine.Personal.ObserveToken("complate", endedSentence: true, customUnixTime: nowUnix);
            testEngine.Personal.ObserveToken("passirt", endedSentence: true, customUnixTime: nowUnix);
        }
        for (int i = 0; i < 6; i++)
            testEngine.Personal.ObserveToken("kinda", endedSentence: true, customUnixTime: nowUnix);

        var langTypoRes = testEngine.Suggest("langue", settings, 0x09, nowUnix);
        var compTypoRes = testEngine.Suggest("compl", settings, 0x09, nowUnix);
        var passTypoRes = testEngine.Suggest("passi", settings, 0x07, nowUnix);
        var slangRes = testEngine.Suggest("kind", settings, 0x09, nowUnix);

        bool languesQuarantined = !langTypoRes.Items.Any(x => x.Text.Equals("langues", StringComparison.OrdinalIgnoreCase));
        bool complateQuarantined = !compTypoRes.Items.Any(x => x.Text.Equals("complate", StringComparison.OrdinalIgnoreCase));
        bool passirtQuarantined = !passTypoRes.Items.Any(x => x.Text.Equals("passirt", StringComparison.OrdinalIgnoreCase));
        bool intentionalSlangKept = slangRes.Items.Any(x => x.Text.Equals("kinda", StringComparison.OrdinalIgnoreCase));
        lines.Add($"[TYPO] languesQuarantined={languesQuarantined} | complateQuarantined={complateQuarantined} | passirtQuarantined={passirtQuarantined} | intentionalSlang6xKept={intentionalSlangKept}");

        // f) Smart Paste Learning tests (category-free: emails, spaced phone numbers, short phrases, unique terms —
        //    while strictly rejecting copied passwords, spaced credit cards, multi-line text, and code!)
        bool pEmail = testEngine.ObservePastedText("alex.miller@gmail.com", allowLearning: true);
        bool pPhone = testEngine.ObservePastedText("+49 176 9876543", allowLearning: true);
        bool pPhrase = testEngine.ObservePastedText("Berliner Platz 12", allowLearning: true);
        bool pCustom = testEngine.ObservePastedText("antigravity", allowLearning: true);
        bool pPasswordRejected = !testEngine.ObservePastedText("Tr0ub4dor&3!", allowLearning: true);
        bool pCardRejected = !testEngine.ObservePastedText("4532 0151 1283 0366", allowLearning: true);
        bool pMultilineRejected = !testEngine.ObservePastedText("Line one\nLine two", allowLearning: true);
        bool pCodeRejected = !testEngine.ObservePastedText("var x = { a: 1 };", allowLearning: true);

        var pastedEmailHit = testEngine.Suggest("alex.", settings, 0x09, nowUnix);
        var pastedPhoneHit = testEngine.Suggest("+49", settings, 0x07, nowUnix);
        var pastedPhraseHit = testEngine.Suggest("Berli", settings, 0x07, nowUnix);
        var pastedCustomHit = testEngine.Suggest("antig", settings, 0x09, nowUnix);

        bool pasteSuggestsAll = pastedEmailHit.Items.Any(x => x.Text == "alex.miller@gmail.com")
            && pastedPhoneHit.Items.Any(x => x.Text == "+49 176 9876543")
            && pastedPhraseHit.Items.Any(x => x.Text == "Berliner Platz 12")
            && pastedCustomHit.Items.Any(x => x.Text == "antigravity");

        lines.Add($"[PASTE] learned={pEmail && pPhone && pPhrase && pCustom} | suggestsAll={pasteSuggestsAll} | blockedPassword={pPasswordRejected} | blockedSpacedCard={pCardRejected} | blockedMultiline={pMultilineRejected} | blockedCode={pCodeRejected}");

        lines.Add($"[COMBO] 'Muste' => {string.Join(" | ", addrPrefix.Items.Select(x => x.Text))}");
        lines.Add($"[COMBO] 'Musterstrase' => {string.Join(" | ", addrTypo.Items.Select(x => x.Text))}");
        lines.Add($"[COMBO] 'Vitam' => {string.Join(" | ", vitaminPrefix.Items.Select(x => x.Text))}");
        lines.Add($"[COMBO] 'git' => {string.Join(" | ", gitPrefix.Items.Select(x => x.Text))}");
        lines.Add($"[COMBO] 1-off 'ich gehe' suppressed={noCommonSpam}");
        lines.Add($"[RANK] 60d dormant 'qui' => {string.Join(" | ", shortQui.Items.Select(x => x.Text))} (hidden={hiddenOnShortPrefix})");
        lines.Add($"[RANK] 60d dormant 'quiksugge' => {string.Join(" | ", typoQuiksugge.Items.Select(x => x.Text))} (top1={resurrectedOnTypo})");
        lines.Add($"[RANK] prefix('ale') => {string.Join(" | ", namePrefix.OrderByDescending(x => x.Score).Take(4).Select(x => x.Text))}");
        lines.Add($"[RANK] next after 'Alex ' => {string.Join(" | ", nextAfterName.Items.Select(x => x.Text))}");
        lines.Add($"[RANK] stutterBlocked={stutterBlocked} | ignoredTypoFaded={typoFaded} | rightClickForgetWorked={forgetWorked}");
        lines.Add($"[MEM] smart email('alex@') => {string.Join(" | ", emailAuto.OrderByDescending(x => x.Score).Take(4).Select(x => x.Text))}");

        // Verify DPAPI encryption round-trip and PrivacyGuard sensitive-data filters
        byte[] enc = PersonalMemory.EncryptLines(new[] { "alex.miller@example.com\t3", "+4917612345678\t2" });
        string[] dec = PersonalMemory.DecryptLines(enc);
        bool rawReadable = System.Text.Encoding.UTF8.GetString(enc).Contains("alex");
        lines.Add($"[SEC] DPAPI round-trip OK={dec.Length == 2 && dec[0].StartsWith("alex")} | rawContainsPlaintext={rawReadable}");
        lines.Add($"[SEC] blocksVisaCard={PrivacyGuard.IsSensitiveToken("4532015112830366")} | blocksOtp6={PrivacyGuard.IsSensitiveToken("482913")} | blocksApiKey={PrivacyGuard.IsSensitiveToken("sk-proj-abc123xyz456")} | allowsPhoneDE={PrivacyGuard.IsSensitiveToken("+4917612345678") == false} | allowsPhoneLocal={PrivacyGuard.IsSensitiveToken("017612345678") == false} | allowsEmail={PrivacyGuard.IsSensitiveToken("alex.miller@example.com") == false}");

        string outPath = Path.Combine(AppContext.BaseDirectory, "selftest_output.txt");
        File.WriteAllLines(outPath, lines, new System.Text.UTF8Encoding(false));
    }
}
