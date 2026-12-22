using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using QuickSuggest.Native;

namespace QuickSuggest.Core;

/// <summary>
/// Keeps QuickSuggest from recording sensitive secrets:
/// - Skips Windows password fields (UIA IsPassword) and known password managers
/// - Filters out credit card numbers (Luhn-valid 13-19 digits), 4/6-digit OTP/PIN codes, and API keys/JWTs
/// - Keeps emails, phone numbers (+49..., 0176...), names, and normal words/combos intact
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

    private static readonly string[] SecretPrefixes =
    {
        "sk-", "sk_live_", "sk_test_", "pk_live_", "rk_live_",
        "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_",
        "AIza", "xoxb-", "xoxp-", "xoxa-", "eyJ", "AKIA"
    };

    private static IntPtr _cachedProcHwnd = IntPtr.Zero;
    private static bool _cachedIsPasswordManager;

    public static bool IsPasswordManagerForeground()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (fg == _cachedProcHwnd) return _cachedIsPasswordManager;

        bool isPm = false;
        try
        {
            Win32.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != 0)
            {
                using var proc = Process.GetProcessById((int)pid);
                isPm = PasswordManagerProcesses.Contains(proc.ProcessName);
            }
        }
        catch { }

        _cachedProcHwnd = fg;
        _cachedIsPasswordManager = isPm;
        return isPm;
    }

    public static bool IsSensitiveContext()
    {
        return IsPasswordManagerForeground() || CaretLocator.IsFocusedControlPassword();
    }

    public static bool IsSensitiveToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return true;
        string t = token.Trim();

        // 1. Known API key / token prefixes
        foreach (string prefix in SecretPrefixes)
        {
            if (t.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        // 2. Standalone 4-digit PINs or 6-digit 2FA/OTP codes (phone numbers are 7+ digits or start with +/0)
        if ((t.Length == 4 || t.Length == 6) && t.All(char.IsDigit))
            return true;

        // 3. Credit card numbers: 13-19 digits (optional dashes), NOT starting with '+' or '0' (keeps phone numbers!),
        //    and passing the Luhn mathematical checksum
        if (!t.StartsWith('+') && !t.StartsWith('0') && !t.Contains('@'))
        {
            string digitsOnly = new string(t.Where(char.IsDigit).ToArray());
            bool onlyDigitsAndDashes = t.All(c => char.IsDigit(c) || c == '-');
            if (onlyDigitsAndDashes && digitsOnly.Length is >= 13 and <= 19 && PassesLuhn(digitsOnly))
                return true;
        }

        // 4. Long random high-entropy secret strings (28+ chars with upper+lower+digits and no '@' or spaces)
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

    /// <summary>
    /// Restricts the QuickSuggest AppData directory NTFS permissions to ONLY the current Windows user.
    /// </summary>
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
