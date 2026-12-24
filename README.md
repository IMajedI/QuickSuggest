# QuickSuggest

Lightweight, offline, open-source predictive typing & typo-correction bar for Windows that works reliably in **Electron / Chromium apps** (VS Code, Discord, Slack, Chrome, Edge, AI desktop apps) as well as all native Windows apps.

## Why QuickSuggest?
Windows' built-in hardware keyboard text suggestions rely on TSF (`TextInputHost`), which Electron/Chromium `contenteditable` editors frequently ignore when clicked or navigated with arrow keys.

**QuickSuggest** bypasses TSF completely:
- Low-level Win32 keyboard hook (`WH_KEYBOARD_LL`) + `ToUnicodeEx` (preserves dead keys, European AltGr layouts, and multi-char Arabic ligature keys like `لا / لأ / لإ`).
- Sleek Windows 11-style dark floating bar (`WS_EX_NOACTIVATE`) that **never steals focus when clicked**.
- Universal replacement via `SendInput` (`VK_DELETE` + `VK_BACK` + `KEYEVENTF_UNICODE`), working identically across Electron, browsers, terminals, and Win32 apps.

## Features
- **54+ Open-Source World Languages & Arabic Dialects (on-demand):**
  - Pick from **Arabic & Dialects** (Standard MSA, Syrian/Levantine, Egyptian, Gulf/Khaleeji, Maghrebi) right at the top plus **49+ World Languages** directly inside the Windows Setup installer (fetched live from open source — no bloated bundle!) OR download/remove/enable/disable any language anytime from the built-in **Languages & Dialects Manager** window! See [HOW_TO_ADD_LANGUAGES.md](dictionaries/HOW_TO_ADD_LANGUAGES.md).
- **Automatic RTL & script detection:** Seamless Left-to-Right / Right-to-Left switching and Arabic orthographic normalization (`انا` → `أنا`, `المانيا` → `ألمانيا`, `مدرسه` → `مدرسة`).
- **Mid-word editing:** Move inside a word with `←`/`→`, delete with `Backspace`/`Delete`, or click into an existing word — suggestions stay alive and replace both sides of your cursor cleanly.
- **Smart domain-agnostic personal memory (encrypted):**
  - Learns frequent words, names, emails, phone numbers, and 2–4 token combos (`Musterstraße 2`, `Vitamin D`, `git commit`, `Alex Miller`, next-word predictions after Space) — **including short tokens & combos you paste via `Ctrl+V` / `Shift+Insert`** — using a unified **Rarity (IDF) × Conditional Stickiness × Frecency** algorithm.
  - **Dormant fallback + personal fuzzy resurrection:** Unused words gently decay out of your way on short prefixes (`qui` → `quick`, `quite`), yet resurface automatically when you type a specific prefix or typo (`quiksugge` → `QuickSuggest`).
  - **Stutter & Typo Quarantine:** Automatically rejects repeated consecutive words (`hello hello`, `ich ich`) and quarantines accidental typos of common words (`langues` → `languages`, `complate` → `complete`, `passirt` → `passiert`) so your own repeated typos don't pollute suggestions — while leaving capitalized names, emails, phone numbers, dialects, and intentional custom words untouched.
  - **Encrypted at rest:** Stored locally in `%APPDATA%\QuickSuggest\` using **Windows DPAPI (`CurrentUser`)** + user-only NTFS folder permissions (plus optional **RAM-only mode** and 1-click **Clear Personal Memory**).
- **Smart `@` email & web domain autocomplete:** Typing `alex@` immediately suggests popular email domains (`@gmail.com`, `@outlook.com`, `@icloud.com`, `@gmx.de`, `@web.de`, etc.).
- **Privacy & Fullscreen Auto-Pause guard:** Automatically skips Windows password fields, password managers (1Password, Bitwarden, KeePass, KeePassXC, LastPass, Dashlane, Proton Pass, Enpass, NordPass, Authy), credit card numbers (Luhn check), 4/6-digit PINs/OTPs, and API keys. Automatically goes **100% passthrough in DirectX fullscreen and borderless full-monitor applications** (plus any process you add to `excluded_apps.txt`) so keys and `SendInput` never interfere with fullscreen apps.

## Installation (Windows 10 / 11 x64)
1. Download **`QuickSuggest-Setup-1.3.0.exe`** (or the portable `.zip`) from the [Releases](../../releases) page.
2. Run the installer and check any **Arabic & Dialects** or **World Languages** you want — Setup fetches your chosen open-source datasets live during installation (no admin rights or `.NET` runtime required!).
3. *(Optional)* Right-click the blue **Q** tray icon → **Windows Typing Settings...** to turn off Windows' overlapping built-in hardware keyboard suggestions.

## Keyboard & Mouse Controls
| Action | Shortcut |
|---|---|
| Insert suggestion | **Left-click** pill |
| Forget / hide suggestion | **Right-click** pill |
| Instant pick #1–#4 | **`Ctrl + 1..4`** or **`Alt + 1..4`** |
| Navigate list | **`Tab`** / **`Shift + Tab`** (or **`↑`** then **`←`/`→`**) |
| Confirm highlighted item | **`Space`** or **`Enter`** (or plain **`1..4`** while highlighted) |
| Dismiss for current word | **`Esc`** |
| Pause / resume globally | **`Ctrl + Shift + Space`** |

## Managing, Downloading & Removing Languages / Dialects
Right-click the blue **Q** tray icon → **Languages & Dialects → Manage Languages & Dialects (Add / Remove)...**:
- **Installed tab:** toggle datasets on/off or remove them cleanly.
- **Download Catalog tab:** search 54+ open-source languages & dialects (**Arabic & Dialects on top**) and install or remove any of them in 1 click.
- **Custom `.txt`:** click `+ Import Local .txt...` to add any personal/domain wordlist. Full guide: [dictionaries/HOW_TO_ADD_LANGUAGES.md](dictionaries/HOW_TO_ADD_LANGUAGES.md).

## Build from Source
Requires **.NET 8 SDK** (and optionally **Inno Setup 6** to build the Windows installer):

```powershell
# Build & run self-tests
dotnet build -c Release
.\bin\Release\net8.0-windows\QuickSuggest.exe --test

# Publish self-contained win-x64 & build Setup.exe
dotnet publish -c Release -r win-x64 --self-contained true -o publish\win-x64
iscc installer\QuickSuggest.iss
```

## Open-Source Credits & License
- Licensed under the [MIT License](LICENSE).
- Spell-correction engine: [SymSpell](https://github.com/wolfgarbe/SymSpell) (MIT).
- Bundled frequency wordlists derived from [hermitdave/FrequencyWords](https://github.com/hermitdave/FrequencyWords) (CC BY-SA 4.0), [wolfgarbe/SymSpell](https://github.com/wolfgarbe/SymSpell), [gambolputty/german-nouns](https://github.com/gambolputty/german-nouns), and [drelhaj/Arabic-Dialects](https://huggingface.co/datasets/drelhaj/Arabic-Dialects).
