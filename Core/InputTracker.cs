using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using QuickSuggest.Native;

namespace QuickSuggest.Core;

/// <summary>
/// Global low-level keyboard + mouse hook that tracks the active token and caret offset
/// (including mid-word edits via arrows, Backspace, Delete, or mouse clicks via UIA recovery),
/// supports Tab cycling, instant Ctrl+1..4 / Alt+1..4 selection, and frequent next-word combos.
/// </summary>
public sealed class InputTracker : IDisposable
{
    private readonly AppSettings _settings;
    private readonly LanguageEngine _engine;
    private readonly TextInjector _injector;
    private readonly CaretLocator _caretLocator;
    private readonly System.Windows.Threading.Dispatcher _uiDispatcher;

    private readonly Win32.LowLevelHookProc _kbProc;
    private readonly Win32.LowLevelHookProc _mouseProc;

    private IntPtr _kbHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;

    private readonly StringBuilder _currentWord = new(64);
    private int _caretOffset; // 0 .. _currentWord.Length
    private bool _justClicked;

    private IntPtr _lastForeground = IntPtr.Zero;
    private IntPtr _popupHwnd = IntPtr.Zero;
    private bool _dismissedForCurrentWord;

    // Live popup state (mutated on UI thread)
    private IReadOnlyList<SuggestionItem> _activeSuggestions = Array.Empty<SuggestionItem>();
    private bool _popupVisible;
    private bool _popupIsRtl;
    private bool _isNextWordMode;
    private int _selectedIndex = -1; // -1 = not highlighted yet

    private int _suggestSeq;
    // Serial lock ensures ObserveToken calls always execute in exact typing order (never scrambling Name + Surname!)
    private readonly SemaphoreSlim _observeSerial = new(1, 1);

    public event Action<IReadOnlyList<SuggestionItem>, bool, int, CaretAnchor>? SuggestionsUpdated;
    public event Action<int>? SelectionIndexChanged;
    public event Action? HideRequested;
    public event Action? TogglePauseRequested;

    public InputTracker(
        AppSettings settings,
        LanguageEngine engine,
        TextInjector injector,
        CaretLocator caretLocator,
        System.Windows.Threading.Dispatcher uiDispatcher)
    {
        _settings = settings;
        _engine = engine;
        _injector = injector;
        _caretLocator = caretLocator;
        _uiDispatcher = uiDispatcher;

        _kbProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
    }

    public void SetPopupWindowHandle(IntPtr hwnd) => _popupHwnd = hwnd;

