using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingHub.App.Services;

namespace GamingHub.App.ViewModels;

public sealed partial class NavItem : ObservableObject
{
    public string Title { get; init; } = string.Empty;
    public string Glyph { get; init; } = string.Empty;
    public string? FlagKey { get; init; }
    public bool AdminOnly { get; init; }
    public bool PremiumOnly { get; init; }
    public ViewModelBase ViewModel { get; init; } = null!;

    [ObservableProperty] private bool _isLocked;
}

public partial class MainViewModel : ViewModelBase
{
    private readonly List<NavItem> _allNav = new();
    private NavItem? _lastSelected;
    private readonly DispatcherTimer _premiumAccessTimer;
    private readonly DispatcherTimer _updateCheckTimer;
    private bool _lastPremiumAccess;
    private bool _isCheckingForUpdates;

    /// <summary>Leichter Hintergrund-Check: alle 30 Sekunden nachsehen, ob es
    /// eine neue Version gibt. Es wird nichts heruntergeladen – die Installation
    /// startet der Nutzer direkt über den Hinweis in der Navigation.</summary>
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, bool> _flags = new()
    {
        { "games_enabled", true },
        { "cleanup_enabled", true },
        { "bugreport_enabled", true },
        { "internet_checker_enabled", true },
        { "lighting_enabled", true }
    };

    public ObservableCollection<NavItem> NavItems { get; } = new();

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private ViewModelBase? _selectedView;
    [ObservableProperty] private string _currentPageTitle = "Spiele";
    [ObservableProperty] private bool _showGamingModeActive;
    [ObservableProperty] private bool _showRunningGame;
    [ObservableProperty] private string _runningGameName = string.Empty;
    [ObservableProperty] private string _runningGameTime = string.Empty;
    private readonly DispatcherTimer _liveStatusTimer;

    public string AppName => AppInfo.AppName;
    public string Tagline => AppInfo.Tagline;
    public string VersionDisplay => AppInfo.VersionDisplay;

    public bool IsSelectedPremiumLocked => SelectedNav?.IsLocked == true;
    public string PremiumLockTitle => $"„{SelectedNav?.Title}“ ist nur mit Premium nutzbar";
    public string PremiumLockText => "Dieser Bereich steht ausschließlich Nutzern mit aktivem Premium zur Verfügung. Im Profil kannst du Premium freischalten und den Bereich sofort nutzen.";

    public bool HasUpdate => AppServices.Updater.LastCheck?.HasUpdate == true;
    public string? UpdateVersion => AppServices.Updater.LastCheck?.Version;

    [ObservableProperty] private string _updateStatusText = string.Empty;
    public bool IsInstallingUpdate { get; private set; }

    public string UpdateBannerText => HasUpdate && !RestartPending
        ? $"Update {UpdateVersion} verfügbar"
        : string.Empty;

    public string UpdateBannerHint => "Jetzt installieren – Gaming Hub startet danach neu";

    public bool ShowUpdateBanner => HasUpdate && !RestartPending && !IsInstallingUpdate;
    public bool ShowUpdateInstalling => IsInstallingUpdate;

    /// <summary>Ein Update wurde bereits installiert und wartet auf den Neustart.</summary>
    [ObservableProperty] private bool _restartPending;

    /// <summary>Popup „Update installiert – Neustart erforderlich“ im Hauptfenster.</summary>
    [ObservableProperty] private bool _showRestartPopup;

    public InternetCheckerViewModel InternetCheckerViewModel { get; }

    /// <summary>Offline-Hinweis in der Sidebar (wenn Internet weg, aber App läuft).</summary>
    public bool ShowOfflineHint => AppServices.Internet.OfflineMode;

    public string RestartBannerText => RestartPending
        ? $"Neu starten, um Version {AppServices.Updater.PendingVersion ?? UpdateVersion} zu aktivieren"
        : string.Empty;

    public bool ShowRestartBanner => RestartPending && !ShowRestartPopup && !IsInstallingUpdate;

    public string RestartPopupText => $"Das Update {AppServices.Updater.PendingVersion ?? UpdateVersion} wurde bereits installiert.\n\n" +
                                          "Für die neue Version ist ein Neustart von Gaming Hub erforderlich.\n\n" +
                                          "Möchtest du jetzt neu starten?";

    public string RestartPopupTitle => $"Update {AppServices.Updater.PendingVersion ?? UpdateVersion} installiert";

