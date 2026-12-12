namespace GamingHub.Core.Models;

public sealed class AppSettings
{
    /// <summary>Ob der Haftungsausschluss bereits akzeptiert wurde.</summary>
    public bool HasAcceptedDisclaimer { get; set; }

    /// <summary>App-Version, in der der Haftungsausschluss zuletzt akzeptiert
    /// wurde. Nach einem Update muss neu eingewilligt werden (Lesezeit-Gate).</summary>
    public string? ConsentVersion { get; set; }

    public DateTime FirstRunUtc { get; set; } = DateTime.UtcNow;

    /// <summary>ISO date of the very first program start. Used for early-bird badges.</summary>
    public DateTime? FirstEverLaunchUtc { get; set; }

    public string ThemeVariant { get; set; } = "Dark";
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoInstallUpdates { get; set; } = true;

    /// <summary>Ob der Autostart (Standard: aktiv) bereits einmal eingerichtet
    /// wurde. null = noch nie gesetzt (Erststart → automatisch aktivieren).</summary>
    public bool? AutostartConfigured { get; set; }

    public bool DesktopNotificationsEnabled { get; set; } = true;
    public bool NotificationSoundEnabled { get; set; } = true;

    public List<string> CleanupScanPaths { get; set; } = new();
    public long CleanupMinFileSizeBytes { get; set; } = 1024 * 1024; // 1 MB
    public bool UseRecycleBin { get; set; } = true;

    public string? SupabaseUrl { get; set; }
    public string? SupabaseAnonKey { get; set; }

    // ---------------- Spiele & Spielzeit ----------------

    /// <summary>Wochenziel in Minuten (0 = kein Ziel).</summary>
    public int WeeklyPlaytimeGoalMinutes { get; set; } = 600;

    /// <summary>Toast anzeigen, wenn ein Spiel startet.</summary>
    public bool GameStartToastEnabled { get; set; } = true;

    /// <summary>Laufzeit des aktuellen Spiels auf der Spielkarte anzeigen.</summary>
    public bool ShowSessionTimer { get; set; } = true;

    // ---------------- Gaming Mode ----------------

    /// <summary>Gaming Mode grundsätzlich erlauben (Schalter in der Bibliothek).</summary>
    public bool GamingModeEnabled { get; set; }

    /// <summary>Gaming Mode automatisch beim Spielstart aktivieren.</summary>
    public bool GamingModeAuto { get; set; } = true;

    /// <summary>Während des Gaming Mode Desktop-Benachrichtigungen unterdrücken.</summary>
    public bool GamingModeMuteNotifications { get; set; } = true;

    /// <summary>Energiesparplan „Höchstleistung“ aktivieren.</summary>
    public bool GamingModeHighPerformance { get; set; } = true;

    /// <summary>Hintergrund-Programme beim Spielstart beenden.</summary>
    public bool GamingModeCloseBackgroundApps { get; set; }

    /// <summary>Prozessnamen (ohne .exe), die der Gaming Mode beenden soll.</summary>
    public List<string> GamingModeCloseProcesses { get; set; } = new() { "chrome", "msedge", "spotify" };

    // ---------------- Discord Rich Presence ----------------

    public bool DiscordPresenceEnabled { get; set; }

    /// <summary>Client-ID der Discord-Anwendung für Rich Presence.</summary>
    public string? DiscordClientId { get; set; }

    // ---------------- RGB Vendor Process Handling ----------------

    /// <summary>Ob automatisch bei erkannten Hersteller‑Programmen
    /// geschlossen werden soll, ohne Nachfrage.</summary>
    public bool RgbVendorCloseProcesses { get; set; } = true;

    /// <summary>Prozess‑Names (ohne .exe), die beim Finden automatisch geschlossen werden.</summary>
    public List<string> RgbVendorProcessesToClose { get; set; } = new()
    {
        "icue", "corairservice", "armourycrate", "armourycratesvc",
        "mysticlight", "razer", "lgd", "lghub", "steelseriesgg",
        "steelservice", "signalrgb"
    };

    // ---------------- Disk Cleanup: große Dateien ----------------

    public long LargeFileMinSizeBytes { get; set; } = 500L * 1024 * 1024;
    public int LargeFileMinAgeDays { get; set; } = 180;
}
