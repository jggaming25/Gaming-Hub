using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingHub.App.Services;
using GamingHub.Core.Models;
using GamingHub.Core.Services;

namespace GamingHub.App.ViewModels;

public sealed record CategoryFilterOption(string Label, GameCategory? Category);

/// <summary>Ein Balken im Wochenbericht der Spielebibliothek.</summary>
public sealed class WeekBarItem
{
    public string DayLabel { get; init; } = string.Empty;
    public string HoursText { get; init; } = string.Empty;
    public string Tooltip { get; init; } = string.Empty;
    public double BarHeight { get; init; }
    public bool IsToday { get; init; }
}

/// <summary>Ein Laufwerks-Filter: <see cref="Label"/> wird angezeigt,
/// <see cref="Root"/> (z. B. "C:\") wird zum Vergleichen mit Installationspfaden genutzt.
/// Bei „Alle Laufwerke“ ist <see cref="Root"/> null.</summary>
public sealed class DriveFilterOption
{
    public string Label { get; init; } = string.Empty;
    public string? Root { get; init; }
    public override string ToString() => Label;
}

public partial class GamesViewModel : ViewModelBase
{
    private readonly List<GameItemViewModel> _all = new();
    private DispatcherTimer? _timer;
    private DispatcherTimer? _sessionTimer;
    private DispatcherTimer? _reportTimer;
    private bool _loadingCovers;

    public ObservableCollection<GameItemViewModel> Games { get; } = new();
    public ObservableCollection<DriveItemViewModel> Volumes { get; } = new();
    public ObservableCollection<WeekBarItem> WeekBars { get; } = new();

    public ObservableCollection<CategoryFilterOption> CategoryOptions { get; } = new()
    {
        new("Alle Kategorien", null),
        new("Spiele", GameCategory.Game),
        new("Game-Tools", GameCategory.GameTool),
        new("Kommunikation", GameCategory.Communication),
        new("Office", GameCategory.Office),
        new("Entwicklung", GameCategory.Development),
        new("Zusätzliche Inhalte", GameCategory.GameContent),
        new("Browser", GameCategory.Browser),
        new("Kreativ & Streaming", GameCategory.Creator),
        new("Antivirus", GameCategory.Antivirus),
        new("KI-Tools", GameCategory.AiTool),
        new("System & Dienstprogramme", GameCategory.SystemService),
        new("Sonstige", GameCategory.Other)
    };

    public ObservableCollection<DriveFilterOption> DriveOptions { get; } = new();

    /// <summary>Sortierung der Bibliothek – für normale Nutzer direkt in der
    /// Kopfzeile wählbar.</summary>
    public ObservableCollection<string> SortOptions { get; } = new()
    {
        "Favoriten zuerst",
        "Name (A–Z)",
        "Größe (groß zuerst)",
        "Zuletzt gespielt",
        "Kategorie",
        "Quelle"
    };

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private CategoryFilterOption _selectedCategory = null!;
    [ObservableProperty] private DriveFilterOption? _selectedDrive;
    [ObservableProperty] private string _selectedSort = "Favoriten zuerst";
    [ObservableProperty] private bool _onlyRunning;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _showHidden;
    [ObservableProperty] private string _statusText = "Bibliothek wird geladen…";
    [ObservableProperty] private string _hiddenInfoText = string.Empty;

    // Wochenbericht
    [ObservableProperty] private string _weekPlaytimeText = "0 Min";
    [ObservableProperty] private string _weekGoalText = "Kein Ziel gesetzt";
    [ObservableProperty] private string _weekGoalHint = "Lege ein Wochenziel in den Einstellungen fest.";
    [ObservableProperty] private double _weekProgressPercent;
    [ObservableProperty] private bool _hasWeekGoal;
    [ObservableProperty] private string _weekTopGameName = "Noch keine Daten";
    [ObservableProperty] private string _weekTopGameText = "Starte ein Spiel, um den Bericht zu füllen.";
    [ObservableProperty] private string _weekSummaryText = "Diese Woche";

