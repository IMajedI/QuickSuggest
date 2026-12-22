# Adding Languages & Dialects to QuickSuggest

QuickSuggest automatically discovers **any `.txt` dataset** placed in either:

1. **User datasets folder (recommended, survives app upgrades):**  
   `%APPDATA%\QuickSuggest\dictionaries\`  
   *(Quickest way: right-click the **Q** tray icon → **Languages & Dialects** → **Add Language / Dialect Dataset Folder...**)*
2. **Bundled app folder:**  
   `<InstallDir>\dictionaries\`

After dropping in a file, click **Languages & Dialects → Reload Datasets** — no restart needed!

---

## File Naming Convention

| Filename | Meaning |
|---|---|
| `fr.txt` | Base language (**Français**) |
| `es.txt` | Base language (**Español**) |
| `tr.txt` | Base language (**Türkçe**) |
| `ru.txt` | Base language (**Русский**) |
| `fa.txt` | Base language (**فارسی** — automatic RTL!) |
| `ar_syrian.txt` | Dialect supplement merged into **Arabic (`ar`)**, independently toggleable |
| `ar_egyptian.txt` | Dialect supplement merged into **Arabic (`ar`)**, independently toggleable |
| `de_austrian.txt` | Dialect supplement merged into **German (`de`)**, independently toggleable |
| `en_medical.txt` | Domain vocabulary merged into **English (`en`)**, independently toggleable |

Script family (Latin, Arabic, Cyrillic, Hebrew, Greek) and **RTL layout** are detected automatically from the file contents.

---

## File Format (UTF-8)

Each line is either `word frequency` (space or tab separated) or just a bare `word`:

```text
bonjour 2500000
merci 1900000
beaucoup 1200000
```

Lines starting with `#` are ignored as comments.

---

## Where to Get Ready-Made Open-Source Wordlists

- **[hermitdave/FrequencyWords](https://github.com/hermitdave/FrequencyWords/tree/master/content/2018)** — 50+ languages (`fr_50k.txt`, `es_50k.txt`, `tr_50k.txt`, `it_50k.txt`, `ru_50k.txt`, `fa_50k.txt`, `pl_50k.txt`, etc.). Just download any `<code>_50k.txt`, rename it to `<code>.txt` (e.g. `fr.txt`), and drop it into `%APPDATA%\QuickSuggest\dictionaries\`.
- **Custom dialect / domain lists** — create `<code>_<name>.txt` (e.g. `ar_lebanese.txt` or `en_devops.txt`) with your everyday words and frequencies (around `500000`–`1800000` to rank alongside common words).
