using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickSuggest.Core;

namespace QuickSuggest.UI;

public partial class LanguageManagerWindow : Window
{
    private readonly AppSettings _settings;
    private readonly LanguageEngine _engine;
    private readonly Action _onDatasetsChanged;

    private bool _showingCatalog;
    private readonly HashSet<string> _downloadingIds = new(StringComparer.OrdinalIgnoreCase);

    private static readonly SolidColorBrush CardBg = new(System.Windows.Media.Color.FromRgb(40, 42, 50));
    private static readonly SolidColorBrush CardBorder = new(System.Windows.Media.Color.FromRgb(58, 61, 74));
    private static readonly SolidColorBrush BadgeBg = new(System.Windows.Media.Color.FromRgb(50, 54, 68));
    private static readonly SolidColorBrush DialectBadgeBg = new(System.Windows.Media.Color.FromRgb(48, 62, 102));
    private static readonly SolidColorBrush InstalledBadgeBg = new(System.Windows.Media.Color.FromRgb(34, 78, 56));
    private static readonly SolidColorBrush PrimaryFg = new(System.Windows.Media.Color.FromRgb(242, 243, 248));
    private static readonly SolidColorBrush MutedFg = new(System.Windows.Media.Color.FromRgb(154, 160, 178));
    private static readonly SolidColorBrush SectionHeaderFg = new(System.Windows.Media.Color.FromRgb(138, 168, 255));

    public LanguageManagerWindow(AppSettings settings, LanguageEngine engine, Action onDatasetsChanged)
    {
        InitializeComponent();
        _settings = settings;
        _engine = engine;
        _onDatasetsChanged = onDatasetsChanged;

        CatalogTabBtn.Content = $"Download Catalog ({LanguageCatalog.Entries.Count})";
        RenderList();
    }

    public void RenderList()
    {
        var installed = _engine.DiscoveredDatasets;
        InstalledTabBtn.Content = $"Installed ({installed.Count})";

        InstalledTabBtn.Style = (Style)FindResource(_showingCatalog ? "TabBtnInactive" : "TabBtnActive");
        CatalogTabBtn.Style = (Style)FindResource(_showingCatalog ? "TabBtnActive" : "TabBtnInactive");

        string query = SearchBox.Text.Trim();
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        DatasetsListPanel.Children.Clear();

        if (_showingCatalog)
            RenderCatalogView(installed, query);
        else
            RenderInstalledView(installed, query);
    }