    // Gaming Mode
    [ObservableProperty] private bool _isGamingModeActive;
    [ObservableProperty] private string _gamingModeStatusText = "Gaming Mode bereit";

    public string GamingModeToggleText => IsGamingModeActive ? "Gaming Mode beenden" : "Gaming Mode starten";
    public bool GamingModeEnabled
    {
        get => AppServices.Settings.Settings.GamingModeEnabled;
        set
        {
            if (AppServices.Settings.Settings.GamingModeEnabled == value)
                return;
            AppServices.Settings.Settings.GamingModeEnabled = value;
            AppServices.Settings.Save();
            AppServices.GamingMode.RefreshFromSettings();
            UpdateGamingModeState();
            OnPropertyChanged();
        }
    }

    partial void OnIsGamingModeActiveChanged(bool value) =>
        OnPropertyChanged(nameof(GamingModeToggleText));

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedCategoryChanged(CategoryFilterOption value) => ApplyFilter();
    partial void OnSelectedDriveChanged(DriveFilterOption? value) => ApplyFilter();
    partial void OnSelectedSortChanged(string value) => ApplyFilter();
    partial void OnOnlyRunningChanged(bool value) => ApplyFilter();
    partial void OnShowHiddenChanged(bool value) => ApplyFilter();

    public GamesViewModel()
    {
        SelectedCategory = CategoryOptions[0];
        LoadVolumes();
        StartTimer();
        StartSessionTimer();
        StartReportTimer();
        UpdateWeekReport();
        UpdateGamingModeState();

        AppServices.GamingMode.Changed += () =>
            Dispatcher.UIThread.Post(UpdateGamingModeState);

        // Bibliothek beim Start automatisch laden – Dank Cache ohne Voll-Rescan:
        // nur wenn sich echt etwas geändert hat, wird neu gescannt.
        _ = ScanAsync();
    }

