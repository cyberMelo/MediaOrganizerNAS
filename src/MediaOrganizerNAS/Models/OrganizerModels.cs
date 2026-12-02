namespace MediaOrganizerNAS.Models;

public enum MediaCategory
{
    Photo,
    Video,
    Other
}

public enum PlannedAction
{
    Transfer,
    SkipDuplicate,
    Error
}

/// <summary>
/// Singolo file analizzato con destinazione proposta e azione prevista.
/// </summary>
public sealed class PlannedMediaItem
{
    public required string SourcePath { get; init; }
    public required string FileName { get; init; }
    public long SizeBytes { get; init; }
    public MediaCategory Category { get; init; }
    public DateTime CaptureDate { get; init; }
    public string CaptureDateSource { get; init; } = "LastWriteTime";
    public string DestinationDirectory { get; init; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public PlannedAction Action { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? SourceHash { get; set; }

    public string CategoryLabel => Category switch
    {
        MediaCategory.Photo => "Foto",
        MediaCategory.Video => "Video",
        _ => "Altro"
    };

    public string ActionLabel => Action switch
    {
        PlannedAction.Transfer => "Trasferisci",
        PlannedAction.SkipDuplicate => "Duplicato (salta)",
        PlannedAction.Error => "Errore",
        _ => Action.ToString()
    };
}

/// <summary>
/// Piano completo generato dalla scansione prima dell'esecuzione.
/// </summary>
public sealed class OrganizerPlan
{
    public List<PlannedMediaItem> Items { get; } = [];
    public List<string> Warnings { get; } = [];

    public int TransferCount => Items.Count(i => i.Action == PlannedAction.Transfer);
    public int DuplicateCount => Items.Count(i => i.Action == PlannedAction.SkipDuplicate);
    public int ErrorCount => Items.Count(i => i.Action == PlannedAction.Error);
    public long TotalTransferBytes => Items.Where(i => i.Action == PlannedAction.Transfer).Sum(i => i.SizeBytes);
}

public sealed record OrganizerProgress(
    int Processed,
    int Total,
    string CurrentFile,
    string Message);

public sealed record OrganizerSummary(
    int Transferred,
    int DuplicatesSkipped,
    int DuplicatesDeletedFromSource,
    int Errors,
    string LogFilePath);
