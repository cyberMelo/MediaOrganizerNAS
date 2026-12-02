using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MediaOrganizerNAS.Models;
using MediaOrganizerNAS.Services;
using Forms = System.Windows.Forms;

namespace MediaOrganizerNAS;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly SettingsStore _settingsStore = new();
    private readonly MediaOrganizerService _organizerService;
    private readonly FolderWatcherCoordinator _watcher = new();
    private readonly SemaphoreSlim _runGate = new(1, 1);

    private AppSettings _settings;
    private CancellationTokenSource? _cts;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _trayAutoWatchMenuItem;
    private List<PlannedMediaItem> _allPlanItems = [];
    private string _activeFilter = "All";
    private bool _isExplicitExit;

    public MainWindow(bool startInTray = false)
    {
        InitializeComponent();

        _organizerService = new MediaOrganizerService(_settingsStore.LogsDirectory);
        _settings = _settingsStore.Load();

        LoadSettingsIntoUi();
        SetupTrayIcon();

        _watcher.FilesSettled += OnWatcherFilesSettledAsync;
        _watcher.WatcherError += msg => Dispatcher.Invoke(() => AppendLog($"[Monitor] {msg}"));
        ApplyWatcherConfiguration();

        if (startInTray)
        {
            Hide();
            AppendLog("Avviato ridotto nella System Tray.");
        }
    }

    private void SetupTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Apri finestra", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Scansiona e trasferisci ora", null, async (_, _) => await RunAutomatedCycleAsync(showBalloon: true));

        _trayAutoWatchMenuItem = new Forms.ToolStripMenuItem("Monitoraggio automatico")
        {
            CheckOnClick = true,
            Checked = _settings.AutoWatchEnabled
        };
        _trayAutoWatchMenuItem.Click += (_, _) =>
        {
            AutoWatchCheckBox.IsChecked = _trayAutoWatchMenuItem.Checked;
            SaveSettingsFromUi();
        };
        menu.Items.Add(_trayAutoWatchMenuItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Esci", null, (_, _) => ExitApplication());

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = LoadAppTrayIcon(),
            Text = "MediaOrganizerNAS",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        UpdateFilterButtonStyles();
    }

    private static Icon LoadAppTrayIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo is not null)
            {
                return new Icon(streamInfo.Stream);
            }
        }
        catch
        {
            // Fallback all'icona di sistema se la risorsa non fosse disponibile.
        }

        return SystemIcons.Application;
    }

    private void LoadSettingsIntoUi()
    {
        SourcesListBox.Items.Clear();
        foreach (string dir in _settings.SourceDirectories)
        {
            SourcesListBox.Items.Add(dir);
        }

        IncludeSubdirsCheckBox.IsChecked = _settings.IncludeSubdirectories;
        PhotosDestTextBox.Text = _settings.PhotosDestination;
        VideosDestTextBox.Text = _settings.VideosDestination;
        OthersDestTextBox.Text = _settings.OthersDestination;

        TransferModeCombo.SelectedIndex = _settings.Mode == TransferMode.MoveAfterVerify ? 0 : 1;
        VerifyShaCheckBox.IsChecked = _settings.VerifyWithSha256;
        SkipDuplicatesCheckBox.IsChecked = _settings.SkipDuplicatesByHash;
        DeleteDupSourceCheckBox.IsChecked = _settings.DeleteSourceDuplicates;
        PrefixDateCheckBox.IsChecked = _settings.PrefixFileNameWithDate;

        AutoWatchCheckBox.IsChecked = _settings.AutoWatchEnabled;
        DebounceTextBox.Text = _settings.WatchDebounceSeconds.ToString();
        MinimizeTrayCheckBox.IsChecked = _settings.MinimizeToTray;
        StartWithWindowsCheckBox.IsChecked = _settings.StartWithWindows;

        UpdateDuplicateDeleteEnabled();
    }

    private AppSettings ReadSettingsFromUi()
    {
        int debounce = int.TryParse(DebounceTextBox.Text, out int parsed) && parsed >= 2 ? parsed : 8;
        TransferMode mode = TransferModeCombo.SelectedIndex == 0
            ? TransferMode.MoveAfterVerify
            : TransferMode.CopyOnly;

        return new AppSettings
        {
            SourceDirectories = SourcesListBox.Items.Cast<string>().ToList(),
            IncludeSubdirectories = IncludeSubdirsCheckBox.IsChecked == true,
            PhotosDestination = PhotosDestTextBox.Text.Trim(),
            VideosDestination = VideosDestTextBox.Text.Trim(),
            OthersDestination = OthersDestTextBox.Text.Trim(),
            PhotoExtensions = _settings.PhotoExtensions,
            VideoExtensions = _settings.VideoExtensions,
            Mode = mode,
            VerifyWithSha256 = VerifyShaCheckBox.IsChecked == true,
            SkipDuplicatesByHash = SkipDuplicatesCheckBox.IsChecked == true,
            DeleteSourceDuplicates = DeleteDupSourceCheckBox.IsChecked == true,
            PrefixFileNameWithDate = PrefixDateCheckBox.IsChecked == true,
            AutoWatchEnabled = AutoWatchCheckBox.IsChecked == true,
            WatchDebounceSeconds = debounce,
            MinimizeToTray = MinimizeTrayCheckBox.IsChecked == true,
            StartWithWindows = StartWithWindowsCheckBox.IsChecked == true
        };
    }

    private void SaveSettingsFromUi()
    {
        _settings = ReadSettingsFromUi();
        _settingsStore.Save(_settings);

        try
        {
            StartupManager.SetStartWithWindows(_settings.StartWithWindows);
        }
        catch (Exception ex)
        {
            AppendLog($"Avviso avvio automatico Windows: {ex.Message}");
        }

        if (_trayAutoWatchMenuItem is not null)
        {
            _trayAutoWatchMenuItem.Checked = _settings.AutoWatchEnabled;
        }

        ApplyWatcherConfiguration();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int darkMode = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));
    }

    private void ApplyWatcherConfiguration()
    {
        _watcher.Configure(
            _settings.SourceDirectories,
            _settings.IncludeSubdirectories,
            _settings.WatchDebounceSeconds,
            _settings.AutoWatchEnabled);

        UpdateWatcherStatusBadge(_settings.AutoWatchEnabled);

        AppendLog(_settings.AutoWatchEnabled
            ? $"Monitoraggio automatico attivo (debounce {_settings.WatchDebounceSeconds}s)."
            : "Monitoraggio automatico disattivato.");
    }

    private void UpdateWatcherStatusBadge(bool enabled)
    {
        if (WatcherStatusDot is null || WatcherStatusText is null)
        {
            return;
        }

        WatcherStatusDot.Fill = CreateBrush(enabled ? "#10B981" : "#64748B");
        WatcherStatusText.Foreground = CreateBrush(enabled ? "#6EE7B7" : "#94A3B8");
        WatcherStatusText.Text = enabled
            ? $"Monitoraggio attivo ({_settings.WatchDebounceSeconds}s)"
            : "Monitoraggio disattivato";
    }

    private void AutoWatchCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        SaveSettingsFromUi();
    }

    private async Task OnWatcherFilesSettledAsync()
    {
        await await Dispatcher.InvokeAsync(async () =>
        {
            AppendLog("[Monitor] Rilevati nuovi file stabili: avvio sincronizzazione automatica...");
            await RunAutomatedCycleAsync(showBalloon: true);
        });
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        await BuildPreviewAsync();
    }

    private async void RunButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteAsync(showBalloon: false);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        AppendLog("Annullamento richiesto...");
    }

    private async Task<OrganizerPlan?> BuildPreviewAsync()
    {
        if (!await _runGate.WaitAsync(0))
        {
            return null;
        }

        try
        {
            SaveSettingsFromUi();
            SetBusyState(true);
            _cts = new CancellationTokenSource();

            var progress = new Progress<OrganizerProgress>(p =>
            {
                UpdateProgress(p.Processed, p.Total, $"{p.CurrentFile} — {p.Message}");
            });

            OrganizerPlan plan = await _organizerService.BuildPlanAsync(_settings, progress, _cts.Token);

            _allPlanItems = plan.Items;
            ApplyStatsAndFilter(plan.TotalTransferBytes);
            foreach (string warning in plan.Warnings)
            {
                AppendLog($"AVVISO: {warning}");
            }

            string sizeMb = (plan.TotalTransferBytes / (1024d * 1024d)).ToString("F1");
            SummaryText.Text = $"Anteprima: {plan.TransferCount} da trasferire ({sizeMb} MB), {plan.DuplicateCount} duplicati, {plan.ErrorCount} errori.";
            AppendLog(SummaryText.Text);
            return plan;
        }
        catch (OperationCanceledException)
        {
            AppendLog("Anteprima annullata.");
            return null;
        }
        catch (Exception ex)
        {
            AppendLog($"ERRORE anteprima: {ex.Message}");
            System.Windows.MessageBox.Show(ex.Message, "Errore", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            SetBusyState(false);
            _runGate.Release();
        }
    }

    private async Task ExecuteAsync(bool showBalloon)
    {
        if (!await _runGate.WaitAsync(0))
        {
            return;
        }

        try
        {
            SaveSettingsFromUi();
            SetBusyState(true);
            _cts = new CancellationTokenSource();

            var scanProgress = new Progress<OrganizerProgress>(p =>
            {
                UpdateProgress(p.Processed, p.Total, $"Scansione: {p.CurrentFile}");
            });

            OrganizerPlan plan = await _organizerService.BuildPlanAsync(_settings, scanProgress, _cts.Token);
            _allPlanItems = plan.Items;
            ApplyStatsAndFilter(plan.TotalTransferBytes);

            foreach (string warning in plan.Warnings)
            {
                AppendLog($"AVVISO: {warning}");
            }

            if (plan.Items.Count == 0)
            {
                SummaryText.Text = "Nessun file nuovo da elaborare.";
                AppendLog(SummaryText.Text);
                return;
            }

            var execProgress = new Progress<OrganizerProgress>(p =>
            {
                UpdateProgress(p.Processed, p.Total, $"{p.CurrentFile} — {p.Message}");
            });

            OrganizerSummary summary = await _organizerService.ExecutePlanAsync(
                plan,
                _settings,
                execProgress,
                line => Dispatcher.Invoke(() => AppendLog(line)),
                _cts.Token);

            ApplyStatsAndFilter(plan.TotalTransferBytes);
            SummaryText.Text =
                $"Completato: {summary.Transferred} trasferiti, {summary.DuplicatesSkipped} duplicati saltati, {summary.Errors} errori.";

            if (showBalloon && _trayIcon is not null && (summary.Transferred > 0 || summary.Errors > 0))
            {
                _trayIcon.ShowBalloonTip(
                    4000,
                    "MediaOrganizerNAS",
                    SummaryText.Text,
                    summary.Errors > 0 ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
            }
        }
        catch (OperationCanceledException)
        {
            SummaryText.Text = "Operazione annullata.";
            AppendLog(SummaryText.Text);
        }
        catch (Exception ex)
        {
            AppendLog($"ERRORE esecuzione: {ex.Message}");
            if (!showBalloon)
            {
                System.Windows.MessageBox.Show(ex.Message, "Errore", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            SetBusyState(false);
            _runGate.Release();
        }
    }

    private Task RunAutomatedCycleAsync(bool showBalloon) => ExecuteAsync(showBalloon);

    private void AddSourceButton_Click(object sender, RoutedEventArgs e)
    {
        string? selected = BrowseFolder("Seleziona cartella sorgente");
        AddSourceDirectory(selected);
    }

    private void AddSourceDirectory(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) &&
            !SourcesListBox.Items.Cast<string>().Any(s => s.Equals(path, StringComparison.OrdinalIgnoreCase)))
        {
            SourcesListBox.Items.Add(path);
        }
        else if (!string.IsNullOrWhiteSpace(path) && !Directory.Exists(path))
        {
            AppendLog($"Percorso ignorato (non è una cartella valida): {path}");
        }
    }

    private void SourcesListBox_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void SourcesListBox_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths)
        {
            foreach (string p in paths)
            {
                AddSourceDirectory(p);
            }
        }
    }

    private void RemoveSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SourcesListBox.SelectedItem is not null)
        {
            SourcesListBox.Items.Remove(SourcesListBox.SelectedItem);
        }
    }

    private void BrowsePhotos_Click(object sender, RoutedEventArgs e)
    {
        string? folder = BrowseFolder("Seleziona cartella destinazione Foto (locale o NAS)");
        if (!string.IsNullOrWhiteSpace(folder)) PhotosDestTextBox.Text = folder;
    }

    private void BrowseVideos_Click(object sender, RoutedEventArgs e)
    {
        string? folder = BrowseFolder("Seleziona cartella destinazione Video (locale o NAS)");
        if (!string.IsNullOrWhiteSpace(folder)) VideosDestTextBox.Text = folder;
    }

    private void BrowseOthers_Click(object sender, RoutedEventArgs e)
    {
        string? folder = BrowseFolder("Seleziona cartella destinazione Altri file");
        if (!string.IsNullOrWhiteSpace(folder)) OthersDestTextBox.Text = folder;
    }

    private static string? BrowseFolder(string description)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true
        };
        return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null;
    }

    private async void CheckNasButton_Click(object sender, RoutedEventArgs e)
    {
        AppSettings current = ReadSettingsFromUi();
        NasStatusText.Text = "Verifica in corso...";
        NasStatusText.Foreground = CreateBrush("#94A3B8");

        (bool allOk, string message) = await Task.Run(() =>
        {
            var failures = new List<string>();
            foreach ((string label, string path) in new[]
                     {
                         ("Foto", current.PhotosDestination),
                         ("Video", current.VideosDestination),
                         ("Altri", current.OthersDestination)
                     })
            {
                if (!MediaOrganizerService.TryCheckDestinationReachable(path, out string err))
                {
                    failures.Add($"{label}: {err}");
                }
            }

            return failures.Count == 0
                ? (true, "Tutte le destinazioni sono raggiungibili.")
                : (false, string.Join(" | ", failures));
        });

        NasStatusText.Text = message;
        NasStatusText.Foreground = CreateBrush(allOk ? "#34D399" : "#F87171");
        AppendLog($"[Verifica NAS] {message}");
    }

    private static SolidColorBrush CreateBrush(string hex) =>
        (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        SummaryText.Text = "Impostazioni salvate.";
        AppendLog($"Impostazioni salvate in {_settingsStore.SettingsFilePath}");
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_settingsStore.LogsDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = _settingsStore.LogsDirectory,
            UseShellExecute = true
        });
    }

    private void TransferModeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateDuplicateDeleteEnabled();
    }

    private void DuplicateCheckChanged(object sender, RoutedEventArgs e)
    {
        UpdateDuplicateDeleteEnabled();
    }

    private void UpdateDuplicateDeleteEnabled()
    {
        if (DeleteDupSourceCheckBox is null || TransferModeCombo is null || SkipDuplicatesCheckBox is null)
        {
            return;
        }

        bool canDeleteDups = TransferModeCombo.SelectedIndex == 0 && SkipDuplicatesCheckBox.IsChecked == true;
        DeleteDupSourceCheckBox.IsEnabled = canDeleteDups;
        if (!canDeleteDups)
        {
            DeleteDupSourceCheckBox.IsChecked = false;
        }
    }

    private void SetBusyState(bool busy)
    {
        PreviewButton.IsEnabled = !busy;
        RunButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        if (!busy)
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void UpdateProgress(int processed, int total, string status)
    {
        ProgressBar.Maximum = Math.Max(1, total);
        ProgressBar.Value = Math.Min(processed, Math.Max(1, total));
        ProgressLabel.Text = $"{processed} / {total}";
        SummaryText.Text = status;
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        LogTextBox.Clear();
    }

    private void FilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _activeFilter = tag;
            UpdateFilterButtonStyles();
            ApplyStatsAndFilter();
        }
    }

    private void UpdateFilterButtonStyles()
    {
        var activeBg = CreateBrush("#2563EB");
        var activeBorder = CreateBrush("#3B82F6");
        var normalBg = CreateBrush("#1B273D");
        var normalBorder = CreateBrush("#293548");

        foreach (System.Windows.Controls.Button btn in new[] { FilterAllButton, FilterTransferButton, FilterDuplicatesButton, FilterErrorsButton })
        {
            bool isActive = string.Equals(btn.Tag as string, _activeFilter, StringComparison.Ordinal);
            btn.Background = isActive ? activeBg : normalBg;
            btn.BorderBrush = isActive ? activeBorder : normalBorder;
        }
    }

    private void ApplyStatsAndFilter(long? overrideTransferBytes = null)
    {
        int transferCount = _allPlanItems.Count(i => i.Action == PlannedAction.Transfer);
        int dupCount = _allPlanItems.Count(i => i.Action == PlannedAction.SkipDuplicate);
        int errCount = _allPlanItems.Count(i => i.Action == PlannedAction.Error);
        long bytes = overrideTransferBytes ?? _allPlanItems.Where(i => i.Action == PlannedAction.Transfer).Sum(i => i.SizeBytes);

        StatTransferText.Text = transferCount.ToString();
        StatSizeText.Text = $"{bytes / (1024d * 1024d):F1} MB";
        StatDuplicatesText.Text = dupCount.ToString();
        StatErrorsText.Text = errCount.ToString();

        IEnumerable<PlannedMediaItem> filtered = _activeFilter switch
        {
            "Transfer" => _allPlanItems.Where(i => i.Action == PlannedAction.Transfer),
            "Duplicate" => _allPlanItems.Where(i => i.Action == PlannedAction.SkipDuplicate),
            "Error" => _allPlanItems.Where(i => i.Action == PlannedAction.Error),
            _ => _allPlanItems
        };

        PreviewGrid.ItemsSource = filtered.ToList();
    }

    private void AppendLog(string line)
    {
        if (LogTextBox.Text.Length > 0)
        {
            LogTextBox.AppendText(Environment.NewLine);
        }

        LogTextBox.AppendText(line);
        LogTextBox.ScrollToEnd();
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExplicitExit && MinimizeTrayCheckBox.IsChecked == true)
        {
            e.Cancel = true;
            SaveSettingsFromUi();
            Hide();
            _trayIcon?.ShowBalloonTip(2000, "MediaOrganizerNAS", "L'app resta attiva nella System Tray.", Forms.ToolTipIcon.Info);
            return;
        }

        CleanupResources();
        base.OnClosing(e);
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        SaveSettingsFromUi();
        CleanupResources();
        System.Windows.Application.Current.Shutdown();
    }

    private void CleanupResources()
    {
        _cts?.Cancel();
        _watcher.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }
}
