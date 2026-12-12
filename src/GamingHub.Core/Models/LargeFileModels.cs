namespace GamingHub.Core.Models;

/// <summary>Eine große, alte Datei aus dem Cleanup-Scan.</summary>
public sealed class LargeFileItem
{
    public string Path { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public DateTime LastAccessUtc { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
    public string DirectoryName => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
}

public sealed class LargeFileScanOptions
{
    public List<string> Roots { get; set; } = new();
    public long MinSizeBytes { get; set; } = 500L * 1024 * 1024;
    public int MinAgeDays { get; set; } = 180;
    public int MaxResults { get; set; } = 250;
}

public sealed class LargeFileScanProgress
{
    public string Phase { get; set; } = string.Empty;
    public long FilesInspected { get; set; }
    public int Matches { get; set; }
    public long MatchedBytes { get; set; }
}
