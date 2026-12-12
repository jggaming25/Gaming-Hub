using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using GamingHub.Core.Models;

namespace GamingHub.App.Services;

/// <summary>Minimaler Discord-RPC-Client (IPC über Named Pipes), ohne externe Bibliothek.</summary>
internal sealed class DiscordRpcClient : IDisposable
{
    private NamedPipeClientStream? _pipe;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _readCts = new();

    public bool IsConnected => _pipe?.IsConnected == true;

    public async Task<bool> ConnectAsync(string clientId, CancellationToken ct)
    {
        Disconnect();

        for (int i = 0; i < 10; i++)
        {
            ct.ThrowIfCancellationRequested();
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}",
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(250);
                await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
                _pipe = pipe;
                _ = Task.Run(() => ReadLoopAsync(pipe, _readCts.Token));

                string handshake = JsonSerializer.Serialize(new
                {
                    v = 1,
                    client_id = clientId
                });
                await WriteFrameAsync(0, handshake, ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                pipe?.Dispose();
            }
            catch
            {
                pipe?.Dispose();
            }
        }

        return false;
    }

    public Task SetActivityAsync(string details, string state, DateTime startedUtc, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(new
        {
            cmd = "SET_ACTIVITY",
            args = new
            {
                pid = Environment.ProcessId,
                activity = new
                {
                    details,
                    state,
                    timestamps = new
                    {
                        start = new DateTimeOffset(startedUtc.ToUniversalTime()).ToUnixTimeMilliseconds()
                    }
                }
            },
            nonce = Guid.NewGuid().ToString("N")
        });
        return WriteFrameAsync(1, json, ct);
    }

    public Task ClearActivityAsync(CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(new
        {
            cmd = "SET_ACTIVITY",
            args = new
            {
                pid = Environment.ProcessId,
                activity = (object?)null
            },
            nonce = Guid.NewGuid().ToString("N")
        });
        return WriteFrameAsync(1, json, ct);
    }

    private async Task WriteFrameAsync(int opcode, string json, CancellationToken ct)
    {
        if (_pipe is not { IsConnected: true })
            return;

        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[8 + payload.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0, 4), opcode);
        BitConverter.TryWriteBytes(frame.AsSpan(4, 4), payload.Length);
        payload.CopyTo(frame, 8);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pipe is not { IsConnected: true })
                return;
            await _pipe.WriteAsync(frame, ct).ConfigureAwait(false);
            await _pipe.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        byte[] header = new byte[8];
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                await pipe.ReadExactlyAsync(header, ct).ConfigureAwait(false);
                int opcode = BitConverter.ToInt32(header, 0);
                int length = BitConverter.ToInt32(header, 4);
                if (length <= 0 || length > 4 * 1024 * 1024)
                    break;
                byte[] payload = new byte[length];
                await pipe.ReadExactlyAsync(payload, ct).ConfigureAwait(false);

                // Discord schickt gelegentlich einen Ping (opcode 3) – mit Pong (4) antworten.
                if (opcode == 3)
                    await WriteFrameAsync(4, Encoding.UTF8.GetString(payload), ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // Verbindung beendet.
        }
    }

    private void Disconnect()
    {
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
    }

    public void Dispose()
    {
        try { _readCts.Cancel(); } catch { }
        Disconnect();
        _writeLock.Dispose();
    }
}

/// <summary>
/// Zeigt das aktuell laufende Spiel in Discord als Rich Presence an.
/// Benötigt eine Discord-Anwendungs-ID in den Einstellungen; der Discord-Client
/// muss auf dem PC laufen.
/// </summary>
public sealed class DiscordPresenceService : IDisposable
{
    private readonly object _lock = new();
    private readonly DiscordRpcClient _rpc = new();
    private readonly System.Threading.Timer _timer;
    private readonly SemaphoreSlim _updateLock = new(1, 1);

    private string? _clientId;
    private bool _enabled;
    private bool _connected;
    private string? _currentGameId;
    private string _currentGameName = string.Empty;
    private DateTime _startedUtc;
    private string _lastStateText = string.Empty;
    private DateTime _lastConnectAttempt = DateTime.MinValue;
    private string _statusText = "Deaktiviert.";

    public event Action? Changed;

    public string StatusText
    {
        get { lock (_lock) return _statusText; }
    }

