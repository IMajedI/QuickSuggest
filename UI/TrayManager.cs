using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using QuickSuggest.Core;

namespace QuickSuggest.UI;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly AppSettings _settings;
    private readonly LanguageEngine _engine;
    private readonly string _bundledDictionariesDir;
    private readonly Action _onExit;
    private readonly Action _onStateChanged;
    private readonly Action _onClearPersonal;
    private readonly Action<bool> _onRamOnlyChanged;
    private readonly Action _onReloadDictionaries;
    private readonly Action _onManageLanguages;

    private ToolStripMenuItem _enabledItem = null!;
    private ToolStripMenuItem _langMenu = null!;
    private Icon? _activeIcon;
    private Icon? _pausedIcon;

    public TrayManager(
        AppSettings settings,
        LanguageEngine engine,
        string bundledDictionariesDir,
        Action onStateChanged,
        Action onClearPersonal,
        Action<bool> onRamOnlyChanged,
        Action onReloadDictionaries,
        Action onManageLanguages,
        Action onExit)
    {
        _settings = settings;
        _engine = engine;
        _bundledDictionariesDir = bundledDictionariesDir;
        _onStateChanged = onStateChanged;
        _onClearPersonal = onClearPersonal;
        _onRamOnlyChanged = onRamOnlyChanged;
        _onReloadDictionaries = onReloadDictionaries;
        _onManageLanguages = onManageLanguages;
        _onExit = onExit;

        _activeIcon = CreateTrayIcon(active: true);
        _pausedIcon = CreateTrayIcon(active: false);

        _notifyIcon = new NotifyIcon
        {
            Icon = _settings.Enabled ? _activeIcon : _pausedIcon,
            Text = "QuickSuggest",
            Visible = true,
            ContextMenuStrip = BuildMenu()
        };

        _notifyIcon.DoubleClick += (_, _) => ToggleEnabled();
    }

    public void RefreshLanguageMenu()
    {
        _langMenu.DropDownItems.Clear();

        var datasets = _engine.DiscoveredDatasets;
        foreach (var ds in datasets)
        {
            string id = ds.Id;
            string label = $"{ds.DisplayName}  [{ds.WordCount:N0}]";
            var item = new ToolStripMenuItem(label)
            {
                Checked = _settings.IsDatasetEnabled(id),
                CheckOnClick = true
            };
            item.Click += (_, _) =>
            {
                _settings.SetDatasetEnabled(id, item.Checked);
                _settings.Save();
                _onReloadDictionaries();
            };
            _langMenu.DropDownItems.Add(item);
        }

        if (datasets.Count > 0)
            _langMenu.DropDownItems.Add(new ToolStripSeparator());

        var manageBtn = new ToolStripMenuItem("Manage Languages & Dialects (Add / Remove)...");
        manageBtn.Click += (_, _) => _onManageLanguages();
        _langMenu.DropDownItems.Add(manageBtn);

        var addCustom = new ToolStripMenuItem("Open Custom Datasets Folder...");
        addCustom.Click += (_, _) =>
        {
            Directory.CreateDirectory(AppSettings.UserDictionariesDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.UserDictionariesDir) { UseShellExecute = true });
        };
        _langMenu.DropDownItems.Add(addCustom);

        var reload = new ToolStripMenuItem("Reload Datasets");
        reload.Click += (_, _) => _onReloadDictionaries();
        _langMenu.DropDownItems.Add(reload);

        var getMore = new ToolStripMenuItem("Download More Languages (FrequencyWords)...");
        getMore.Click += (_, _) =>
        {
            Process.Start(new ProcessStartInfo("https://github.com/hermitdave/FrequencyWords/tree/master/content/2018") { UseShellExecute = true });
        };
        _langMenu.DropDownItems.Add(getMore);
    }

    public void ToggleEnabled()
    {
        _settings.Enabled = !_settings.Enabled;
        _settings.Save();
        RefreshStatus();
        _onStateChanged();
    }

    public void ShowBalloon(string title, string text)
    {
        _notifyIcon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info);
    }

    private void RefreshStatus()
    {
        _enabledItem.Checked = _settings.Enabled;
        _enabledItem.Text = _settings.Enabled ? "Active (Ctrl+Shift+Space to pause)" : "Paused (Ctrl+Shift+Space to resume)";
        _notifyIcon.Icon = _settings.Enabled ? _activeIcon : _pausedIcon;
        _notifyIcon.Text = _settings.Enabled ? "QuickSuggest — Active" : "QuickSuggest — Paused";
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();

        _enabledItem = new ToolStripMenuItem("Active (Ctrl+Shift+Space to pause)")
        {
            Checked = _settings.Enabled,
            CheckOnClick = false
        };
        _enabledItem.Click += (_, _) => ToggleEnabled();
        menu.Items.Add(_enabledItem);
        menu.Items.Add(new ToolStripSeparator());

        _langMenu = new ToolStripMenuItem("Languages & Dialects");
        _langMenu.DropDownOpening += (_, _) => RefreshLanguageMenu();
        menu.Items.Add(_langMenu);

        var optsMenu = new ToolStripMenuItem("Options");
        AddToggle(optsMenu, "Only show inside editable text fields", () => _settings.OnlyInTextFields, v => _settings.OnlyInTextFields = v);
        AddToggle(optsMenu, "Auto-pause in fullscreen apps", () => _settings.AutoPauseInGames, v => _settings.AutoPauseInGames = v);
        AddToggle(optsMenu, "Learn frequent words, emails, numbers & combos (encrypted)", () => _settings.EnablePersonalLearning, v => _settings.EnablePersonalLearning = v);
        AddToggle(optsMenu, "Learn short pasted tokens & combos (Ctrl+V)", () => _settings.LearnFromPaste, v => _settings.LearnFromPaste = v);
        var ramOnlyItem = new ToolStripMenuItem("RAM-only memory (wipe on exit, don't save to disk)")
        {
            Checked = _settings.RamOnlyPersonalMemory,
            CheckOnClick = true
        };
        ramOnlyItem.Click += (_, _) =>
        {
            _settings.RamOnlyPersonalMemory = ramOnlyItem.Checked;
            _settings.Save();
            _onRamOnlyChanged(ramOnlyItem.Checked);
        };
        optsMenu.DropDownItems.Add(ramOnlyItem);
        AddToggle(optsMenu, "Predict next word after Space", () => _settings.PredictNextWord, v => _settings.PredictNextWord = v);
        optsMenu.DropDownItems.Add(new ToolStripSeparator());
        AddToggle(optsMenu, "Add space after suggestion", () => _settings.AddSpaceAfterAccept, v => _settings.AddSpaceAfterAccept = v);
        AddToggle(optsMenu, "Tab / Shift+Tab navigates list (Enter/Space confirms)", () => _settings.TabCyclesSuggestions, v => _settings.TabCyclesSuggestions = v);
        AddToggle(optsMenu, "Ctrl+1..4 (and Alt+1..4) quick-pick", () => _settings.CtrlNumberSelects, v => _settings.CtrlNumberSelects = v);
        AddToggle(optsMenu, "Up arrow + Enter selects", () => _settings.ArrowKeysSelect, v => _settings.ArrowKeysSelect = v);

        var autoStart = new ToolStripMenuItem("Start with Windows")
        {
            Checked = AppSettings.IsAutoStartEnabled(),
            CheckOnClick = true
        };
        autoStart.Click += (_, _) => AppSettings.SetAutoStart(autoStart.Checked);
        optsMenu.DropDownItems.Add(new ToolStripSeparator());
        optsMenu.DropDownItems.Add(autoStart);
        menu.Items.Add(optsMenu);

        var winSettingsItem = new ToolStripMenuItem("Windows Typing Settings...");
        winSettingsItem.Click += (_, _) =>
        {
            Process.Start(new ProcessStartInfo("ms-settings:typing") { UseShellExecute = true });
        };
        menu.Items.Add(winSettingsItem);

        menu.Items.Add(new ToolStripSeparator());

        var editExcluded = new ToolStripMenuItem("Edit Excluded Apps...");
        editExcluded.Click += (_, _) =>
        {
            PrivacyGuard.EnsureExcludedAppsFileExists();
            Process.Start(new ProcessStartInfo(AppSettings.ExcludedAppsPath) { UseShellExecute = true });
        };
        menu.Items.Add(editExcluded);

        var openDict = new ToolStripMenuItem("Open Bundled Dictionaries Folder");
        openDict.Click += (_, _) =>
        {
            if (Directory.Exists(_bundledDictionariesDir))
                Process.Start(new ProcessStartInfo("explorer.exe", _bundledDictionariesDir) { UseShellExecute = true });
        };
        menu.Items.Add(openDict);

        var clearPersonal = new ToolStripMenuItem("Clear Personal Memory...");
        clearPersonal.Click += (_, _) =>
        {
            var res = MessageBox.Show(
                "Delete all learned words, emails, phone numbers, and phrase combos?",
                "QuickSuggest — Clear Personal Memory",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (res == DialogResult.Yes)
            {
                _onClearPersonal();
                ShowBalloon("Personal Memory Cleared", "All learned tokens and phrases were deleted.");
            }
        };
        menu.Items.Add(clearPersonal);

        var openPersonal = new ToolStripMenuItem("Open Encrypted Data Folder");
        openPersonal.Click += (_, _) =>
        {
            Directory.CreateDirectory(AppSettings.AppDataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.AppDataDir) { UseShellExecute = true });
        };
        menu.Items.Add(openPersonal);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit QuickSuggest");
        exitItem.Click += (_, _) => _onExit();
        menu.Items.Add(exitItem);

        return menu;
    }

    private void AddToggle(ToolStripMenuItem parent, string label, Func<bool> getter, Action<bool> setter)
    {
        var item = new ToolStripMenuItem(label)
        {
            Checked = getter(),
            CheckOnClick = true
        };
        item.Click += (_, _) =>
        {
            setter(item.Checked);
            _settings.Save();
            _onStateChanged();
        };
        parent.DropDownItems.Add(item);
    }

    private static Icon CreateTrayIcon(bool active)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(active ? Color.FromArgb(74, 108, 224) : Color.FromArgb(110, 114, 126));
        using var path = RoundedRect(new Rectangle(2, 4, 28, 24), 7);
        g.FillPath(bgBrush, path);

        using var font = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.White);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("Q", font, textBrush, new RectangleF(2, 4, 28, 24), sf);

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var gp = new GraphicsPath();
        gp.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        gp.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        gp.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        gp.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        gp.CloseFigure();
        return gp;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _activeIcon?.Dispose();
        _pausedIcon?.Dispose();
    }
}
