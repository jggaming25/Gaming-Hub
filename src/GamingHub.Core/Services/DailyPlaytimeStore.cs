using System.Globalization;
using System.Text.Json;

namespace GamingHub.Core.Services;

/// <summary>Ein Tageswert für das Spielzeit-Diagramm.</summary>
public sealed record DailyPlaytimePoint(DateTime Date, double Seconds);

/// <summary>
/// Speichert die Spielzeit zusätzlich pro Kalendertag. Der normale
/// <see cref="PlaytimeStore"/> bleibt die kumulierte Gesamtanzeige; dieser
/// Speicher ermöglicht Wochenberichte und Tagesdiagramme.
/// </summary>
public sealed class DailyPlaytimeStore
{
    private const int RetentionDays = 120;
    private static readonly string[] DateFormats = { "yyyy-MM-dd" };

    private readonly string _path;
    private readonly object _lock = new();
    private Dictionary<string, Dictionary<string, double>> _days = new(StringComparer.Ordinal);

    public DailyPlaytimeStore(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, "playtime-daily.json");
        Load();
    }

    public void AddSeconds(string gameId, double seconds, DateTime utc)
    {
        if (seconds <= 0 || string.IsNullOrWhiteSpace(gameId))
            return;

        string day = utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_lock)
        {
            if (!_days.TryGetValue(day, out var games))
            {
                games = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                _days[day] = games;
            }

            games.TryGetValue(gameId, out double current);
            games[gameId] = current + seconds;
        }
    }

    /// <summary>Summe aller Spiele zwischen zwei lokalen Kalendertagen (inklusive).</summary>
    public double GetTotalSeconds(DateTime fromLocalDate, DateTime toLocalDate)
    {
        lock (_lock)
        {
            double total = 0;
            foreach (var (day, games) in _days)
            {
                if (!TryParseDay(day, out var date) || date < fromLocalDate.Date || date > toLocalDate.Date)
                    continue;
                total += games.Values.Sum();
            }
            return total;
        }
    }

    /// <summary>Spielzeit je Spiel-ID im angegebenen Zeitraum.</summary>
    public Dictionary<string, double> GetGameTotals(DateTime fromLocalDate, DateTime toLocalDate)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var (day, games) in _days)
            {
                if (!TryParseDay(day, out var date) || date < fromLocalDate.Date || date > toLocalDate.Date)
                    continue;

                foreach (var (id, seconds) in games)
                {
                    result.TryGetValue(id, out double current);
                    result[id] = current + seconds;
                }
            }
        }
        return result;
    }

    /// <summary>Die letzten Tage inklusive heute, aufsteigend sortiert.</summary>
    public IReadOnlyList<DailyPlaytimePoint> GetLastDays(int days, DateTime? todayLocal = null)
    {
        days = Math.Clamp(days, 1, 31);
        var today = (todayLocal ?? DateTime.Now).Date;
        var result = new List<DailyPlaytimePoint>(days);

        lock (_lock)
        {
            for (int i = days - 1; i >= 0; i--)
            {
                var date = today.AddDays(-i);
                string key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                double seconds = _days.TryGetValue(key, out var games) ? games.Values.Sum() : 0;
                result.Add(new DailyPlaytimePoint(date, seconds));
            }
        }

        return result;
    }

    public void Save()
    {
        try
        {
            lock (_lock)
            {
                Prune();
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var json = JsonSerializer.Serialize(_days, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_path, json);
            }
        }
        catch
        {
            // Persistenzfehler dürfen die App nicht stören.
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(
                File.ReadAllText(_path));
            if (data is null)
                return;

            lock (_lock)
            {
                _days = new Dictionary<string, Dictionary<string, double>>(
                    data.Where(kv => TryParseDay(kv.Key, out _)),
                    StringComparer.Ordinal);
                foreach (var key in _days.Keys.ToList())
                {
                    _days[key] = new Dictionary<string, double>(
                        _days[key], StringComparer.OrdinalIgnoreCase);
                }
                Prune();
            }
        }
        catch
        {
            _days = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.Now.Date.AddDays(-RetentionDays);
        foreach (var key in _days.Keys.ToList())
        {
            if (!TryParseDay(key, out var date) || date < cutoff)
                _days.Remove(key);
        }
    }

    private static bool TryParseDay(string? value, out DateTime date)
    {
        date = default;
        return !string.IsNullOrWhiteSpace(value) &&
               DateTime.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture,
                   DateTimeStyles.None, out date);
    }
}