    private void RenderInstalledView(IReadOnlyList<DatasetDescriptor> datasets, string query)
    {
        var filtered = datasets
            .Where(d => string.IsNullOrEmpty(query)
                || d.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || d.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || d.Script.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
            // Keep Arabic & dialects right at the top!
            .OrderBy(d => d.BaseLangCode.Equals("ar", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(d => d.BaseLangCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.IsDialectSupplement ? 1 : 0)
            .ThenBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (filtered.Count == 0)
        {
            DatasetsListPanel.Children.Add(new TextBlock
            {
                Text = datasets.Count == 0
                    ? "No language datasets installed yet. Switch to 'Download Catalog' above to install Arabic, dialects, or world languages in 1 click."
                    : $"No installed datasets match '{query}'. Switch to 'Download Catalog' to download it!",
                Foreground = MutedFg,
                FontSize = 13,
                Margin = new Thickness(14, 18, 14, 18),
                TextWrapping = TextWrapping.Wrap
            });
            StatusLabel.Text = $"{datasets.Count} installed";
            return;
        }

        int enabledCount = datasets.Count(d => _settings.IsDatasetEnabled(d.Id));
        foreach (var ds in filtered)
        {
            bool enabled = _settings.IsDatasetEnabled(ds.Id);

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new System.Windows.Controls.CheckBox
            {
                IsChecked = enabled,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var captured = ds;
            cb.Checked += (_, _) => ToggleDataset(captured, true);
            cb.Unchecked += (_, _) => ToggleDataset(captured, false);
            Grid.SetColumn(cb, 0);
            rowGrid.Children.Add(cb);

            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = ds.DisplayName,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryFg,
                VerticalAlignment = VerticalAlignment.Center
            });

            titleRow.Children.Add(CreatePillBadge(
                ds.IsDialectSupplement ? "Dialect" : "Language",
                ds.IsDialectSupplement ? DialectBadgeBg : BadgeBg));

            if (LanguageEngine.IsRtlScript(ds.Script))
                titleRow.Children.Add(CreatePillBadge("RTL", BadgeBg));

            infoStack.Children.Add(titleRow);
            infoStack.Children.Add(new TextBlock
            {
                Text = $"{ds.WordCount:N0} words  •  {ds.Script} script  •  {Path.GetFileName(ds.FilePath)}",
                FontSize = 11.5,
                Foreground = MutedFg,
                Margin = new Thickness(0, 3, 0, 0)
            });

            Grid.SetColumn(infoStack, 1);
            rowGrid.Children.Add(infoStack);

            var removeBtn = new System.Windows.Controls.Button
            {
                Content = "Remove",
                Style = (Style)FindResource("DangerBtn"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            removeBtn.Click += (_, _) => RemoveDataset(captured);
            Grid.SetColumn(removeBtn, 2);
            rowGrid.Children.Add(removeBtn);

            DatasetsListPanel.Children.Add(CreateCard(rowGrid));
        }

        StatusLabel.Text = $"{enabledCount} of {datasets.Count} active";
    }

    private void RenderCatalogView(IReadOnlyList<DatasetDescriptor> installed, string query)
    {
        var installedById = installed.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

        var filtered = LanguageCatalog.Entries
            .Where(e => string.IsNullOrEmpty(query)
                || e.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (filtered.Count == 0)
        {
            DatasetsListPanel.Children.Add(new TextBlock
            {
                Text = $"No catalog entries match '{query}'. You can still import any custom .txt wordlist with '+ Import Local .txt...'.",
                Foreground = MutedFg,
                FontSize = 13,
                Margin = new Thickness(14, 18, 14, 18),
                TextWrapping = TextWrapping.Wrap
            });
            StatusLabel.Text = "0 matches";
            return;
        }

        string? lastCategory = null;
        foreach (var entry in filtered)
        {
            if (entry.Category != lastCategory)
            {
                lastCategory = entry.Category;
                DatasetsListPanel.Children.Add(new TextBlock
                {
                    Text = lastCategory.ToUpperInvariant(),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = SectionHeaderFg,
                    Margin = new Thickness(8, lastCategory == "Arabic & Dialects" ? 6 : 14, 8, 4)
                });
            }

            bool isInstalled = installedById.TryGetValue(entry.Id, out var installedDs);
            bool isDownloading = _downloadingIds.Contains(entry.Id);

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryFg,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (entry.IsDialect)
                titleRow.Children.Add(CreatePillBadge("Dialect", DialectBadgeBg));
            if (entry.IsRtl)
                titleRow.Children.Add(CreatePillBadge("RTL", BadgeBg));
            if (isInstalled)
                titleRow.Children.Add(CreatePillBadge("Installed", InstalledBadgeBg));

            infoStack.Children.Add(titleRow);
            infoStack.Children.Add(new TextBlock
            {
                Text = $"ID: {entry.Id}  •  Open-source: {entry.SourceLabel}",
                FontSize = 11.5,
                Foreground = MutedFg,
                Margin = new Thickness(0, 3, 0, 0)
            });

            Grid.SetColumn(infoStack, 0);
            rowGrid.Children.Add(infoStack);

            var actionPanel = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var capturedEntry = entry;
            if (isDownloading)
            {
                actionPanel.Children.Add(new System.Windows.Controls.Button
                {
                    Content = "Downloading...",
                    Style = (Style)FindResource("SecondaryBtn"),
                    IsEnabled = false
                });
            }
            else if (isInstalled)
            {
                var removeBtn = new System.Windows.Controls.Button
                {
                    Content = "Remove",
                    Style = (Style)FindResource("DangerBtn")
                };
                var capturedDs = installedDs;
                removeBtn.Click += (_, _) => RemoveDataset(capturedDs);
                actionPanel.Children.Add(removeBtn);
            }
            else
            {
                var installBtn = new System.Windows.Controls.Button
                {
                    Content = "Download & Install",
                    Style = (Style)FindResource("PrimaryBtn")
                };
                installBtn.Click += (_, _) => DownloadCatalogEntry(capturedEntry);
                actionPanel.Children.Add(installBtn);
            }

            Grid.SetColumn(actionPanel, 1);
            rowGrid.Children.Add(actionPanel);

            DatasetsListPanel.Children.Add(CreateCard(rowGrid));
        }

        StatusLabel.Text = $"{filtered.Count} in catalog • {installed.Count} installed";
    }

    private static Border CreateCard(UIElement child)
    {
        return new Border
        {
            Child = child,
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(4)
        };
    }

    private static Border CreatePillBadge(string text, SolidColorBrush bg)
    {
        return new Border
        {
            Background = bg,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(215, 222, 238))
            }
        };
    }

    private async void DownloadCatalogEntry(CatalogEntry entry)
    {
        if (!_downloadingIds.Add(entry.Id))
            return;

        StatusLabel.Text = $"Downloading {entry.Id}...";
        RenderList();

        var (ok, wordCount, err) = await LanguageCatalog.DownloadAndInstallAsync(entry, _settings, _engine);
        _downloadingIds.Remove(entry.Id);

        if (!ok)
        {
            System.Windows.MessageBox.Show(this, $"Failed to install '{entry.DisplayName}':\n\n{err}", "Download Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusLabel.Text = "Download failed";
        }
        else
        {
            StatusLabel.Text = $"Installed {entry.Id} ({wordCount:N0} words)";
        }

        RenderList();
        _onDatasetsChanged();
    }

    private void ToggleDataset(DatasetDescriptor ds, bool enabled)
    {
        _settings.SetDatasetEnabled(ds.Id, enabled);
        _settings.Save();
        StatusLabel.Text = "Reloading...";

        Task.Run(() =>
        {
            _engine.ReloadDatasets(_settings);
            Dispatcher.BeginInvoke(() =>
            {
                RenderList();
                _onDatasetsChanged();
            });
        });
    }

    private void RemoveDataset(DatasetDescriptor ds)
    {
        var result = System.Windows.MessageBox.Show(
            this,
            $"Remove '{ds.DisplayName}' ({Path.GetFileName(ds.FilePath)})?\n\nYou can re-download it anytime from the Download Catalog tab.",
            "Remove Language / Dialect",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
            return;

        StatusLabel.Text = "Removing...";
        Task.Run(() =>
        {
            bool ok = _engine.RemoveDataset(ds, _settings, out string err);
            Dispatcher.BeginInvoke(() =>
            {
                if (!ok)
                    System.Windows.MessageBox.Show(this, err, "Remove Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                RenderList();
                _onDatasetsChanged();
            });
        });
    }

    private void OnInstalledTabClick(object sender, RoutedEventArgs e)
    {
        _showingCatalog = false;
        RenderList();
    }

    private void OnCatalogTabClick(object sender, RoutedEventArgs e)
    {
        _showingCatalog = true;
        RenderList();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        RenderList();
    }

    private void OnAddDatasetClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Language or Dialect Wordlist (.txt)",
            Filter = "Wordlist text files (*.txt)|*.txt|All files (*.*)|*.*",
            Multiselect = false
        };

        if (dlg.ShowDialog(this) != true)
            return;

        string suggestedId = LanguageEngine.SuggestDatasetIdFromFilename(dlg.FileName);
        string? chosenId = PromptForDatasetId(dlg.FileName, suggestedId);
        if (string.IsNullOrWhiteSpace(chosenId))
            return;

        StatusLabel.Text = "Importing...";
        Task.Run(() =>
        {
            bool ok = _engine.ImportDataset(dlg.FileName, chosenId, _settings, out string err);
            Dispatcher.BeginInvoke(() =>
            {
                if (!ok)
                    System.Windows.MessageBox.Show(this, err, "Import Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                RenderList();
                _onDatasetsChanged();
            });
        });
    }

    private string? PromptForDatasetId(string sourcePath, string defaultId)
    {
        var prompt = new Window
        {
            Title = "Set Language / Dialect ID",
            Width = 440,
            Height = 230,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(27, 28, 32)),
            Foreground = PrimaryFg,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI")
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = $"Importing: {Path.GetFileName(sourcePath)}",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13.5,
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Enter a base language code (e.g. fr, es, tr, fa) or dialect code (e.g. ar_egyptian, de_austrian):",
            Foreground = MutedFg,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var box = new System.Windows.Controls.TextBox
        {
            Text = defaultId,
            FontSize = 14,
            Padding = new Thickness(8, 5, 8, 5),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 42, 50)),
            Foreground = PrimaryFg,
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(74, 108, 224)),
            CaretBrush = PrimaryFg
        };
        box.SelectAll();
        root.Children.Add(box);

        var btnRow = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };

        string? result = null;
        var cancelBtn = new System.Windows.Controls.Button
        {
            Content = "Cancel",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        var okBtn = new System.Windows.Controls.Button
        {
            Content = "Import",
            Style = (Style)FindResource("PrimaryBtn"),
            IsDefault = true
        };
        okBtn.Click += (_, _) =>
        {
            result = box.Text;
            prompt.DialogResult = true;
            prompt.Close();
        };

        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(okBtn);
        root.Children.Add(btnRow);

        prompt.Content = root;
        prompt.Loaded += (_, _) => box.Focus();

        return prompt.ShowDialog() == true ? result : null;
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.UserDictionariesDir);
        Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.UserDictionariesDir) { UseShellExecute = true });
    }

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        StatusLabel.Text = "Reloading...";
        Task.Run(() =>
        {
            _engine.ReloadDatasets(_settings);
            Dispatcher.BeginInvoke(() =>
            {
                RenderList();
                _onDatasetsChanged();
            });
        });
    }
}
