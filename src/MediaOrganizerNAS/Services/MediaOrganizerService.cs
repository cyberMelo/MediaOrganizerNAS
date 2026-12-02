using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MediaOrganizerNAS.Models;

namespace MediaOrganizerNAS.Services;

/// <summary>
/// Motore di scansione, classificazione, deduplicazione SHA-256 e trasferimento sicuro su NAS/locale.
/// </summary>
public sealed partial class MediaOrganizerService
{
    private const int CopyBufferSize = 256 * 1024;

    private static readonly HashSet<string> IgnoredFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "desktop.ini", ".DS_Store"
    };

    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".part", ".crdownload", ".nas_tmp"
    };

    private readonly string _logsDirectory;

    public MediaOrganizerService(string? logsDirectory = null)
    {
        _logsDirectory = logsDirectory ?? new SettingsStore().LogsDirectory;
    }

    public static bool TryCheckDestinationReachable(string path, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Percorso non specificato.";
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(path);
            if (Directory.Exists(fullPath))
            {
                return true;
            }

            // Per percorsi UNC (es. \\TRUENAS\Photos), verifica che la share radice esista.
            string? root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            {
                return true;
            }

            error = $"Percorso o condivisione non raggiungibile: {path}";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public Task<OrganizerPlan> BuildPlanAsync(
        AppSettings settings,
        IProgress<OrganizerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => BuildPlanInternal(settings, progress, cancellationToken), cancellationToken);
    }

    public async Task<OrganizerSummary> ExecutePlanAsync(
        OrganizerPlan plan,
        AppSettings settings,
        IProgress<OrganizerProgress>? progress = null,
        Action<string>? logLine = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_logsDirectory);
        string logFilePath = Path.Combine(_logsDirectory, $"log_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        var logLines = new List<string>();

        void Log(string message)
        {
            string stamped = $"[{DateTime.Now:HH:mm:ss}] {message}";
            logLines.Add(stamped);
            logLine?.Invoke(stamped);
        }

        Log("Avvio elaborazione...");

        int transferred = 0;
        int duplicatesSkipped = 0;
        int duplicatesDeleted = 0;
        int errors = 0;
        int total = plan.Items.Count;
        int processed = 0;

        foreach (PlannedMediaItem item in plan.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            if (item.Action == PlannedAction.Error)
            {
                errors++;
                Log($"ERRORE {item.FileName}: {item.Reason}");
                progress?.Report(new OrganizerProgress(processed, total, item.FileName, item.Reason));
                continue;
            }

            if (item.Action == PlannedAction.SkipDuplicate)
            {
                duplicatesSkipped++;
                if (settings.DeleteSourceDuplicates && settings.Mode == TransferMode.MoveAfterVerify)
                {
                    try
                    {
                        File.Delete(item.SourcePath);
                        duplicatesDeleted++;
                        Log($"DUPLICATO rimosso dalla sorgente: {item.FileName} ({item.Reason})");
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        Log($"ERRORE rimozione duplicato {item.FileName}: {ex.Message}");
                    }
                }
                else
                {
                    Log($"DUPLICATO saltato: {item.FileName} ({item.Reason})");
                }

                progress?.Report(new OrganizerProgress(processed, total, item.FileName, "Duplicato saltato"));
                continue;
            }

            progress?.Report(new OrganizerProgress(processed, total, item.FileName, $"Trasferimento -> {item.DestinationPath}"));

            try
            {
                await TransferSingleItemAsync(item, settings, cancellationToken);
                transferred++;
                string verb = settings.Mode == TransferMode.MoveAfterVerify ? "Spostato" : "Copiato";
                Log($"{verb} [{item.CategoryLabel}]: {item.FileName} -> {item.DestinationPath}");
            }
            catch (OperationCanceledException)
            {
                Log($"Operazione annullata dall'utente durante {item.FileName}.");
                await File.WriteAllLinesAsync(logFilePath, logLines, Encoding.UTF8, CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                errors++;
                item.Action = PlannedAction.Error;
                item.Reason = ex.Message;
                Log($"ERRORE trasferimento {item.FileName}: {ex.Message}");
            }
        }

        Log($"Completato. Trasferiti: {transferred}, Duplicati saltati: {duplicatesSkipped}, Duplicati rimossi: {duplicatesDeleted}, Errori: {errors}");
        await File.WriteAllLinesAsync(logFilePath, logLines, Encoding.UTF8, CancellationToken.None);

        return new OrganizerSummary(transferred, duplicatesSkipped, duplicatesDeleted, errors, logFilePath);
    }

    private OrganizerPlan BuildPlanInternal(
        AppSettings settings,
        IProgress<OrganizerProgress>? progress,
        CancellationToken cancellationToken)
    {
        var plan = new OrganizerPlan();

        var photoExts = new HashSet<string>(settings.PhotoExtensions, StringComparer.OrdinalIgnoreCase);
        var videoExts = new HashSet<string>(settings.VideoExtensions, StringComparer.OrdinalIgnoreCase);

        var sourceFiles = new List<FileInfo>();
        foreach (string srcDir in settings.SourceDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(srcDir))
            {
                plan.Warnings.Add($"Cartella sorgente non trovata: {srcDir}");
                continue;
            }

            var option = settings.IncludeSubdirectories
                ? SearchOption.AllDirectories
                : SearchOption.TopDirectoryOnly;

            foreach (string path in Directory.EnumerateFiles(srcDir, "*", option))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fileName = Path.GetFileName(path);
                string ext = Path.GetExtension(path);

                if (IgnoredFileNames.Contains(fileName) || IgnoredExtensions.Contains(ext))
                {
                    continue;
                }

                sourceFiles.Add(new FileInfo(path));
            }
        }

        if (sourceFiles.Count == 0)
        {
            return plan;
        }

        // Verifica preventiva delle destinazioni effettivamente necessarie per i file trovati.
        var destinationIndexCache = new Dictionary<string, DestinationFolderIndex>(StringComparer.OrdinalIgnoreCase);
        var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchHashesByDestDir = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < sourceFiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileInfo file = sourceFiles[i];

            progress?.Report(new OrganizerProgress(i + 1, sourceFiles.Count, file.Name, "Analisi metadati..."));

            if (IsFileLocked(file.FullName))
            {
                plan.Items.Add(new PlannedMediaItem
                {
                    SourcePath = file.FullName,
                    FileName = file.Name,
                    SizeBytes = file.Length,
                    Category = MediaCategory.Other,
                    CaptureDate = file.LastWriteTime,
                    Action = PlannedAction.Error,
                    Reason = "File ancora in uso da un altro processo"
                });
                continue;
            }

            MediaCategory category = Classify(file.Extension, photoExts, videoExts);
            string destRoot = category switch
            {
                MediaCategory.Photo => settings.PhotosDestination,
                MediaCategory.Video => settings.VideosDestination,
                _ => settings.OthersDestination
            };

            if (!TryCheckDestinationReachable(destRoot, out string reachError))
            {
                plan.Items.Add(new PlannedMediaItem
                {
                    SourcePath = file.FullName,
                    FileName = file.Name,
                    SizeBytes = file.Length,
                    Category = category,
                    CaptureDate = file.LastWriteTime,
                    Action = PlannedAction.Error,
                    Reason = reachError
                });
                continue;
            }

            (DateTime captureDate, string dateSource) = CaptureDateReader.Read(file.FullName);
            string year = captureDate.Year.ToString("D4", CultureInfo.InvariantCulture);
            string month = captureDate.Month.ToString("D2", CultureInfo.InvariantCulture);
            string destDir = Path.Combine(destRoot, year, month);

            string targetFileName = BuildTargetFileName(file.Name, captureDate, settings.PrefixFileNameWithDate);

            var item = new PlannedMediaItem
            {
                SourcePath = file.FullName,
                FileName = file.Name,
                SizeBytes = file.Length,
                Category = category,
                CaptureDate = captureDate,
                CaptureDateSource = dateSource,
                DestinationDirectory = destDir
            };

            if (settings.SkipDuplicatesByHash)
            {
                if (!destinationIndexCache.TryGetValue(destDir, out DestinationFolderIndex? index))
                {
                    index = DestinationFolderIndex.Build(destDir);
                    destinationIndexCache[destDir] = index;
                }

                bool hasSameSizeOnDest = index.HasSize(file.Length);
                bool hasBatchHashCandidates = batchHashesByDestDir.TryGetValue(destDir, out HashSet<string>? batchHashes) && batchHashes.Count > 0;

                if (hasSameSizeOnDest || hasBatchHashCandidates)
                {
                    item.SourceHash ??= ComputeSha256(file.FullName);

                    if (hasSameSizeOnDest && index.TryFindMatchingFile(file.Length, item.SourceHash, out string existingMatch))
                    {
                        item.Action = PlannedAction.SkipDuplicate;
                        item.DestinationPath = existingMatch;
                        item.Reason = $"Identico a {Path.GetFileName(existingMatch)}";
                        plan.Items.Add(item);
                        continue;
                    }

                    if (hasBatchHashCandidates && batchHashes!.Contains(item.SourceHash))
                    {
                        item.Action = PlannedAction.SkipDuplicate;
                        item.Reason = "Duplicato presente nella stessa importazione";
                        plan.Items.Add(item);
                        continue;
                    }
                }
            }

            string uniqueDestPath = GetUniqueDestinationPath(destDir, targetFileName, reservedPaths);
            reservedPaths.Add(uniqueDestPath);

            if (settings.SkipDuplicatesByHash)
            {
                item.SourceHash ??= ComputeSha256(file.FullName);
                if (!batchHashesByDestDir.TryGetValue(destDir, out HashSet<string>? hashes))
                {
                    hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    batchHashesByDestDir[destDir] = hashes;
                }

                hashes.Add(item.SourceHash);
            }

            item.DestinationPath = uniqueDestPath;
            item.Action = PlannedAction.Transfer;
            item.Reason = settings.Mode == TransferMode.MoveAfterVerify
                ? "Sposta con verifica"
                : "Copia";

            plan.Items.Add(item);
        }

        return plan;
    }

    private static async Task TransferSingleItemAsync(
        PlannedMediaItem item,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(item.DestinationDirectory);

        // Se nel frattempo un altro processo ha creato il file, ricalcola un nome univoco.
        string finalDestPath = File.Exists(item.DestinationPath)
            ? GetUniqueDestinationPath(item.DestinationDirectory, Path.GetFileName(item.DestinationPath), new HashSet<string>())
            : item.DestinationPath;

        string tempPath = Path.Combine(
            item.DestinationDirectory,
            $".{Path.GetFileName(finalDestPath)}.{Guid.NewGuid():N}.nas_tmp");

        DateTime originalWriteTime = File.GetLastWriteTime(item.SourcePath);

        try
        {
            string sourceHash = await CopyWithHashAsync(item.SourcePath, tempPath, settings.VerifyWithSha256, cancellationToken);

            var destTempInfo = new FileInfo(tempPath);
            if (destTempInfo.Length != item.SizeBytes)
            {
                throw new IOException(
                    $"Verifica dimensione fallita per {item.FileName}: attesi {item.SizeBytes} byte, scritti {destTempInfo.Length} byte.");
            }

            if (settings.VerifyWithSha256)
            {
                string destHash = await ComputeSha256Async(tempPath, cancellationToken);
                if (!string.Equals(sourceHash, destHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Verifica SHA-256 fallita per {item.FileName}.");
                }
            }

            File.SetLastWriteTime(tempPath, originalWriteTime);
            File.Move(tempPath, finalDestPath, overwrite: false);
            item.DestinationPath = finalDestPath;

            if (settings.Mode == TransferMode.MoveAfterVerify)
            {
                File.Delete(item.SourcePath);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup del file temporaneo.
                }
            }
        }
    }

    private static async Task<string> CopyWithHashAsync(
        string sourcePath,
        string destinationTempPath,
        bool computeHash,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[CopyBufferSize];
        using var hasher = computeHash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

        await using var sourceStream = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            CopyBufferSize,
            useAsync: true);

        await using var destStream = new FileStream(
            destinationTempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            CopyBufferSize,
            useAsync: true);

        int bytesRead;
        while ((bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
        {
            await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            hasher?.AppendData(buffer.AsSpan(0, bytesRead));
        }

        await destStream.FlushAsync(cancellationToken);
        return hasher is null ? string.Empty : Convert.ToHexString(hasher.GetHashAndReset());
    }

    public static string ComputeSha256(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, cancellationToken);
        return Convert.ToHexString(hash);
    }

    public static MediaCategory Classify(
        string extension,
        ISet<string> photoExtensions,
        ISet<string> videoExtensions)
    {
        if (videoExtensions.Contains(extension))
        {
            return MediaCategory.Video;
        }

        if (photoExtensions.Contains(extension))
        {
            return MediaCategory.Photo;
        }

        return MediaCategory.Other;
    }

    public static string BuildTargetFileName(string originalName, DateTime captureDate, bool prefixWithDate)
    {
        if (!prefixWithDate || DatePrefixRegex().IsMatch(originalName))
        {
            return originalName;
        }

        return $"{captureDate:yyyyMMdd_HHmmss}_{originalName}";
    }

    public static string GetUniqueDestinationPath(
        string destinationDir,
        string fileName,
        ISet<string> reservedPaths)
    {
        string candidate = Path.Combine(destinationDir, fileName);
        if (!File.Exists(candidate) && !reservedPaths.Contains(candidate))
        {
            return candidate;
        }

        string baseName = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        int counter = 1;

        do
        {
            candidate = Path.Combine(destinationDir, $"{baseName} ({counter}){ext}");
            counter++;
        } while (File.Exists(candidate) || reservedPaths.Contains(candidate));

        return candidate;
    }

    private static bool IsFileLocked(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"^\d{8}_\d{6}_", RegexOptions.Compiled)]
    private static partial Regex DatePrefixRegex();

    private sealed class DestinationFolderIndex
    {
        private readonly Dictionary<long, List<string>> _filesBySize = [];
        private readonly Dictionary<string, string> _hashByPath = new(StringComparer.OrdinalIgnoreCase);

        public static DestinationFolderIndex Build(string directory)
        {
            var index = new DestinationFolderIndex();
            if (!Directory.Exists(directory))
            {
                return index;
            }

            foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (IgnoredExtensions.Contains(info.Extension))
                    {
                        continue;
                    }

                    if (!index._filesBySize.TryGetValue(info.Length, out List<string>? list))
                    {
                        list = [];
                        index._filesBySize[info.Length] = list;
                    }

                    list.Add(path);
                }
                catch
                {
                    // Ignora file inaccessibili su share remota durante l'indicizzazione.
                }
            }

            return index;
        }

        public bool HasSize(long sizeBytes) => _filesBySize.ContainsKey(sizeBytes);

        public bool TryFindMatchingFile(long sizeBytes, string sourceHash, out string matchedPath)
        {
            matchedPath = string.Empty;
            if (!_filesBySize.TryGetValue(sizeBytes, out List<string>? candidates))
            {
                return false;
            }

            foreach (string candidate in candidates)
            {
                if (!_hashByPath.TryGetValue(candidate, out string? existingHash))
                {
                    try
                    {
                        existingHash = ComputeSha256(candidate);
                        _hashByPath[candidate] = existingHash;
                    }
                    catch
                    {
                        continue;
                    }
                }

                if (string.Equals(existingHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                {
                    matchedPath = candidate;
                    return true;
                }
            }

            return false;
        }
    }
}