    partial void OnRestartPendingChanged(bool value)
    {
        OnPropertyChanged(nameof(UpdateBannerText));
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(RestartBannerText));
        OnPropertyChanged(nameof(ShowRestartBanner));
    }

    partial void OnShowRestartPopupChanged(bool value) => OnPropertyChanged(nameof(ShowRestartBanner));

    partial void OnUpdateStatusTextChanged(string value) => OnPropertyChanged(nameof(UpdateBannerText));

    [RelayCommand]
    private void RestartNow()
    {
        if (IsInstallingUpdate) return;
        try
        {
            AppServices.Updater.RestartToApply();
        }
        catch (Exception ex)
        {
            LogService.Error("restart-to-update", ex);
            AppServices.Notifications.Show("Neustart fehlgeschlagen",
                "Der automatische Neustart ist fehlgeschlagen. Bitte starte Gaming Hub manuell neu.");
            ShowRestartPopup = false;
        }
    }

    [RelayCommand]
    private void RestartLater() => ShowRestartPopup = false;

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (IsInstallingUpdate || !HasUpdate) return;
        IsInstallingUpdate = true;
        UpdateStatusText = $"Update {UpdateVersion} wird heruntergeladen…";
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(ShowUpdateInstalling));
        try
        {
            bool ok = await AppServices.Updater.DownloadAndRestartAsync(
                p => UpdateStatusText = $"Update wird heruntergeladen… {p}%");
            if (!ok)
            {
                UpdateStatusText = "Das Update konnte nicht installiert werden (Portable-Build?).";
                AppServices.Notifications.Show("Update fehlgeschlagen",
                    "Das Update konnte nicht automatisch installiert werden. Bitte nutze den Download auf der Website.");
                IsInstallingUpdate = false;
                NotifyUpdateStateChanged();
                OnPropertyChanged(nameof(ShowUpdateInstalling));
            }
        }
        catch (Exception ex)
        {
            LogService.Error("nav-update", ex);
            UpdateStatusText = "Beim Update ist ein Fehler aufgetreten. Details: " + LogService.LogFile;
            AppServices.Notifications.Show("Update fehlgeschlagen",
                "Der Download war nicht erfolgreich. Details stehen im Log unter Einstellungen.");
            IsInstallingUpdate = false;
            NotifyUpdateStateChanged();
            OnPropertyChanged(nameof(ShowUpdateInstalling));
        }
    }

    public MainViewModel()
    {
        var games = new GamesViewModel();
        var cleanup = new CleanupViewModel();
        var resources = new ResourcesViewModel();
        var bug = new BugReportViewModel();
        var help = new HelpViewModel();
        var profile = new ProfileViewModel();
        var settings = new SettingsViewModel();
        var internetChecker = new InternetCheckerViewModel();
        InternetCheckerViewModel = internetChecker;
        var drivers = new DriversViewModel();
        var lighting = new LightingViewModel();
        var screenTime = new ScreenTimeViewModel();
        var adminStats = new AdminStatsViewModel();

        _allNav.Add(new NavItem { Title = "Spiele", Glyph = "\uE7FC", FlagKey = "games_enabled", ViewModel = games });
        _allNav.Add(new NavItem { Title = "System-Ressourcen", Glyph = "\uE9D9", ViewModel = resources });
        _allNav.Add(new NavItem { Title = "Disk Cleanup", Glyph = "\uE74D", FlagKey = "cleanup_enabled", ViewModel = cleanup });
        _allNav.Add(new NavItem { Title = "Treiber", Glyph = "\uE90F", PremiumOnly = true, ViewModel = drivers });
        _allNav.Add(new NavItem { Title = "Bildschirmzeit", Glyph = "\uE916", ViewModel = screenTime });
        _allNav.Add(new NavItem { Title = "Internet-Checker", Glyph = "\uE727", FlagKey = "internet_checker_enabled", ViewModel = internetChecker });
        _allNav.Add(new NavItem { Title = "Beleuchtung", Glyph = "\uE7F4", PremiumOnly = true, ViewModel = lighting });
        _allNav.Add(new NavItem { Title = "Profil", Glyph = "\uE77B", ViewModel = profile });
        _allNav.Add(new NavItem { Title = "Bugreport", Glyph = "\uE7BA", FlagKey = "bugreport_enabled", ViewModel = bug });
        _allNav.Add(new NavItem { Title = "Hilfe", Glyph = "\uE897", ViewModel = help });
        _allNav.Add(new NavItem { Title = "Einstellungen", Glyph = "\uE713", ViewModel = settings });
        _allNav.Add(new NavItem { Title = "Statistik", Glyph = "\uE9D2", AdminOnly = true, ViewModel = adminStats });

        RebuildNav(_flags);
        SelectedNav = NavItems.FirstOrDefault();

        AppServices.Notifications.Activated += _ =>
        {
            // No chat tab anymore
        };

        AppServices.Profile.Changed += () => Dispatcher.UIThread.Post(() => RebuildNav(_flags));

        _premiumAccessTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _premiumAccessTimer.Tick += (_, _) =>
        {
            bool hasPremium = HasActivePremiumAccess;
            if (hasPremium == _lastPremiumAccess) return;
            RebuildNav(_flags);
        };
        _premiumAccessTimer.Start();

        // Autonomer Update-Check alle 30 Sekunden. Der Start-Check läuft bereits
        // im Splash, deshalb beginnt der Timer erst nach dem ersten Intervall.
        _updateCheckTimer = new DispatcherTimer { Interval = UpdateCheckInterval };
        _updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesInBackgroundAsync();
        _updateCheckTimer.Start();

        _liveStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _liveStatusTimer.Tick += (_, _) => UpdateLiveStatus();
        _liveStatusTimer.Start();
        UpdateLiveStatus();

        _ = LoadFlagsAsync();
    }

    private void UpdateLiveStatus()
    {
        ShowGamingModeActive = AppServices.GamingMode.IsActive;

        var running = AppServices.Games.Games
            .FirstOrDefault(g => g.IsRunning && g.Category == GamingHub.Core.Models.GameCategory.Game);
        ShowRunningGame = running is not null;
        if (running is null)
        {
            RunningGameName = string.Empty;
            RunningGameTime = string.Empty;
            return;
        }

        RunningGameName = running.Name;
        var elapsed = AppServices.Games.GetSessionDuration(running);
        if (elapsed is null)
        {
            RunningGameTime = string.Empty;
            return;
        }

        var value = elapsed.Value;
        RunningGameTime = value.TotalHours >= 1
            ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }

    private async Task CheckForUpdatesInBackgroundAsync()
    {
        if (_isCheckingForUpdates || IsInstallingUpdate || RestartPending)
            return;

        // Respektiert die Einstellung und vermeidet sinnlose Anfragen offline.
        if (!AppServices.Settings.Settings.AutoCheckUpdates || AppServices.Internet.OfflineMode)
            return;

        _isCheckingForUpdates = true;
        try
        {
            await AppServices.Updater.CheckForUpdatesAsync();
            NotifyUpdateStateChanged();
        }
        catch (Exception ex)
        {
            // Ein fehlgeschlagener Hintergrund-Check darf die App nie stören.
            LogService.Warn("Hintergrund-Update-Check fehlgeschlagen.", ex);
        }
        finally
        {
            _isCheckingForUpdates = false;
        }
    }

    private void NotifyUpdateStateChanged()
    {
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateVersion));
        OnPropertyChanged(nameof(UpdateBannerText));
        OnPropertyChanged(nameof(UpdateBannerHint));
        OnPropertyChanged(nameof(ShowUpdateBanner));
    }

    private async Task LoadFlagsAsync()
    {
        try
        {
            // For now, use default flags (all enabled)
            RebuildNav(_flags);
        }
        catch
        {
            // ignore – show all tabs on failure
        }
    }

    private void RebuildNav(Dictionary<string, bool> flags)
    {
        bool isAdmin = AppServices.Profile?.IsAdmin == true;
        bool isPremium = HasActivePremiumAccess;
        _lastPremiumAccess = isPremium;
        _lastSelected = SelectedNav;

        NavItems.Clear();
        foreach (var item in _allNav)
        {
            if (item.AdminOnly && !isAdmin)
                continue;

            item.IsLocked = item.PremiumOnly && !isPremium && !isAdmin;

            bool enabled = item.FlagKey is null
                           || isAdmin
                           || (item.FlagKey == "internet_checker_enabled" && isPremium)
                           || !flags.TryGetValue(item.FlagKey, out var v)
                           || v;
            if (enabled)
                NavItems.Add(item);
        }

        SelectedNav = _lastSelected is not null && NavItems.Contains(_lastSelected)
            ? _lastSelected
            : NavItems.FirstOrDefault();

        NotifyPremiumLockChanged();
    }

    private void NotifyPremiumLockChanged()
    {
        OnPropertyChanged(nameof(IsSelectedPremiumLocked));
        OnPropertyChanged(nameof(PremiumLockTitle));
        OnPropertyChanged(nameof(PremiumLockText));
    }

    private static bool HasActivePremiumAccess =>
        AppServices.Profile?.IsPremium == true && AppServices.Profile?.PremiumBanned != true;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        SelectedView = value?.ViewModel;
        CurrentPageTitle = value?.Title ?? string.Empty;
        NotifyPremiumLockChanged();

        if (value?.ViewModel is ResourcesViewModel res)
        {
            AppServices.SystemMonitor.RefreshActivationTime();
            res.ReloadGameNames();
        }

        if (value?.ViewModel is LightingViewModel lighting)
            lighting.Activate();

        if (value?.ViewModel is DriversViewModel drivers)
            drivers.Activate();

        if (value?.ViewModel is AdminStatsViewModel stats)
            stats.EnsureLoaded();
    }

    [RelayCommand]
    private void Navigate(NavItem? item)
    {
        if (item is not null)
            SelectedNav = item;
    }

    [RelayCommand]
    private void OpenPremium()
    {
        var profile = _allNav.FirstOrDefault(item => item.ViewModel is ProfileViewModel);
        if (profile is not null)
            SelectedNav = profile;
    }
}
