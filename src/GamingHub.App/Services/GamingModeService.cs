using System.Diagnostics;
using System.Text.RegularExpressions;
using GamingHub.Core.Models;

namespace GamingHub.App.Services;

/// <summary>
/// „Gaming Mode“: Beim Spielstart werden optional Benachrichtigungen
/// unterdrückt, der Energiesparplan auf Höchstleistung gestellt und
/// konfigurierte Hintergrund-Programme beendet. Beim Beenden des letzten
/// Spiels wird alles wieder zurückgesetzt.
/// </summary>
public sealed class GamingModeService
{
    private const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private readonly object _lock = new();
    private int _activeSessions;
    private bool _active;
    private bool _activatedAutomatically;
    private string? _previousPowerPlan;

    /// <summary>Wird bei jeder Zustandsänderung ausgelöst (auch aus Hintergrundthreads).</summary>
    public event Action? Changed;

    public bool IsActive
    {
        get { lock (_lock) return _active; }
    }

    public bool IsEnabled => AppServices.Settings.Settings.GamingModeEnabled;

    public void OnGameStarted(GameInfo game)
    {
        if (game.Category != GameCategory.Game)
            return;

        bool shouldActivate = false;
        lock (_lock)
        {
            _activeSessions++;
            if (!_active &&
                AppServices.Settings.Settings.GamingModeEnabled &&
                AppServices.Settings.Settings.GamingModeAuto)
            {
                shouldActivate = true;
                _activatedAutomatically = true;
            }
        }

        if (shouldActivate)
            Activate();
    }

    public void OnGameEnded(GameInfo game)
    {
        if (game.Category != GameCategory.Game)
            return;

        bool shouldDeactivate = false;
        lock (_lock)
        {
            _activeSessions = Math.Max(0, _activeSessions - 1);
            if (_active && _activatedAutomatically && _activeSessions == 0)
                shouldDeactivate = true;
        }

        if (shouldDeactivate)
            Deactivate();
    }

    /// <summary>Manueller Schalter (z. B. aus der Spielebibliothek).</summary>
    public void Toggle()
    {
        if (IsActive)
            Deactivate();
        else
            Activate(manual: true);
    }

    /// <summary>Auf Änderungen in den Einstellungen reagieren.</summary>
    public void RefreshFromSettings()
    {
        if (!IsEnabled && IsActive)
            Deactivate();
        Changed?.Invoke();
    }

    private void Activate(bool manual = false)
    {
        var settings = AppServices.Settings.Settings;
        lock (_lock)
        {
            if (_active)
                return;
            _active = true;
            _activatedAutomatically = !manual;
            if (!manual)
                _previousPowerPlan = GetActivePowerPlan();
        }

        LogService.Info("Gaming Mode aktiviert.");

        if (settings.GamingModeMuteNotifications)
            AppServices.Notifications.Suppressed = true;

        if (settings.GamingModeHighPerformance)
            SetPowerPlan(HighPerformanceGuid);

        if (settings.GamingModeCloseBackgroundApps)
            CloseBackgroundProcesses(settings);

        Changed?.Invoke();
    }

    private void Deactivate()
    {
        var settings = AppServices.Settings.Settings;
        string? restorePlan;

        lock (_lock)
        {
            if (!_active)
                return;
            _active = false;
            _activatedAutomatically = false;
            restorePlan = _previousPowerPlan;
            _previousPowerPlan = null;
        }

        AppServices.Notifications.Suppressed = false;

        if (settings.GamingModeHighPerformance && !string.IsNullOrWhiteSpace(restorePlan))
            SetPowerPlan(restorePlan);

        LogService.Info("Gaming Mode deaktiviert.");
        Changed?.Invoke();
    }

    private static void CloseBackgroundProcesses(AppSettings settings)
    {
        var names = settings.GamingModeCloseProcesses
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => Path.GetFileNameWithoutExtension(n.Trim()))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (names.Count == 0)
            return;

        // Die eigene App und Discord (für Rich Presence) niemals unbeabsichtigt beenden.
        names.Remove("gaminghub");
        if (settings.DiscordPresenceEnabled)
            names.Remove("discord");

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId || !names.Contains(process.ProcessName))
                    continue;

                LogService.Info($"Gaming Mode beendet Hintergrundprozess {process.ProcessName} (PID {process.Id}).");
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Prozess kann bereits beendet oder geschützt sein.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static string? GetActivePowerPlan()
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg.exe", "/getactivescheme")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var process = Process.Start(psi);
            if (process is null)
                return null;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(4000);
            var match = Regex.Match(output, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SetPowerPlan(string guid)
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg.exe", $"/setactive {guid}")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var process = Process.Start(psi);
            process?.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            LogService.Warn("Energiesparplan konnte nicht umgestellt werden.", ex);
        }
    }
}
