using System.Runtime.InteropServices;
using QuickSuggest.Native;

namespace QuickSuggest.Core;

/// <summary>
/// Replaces typed text universally across native Win32, Chromium, and Electron apps
/// using SendInput (Backspaces + KEYEVENTF_UNICODE) without relying on Windows TSF.
/// </summary>
public sealed class TextInjector
{
    private static readonly UIntPtr QuickSuggestTag = new(0x51535547); // "QSUG"
    private readonly SemaphoreSlim _lock = new(1, 1);

    public volatile bool IsInjecting;

    public static bool IsOwnInjectedEvent(Win32.KBDLLHOOKSTRUCT kb)
    {
        return kb.dwExtraInfo == QuickSuggestTag
            || (kb.flags & Win32.LLKHF_INJECTED) != 0
            || (kb.flags & Win32.LLKHF_LOWER_IL_INJECTED) != 0;
    }

    public async Task ReplaceWordAsync(int charsBeforeCaret, int charsAfterCaret, string replacement, bool appendSpace)
    {
        await _lock.WaitAsync();
        IsInjecting = true;
        try
        {
            // Small yield so the triggering key-up or mouse click finishes cleanly
            await Task.Delay(8);

            // Release modifier keys if user triggered via Ctrl+1..4 / Alt+1..4 / Shift+Tab
            ReleaseStuckModifiers();

            string finalText = appendSpace ? replacement + " " : replacement;

            // Phase 1a: If caret is in the middle of a word, erase characters to the right of the caret first
            for (int i = 0; i < charsAfterCaret; i++)
            {
                SendVirtualKey(Win32.VK_DELETE);
                if (charsAfterCaret > 3)
                    await Task.Delay(2);
            }

            // Phase 1b: Erase characters to the left of the caret with Backspace
            for (int i = 0; i < charsBeforeCaret; i++)
            {
                SendVirtualKey(Win32.VK_BACK);
                if (charsBeforeCaret > 4)
                    await Task.Delay(2);
            }

            if (charsBeforeCaret + charsAfterCaret > 0)
                await Task.Delay(12);

            // Phase 2: Inject replacement as Unicode code units (works identically for DE äöüß, EN, AR, emails, phone numbers).
            foreach (char ch in finalText)
            {
                SendUnicodeChar(ch);
                await Task.Delay(1);
            }

            // Brief grace period so any trailing injected hook events are ignored
            await Task.Delay(15);
        }
        finally
        {
            IsInjecting = false;
            _lock.Release();
        }
    }

    private static void ReleaseStuckModifiers()
    {
        var releases = new List<Win32.INPUT>();
        ushort[] mods = { Win32.VK_LMENU, Win32.VK_RMENU, Win32.VK_MENU, Win32.VK_LCONTROL, Win32.VK_RCONTROL, Win32.VK_LSHIFT, Win32.VK_RSHIFT };
        foreach (ushort vk in mods)
        {
            if (Win32.IsKeyDown(vk))
            {
                releases.Add(new Win32.INPUT
                {
                    type = Win32.INPUT_KEYBOARD,
                    U = new Win32.InputUnion
                    {
                        ki = new Win32.KEYBDINPUT
                        {
                            wVk = vk,
                            dwFlags = Win32.KEYEVENTF_KEYUP,
                            dwExtraInfo = QuickSuggestTag
                        }
                    }
                });
            }
        }
        if (releases.Count > 0)
        {
            var arr = releases.ToArray();
            Win32.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32.INPUT>());
        }
    }

    private static void SendVirtualKey(ushort vk)
    {
        var inputs = new Win32.INPUT[2];
        inputs[0] = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = vk,
                    dwFlags = 0,
                    dwExtraInfo = QuickSuggestTag
                }
            }
        };
        inputs[1] = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = vk,
                    dwFlags = Win32.KEYEVENTF_KEYUP,
                    dwExtraInfo = QuickSuggestTag
                }
            }
        };
        Win32.SendInput(2, inputs, Marshal.SizeOf<Win32.INPUT>());
    }

    private static void SendUnicodeChar(char ch)
    {
        var inputs = new Win32.INPUT[2];
        inputs[0] = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = Win32.KEYEVENTF_UNICODE,
                    dwExtraInfo = QuickSuggestTag
                }
            }
        };
        inputs[1] = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = Win32.KEYEVENTF_UNICODE | Win32.KEYEVENTF_KEYUP,
                    dwExtraInfo = QuickSuggestTag
                }
            }
        };
        Win32.SendInput(2, inputs, Marshal.SizeOf<Win32.INPUT>());
    }
}