    public void Start()
    {
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = Win32.GetModuleHandle(curModule?.ModuleName);

        _kbHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _kbProc, hMod, 0);
        _mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, hMod, 0);
    }

    public void AcceptSuggestionFromClick(int index)
    {
        if (index < 0 || index >= _activeSuggestions.Count)
            return;

        AcceptSuggestion(index);
    }

    public void ForgetSuggestionFromRightClick(int index)
    {
        if (index < 0 || index >= _activeSuggestions.Count)
            return;

        string target = _activeSuggestions[index].Text;
        _ = Task.Run(() => _engine.ForgetSuggestion(target));

        var remaining = _activeSuggestions.Where((_, i) => i != index).ToList();
        if (remaining.Count == 0)
        {
            HidePopupOnly();
        }
        else
        {
            _activeSuggestions = remaining;
            _selectedIndex = -1;
            var anchor = _caretLocator.LocateCaret();
            SuggestionsUpdated?.Invoke(_activeSuggestions, _popupIsRtl, -1, anchor);
        }
    }

    public void ResetState(bool clearPhraseContext = false)
    {
        Interlocked.Increment(ref _suggestSeq);
        _currentWord.Clear();
        _caretOffset = 0;
        _dismissedForCurrentWord = false;
        _activeSuggestions = Array.Empty<SuggestionItem>();
        _popupVisible = false;
        _isNextWordMode = false;
        _selectedIndex = -1;
        if (clearPhraseContext)
            _engine.ClearPhraseContext();
        HideRequested?.Invoke();
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);

        int msg = wParam.ToInt32();
        if (msg != Win32.WM_KEYDOWN && msg != Win32.WM_SYSKEYDOWN)
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);

        var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);

        if (_injector.IsInjecting || TextInjector.IsOwnInjectedEvent(kb))
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);

        bool ctrl = Win32.IsKeyDown(Win32.VK_CONTROL) || Win32.IsKeyDown(Win32.VK_LCONTROL) || Win32.IsKeyDown(Win32.VK_RCONTROL);
        bool shift = Win32.IsKeyDown(Win32.VK_SHIFT) || Win32.IsKeyDown(Win32.VK_LSHIFT) || Win32.IsKeyDown(Win32.VK_RSHIFT);
        bool alt = Win32.IsKeyDown(Win32.VK_MENU) || Win32.IsKeyDown(Win32.VK_LMENU) || Win32.IsKeyDown(Win32.VK_RMENU);
        bool win = Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN);
        bool altGr = ctrl && Win32.IsKeyDown(Win32.VK_RMENU);

        // Global pause/resume shortcut: Ctrl + Shift + Space
        if (ctrl && shift && !alt && !win && kb.vkCode == Win32.VK_SPACE)
        {
            ResetState(clearPhraseContext: true);
            TogglePauseRequested?.Invoke();
            return (IntPtr)1;
        }

        if (!_settings.Enabled)
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);

        // Fullscreen / Excluded Apps guard: 100% passthrough — zero popups, zero intercepted keys, zero SendInput
        if (PrivacyGuard.IsGameOrExcludedForeground(_settings.AutoPauseInGames))
        {
            if (_popupVisible || _currentWord.Length > 0)
                ResetState(clearPhraseContext: true);
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        if (IsModifierKey(kb.vkCode))
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);

        // Detect foreground window change -> commit any pending word, then reset buffer & phrase context
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg != _lastForeground)
        {
            _lastForeground = fg;
            _justClicked = false;
            CommitPendingWordAndReset(clearPhraseContext: true);
        }

        // === Popup selection controls (intercepted before Electron/Chromium can eat them!) ===
        if (_popupVisible && _activeSuggestions.Count > 0)
        {
            // Instant direct pick: Ctrl + 1..4 OR Alt + 1..4
            if (kb.vkCode >= '1' && kb.vkCode <= '4' && !win && !shift)
            {
                bool ctrlPick = _settings.CtrlNumberSelects && ctrl && !alt;
                bool altPick = alt && !ctrl;
                if (ctrlPick || altPick)
                {
                    int idx = (int)(kb.vkCode - '1');
                    if (idx < _activeSuggestions.Count)
                    {
                        AcceptSuggestion(idx);
                        return (IntPtr)1;
                    }
                }
            }

            // Tab / Shift+Tab -> navigate across suggestions (instead of blindly taking #1)
            if (_settings.TabCyclesSuggestions && !ctrl && !alt && !win && kb.vkCode == Win32.VK_TAB)
            {
                int count = _activeSuggestions.Count;
                if (shift)
                    _selectedIndex = _selectedIndex <= 0 ? count - 1 : _selectedIndex - 1;
                else
                    _selectedIndex = _selectedIndex < 0 ? 0 : (_selectedIndex + 1) % count;

                SelectionIndexChanged?.Invoke(_selectedIndex);
                return (IntPtr)1;
            }

            // Escape -> dismiss popup for current word & record negative feedback so unwanted suggestions decay
            if (!ctrl && !alt && !win && kb.vkCode == Win32.VK_ESCAPE)
            {
                RecordShownAsIgnored(excludeText: null, weight: 2);
                _dismissedForCurrentWord = true;
                HidePopupOnly();
                return (IntPtr)1;
            }

            // Up Arrow -> enter / cycle suggestion highlight
            if (_settings.ArrowKeysSelect && !ctrl && !alt && !win && !shift && kb.vkCode == Win32.VK_UP)
            {
                _selectedIndex = _selectedIndex < 0 ? 0 : (_selectedIndex + 1) % _activeSuggestions.Count;
                SelectionIndexChanged?.Invoke(_selectedIndex);
                return (IntPtr)1;
            }

            // When a suggestion is actively highlighted (via Tab or Up Arrow):
            if (_selectedIndex >= 0 && !ctrl && !alt && !win)
            {
                // Plain 1..4 picks directly once you're navigating the bar!
                if (!shift && kb.vkCode >= '1' && kb.vkCode <= '4')
                {
                    int idx = (int)(kb.vkCode - '1');
                    if (idx < _activeSuggestions.Count)
                    {
                        AcceptSuggestion(idx);
                        return (IntPtr)1;
                    }
                }

                // Enter or Space confirms the highlighted suggestion
                if (!shift && (kb.vkCode == Win32.VK_RETURN || kb.vkCode == Win32.VK_SPACE))
                {
                    AcceptSuggestion(_selectedIndex);
                    return (IntPtr)1;
                }

                // Left/Right move across pills (RTL-aware for Arabic!)
                if (!shift && kb.vkCode == Win32.VK_LEFT)
                {
                    _selectedIndex = _popupIsRtl
                        ? (_selectedIndex + 1) % _activeSuggestions.Count
                        : (_selectedIndex - 1 + _activeSuggestions.Count) % _activeSuggestions.Count;
                    SelectionIndexChanged?.Invoke(_selectedIndex);
                    return (IntPtr)1;
                }
                if (!shift && kb.vkCode == Win32.VK_RIGHT)
                {
                    _selectedIndex = _popupIsRtl
                        ? (_selectedIndex - 1 + _activeSuggestions.Count) % _activeSuggestions.Count
                        : (_selectedIndex + 1) % _activeSuggestions.Count;
                    SelectionIndexChanged?.Invoke(_selectedIndex);
                    return (IntPtr)1;
                }

                // Down Arrow leaves highlight mode without hiding popup
                if (!shift && kb.vkCode == Win32.VK_DOWN)
                {
                    _selectedIndex = -1;
                    SelectionIndexChanged?.Invoke(-1);
                    return (IntPtr)1;
                }
            }
        }

        // === Smart Paste Learning: catch Ctrl+V / Shift+Insert without blocking the paste! ===
        bool isCtrlV = ctrl && !alt && !win && !shift && kb.vkCode == 'V';
        bool isShiftInsert = shift && !ctrl && !alt && !win && kb.vkCode == Win32.VK_INSERT;
        if (isCtrlV || isShiftInsert)
        {
            _justClicked = false;
            ResetState(clearPhraseContext: false);

            if (_settings.EnablePersonalLearning && _settings.LearnFromPaste)
                CapturePasteOnUiThread();

            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // Ctrl/Win/Alt shortcuts (except AltGr) reset buffer
        if ((ctrl && !altGr) || win || (alt && !altGr))
        {
            _justClicked = false;
            ResetState(clearPhraseContext: true);
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // === Mid-word caret movement (Left / Right keep _currentWord alive!) ===
        if (kb.vkCode == Win32.VK_LEFT && !shift)
        {
            _justClicked = false;
            if (_caretOffset > 0)
            {
                _caretOffset--;
                _isNextWordMode = false;
            }
            else
            {
                ResetState(clearPhraseContext: true);
            }
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        if (kb.vkCode == Win32.VK_RIGHT && !shift)
        {
            _justClicked = false;
            if (_caretOffset < _currentWord.Length)
            {
                _caretOffset++;
                _isNextWordMode = false;
            }
            else
            {
                ResetState(clearPhraseContext: true);
            }
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // === Backspace (works at end OR in the middle of a word — even after a mouse click!) ===
        if (kb.vkCode == Win32.VK_BACK)
        {
            _justClicked = false;
            _isNextWordMode = false;
            _dismissedForCurrentWord = false;
            _selectedIndex = -1;

            if (_caretOffset > 0 && _caretOffset <= _currentWord.Length)
            {
                _currentWord.Remove(_caretOffset - 1, 1);
                _caretOffset--;
                if (_currentWord.Length >= 2)
                    TriggerSuggestAsync(_currentWord.ToString(), GetActivePrimaryLangId());
                else
                    HidePopupOnly();
            }
            else
            {
                // Buffer empty (e.g. user clicked into an existing word with mouse and hit Backspace):
                // recover the edited word directly from the caret via UI Automation!
                RecoverWordAtCaretAsync(delayMs: 28, GetActivePrimaryLangId());
            }
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // === Delete key (mid-word forward delete keeps suggestions alive!) ===
        if (kb.vkCode == Win32.VK_DELETE)
        {
            _justClicked = false;
            _isNextWordMode = false;
            _dismissedForCurrentWord = false;
            _selectedIndex = -1;

            if (_caretOffset < _currentWord.Length)
            {
                _currentWord.Remove(_caretOffset, 1);
                if (_currentWord.Length >= 2)
                    TriggerSuggestAsync(_currentWord.ToString(), GetActivePrimaryLangId());
                else
                    HidePopupOnly();
            }
            else
            {
                RecoverWordAtCaretAsync(delayMs: 28, GetActivePrimaryLangId());
            }
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // Other navigation keys reset buffer
        if (kb.vkCode is Win32.VK_UP or Win32.VK_DOWN or Win32.VK_HOME or Win32.VK_END
            or Win32.VK_PRIOR or Win32.VK_NEXT or Win32.VK_TAB)
        {
            _justClicked = false;
            ResetState(clearPhraseContext: true);
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // === Space: finish token, record ignored suggestions, learn word + combos, and predict frequent next word! ===
        if (kb.vkCode == Win32.VK_SPACE)
        {
            _justClicked = false;
            string finished = _currentWord.ToString();
            bool endedSentence = finished.EndsWith('.') || finished.EndsWith('!') || finished.EndsWith('?');

            if (_popupVisible && _activeSuggestions.Count > 0)
                RecordShownAsIgnored(excludeText: finished, weight: 1);

            _currentWord.Clear();
            _caretOffset = 0;
            _dismissedForCurrentWord = false;
            _selectedIndex = -1;

            if (finished.Length >= 1)
            {
                HidePopupOnly();
                ObserveAndPredictNextAsync(finished, endedSentence);
            }
            else
            {
                ResetState(clearPhraseContext: false);
            }
            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // === Enter: finish token & sentence ===
        if (kb.vkCode == Win32.VK_RETURN)
        {
            _justClicked = false;
            string finished = _currentWord.ToString();
            if (_popupVisible && _activeSuggestions.Count > 0)
                RecordShownAsIgnored(excludeText: finished, weight: 1);
            ResetState(clearPhraseContext: false);

            if (finished.Length >= 1)
                EnqueueObserveToken(finished, endedSentence: true);
            else
                EnqueueClearContext();

            return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        // === Normal typed character(s) (DE äöüß, EN, AR including لا/لأ/لإ, digits, @ . + _ -) ===
        string decoded = Win32.DecodeKey(kb.vkCode, kb.scanCode, out IntPtr hkl);
        if (decoded.Length >= 1)
        {
            bool allTokenChars = true;
            foreach (char ch in decoded)
            {
                if (!IsTokenChar(ch)) { allTokenChars = false; break; }
            }

            if (allTokenChars)
            {
                // If user was shown a next-word suggestion after Space and typed something that doesn't match it,
                // gently record it as ignored so 1-off accidental combos fade away automatically!
                if (_isNextWordMode && _popupVisible && _activeSuggestions.Count > 0)
                {
                    var unmatched = _activeSuggestions
                        .Select(s => s.Text)
                        .Where(t => !t.StartsWith(decoded, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (unmatched.Count > 0)
                        _ = Task.Run(() => _engine.RecordIgnoredSuggestions(unmatched, weight: 1));
                }

                bool wasJustClicked = _justClicked;
                _justClicked = false;
                _isNextWordMode = false;

                if (_currentWord.Length + decoded.Length <= 60)
                {
                    _currentWord.Insert(_caretOffset, decoded);
                    _caretOffset += decoded.Length;
                    _selectedIndex = -1;

                    int primaryLang = Win32.GetPrimaryLangId(hkl);

                    // If the user just clicked into the middle of an existing word and typed a letter,
                    // sync the full surrounding word from UIA so suggestions cover the whole word!
                    if (wasJustClicked && _currentWord.Length == decoded.Length)
                    {
                        RecoverWordAtCaretAsync(delayMs: 28, primaryLang);
                    }
                    else if (!_dismissedForCurrentWord && _currentWord.Length >= 2)
                    {
                        TriggerSuggestAsync(_currentWord.ToString(), primaryLang);
                    }
                }
            }
            else
            {
                _justClicked = false;
                string finished = _currentWord.ToString();
                bool endedSentence = decoded.IndexOfAny(new[] { '.', '!', '?', '\n' }) >= 0;
                ResetState(clearPhraseContext: false);

                if (finished.Length >= 1)
                    EnqueueObserveToken(finished, endedSentence);
                else if (endedSentence)
                    EnqueueClearContext();
            }
        }

        return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is Win32.WM_LBUTTONDOWN or Win32.WM_RBUTTONDOWN or Win32.WM_MBUTTONDOWN)
            {
                var ms = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);

                // Click inside our floating suggestion bar -> let WPF button handle it without resetting!
                if (_popupVisible && _popupHwnd != IntPtr.Zero &&
                    Win32.GetWindowRect(_popupHwnd, out var popupRect) &&
                    ms.pt.X >= popupRect.Left && ms.pt.X <= popupRect.Right &&
                    ms.pt.Y >= popupRect.Top && ms.pt.Y <= popupRect.Bottom)
                {
                    return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                _caretLocator.RecordMouseClick(ms.pt, Win32.GetForegroundWindow());
                _justClicked = true;
                // Commit any word typed right before clicking Send or another box (so "Name Surname" + click Send still saves!)
                CommitPendingWordAndReset(clearPhraseContext: true);
            }
        }
        return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void RecordShownAsIgnored(string? excludeText, int weight)
    {
        if (_activeSuggestions.Count == 0) return;
        var ignored = _activeSuggestions
            .Select(s => s.Text)
            .Where(t => string.IsNullOrEmpty(excludeText) || !string.Equals(t, excludeText, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (ignored.Count > 0)
            _ = Task.Run(() => _engine.RecordIgnoredSuggestions(ignored, weight));
    }

    private void CommitPendingWordAndReset(bool clearPhraseContext)
    {
        string pending = _currentWord.ToString();
        ResetState(clearPhraseContext: false);
        if (pending.Length >= 1)
            EnqueueObserveToken(pending, endedSentence: true);
        else if (clearPhraseContext)
            EnqueueClearContext();
    }

    private void CapturePasteOnUiThread()
    {
        // Read clipboard safely on WPF STA UI thread right after Ctrl+V, then validate & learn asynchronously
        _ = _uiDispatcher.BeginInvoke(() =>
        {
            string? clipText = null;
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                    clipText = System.Windows.Clipboard.GetText();
            }
            catch { }

            if (string.IsNullOrWhiteSpace(clipText))
                return;

            string snapshot = clipText;
            _ = Task.Run(async () =>
            {
                await _observeSerial.WaitAsync();
                try
                {
                    if (PrivacyGuard.IsSensitiveContext())
                        return;
                    if (_settings.OnlyInTextFields && !CaretLocator.IsEditableTextFocused())
                        return;

                    _engine.ObservePastedText(snapshot, _settings.EnablePersonalLearning && _settings.LearnFromPaste);
                }
                finally
                {
                    _observeSerial.Release();
                }
            });
        });
    }

    private void EnqueueObserveToken(string token, bool endedSentence)
    {
        _ = Task.Run(async () =>
        {
            await _observeSerial.WaitAsync();
            try
            {
                if (_settings.OnlyInTextFields && !CaretLocator.IsEditableTextFocused())
                    return;
                bool allowLearn = _settings.EnablePersonalLearning && !PrivacyGuard.IsSensitiveContext();
                _engine.ObserveCompletedToken(token, endedSentence, allowLearn);
            }
            finally
            {
                _observeSerial.Release();
            }
        });
    }

    private void EnqueueClearContext()
    {
        _ = Task.Run(async () =>
        {
            await _observeSerial.WaitAsync();
            try
            {
                _engine.ClearPhraseContext();
            }
            finally
            {
                _observeSerial.Release();
            }
        });
    }

    private void TriggerSuggestAsync(string wordSnapshot, int primaryLangId)
    {
        int seq = Interlocked.Increment(ref _suggestSeq);
        Task.Run(() =>
        {
            if (PrivacyGuard.IsSensitiveContext())
                return;

            // Never pop up when the user isn't actually focused in an editable text field
            if (!_caretLocator.TryLocateEditableCaret(_settings.OnlyInTextFields, out var anchor))
            {
                _ = _uiDispatcher.BeginInvoke(() =>
                {
                    if (seq == Volatile.Read(ref _suggestSeq))
                        HidePopupOnly();
                });
                return;
            }
            if (seq != Volatile.Read(ref _suggestSeq))
                return;

            var result = _engine.Suggest(wordSnapshot, _settings, primaryLangId);
            if (seq != Volatile.Read(ref _suggestSeq))
                return;

            _uiDispatcher.BeginInvoke(() =>
            {
                if (seq != Volatile.Read(ref _suggestSeq))
                    return;
                if (_dismissedForCurrentWord || _currentWord.ToString() != wordSnapshot)
                    return;

                if (result.Items.Count == 0)
                {
                    HidePopupOnly();
                    return;
                }

                _activeSuggestions = result.Items;
                _popupIsRtl = result.IsRtl;
                _isNextWordMode = false;
                _popupVisible = true;
                _selectedIndex = -1;

                SuggestionsUpdated?.Invoke(result.Items, result.IsRtl, -1, anchor);
            });
        });
    }

    private void RecoverWordAtCaretAsync(int delayMs, int primaryLangId)
    {
        int seq = Interlocked.Increment(ref _suggestSeq);
        Task.Run(async () =>
        {
            await Task.Delay(delayMs);
            if (seq != Volatile.Read(ref _suggestSeq))
                return;

            if (!_caretLocator.TryLocateEditableCaret(_settings.OnlyInTextFields, out var anchor))
                return;

            if (!CaretLocator.TryReadWordAtCaret(IsTokenChar, out string recoveredWord, out int recoveredOffset))
                return;

            if (recoveredWord.Length < 2 || recoveredWord.Length > 60)
            {
                _ = _uiDispatcher.BeginInvoke(() =>
                {
                    if (seq == Volatile.Read(ref _suggestSeq))
                    {
                        _currentWord.Clear();
                        _currentWord.Append(recoveredWord);
                        _caretOffset = recoveredOffset;
                        HidePopupOnly();
                    }
                });
                return;
            }

            var result = _engine.Suggest(recoveredWord, _settings, primaryLangId);
            if (seq != Volatile.Read(ref _suggestSeq))
                return;

            _ = _uiDispatcher.BeginInvoke(() =>
            {
                if (seq != Volatile.Read(ref _suggestSeq))
                    return;

                _currentWord.Clear();
                _currentWord.Append(recoveredWord);
                _caretOffset = Math.Clamp(recoveredOffset, 0, recoveredWord.Length);
                _dismissedForCurrentWord = false;

                if (result.Items.Count == 0)
                {
                    HidePopupOnly();
                    return;
                }

                _activeSuggestions = result.Items;
                _popupIsRtl = result.IsRtl;
                _isNextWordMode = false;
                _popupVisible = true;
                _selectedIndex = -1;

                SuggestionsUpdated?.Invoke(result.Items, result.IsRtl, -1, anchor);
            });
        });
    }

    private void ObserveAndPredictNextAsync(string finishedToken, bool endedSentence)
    {
        int seq = Interlocked.Increment(ref _suggestSeq);
        _ = Task.Run(async () =>
        {
            bool isEditable = !_settings.OnlyInTextFields || _caretLocator.TryLocateEditableCaret(true, out _);
            if (!isEditable)
                return;

            bool isSensitive;
            await _observeSerial.WaitAsync();
            try
            {
                isSensitive = PrivacyGuard.IsSensitiveContext();
                bool allowLearn = _settings.EnablePersonalLearning && !isSensitive;
                _engine.ObserveCompletedToken(finishedToken, endedSentence, allowLearn);
            }
            finally
            {
                _observeSerial.Release();
            }

            if (endedSentence || isSensitive || !_settings.PredictNextWord)
                return;

            if (seq != Volatile.Read(ref _suggestSeq))
                return;

            var next = _engine.PredictNextAfterSpace(_settings);
            if (next.Items.Count == 0)
                return;

            if (!_caretLocator.TryLocateEditableCaret(_settings.OnlyInTextFields, out var anchor))
                return;
            if (seq != Volatile.Read(ref _suggestSeq))
                return;

            _ = _uiDispatcher.BeginInvoke(() =>
            {
                if (seq != Volatile.Read(ref _suggestSeq) || _currentWord.Length > 0)
                    return;

                _activeSuggestions = next.Items;
                _popupIsRtl = next.IsRtl;
                _isNextWordMode = true;
                _popupVisible = true;
                _selectedIndex = -1;

                SuggestionsUpdated?.Invoke(next.Items, next.IsRtl, -1, anchor);
            });
        });
    }

    private void AcceptSuggestion(int index)
    {
        if (index < 0 || index >= _activeSuggestions.Count)
            return;

        var chosen = _activeSuggestions[index];
        int charsBefore = _isNextWordMode ? 0 : _caretOffset;
        int charsAfter = _isNextWordMode ? 0 : Math.Max(0, _currentWord.Length - _caretOffset);
        bool appendSpace = _settings.AddSpaceAfterAccept;

        ResetState(clearPhraseContext: false);

        int seq = Interlocked.Increment(ref _suggestSeq);
        _ = Task.Run(async () =>
        {
            await _injector.ReplaceWordAsync(charsBefore, charsAfter, chosen.Text, appendSpace);

            bool isSensitive;
            await _observeSerial.WaitAsync();
            try
            {
                isSensitive = PrivacyGuard.IsSensitiveContext();
                bool allowLearn = _settings.EnablePersonalLearning && !isSensitive;
                _engine.RecordAcceptedSuggestion(chosen.Text, chosen.LangCode, allowLearn);
            }
            finally
            {
                _observeSerial.Release();
            }

            // If we appended a space and there's a learned frequent continuation, surface it smoothly!
            if (appendSpace && !isSensitive && _settings.PredictNextWord && seq == Volatile.Read(ref _suggestSeq))
            {
                var next = _engine.PredictNextAfterSpace(_settings);
                if (next.Items.Count > 0 && seq == Volatile.Read(ref _suggestSeq))
                {
                    var anchor = _caretLocator.LocateCaret();
                    _ = _uiDispatcher.BeginInvoke(() =>
                    {
                        if (seq != Volatile.Read(ref _suggestSeq) || _currentWord.Length > 0)
                            return;

                        _activeSuggestions = next.Items;
                        _popupIsRtl = next.IsRtl;
                        _isNextWordMode = true;
                        _popupVisible = true;
                        _selectedIndex = -1;

                        SuggestionsUpdated?.Invoke(next.Items, next.IsRtl, -1, anchor);
                    });
                }
            }
        });
    }

    private void HidePopupOnly()
    {
        _activeSuggestions = Array.Empty<SuggestionItem>();
        _popupVisible = false;
        _isNextWordMode = false;
        _selectedIndex = -1;
        HideRequested?.Invoke();
    }

    private static int GetActivePrimaryLangId()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint tid = fg != IntPtr.Zero ? Win32.GetWindowThreadProcessId(fg, out _) : 0;
        return Win32.GetPrimaryLangId(Win32.GetKeyboardLayout(tid));
    }

    /// <summary>
    /// Allows letters (Latin, German äöüß, Arabic), digits, and intra-token punctuation
    /// (@, ., +, _, -, ') so emails, phone numbers, handles, and names are tracked seamlessly.
    /// </summary>
    public static bool IsTokenChar(char ch)
    {
        if (char.IsLetterOrDigit(ch)) return true;
        if (ch is '\'' or '@' or '.' or '+' or '_' or '-') return true;
        if (ch >= '\u0621' && ch <= '\u065F') return true;
        return false;
    }

    private static bool IsModifierKey(uint vk) =>
        vk is Win32.VK_SHIFT or Win32.VK_LSHIFT or Win32.VK_RSHIFT
            or Win32.VK_CONTROL or Win32.VK_LCONTROL or Win32.VK_RCONTROL
            or Win32.VK_MENU or Win32.VK_LMENU or Win32.VK_RMENU
            or Win32.VK_LWIN or Win32.VK_RWIN or Win32.VK_CAPITAL;

    public void Dispose()
    {
        if (_kbHook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_kbHook);
            _kbHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }
}
