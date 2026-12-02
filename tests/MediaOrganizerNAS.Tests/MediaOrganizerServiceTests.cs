using System.IO;
using MediaOrganizerNAS.Models;
using MediaOrganizerNAS.Services;

namespace MediaOrganizerNAS.Tests;

public sealed class MediaOrganizerServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MediaOrgSvcTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _sourceDir;
    private readonly string _photosDir;
    private readonly string _videosDir;
    private readonly string _othersDir;
    private readonly string _logsDir;

    public MediaOrganizerServiceTests()
    {
        _sourceDir = Path.Combine(_root, "Camera");
        _photosDir = Path.Combine(_root, "NAS", "Photos");
        _videosDir = Path.Combine(_root, "NAS", "Video");
        _othersDir = Path.Combine(_root, "NAS", "Altri");
        _logsDir = Path.Combine(_root, "Logs");

        Directory.CreateDirectory(_sourceDir);
        Directory.CreateDirectory(_photosDir);
        Directory.CreateDirectory(_videosDir);
        Directory.CreateDirectory(_othersDir);
    }

    [Fact]
    public async Task BuildPlanAsync_DoesNotMutateFilesystem_AndClassifiesCorrectly()
    {
        string photo = Path.Combine(_sourceDir, "Nested", "IMG_01.jpg");
        string video = Path.Combine(_sourceDir, "VID_01.mp4");
        string other = Path.Combine(_sourceDir, "DOC_01.pdf");

        Directory.CreateDirectory(Path.GetDirectoryName(photo)!);
        await File.WriteAllBytesAsync(photo, [1, 2, 3]);
        await File.WriteAllBytesAsync(video, [4, 5, 6]);
        await File.WriteAllBytesAsync(other, [7, 8, 9]);

        var dt = new DateTime(2025, 11, 5, 10, 0, 0);
        File.SetLastWriteTime(photo, dt);
        File.SetLastWriteTime(video, dt);
        File.SetLastWriteTime(other, dt);

        var settings = CreateSettings();
        var service = new MediaOrganizerService(_logsDir);

        OrganizerPlan plan = await service.BuildPlanAsync(settings);

        Assert.Equal(3, plan.TransferCount);
        Assert.Contains(plan.Items, i => i.Category == MediaCategory.Photo && i.DestinationPath == Path.Combine(_photosDir, "2025", "11", "IMG_01.jpg"));
        Assert.Contains(plan.Items, i => i.Category == MediaCategory.Video && i.DestinationPath == Path.Combine(_videosDir, "2025", "11", "VID_01.mp4"));
        Assert.Contains(plan.Items, i => i.Category == MediaCategory.Other && i.DestinationPath == Path.Combine(_othersDir, "2025", "11", "DOC_01.pdf"));

        // Dry-run non deve spostare né creare cartelle destinazione.
        Assert.True(File.Exists(photo));
        Assert.False(Directory.Exists(Path.Combine(_photosDir, "2025")));
    }

    [Fact]
    public async Task ExecutePlanAsync_SkipsExactDuplicateBySha256_AndRenamesDifferentContent()
    {
        var dt = new DateTime(2025, 6, 12, 12, 0, 0);
        string existingDir = Path.Combine(_photosDir, "2025", "06");
        Directory.CreateDirectory(existingDir);

        byte[] sameBytes = [10, 20, 30, 40];
        byte[] differentBytes = [99, 98, 97, 96];

        await File.WriteAllBytesAsync(Path.Combine(existingDir, "IMG_100.jpg"), sameBytes);
        await File.WriteAllBytesAsync(Path.Combine(existingDir, "IMG_200.jpg"), sameBytes);

        string dupSource = Path.Combine(_sourceDir, "IMG_100.jpg");
        string diffSource = Path.Combine(_sourceDir, "IMG_200.jpg");
        await File.WriteAllBytesAsync(dupSource, sameBytes);
        await File.WriteAllBytesAsync(diffSource, differentBytes);
        File.SetLastWriteTime(dupSource, dt);
        File.SetLastWriteTime(diffSource, dt);

        var settings = CreateSettings();
        var service = new MediaOrganizerService(_logsDir);

        OrganizerPlan plan = await service.BuildPlanAsync(settings);
        OrganizerSummary summary = await service.ExecutePlanAsync(plan, settings);

        Assert.Equal(1, summary.Transferred);
        Assert.Equal(1, summary.DuplicatesSkipped);
        Assert.Equal(0, summary.Errors);

        // Il duplicato resta intatto senza creare "IMG_100 (1).jpg".
        Assert.False(File.Exists(Path.Combine(existingDir, "IMG_100 (1).jpg")));
        Assert.True(File.Exists(dupSource));

        // Il file con stesso nome ma contenuto diverso riceve suffisso (1) e la sorgente viene spostata.
        string renamedDest = Path.Combine(existingDir, "IMG_200 (1).jpg");
        Assert.True(File.Exists(renamedDest));
        Assert.Equal(differentBytes, await File.ReadAllBytesAsync(renamedDest));
        Assert.False(File.Exists(diffSource));
        Assert.True(File.Exists(summary.LogFilePath));
    }

    [Fact]
    public async Task ExecutePlanAsync_CopyOnlyMode_KeepsSourceFile()
    {
        string sourceFile = Path.Combine(_sourceDir, "IMG_COPY.jpg");
        await File.WriteAllBytesAsync(sourceFile, [5, 6, 7, 8]);
        File.SetLastWriteTime(sourceFile, new DateTime(2025, 4, 2));

        AppSettings settings = CreateSettings();
        settings.Mode = TransferMode.CopyOnly;
        settings.PrefixFileNameWithDate = true;

        var service = new MediaOrganizerService(_logsDir);
        OrganizerPlan plan = await service.BuildPlanAsync(settings);
        OrganizerSummary summary = await service.ExecutePlanAsync(plan, settings);

        Assert.Equal(1, summary.Transferred);
        Assert.True(File.Exists(sourceFile));
        Assert.True(File.Exists(Path.Combine(_photosDir, "2025", "04", "20250402_000000_IMG_COPY.jpg")));
    }

    private AppSettings CreateSettings() => new()
    {
        SourceDirectories = [_sourceDir],
        IncludeSubdirectories = true,
        PhotosDestination = _photosDir,
        VideosDestination = _videosDir,
        OthersDestination = _othersDir,
        Mode = TransferMode.MoveAfterVerify,
        VerifyWithSha256 = true,
        SkipDuplicatesByHash = true,
        DeleteSourceDuplicates = false
    };

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
