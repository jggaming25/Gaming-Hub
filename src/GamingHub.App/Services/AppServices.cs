using GamingHub.Core.Services;

namespace GamingHub.App.Services;

/// <summary>
/// Simple manual composition root. Creates and shares the core services
/// for the lifetime of the application.
/// </summary>
public static class AppServices
{
    public static SettingsService Settings { get; }
    public static GameLibraryService Games { get; }
    public static DiskUsageService DiskUsage { get; }
    public static DuplicateFinderService DuplicateFinder { get; }
    public static FileDeletionService FileDeletion { get; }
    public static SystemMonitorService SystemMonitor { get; }
    public static HistoryService History { get; }
    public static InternetService Internet { get; }
    public static NetworkDiagnosticsService NetDiag { get; }
    public static RgbService Rgb { get; }
    public static CompatibilityService Compatibility { get; }
    public static WebResearchService WebResearch { get; }
    public static UpdateService Updater { get; }
    public static AuthService Auth { get; }
    public static ProfileService Profile { get; }
    public static PremiumService Premium { get; }
    public static BadgeService Badges { get; }
    public static BugService Bugs { get; }
    public static ScreenTimeService ScreenTime { get; }
    public static DuplicateProcessCleanupService DuplicateProcessCleanup { get; }
    public static CoverArtService Covers { get; }
    public static LargeFileFinderService LargeFiles { get; }
    public static HardwareHealthService HardwareHealth { get; }
    public static GamingModeService GamingMode { get; }
    public static DiscordPresenceService Discord { get; }
    public static NotificationService Notifications { get; } = new();

    public static void Shutdown()
    {
        Internet.Stop();
        History.Stop();
        ScreenTime.Stop();
        DuplicateProcessCleanup.Stop();
        Rgb.Disconnect();
        Auth.Stop();
        Discord.Shutdown();
        HardwareHealth.Dispose();
        Notifications.Shutdown();
    }

    public static void OpenBrowser(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
            {
                UseShellExecute = true,
                Verb = "open"
            });
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>Öffnet die Gmail-Weboberfläche zum Verfassen einer E-Mail.
    /// So wird nicht der Standard-Mailclient (z. B. Opera) geöffnet.</summary>
    public static void OpenEmail(string address, string subject = "", string? body = null)
    {
        string url = "https://mail.google.com/mail/?view=cm&fs=1&to=" +
                     Uri.EscapeDataString(address);
        if (!string.IsNullOrWhiteSpace(subject))
            url += "&su=" + Uri.EscapeDataString(subject);
        if (!string.IsNullOrWhiteSpace(body))
            url += "&body=" + Uri.EscapeDataString(body);
        OpenBrowser(url);
    }

    static AppServices()
    {
        Settings = new SettingsService();
        Games = new GameLibraryService(Settings.DataDirectory);
        DiskUsage = new DiskUsageService();
        DuplicateFinder = new DuplicateFinderService();
        FileDeletion = new FileDeletionService();
        SystemMonitor = new SystemMonitorService();
        History = new HistoryService();
        Internet = new InternetService();
        NetDiag = new NetworkDiagnosticsService();
        Rgb = new RgbService(Settings.DataDirectory);
        Compatibility = new CompatibilityService();
        WebResearch = new WebResearchService();
        Updater = new UpdateService();
        Auth = new AuthService(Settings.DataDirectory);
        Profile = new ProfileService();
        Badges = new BadgeService(Settings.DataDirectory);
        Badges.EvaluateAutomatic(Settings.Settings.FirstEverLaunchUtc);
        Premium = new PremiumService();
        Bugs = new BugService();
        ScreenTime = new ScreenTimeService(Settings.DataDirectory);
        DuplicateProcessCleanup = new DuplicateProcessCleanupService();
        DuplicateProcessCleanup.Message += LogService.Info;
        Covers = new CoverArtService(Settings.DataDirectory);
        LargeFiles = new LargeFileFinderService();
        HardwareHealth = new HardwareHealthService();
        GamingMode = new GamingModeService();
        Discord = new DiscordPresenceService();
        WireGameEvents();
        Internet.Start();
        ScreenTime.Start();
        DuplicateProcessCleanup.Start();
        Discord.RefreshConfiguration();
    }

    private static void WireGameEvents()
    {
        Games.SessionStarted += game =>
        {
            GamingMode.OnGameStarted(game);
            Discord.OnGameStarted(game);

            if (game.Category == GamingHub.Core.Models.GameCategory.Game &&
                Settings.Settings.GameStartToastEnabled)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    Notifications.Show("Spiel gestartet", $"{game.Name} gestartet – viel Spaß!"));
            }
        };

        Games.SessionEnded += game =>
        {
            GamingMode.OnGameEnded(game);
            Discord.OnGameEnded(game);
        };
    }
}
