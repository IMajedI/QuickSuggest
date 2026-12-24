using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using QuickSuggest.Native;

namespace QuickSuggest.Core;

/// <summary>
/// Privacy & Fullscreen Auto-Pause guard:
/// - Auto-pauses completely (100% key passthrough, zero popups, zero SendInput) inside
///   DirectX/exclusive fullscreen apps, borderless full-monitor apps, and any process listed
///   in the user-editable excluded_apps.txt
/// - Skips Windows password fields (UIA IsPassword) and known password managers
/// - Filters out credit card numbers (Luhn-valid 13-19 digits), 4/6-digit OTP/PIN codes, and API keys/JWTs
/// - Locks %APPDATA%\QuickSuggest NTFS ACL strictly to the current Windows user
/// </summary>
public static class PrivacyGuard
{
    private static readonly HashSet<string> PasswordManagerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "1password", "1password-browser-support",
        "bitwarden",
        "keepass", "keepassxc",
        "lastpass",
        "dashlane",
        "protonpass", "proton pass",
        "enpass",
        "nordpass",
        "roboform",
        "authy", "authy desktop",
        "credentialuibroker"
    };

    // Standard desktop shell, browser, editor, and chat apps that should remain active even when full-screened
    private static readonly HashSet<string> StandardDesktopApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc",
        "code", "devenv", "rider64", "idea64", "pycharm64", "webstorm64",
        "Antigravity", "Cursor", "Windsurf",
        "Discord", "Slack", "Teams", "ms-teams", "Telegram", "WhatsApp",
        "Obsidian", "Notion", "WINWORD", "EXCEL", "POWERPNT", "OUTLOOK",
        "notepad", "notepad++", "WindowsTerminal", "pwsh", "powershell", "cmd"
    };

    private static readonly string[] SecretPrefixes =
    {
        "sk-", "sk_live_", "sk_test_", "pk_live_", "rk_live_",
        "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_",
        "AIza", "xoxb-", "xoxp-", "xoxa-", "eyJ", "AKIA"
    };

    private static HashSet<string> _userExcludedApps = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _excludedFileLastWriteUtc = DateTime.MinValue;
    private static readonly object _excludedLock = new();

    private static IntPtr _cachedProcHwnd = IntPtr.Zero;
    private static string _cachedProcName = string.Empty;
    private static bool _cachedIsPasswordManager;

    private static IntPtr _cachedGameHwnd = IntPtr.Zero;
    private static long _cachedGameTickMs;
    private static bool _cachedIsGamePaused;

    public static void EnsureExcludedAppsFileExists()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.AppDataDir);
            string path = AppSettings.ExcludedAppsPath;
            if (!File.Exists(path))
            {
                string template = string.Join(Environment.NewLine, new[]
                {
                    "# QuickSuggest — Excluded Applications",
                    "# Add one Windows process name per line (without .exe), e.g.:",
                    "#   MyFullscreenApp",
                    "#",
                    "# DirectX exclusive fullscreen and borderless full-monitor apps are already",
                    "# auto-paused automatically when Auto-Pause is enabled in Options.",
                    "# Save this file and changes take effect within ~2 seconds."
                });
                File.WriteAllText(path, template, new UTF8Encoding(false));
            }
            ReloadUserExcludedAppsIfNeeded();
        }
        catch { }
    }

    public static void ReloadUserExcludedAppsIfNeeded()
    {
        try
        {
            string path = AppSettings.ExcludedAppsPath;
            if (!File.Exists(path)) return;

            DateTime lastWrite = File.GetLastWriteTimeUtc(path);
            lock (_excludedLock)
            {
                if (lastWrite == _excludedFileLastWriteUtc)
                    return;

                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in File.ReadLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) continue;
                    if (line.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        line = line.Substring(0, line.Length - 4);
                    if (line.Length > 0)
                        set.Add(line);
                }

                _userExcludedApps = set;
                _excludedFileLastWriteUtc = lastWrite;
                _cachedGameHwnd = IntPtr.Zero;
            }
        }
        catch { }
    }

    private static string GetForegroundProcessName(IntPtr fg)
    {
        if (fg == IntPtr.Zero) return string.Empty;
        if (fg == _cachedProcHwnd) return _cachedProcName;

        string name = string.Empty;
        try
        {
            Win32.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != 0)
            {
                using var proc = Process.GetProcessById((int)pid);
                name = proc.ProcessName;
            }
        }
        catch { }

        _cachedProcHwnd = fg;
        _cachedProcName = name;
        _cachedIsPasswordManager = !string.IsNullOrEmpty(name) && PasswordManagerProcesses.Contains(name);
        return name;
    }

    public static bool IsPasswordManagerForeground()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        _ = GetForegroundProcessName(fg);
        return _cachedIsPasswordManager;
    }

    /// <summary>
    /// Fast, cached check returning true when QuickSuggest should go 100% passthrough because
    /// a DirectX fullscreen app, borderless full-monitor app, or user-excluded process is focused.
    /// </summary>
    public static bool IsGameOrExcludedForeground(bool autoPauseInGames)
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        long nowMs = Environment.TickCount64;
        if (fg == _cachedGameHwnd && (nowMs - _cachedGameTickMs) < 1500)
            return _cachedIsGamePaused;

        ReloadUserExcludedAppsIfNeeded();

        bool paused = false;
        string procName = GetForegroundProcessName(fg);

        // 1. Always honor explicit user-excluded processes (excluded_apps.txt)
        lock (_excludedLock)
        {
            if (!string.IsNullOrEmpty(procName) && _userExcludedApps.Contains(procName))
                paused = true;
        }

        if (!paused && autoPauseInGames)
        {
            // 2. DirectX / exclusive fullscreen state via official Windows shell API
            if (Win32.SHQueryUserNotificationState(out var qState) == 0 &&
                qState == Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN)
            {
                paused = true;
            }
            // 3. Borderless full-monitor window (covers full monitor bounds including taskbar,
            //    excluding desktop shell and standard browsers/editors/chat apps)
            else if (!string.IsNullOrEmpty(procName) &&
                     !StandardDesktopApps.Contains(procName) &&
                     IsBorderlessFullMonitorWindow(fg))
            {
                paused = true;
            }
        }

        _cachedGameHwnd = fg;
        _cachedGameTickMs = nowMs;
        _cachedIsGamePaused = paused;
        return paused;
    }

    private static bool IsBorderlessFullMonitorWindow(IntPtr hwnd)
    {
        try
        {
            if (!Win32.GetWindowRect(hwnd, out var rect))
                return false;

            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 640 || h < 480) return false;

            var center = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            var bounds = Screen.FromPoint(center).Bounds;

            return rect.Left <= bounds.Left + 2
                && rect.Top <= bounds.Top + 2
                && rect.Right >= bounds.Right - 2
                && rect.Bottom >= bounds.Bottom - 2;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsProcessExcludedByUser(string procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return false;
        lock (_excludedLock)
            return _userExcludedApps.Contains(procName);
    }

    public static bool IsSensitiveContext()
    {
        return IsPasswordManagerForeground() || CaretLocator.IsFocusedControlPassword();
    }

    public static bool IsSensitiveToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return true;
        string t = token.Trim();

        foreach (string prefix in SecretPrefixes)
        {
            if (t.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        if ((t.Length == 4 || t.Length == 6) && t.All(char.IsDigit))
            return true;

        if (!t.StartsWith('+') && !t.StartsWith('0') && !t.Contains('@'))
        {
            string digitsOnly = new string(t.Where(char.IsDigit).ToArray());
            bool onlyDigitsAndDashes = t.All(c => char.IsDigit(c) || c == '-');
            if (onlyDigitsAndDashes && digitsOnly.Length is >= 13 and <= 19 && PassesLuhn(digitsOnly))
                return true;
        }

        if (t.Length >= 28 && !t.Contains('@') && !t.Contains(' '))
        {
            bool hasUpper = t.Any(char.IsUpper);
            bool hasLower = t.Any(char.IsLower);
            bool hasDigit = t.Any(char.IsDigit);
            if (hasUpper && hasLower && hasDigit)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Extra safety check for clipboard pastes: blocks likely copied passwords
    /// (single tokens mixing upper + lower + digit + symbol, without email @domain structure)
    /// while keeping emails, phone numbers, names, addresses, and normal tokens intact.
    /// </summary>
    public static bool IsLikelyClipboardPassword(string token)
    {
        if (IsSensitiveToken(token))
            return true;

        string t = token.Trim();
        if (t.Length < 8 || t.Contains(' '))
            return false;

        // Emails like "Alex.Miller99@gmail.com" have '@' followed by a dot in the domain -> NOT a password
        int at = t.IndexOf('@');
        if (at > 0 && t.IndexOf('.', at + 1) > at + 1)
            return false;

        bool hasUpper = false, hasLower = false, hasDigit = false, hasSymbol = false;
        foreach (char c in t)
        {
            if (char.IsUpper(c)) hasUpper = true;
            else if (char.IsLower(c)) hasLower = true;
            else if (char.IsDigit(c)) hasDigit = true;
            else if (!char.IsWhiteSpace(c)) hasSymbol = true;
        }

        // Classic generated password pattern: all 4 character classes (upper+lower+digit+symbol)
        if (hasUpper && hasLower && hasDigit && hasSymbol)
            return true;

        // 12+ char mixed upper+lower+digit string containing non-standard symbols like !#$%^&*
        if (t.Length >= 12 && hasDigit && (hasUpper || hasLower) && t.IndexOfAny(new[] { '!', '#', '$', '%', '^', '&', '*', '?', '~' }) >= 0)
            return true;

        return false;
    }

    private static bool PassesLuhn(string digits)
    {
        int sum = 0;
        bool alt = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int n = digits[i] - '0';
            if (alt)
            {
                n *= 2;
                if (n > 9) n -= 9;
            }
            sum += n;
            alt = !alt;
        }
        return sum % 10 == 0;
    }

    public static void RestrictDirectoryToCurrentUser(string dirPath)
    {
        try
        {
            Directory.CreateDirectory(dirPath);
            var dirInfo = new DirectoryInfo(dirPath);
            var security = dirInfo.GetAccessControl();
            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser == null) return;

            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                security.RemoveAccessRule(rule);

            security.AddAccessRule(new FileSystemAccessRule(
                currentUser,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            dirInfo.SetAccessControl(security);
        }
        catch { }
    }
}
