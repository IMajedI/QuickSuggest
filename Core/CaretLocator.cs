using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using QuickSuggest.Native;

namespace QuickSuggest.Core;

public readonly record struct CaretAnchor(double ScreenX, double ScreenY, double LineHeight, bool IsReliable);

/// <summary>
/// Locates the current text caret in physical screen pixels across Win32, Chromium,
/// and Electron apps using a 3-tier fallback strategy (UI Automation -> Win32 Caret -> Smart Element/Click Anchor).
/// Always called off the hook thread so typing latency stays 0ms.
/// </summary>
public sealed class CaretLocator
{
    private Win32.POINT _lastClickScreen;
    private IntPtr _lastClickWindow;

    public void RecordMouseClick(Win32.POINT screenPt, IntPtr foregroundWindow)
    {
        _lastClickScreen = screenPt;
        _lastClickWindow = foregroundWindow;
    }

    /// <summary>
    /// Returns true when the currently focused control is a password box so QuickSuggest
    /// never learns or logs sensitive passwords.
    /// </summary>
    public static bool IsFocusedControlPassword()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            return focused != null && focused.Current.IsPassword;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the contiguous token/word directly around the text caret via Windows UI Automation.
    /// Enables suggestions to reappear even after clicking into the middle of an existing word
    /// and deleting/editing a character inside Chrome, Electron (Antigravity), Notepad, or Word.
    /// </summary>
    public static bool TryReadWordAtCaret(Func<char, bool> isTokenChar, out string word, out int caretOffsetInWord)
    {
        word = string.Empty;
        caretOffsetInWord = 0;
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null || focused.Current.IsPassword)
                return false;

            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out object? pObj) || pObj is not TextPattern tp)
                return false;

            var sel = tp.GetSelection();
            if (sel is not { Length: > 0 })
                return false;

            var caretRange = sel[0];

            // Read up to 36 chars before the caret
            var beforeRange = caretRange.Clone();
            beforeRange.MoveEndpointByUnit(
                System.Windows.Automation.Text.TextPatternRangeEndpoint.Start,
                System.Windows.Automation.Text.TextUnit.Character,
                -36);
            string beforeText = beforeRange.GetText(36) ?? string.Empty;

            // Read up to 36 chars after the caret
            var afterRange = caretRange.Clone();
            afterRange.MoveEndpointByUnit(
                System.Windows.Automation.Text.TextPatternRangeEndpoint.End,
                System.Windows.Automation.Text.TextUnit.Character,
                36);
            string afterText = afterRange.GetText(36) ?? string.Empty;

            // Extract contiguous token chars immediately left of caret
            int leftStart = beforeText.Length;
            while (leftStart > 0 && isTokenChar(beforeText[leftStart - 1]))
                leftStart--;
            string leftPart = beforeText.Substring(leftStart);

            // Extract contiguous token chars immediately right of caret
            int rightEnd = 0;
            while (rightEnd < afterText.Length && isTokenChar(afterText[rightEnd]))
                rightEnd++;
            string rightPart = afterText.Substring(0, rightEnd);

            string combined = leftPart + rightPart;
            if (combined.Length == 0)
                return false;

            word = combined;
            caretOffsetInWord = leftPart.Length;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Checks whether the currently focused control is an actual editable text input
    /// (Win32 caret, UIA Edit, editable ComboBox, or editable Document/TextPattern with IsReadOnly == false)
    /// and returns its screen anchor. Prevents the popup from appearing when browsing web pages,
    /// pressing shortcuts on the desktop, or navigating file lists/buttons.
    /// </summary>
    public bool TryLocateEditableCaret(bool requireEditableField, out CaretAnchor anchor)
    {
        if (!requireEditableField)
        {
            anchor = LocateCaret();
            return true;
        }

        anchor = default;
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;

        // Tier 1: Classic Win32 active caret (Notepad, WordPad, Win32 Edit/RichEdit, Explorer rename/address bar)
        if (TryGetWin32Caret(fg, out anchor))
            return true;

        // Tier 2: Windows UI Automation — verify the focused element is actually editable!
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null)
                return false;

            if (!IsEditableUiaElement(focused))
                return false;

            if (TryGetUiaCaretFromElement(focused, out anchor))
                return true;

            // Focused element IS confirmed editable (e.g. an empty text box before caret rect is ready):
            // fall back cleanly to last click / window anchor
            anchor = LocateFallbackAnchor(fg);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Fast editable-field check (no caret geometry needed) used before learning tokens or
    /// showing post-Space next-word suggestions.
    /// </summary>
    public static bool IsEditableTextFocused()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        if (TryGetWin32Caret(fg, out _))
            return true;

        try
        {
            var focused = AutomationElement.FocusedElement;
            return focused != null && IsEditableUiaElement(focused);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsEditableUiaElement(AutomationElement focused)
    {
        var current = focused.Current;
        if (!current.IsEnabled || current.IsPassword)
            return false;

        var ctrlType = current.ControlType;

        // Explicitly reject non-text interactive & container controls
        if (ctrlType == ControlType.Button ||
            ctrlType == ControlType.Hyperlink ||
            ctrlType == ControlType.ListItem ||
            ctrlType == ControlType.TreeItem ||
            ctrlType == ControlType.MenuItem ||
            ctrlType == ControlType.TabItem ||
            ctrlType == ControlType.Image ||
            ctrlType == ControlType.CheckBox ||
            ctrlType == ControlType.RadioButton ||
            ctrlType == ControlType.Slider ||
            ctrlType == ControlType.ScrollBar ||
            ctrlType == ControlType.ToolBar ||
            ctrlType == ControlType.List ||
            ctrlType == ControlType.Tree ||
            ctrlType == ControlType.Table ||
            ctrlType == ControlType.DataGrid ||
            ctrlType == ControlType.Header ||
            ctrlType == ControlType.Menu ||
            ctrlType == ControlType.MenuBar ||
            ctrlType == ControlType.StatusBar ||
            ctrlType == ControlType.TitleBar ||
            ctrlType == ControlType.Text)
        {
            return false;
        }

        // Check ValuePattern (present on <input>, <textarea>, contenteditable, Antigravity ComboBox chat input, URL bar)
        bool hasValue = focused.TryGetCurrentPattern(ValuePattern.Pattern, out object? valObj) && valObj is ValuePattern vp;
        if (hasValue)
        {
            bool isReadOnly = ((ValuePattern)valObj!).Current.IsReadOnly;
            if (isReadOnly)
                return false;

            if (ctrlType == ControlType.Edit ||
                ctrlType == ControlType.ComboBox ||
                ctrlType == ControlType.Document ||
                ctrlType == ControlType.Custom)
            {
                return true;
            }
        }

        // Standard Edit control without explicit ReadOnly ValuePattern
        if (ctrlType == ControlType.Edit)
            return true;

        // Document (Word, Win11 Notepad, rich-text editors, vs read-only browser web pages!)
        if (ctrlType == ControlType.Document || ctrlType == ControlType.Custom || ctrlType == ControlType.Pane)
        {
            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? tpObj) && tpObj is TextPattern tp)
            {
                var sel = tp.GetSelection();
                if (sel is { Length: > 0 })
                {
                    object? roAttr = sel[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute);
                    if (roAttr is bool isRo)
                        return !isRo;

                    // On Chrome/Electron without ValuePattern and without IsReadOnlyAttribute=false,
                    // a bare Document is a read-only web page (e.g. GitHub / YouTube), not an input box.
                    if (string.Equals(current.FrameworkId, "Chrome", StringComparison.OrdinalIgnoreCase))
                        return false;

                    // Non-Chrome Document with live selection (e.g. Word, Windows Terminal, native rich edit)
                    return ctrlType == ControlType.Document;
                }
            }
        }

        return false;
    }

    public CaretAnchor LocateCaret()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return FallbackAtCursor();

        // Tier 1: Classic Win32 caret (fastest — microseconds, works in Notepad/Explorer/Win32 apps)
        if (TryGetWin32Caret(fg, out var win32Anchor))
            return win32Anchor;

        // Tier 2: Windows UI Automation (works in Electron/Chromium/Edge/Word/Win11 Notepad)
        if (TryGetUiaCaret(out var uiaAnchor))
            return uiaAnchor;

        return LocateFallbackAnchor(fg);
    }

    private CaretAnchor LocateFallbackAnchor(IntPtr fg)
    {
        // Tier 3: Last mouse click inside the active window (great for custom canvases / terminals)
        if (fg == _lastClickWindow && Win32.GetWindowRect(fg, out var winRect))
        {
            if (_lastClickScreen.X >= winRect.Left && _lastClickScreen.X <= winRect.Right &&
                _lastClickScreen.Y >= winRect.Top && _lastClickScreen.Y <= winRect.Bottom)
            {
                return new CaretAnchor(_lastClickScreen.X, _lastClickScreen.Y, 24, false);
            }

            double x = winRect.Left + Math.Min(120, (winRect.Right - winRect.Left) * 0.2);
            double y = winRect.Bottom - 110;
            return new CaretAnchor(x, y, 24, false);
        }

        return FallbackAtCursor();
    }

    private static bool TryGetWin32Caret(IntPtr fg, out CaretAnchor anchor)
    {
        anchor = default;
        uint threadId = Win32.GetWindowThreadProcessId(fg, out _);
        if (threadId == 0) return false;

        var info = new Win32.GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<Win32.GUITHREADINFO>() };
        if (!Win32.GetGUIThreadInfo(threadId, ref info))
            return false;

        if (info.hwndCaret == IntPtr.Zero)
            return false;

        // Ignore degenerate zero rects that Chromium sometimes exposes on hwndCaret
        int h = info.rcCaret.Bottom - info.rcCaret.Top;
        if (h <= 0 || h > 200)
            return false;

        var pt = new Win32.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
        if (!Win32.ClientToScreen(info.hwndCaret, ref pt))
            return false;

        if (pt.X == 0 && pt.Y == 0)
            return false;

        anchor = new CaretAnchor(pt.X, pt.Y, Math.Max(18, h), true);
        return true;
    }

    private static bool TryGetUiaCaret(out CaretAnchor anchor)
    {
        anchor = default;
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) return false;
            return TryGetUiaCaretFromElement(focused, out anchor);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetUiaCaretFromElement(AutomationElement focused, out CaretAnchor anchor)
    {
        anchor = default;
        try
        {

            // Try standard TextPattern selection range (supported by Chromium, Electron, Edge, Word, Win11 Notepad)
            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? pObj) && pObj is TextPattern tp)
            {
                var sel = tp.GetSelection();
                if (sel is { Length: > 0 })
                {
                    var range = sel[0];
                    var rects = range.GetBoundingRectangles();
                    if (rects is { Length: > 0 } && IsValidRect(rects[0]))
                    {
                        var r = rects[0];
                        anchor = new CaretAnchor(r.Left, r.Top, Math.Clamp(r.Height, 18, 60), true);
                        return true;
                    }

                    // Chromium/Electron often returns empty rects for a collapsed 0-width caret range:
                    // expand 1 char backward to get the exact bounding box of the character just typed!
                    try
                    {
                        var prevChar = range.Clone();
                        int moved = prevChar.MoveEndpointByUnit(
                            System.Windows.Automation.Text.TextPatternRangeEndpoint.Start,
                            System.Windows.Automation.Text.TextUnit.Character,
                            -1);
                        if (moved != 0)
                        {
                            var prevRects = prevChar.GetBoundingRectangles();
                            if (prevRects is { Length: > 0 } && IsValidRect(prevRects[^1]))
                            {
                                var r = prevRects[^1];
                                anchor = new CaretAnchor(r.Right, r.Top, Math.Clamp(r.Height, 18, 60), true);
                                return true;
                            }
                        }
                    }
                    catch { }
                }
            }

            // Fallback: use the focused input box's bounding rectangle if it looks like a text input
            var box = focused.Current.BoundingRectangle;
            if (IsValidRect(box) && box.Height is > 14 and < 360 && box.Width > 40)
            {
                // Anchor near the top-left of the input box (right above the typed text)
                anchor = new CaretAnchor(box.Left + 16, box.Top + 12, 24, false);
                return true;
            }
        }
        catch
        {
            // UI Automation can throw COM/ElementNotAvailable during rapid focus transitions — safe to ignore
        }

        return false;
    }

    private static bool IsValidRect(Rect r)
    {
        return !r.IsEmpty
            && !double.IsNaN(r.Left) && !double.IsNaN(r.Top)
            && !double.IsInfinity(r.Left) && !double.IsInfinity(r.Top)
            && (r.Left != 0 || r.Top != 0 || r.Width > 0);
    }

    private static CaretAnchor FallbackAtCursor()
    {
        if (Win32.GetCursorPos(out var pt))
            return new CaretAnchor(pt.X, pt.Y, 24, false);
        return new CaretAnchor(400, 400, 24, false);
    }
}
