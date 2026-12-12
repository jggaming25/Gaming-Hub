using System.Net.Http;
using GamingHub.Core.Models;

namespace GamingHub.Core.Services;

/// <summary>
/// Lädt offizielle Steam-Header-Bilder als Cover für die Spielebibliothek.
/// Die Bilder werden lokal zwischengespeichert, damit sie offline und ohne
/// wiederholte Downloads angezeigt werden können.
/// </summary>
public sealed class CoverArtService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly string _coverDirectory;
    private readonly SemaphoreSlim _downloads = new(3, 3);
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);

    public CoverArtService(string dataDirectory)
    {
        _coverDirectory = Path.Combine(dataDirectory, "game-covers");
        Directory.CreateDirectory(_coverDirectory);
    }

    public string CoverDirectory => _coverDirectory;

    /// <summary>Gibt einen bereits gecachten Cover-Pfad zurück, falls vorhanden.</summary>
    public string? GetCachedPath(GameInfo game)
    {
        if (!TryGetSteamAppId(game.Id, out string appId))
            return null;

        string path = Path.Combine(_coverDirectory, appId + ".jpg");
        return File.Exists(path) && new FileInfo(path).Length > 1024 ? path : null;
    }

    /// <summary>Lädt – falls nötig – das Cover zu einem Steam-Spiel herunter.</summary>
    public async Task<string?> EnsureCoverAsync(GameInfo game, CancellationToken ct = default)
    {
        if (game.Source != GameSource.Steam || !TryGetSteamAppId(game.Id, out string appId))
            return null;

        string path = Path.Combine(_coverDirectory, appId + ".jpg");
        if (File.Exists(path) && new FileInfo(path).Length > 1024)
            return path;

        if (!_failed.Add(appId))
            return null;

        await _downloads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Mehrere Quellen, da Steam/CDN je nach Region unterschiedlich antwortet.
            string[] urls =
            {
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg",
                $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg"
            };

            foreach (string url in urls)
            {
                try
                {
                    using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                        .ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        continue;

                    byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    if (bytes.Length < 1024)
                        continue;

                    string temp = path + ".tmp";
                    await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
                    File.Move(temp, path, overwrite: true);
                    return path;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // nächste Quelle versuchen
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Cover sind optional – Fehler werden bewusst ignoriert.
        }
        finally
        {
            _downloads.Release();
            // Fehlgeschlagene Titel erst in einer neuen Sitzung erneut versuchen.
            if (!File.Exists(path))
                _failed.Add(appId);
        }

        return null;
    }

    public static bool TryGetSteamAppId(string? id, out string appId)
    {
        appId = string.Empty;
        if (string.IsNullOrWhiteSpace(id) ||
            !id.StartsWith("steam:", StringComparison.OrdinalIgnoreCase))
            return false;

        string value = id["steam:".Length..].Trim();
        if (value.Length == 0 || !value.All(char.IsDigit))
            return false;

        appId = value;
        return true;
    }
}