    public DiscordPresenceService()
    {
        _timer = new System.Threading.Timer(_ => _ = TickAsync(), null,
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));
    }

    public void OnGameStarted(GameInfo game)
    {
        if (game.Category != GameCategory.Game)
            return;

        lock (_lock)
        {
            _currentGameId = game.Id;
            _currentGameName = game.Name;
            _startedUtc = DateTime.UtcNow;
            _lastStateText = string.Empty;
        }

        _ = UpdatePresenceAsync(force: true);
    }

    public void OnGameEnded(GameInfo game)
    {
        lock (_lock)
        {
            if (!string.Equals(_currentGameId, game.Id, StringComparison.OrdinalIgnoreCase))
                return;
            _currentGameId = null;
            _currentGameName = string.Empty;
            _lastStateText = string.Empty;
        }

        _ = ClearPresenceAsync();
    }

    /// <summary>Wird aufgerufen, wenn sich Einstellungen geändert haben.</summary>
    public void RefreshConfiguration()
    {
        var settings = AppServices.Settings.Settings;
        bool enabled = settings.DiscordPresenceEnabled;
        string? id = string.IsNullOrWhiteSpace(settings.DiscordClientId)
            ? null
            : settings.DiscordClientId!.Trim();
        string? userId = settings.DiscordUserId;

        bool reconnect;
        lock (_lock)
        {
            bool wasEnabled = _enabled;
            string? previousId = _clientId;
            _enabled = enabled;
            _clientId = id;
            reconnect = !wasEnabled && enabled || !string.Equals(previousId, id, StringComparison.Ordinal);
            _statusText = !enabled
                ? "Deaktiviert."
                : id is null
                    ? "App-ID fehlt – trage unten die Client-ID deiner Discord-Anwendung ein."
                    : userId is not null
                        ? _connected
                            ? "Verbunden – Rich Presence ist aktiv."
                            : "Bereit – verbindet sich beim nächsten Spielstart mit Discord."
                        : "Verbunden – Rich Presence aktiv (User-ID optional)";
        }

        if (!enabled || id is null)
        {
            _ = ClearPresenceAsync();
        }
        else if (reconnect)
        {
            _ = ConnectAndUpdateAsync();
        }

        Changed?.Invoke();
    }

    private async Task TickAsync()
    {
        try
        {
            var settings = AppServices.Settings.Settings;
            if (!settings.DiscordPresenceEnabled || string.IsNullOrWhiteSpace(settings.DiscordClientId))
                return;

            EnsureCurrentGame();

            lock (_lock)
            {
                if (_currentGameId is not null && _connected)
                {
                    string state = BuildStateText();
                    if (string.Equals(state, _lastStateText, StringComparison.Ordinal))
                        return;
                }
            }

            await UpdatePresenceAsync().ConfigureAwait(false);
        }
        catch
        {
            // Hintergrunddienst – Fehler nie nach außen tragen.
        }
    }

    private void EnsureCurrentGame()
    {
        lock (_lock)
        {
            if (_currentGameId is not null)
                return;

            var game = AppServices.Games.Games
                .FirstOrDefault(g => g.IsRunning && g.Category == GameCategory.Game);
            if (game is null)
                return;

            _currentGameId = game.Id;
            _currentGameName = game.Name;
            _startedUtc = DateTime.UtcNow;
            _lastStateText = string.Empty;
        }
    }

    private async Task UpdatePresenceAsync(bool force = false)
    {
        await _updateLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var settings = AppServices.Settings.Settings;
            if (!settings.DiscordPresenceEnabled || string.IsNullOrWhiteSpace(settings.DiscordClientId))
                return;

            string gameName;
            DateTime started;
            lock (_lock)
            {
                if (_currentGameId is null)
                    return;
                gameName = _currentGameName;
                started = _startedUtc;
            }

            if (!_rpc.IsConnected)
            {
                lock (_lock)
                {
                    if ((DateTime.UtcNow - _lastConnectAttempt).TotalSeconds < 30)
                        return;
                    _lastConnectAttempt = DateTime.UtcNow;
                }

                bool ok = await _rpc.ConnectAsync(settings.DiscordClientId!.Trim(), CancellationToken.None)
                    .ConfigureAwait(false);
                lock (_lock)
                {
                    _connected = ok;
                    _statusText = ok
                        ? "Verbunden – Rich Presence ist aktiv."
                        : "Discord nicht gefunden – läuft der Discord-Client?";
                }
                Changed?.Invoke();
                if (!ok)
                    return;
            }

            string state = BuildStateText();
            string userRef = settings.DiscordUserId;
            string details = userRef is not null
                ? $"Spielt {gameName} (via Gaming Hub, {userRef})"
                : $"Spielt {gameName}";
            await _rpc.SetActivityAsync(details, state, started, CancellationToken.None)
                .ConfigureAwait(false);
            lock (_lock)
            {
                _lastStateText = state;
                _statusText = $"Zeigt „{gameName}“ in Discord an.";
            }
            Changed?.Invoke();
        }
        catch
        {
            lock (_lock)
            {
                _connected = false;
                _statusText = "Verbindung zu Discord fehlgeschlagen.";
            }
            Changed?.Invoke();
        }
        finally
        {
            _updateLock.Release();
        }
    }

    private async Task ClearPresenceAsync()
    {
        try
        {
            if (_rpc.IsConnected)
                await _rpc.ClearActivityAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // ignorieren
        }

        lock (_lock)
        {
            if (!_enabled || _clientId is null)
                _statusText = "Deaktiviert.";
            else if (_connected)
                _statusText = "Bereit – verbindet sich beim nächsten Spielstart mit Discord.";
            _lastStateText = string.Empty;
        }
        Changed?.Invoke();
    }

    private async Task ConnectAndUpdateAsync()
    {
        await UpdatePresenceAsync(force: true).ConfigureAwait(false);
    }

    private string BuildStateText()
    {
        DateTime started;
        lock (_lock) started = _startedUtc;
        int minutes = Math.Max(0, (int)(DateTime.UtcNow - started).TotalMinutes);
        return minutes <= 0 ? "Gerade gestartet" : $"Seit {minutes} min";
    }

    public void Shutdown()
    {
        try { _rpc.ClearActivityAsync(CancellationToken.None).Wait(500); } catch { }
        try { _timer.Dispose(); } catch { }
        _rpc.Dispose();
        _updateLock.Dispose();
    }

    public void Dispose() => Shutdown();
}
