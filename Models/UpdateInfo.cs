namespace HadIsland.Models;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Error
}

public sealed class UpdateInfo
{
    public long ReleaseId { get; init; }
    public string VersionTag { get; init; } = string.Empty;
    public Version ParsedVersion { get; init; } = new(1, 0, 0, 0);
    public string ReleaseNotes { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public string ReleasePageUrl { get; init; } = string.Empty;
    public string AssetFileName { get; init; } = string.Empty;
    public string AssetStamp { get; init; } = string.Empty;
    public long AssetSizeBytes { get; init; }

    public string SizeLabel
    {
        get
        {
            if (AssetSizeBytes <= 0) return string.Empty;
            double mb = AssetSizeBytes / (1024.0 * 1024.0);
            return mb >= 1.0 ? $"{mb:0.#} MB" : $"{AssetSizeBytes / 1024.0:0} KB";
        }
    }
}

public sealed class UpdateCheckResult
{
    public UpdateCheckStatus Status { get; init; }
    public UpdateInfo? Update { get; init; }
    public string Message { get; init; } = string.Empty;
}
