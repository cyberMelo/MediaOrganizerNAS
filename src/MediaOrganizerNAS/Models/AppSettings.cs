namespace MediaOrganizerNAS.Models;

/// <summary>
/// Definisce come gestire i file sorgente dopo il trasferimento a destinazione.
/// </summary>
public enum TransferMode
{
    MoveAfterVerify,
    CopyOnly
}

/// <summary>
/// Configurazione persistente dell'applicazione.
/// </summary>
public sealed class AppSettings
{
    public List<string> SourceDirectories { get; set; } = [@"C:\Camera"];
    public bool IncludeSubdirectories { get; set; } = true;

    public string PhotosDestination { get; set; } = @"\\TRUENAS\Photos";
    public string VideosDestination { get; set; } = @"\\TRUENAS\Video";
    public string OthersDestination { get; set; } = @"\\TRUENAS\Altri";

    public List<string> PhotoExtensions { get; set; } =
        [".heic", ".jpg", ".jpeg", ".png", ".webp", ".dng"];

    public List<string> VideoExtensions { get; set; } =
        [".mp4", ".mov", ".avi", ".mkv", ".3gp", ".m4v"];

    public TransferMode Mode { get; set; } = TransferMode.MoveAfterVerify;
    public bool VerifyWithSha256 { get; set; } = true;
    public bool SkipDuplicatesByHash { get; set; } = true;
    public bool DeleteSourceDuplicates { get; set; } = false;
    public bool PrefixFileNameWithDate { get; set; } = false;

    public bool AutoWatchEnabled { get; set; } = false;
    public int WatchDebounceSeconds { get; set; } = 8;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
}