    private void StartTimer()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => RefreshStates();
        _timer.Start();
    }

    /// <summary>Aktualisiert nur die Laufzeit-Anzeige der laufenden Spiele –
    /// ohne teure Prozessabfrage, damit der Timer flüssig läuft.</summary>
    private void StartSessionTimer()
    {
        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sessionTimer.Tick += (_, _) =>
        {
            foreach (var game in Games)
                game.RefreshSessionTime();
        };
        _sessionTimer.Start();
    }

    private void StartReportTimer()
    {
        _reportTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _reportTimer.Tick += (_, _) => UpdateWeekReport();
        _reportTimer.Start();
    }

    private bool _refreshingStates;
    private bool _computingSizes;

    private async void RefreshStates()
    {
        // UpdateRunningStates() liest für jeden Prozess den Pfad (MainModule) aus –
        // teuer, deshalb im Hintergrund; die UI-Aktualisierung erfolgt danach.
        if (_refreshingStates) return;
        _refreshingStates = true;
        try
        {
            await Task.Run(AppServices.Games.UpdateRunningStates);
            foreach (var g in _all)
                g.Refresh();
        }
        catch
        {
            // beim nächsten Tick erneut versuchen
        }
        finally
        {
            _refreshingStates = false;
        }
    }

    public void LoadVolumes()
    {
        Volumes.Clear();
        DriveOptions.Clear();

        var all = new DriveFilterOption { Label = "Alle Laufwerke", Root = null };
        DriveOptions.Add(all);
        foreach (var v in AppServices.DiskUsage.GetVolumes())
        {
            Volumes.Add(new DriveItemViewModel(v));
            DriveOptions.Add(new DriveFilterOption
            {
                Label = string.IsNullOrWhiteSpace(v.Label) ? v.Root : $"{v.Root} ({v.Label})",
                Root = v.Root
            });
        }

        if (SelectedDrive is null || !DriveOptions.Contains(SelectedDrive))
            SelectedDrive = all;
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        bool usedCache = AppServices.Games.HasCache;
        StatusText = usedCache ? "Prüfe, ob sich deine Bibliothek geändert hat…" : "Scanne Spielbibliotheken (Steam, Epic, Registry)…";
        try
        {
            var games = await AppServices.Games.RefreshAsync();
            _all.Clear();
            foreach (var g in games)
                _all.Add(CreateItem(g));
            ApplyFilter();
            StatusText = usedCache
                ? $"Bibliothek aus dem Cache geladen: {games.Count} Einträge (nur Änderungen werden angewendet)."
                : $"{games.Count} Einträge gefunden.";
            _ = ComputeMissingSizesAsync();
            _ = ResearchUnknownAsync();
            _ = LoadCoversAsync();
            UpdateWeekReport();
            if (games.Any(g => g.Category == GameCategory.Game))
                AppServices.Badges.Grant("bibliothekar");
        }
        catch (Exception ex)
        {
            StatusText = "Fehler beim Scannen: " + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task FullRescanAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusText = "Scanne komplett neu (ignoriert Cache)…";
        try
        {
            var games = await AppServices.Games.RefreshAsync(forceRescan: true);
            _all.Clear();
            foreach (var g in games)
                _all.Add(CreateItem(g));
            ApplyFilter();
            StatusText = $"{games.Count} Einträge gefunden (vollständiger Scan).";
            AppServices.Notifications.ShowCompleted(
                "Spielbibliothek aktualisiert",
                $"{games.Count} Einträge gefunden.");
            _ = ComputeMissingSizesAsync();
            _ = ResearchUnknownAsync();
            _ = LoadCoversAsync();
            UpdateWeekReport();
            if (games.Any(g => g.Category == GameCategory.Game))
                AppServices.Badges.Grant("bibliothekar");
        }
        catch (Exception ex)
        {
            StatusText = "Fehler beim vollständigen Scannen: " + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void ClearScan()
    {
        _all.Clear();
        Games.Clear();
        StatusText = "Scan gelöscht – klicke auf „Bibliothek scannen“, um erneut zu prüfen.";
    }

    [RelayCommand]
    private async Task LoadSizesAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusText = "Berechne Speicherplatzbelegung…";
        try
        {
            foreach (var g in _all.Where(x => x.SizeBytes == 0 && !string.IsNullOrWhiteSpace(x.Model.InstallPath)))
            {
                long size = await Task.Run(() => AppServices.DiskUsage.GetDirectorySize(g.Model.InstallPath!));
                g.SizeBytes = size;
            }
            StatusText = "Speicherplatz berechnet.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void RefreshVolumes() => LoadVolumes();

    /// <summary>Berechnet fehlende Ordnergrößen im Hintergrund, damit Karten
    /// direkt Größe und Pfad anzeigen können.</summary>
    private async Task ComputeMissingSizesAsync()
    {
        if (_computingSizes) return;
        _computingSizes = true;
        try
        {
            foreach (var g in _all.Where(x => x.SizeBytes == 0 && !string.IsNullOrWhiteSpace(x.Model.InstallPath)).ToList())
            {
                try
                {
                    g.SizeBytes = await Task.Run(() => AppServices.DiskUsage.GetDirectorySize(g.Model.InstallPath!));
                }
                catch
                {
                    // Einzelne Ordner dürfen den Rest nicht blockieren.
                }
            }
        }
        finally
        {
            _computingSizes = false;
        }
    }

    /// <summary>Lässt „Sonstige“-Einträge im Hintergrund per Web-Recherche
    /// einordnen und aktualisiert die Liste, sobald ein Spiel erkannt wurde.</summary>
    private async Task ResearchUnknownAsync()
    {
        try
        {
            int changed = await AppServices.Games.ResearchUnknownAsync();
            if (changed <= 0)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var game in _all)
                    game.Refresh();
                ApplyFilter();
                StatusText += $" · {changed} Sonstige automatisch als Spiel eingeordnet.";
            });
        }
        catch
        {
            // Ohne Internet bleibt die bisherige Einordnung bestehen.
        }
    }

    private GameItemViewModel CreateItem(GameInfo game)
    {
        var item = new GameItemViewModel(game, AppServices.Games, AppServices.Auth);
        item.HiddenChanged += ApplyFilter;
        item.FavoriteChanged += ApplyFilter;
        return item;
    }

    private void ApplyFilter()
    {
        string q = SearchText?.Trim() ?? string.Empty;
        GameCategory? category = SelectedCategory?.Category;
        string? driveRoot = SelectedDrive?.Root;
        int hiddenCount = 0;

        var filtered = new List<GameItemViewModel>();
        foreach (var g in _all)
        {
            if (g.Model.IsHidden)
            {
                hiddenCount++;
                if (!ShowHidden)
                    continue;
            }
            if (OnlyRunning && !g.IsRunning)
                continue;
            if (q.Length > 0 && !g.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            if (category is { } cat && g.Model.Category != cat)
                continue;
            if (!string.IsNullOrWhiteSpace(driveRoot) &&
                !(g.Model.InstallPath?.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase) ?? false))
                continue;
            filtered.Add(g);
        }

        IEnumerable<GameItemViewModel> sorted = SelectedSort switch
        {
            "Favoriten zuerst" => filtered
                .OrderByDescending(g => g.Model.IsFavorite)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            "Größe (groß zuerst)" => filtered.OrderByDescending(g => g.SizeBytes),
            "Zuletzt gespielt" => filtered.OrderByDescending(g => g.Model.LastPlayedUtc ?? DateTime.MinValue),
            "Kategorie" => filtered.OrderBy(g => g.CategoryDisplay, StringComparer.OrdinalIgnoreCase)
                                   .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            "Quelle" => filtered.OrderBy(g => g.SourceName, StringComparer.OrdinalIgnoreCase)
                                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            _ => filtered.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        };

        Games.Clear();
        foreach (var g in sorted)
            Games.Add(g);

        HiddenInfoText = hiddenCount == 0
            ? string.Empty
            : $"{hiddenCount} ausgeblendet";
    }

    /// <summary>Lädt fehlende Steam-Cover im Hintergrund nach.</summary>
    private async Task LoadCoversAsync()
    {
        if (_loadingCovers || AppServices.Internet.OfflineMode)
            return;

        _loadingCovers = true;
        try
        {
            var targets = _all.Where(g => g.NeedsCover).Take(250).ToList();
            if (targets.Count == 0)
                return;

            int changed = 0;
            using var gate = new SemaphoreSlim(3);
            var tasks = targets.Select(async item =>
            {
                await gate.WaitAsync();
                try
                {
                    string? path = await AppServices.Covers.EnsureCoverAsync(item.Model);
                    if (path is null)
                        return;

                    item.Model.ThumbnailPath = path;
                    Interlocked.Increment(ref changed);
                    Dispatcher.UIThread.Post(() => item.ReloadThumbnail(path));
                }
                catch
                {
                    // Einzelne Cover dürfen die Bibliothek nicht stören.
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks);
            if (changed > 0)
                AppServices.Games.SaveMetadata();
        }
        finally
        {
            _loadingCovers = false;
        }
    }

    /// <summary>Berechnet den Wochenbericht aus den täglichen Spielzeiten.</summary>
    private void UpdateWeekReport()
    {
        DateTime today = DateTime.Today;
        int daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        DateTime monday = today.AddDays(-daysSinceMonday);

        var daily = AppServices.Games.DailyPlaytime;
        var gameTotals = daily.GetGameTotals(monday, today);
        double totalSeconds = gameTotals.Values.Sum();

        var dayValues = new double[7];
        var points = daily.GetLastDays(daysSinceMonday + 1, today);
        foreach (var point in points)
        {
            int index = (point.Date.Date - monday).Days;
            if (index is >= 0 and < 7)
                dayValues[index] = point.Seconds;
        }

        double max = Math.Max(dayValues.Max(), 1);
        WeekBars.Clear();
        string[] labels = { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" };
        for (int i = 0; i < 7; i++)
        {
            double seconds = dayValues[i];
            WeekBars.Add(new WeekBarItem
            {
                DayLabel = labels[i],
                HoursText = seconds < 60 ? "–" : Format.Playtime(TimeSpan.FromSeconds(seconds)),
                Tooltip = $"{monday.AddDays(i):dd.MM.yyyy}: {Format.Playtime(TimeSpan.FromSeconds(seconds))}",
                BarHeight = seconds <= 0 ? 4 : 8 + seconds / max * 44,
                IsToday = monday.AddDays(i).Date == today
            });
        }

        WeekSummaryText = $"{monday:dd.MM.} – {monday.AddDays(6):dd.MM.}";
        WeekPlaytimeText = totalSeconds < 60 ? "0 Min" : Format.Playtime(TimeSpan.FromSeconds(totalSeconds));

        int goalMinutes = Math.Max(0, AppServices.Settings.Settings.WeeklyPlaytimeGoalMinutes);
        HasWeekGoal = goalMinutes > 0;
        if (HasWeekGoal)
        {
            double goalSeconds = goalMinutes * 60.0;
            WeekProgressPercent = Math.Clamp(totalSeconds / goalSeconds * 100, 0, 100);
            WeekGoalText = $"Ziel: {goalMinutes / 60.0:0.#} h";
            double remaining = Math.Max(0, goalSeconds - totalSeconds);
            WeekGoalHint = remaining <= 0
                ? "Wochenziel erreicht – stark!"
                : $"Noch {Format.Playtime(TimeSpan.FromSeconds(remaining))} bis zum Ziel.";
        }
        else
        {
            WeekProgressPercent = 0;
            WeekGoalText = "Kein Ziel gesetzt";
            WeekGoalHint = "Lege ein Wochenziel in den Einstellungen fest.";
        }

        var top = gameTotals.OrderByDescending(kv => kv.Value).FirstOrDefault();
        if (top.Value >= 60)
        {
            var game = _all.FirstOrDefault(g =>
                string.Equals(g.Model.Id, top.Key, StringComparison.OrdinalIgnoreCase));
            WeekTopGameName = game?.Name ?? AppServices.Games.Games
                .FirstOrDefault(g => string.Equals(g.Id, top.Key, StringComparison.OrdinalIgnoreCase))?.Name ?? top.Key;
            WeekTopGameText = Format.Playtime(TimeSpan.FromSeconds(top.Value));
        }
        else
        {
            WeekTopGameName = "Noch keine Daten";
            WeekTopGameText = "Starte ein Spiel, um den Bericht zu füllen.";
        }
    }

    private void UpdateGamingModeState()
    {
        IsGamingModeActive = AppServices.GamingMode.IsActive;
        bool enabled = AppServices.Settings.Settings.GamingModeEnabled;
        bool auto = AppServices.Settings.Settings.GamingModeAuto;

        GamingModeStatusText = IsGamingModeActive
            ? "Aktiv – Benachrichtigungen und Hintergrundlast reduziert."
            : !enabled
                ? "Ausgeschaltet – in den Einstellungen aktivieren."
                : auto
                    ? "Bereit – startet automatisch mit dem nächsten Spiel."
                    : "Bereit – manuell über den Knopf starten.";

        OnPropertyChanged(nameof(GamingModeEnabled));
        OnPropertyChanged(nameof(GamingModeToggleText));
    }

    [RelayCommand]
    private void ToggleGamingMode()
    {
        AppServices.GamingMode.Toggle();
        UpdateGamingModeState();
    }
}