using GamingHub.Core.Models;

namespace GamingHub.Core.Services;

/// <summary>
/// Sucht große, länger nicht geänderte Dateien in ausgewählten Ordnern.
/// Systemordner werden grundsätzlich übersprungen, damit der Scan nicht
/// versehentlich Windows-Dateien als „aufräumbar“ vorschlägt.
/// </summary>
public sealed class LargeFileFinderService
{
    private static readonly string[] ExcludedSegments =
    {
        "\\windows\\",
        "\\windows",
        "\\$recycle.bin",
        "\\system volume information",
        "\\program files\\windowsapps",
        "\\recovery\\",
        "\\perflogs\\",
        "\\appdata\\local\\temp\\"
    };

    public Task<List<LargeFileItem>> FindAsync(
        LargeFileScanOptions options,
        IProgress<LargeFileScanProgress>? progress,
        CancellationToken ct = default)
    {
        return Task.Run(() => FindCore(options, progress, ct), ct);
    }

    private static List<LargeFileItem> FindCore(
        LargeFileScanOptions options,
        IProgress<LargeFileScanProgress>? progress,
        CancellationToken ct)
    {
        var result = new List<LargeFileItem>();
        long inspected = 0;
        long matchedBytes = 0;
        DateTime cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, options.MinAgeDays));

        var enumeration = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        foreach (string root in options.Roots.Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new LargeFileScanProgress
            {
                Phase = $"Durchsuche {root}",
                FilesInspected = inspected,
                Matches = result.Count,
                MatchedBytes = matchedBytes
            });

            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*", enumeration))
                {
                    ct.ThrowIfCancellationRequested();
                    inspected++;

                    if (inspected % 250 == 0)
                    {
                        progress?.Report(new LargeFileScanProgress
                        {
                            Phase = $"Durchsuche {Path.GetFileName(root.TrimEnd('\\'))}",
                            FilesInspected = inspected,
                            Matches = result.Count,
                            MatchedBytes = matchedBytes
                        });
                    }

                    if (IsExcluded(file))
                        continue;

                    FileInfo info;
                    try
                    {
                        info = new FileInfo(file);
                        if (!info.Exists || info.Length < options.MinSizeBytes)
                            continue;
                    }
                    catch
                    {
                        continue;
                    }

                    if (info.LastWriteTimeUtc > cutoff)
                        continue;

                    result.Add(new LargeFileItem
                    {
                        Path = info.FullName,
                        Size = info.Length,
                        LastWriteUtc = info.LastWriteTimeUtc,
                        LastAccessUtc = info.LastAccessTimeUtc
                    });
                    matchedBytes += info.Length;

                    if (result.Count >= options.MaxResults)
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ein nicht lesbarer Ordner darf den gesamten Scan nicht abbrechen.
            }

            if (result.Count >= options.MaxResults)
                break;
        }

        progress?.Report(new LargeFileScanProgress
        {
            Phase = "Sortiere Ergebnisse",
            FilesInspected = inspected,
            Matches = result.Count,
            MatchedBytes = matchedBytes
        });

        return result
            .OrderByDescending(f => f.Size)
            .ThenBy(f => f.LastWriteUtc)
            .ToList();
    }

    private static bool IsExcluded(string path)
    {
        string normalized = "\\" + path.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        foreach (string segment in ExcludedSegments)
        {
            if (normalized.Contains(segment, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
