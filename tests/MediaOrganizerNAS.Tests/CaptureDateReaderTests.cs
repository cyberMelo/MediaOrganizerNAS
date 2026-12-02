using System.Buffers.Binary;
using System.IO;
using System.Text;
using MediaOrganizerNAS.Services;

namespace MediaOrganizerNAS.Tests;

public sealed class CaptureDateReaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "MediaOrganizerTests_" + Guid.NewGuid().ToString("N"));

    public CaptureDateReaderTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Read_JpegWithExifDateTimeOriginal_ReturnsExifDate()
    {
        string path = Path.Combine(_tempDir, "sample.jpg");
        byte[] jpeg = BuildMinimalJpegWithExif("2024:08:15 14:32:10");
        File.WriteAllBytes(path, jpeg);
        File.SetLastWriteTime(path, new DateTime(2026, 1, 1));

        (DateTime date, string source) = CaptureDateReader.Read(path);

        Assert.Equal("EXIF", source);
        Assert.Equal(new DateTime(2024, 8, 15, 14, 32, 10), date);
    }

    [Fact]
    public void Read_Mp4WithMvhdCreationTime_ReturnsQuickTimeDate()
    {
        string path = Path.Combine(_tempDir, "clip.mp4");
        var expectedUtc = new DateTime(2023, 7, 20, 18, 45, 0, DateTimeKind.Utc);
        byte[] mp4 = BuildMinimalMp4WithMvhd(expectedUtc);
        File.WriteAllBytes(path, mp4);
        File.SetLastWriteTime(path, new DateTime(2026, 1, 1));

        (DateTime date, string source) = CaptureDateReader.Read(path);

        Assert.Equal("QuickTime mvhd", source);
        Assert.Equal(expectedUtc.ToLocalTime(), date);
    }

    [Fact]
    public void Read_PlainFileWithoutMetadata_FallsBackToLastWriteTime()
    {
        string path = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(path, "hello");
        var expected = new DateTime(2025, 3, 10, 9, 15, 0);
        File.SetLastWriteTime(path, expected);

        (DateTime date, string source) = CaptureDateReader.Read(path);

        Assert.Equal("LastWriteTime", source);
        Assert.Equal(expected, date);
    }

    private static byte[] BuildMinimalJpegWithExif(string dateTimeOriginal)
    {
        // Costruisce TIFF little-endian: header(8) + IFD0(18) + ExifIFD(18) + string(20)
        byte[] dateBytes = Encoding.ASCII.GetBytes(dateTimeOriginal + "\0");
        const uint ifd0Offset = 8;
        const uint exifIfdOffset = 8 + 2 + 12 + 4; // 26
        const uint stringOffset = 26 + 2 + 12 + 4; // 44

        var tiff = new byte[stringOffset + dateBytes.Length];
        tiff[0] = (byte)'I';
        tiff[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4, 4), ifd0Offset);

        // IFD0: 1 entry -> 0x8769 (ExifIFD pointer)
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan((int)ifd0Offset, 2), 1);
        int e0 = (int)ifd0Offset + 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(e0, 2), 0x8769);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(e0 + 2, 2), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(e0 + 4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(e0 + 8, 4), exifIfdOffset);

        // ExifIFD: 1 entry -> 0x9003 (DateTimeOriginal)
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan((int)exifIfdOffset, 2), 1);
        int e1 = (int)exifIfdOffset + 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(e1, 2), 0x9003);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(e1 + 2, 2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(e1 + 4, 4), (uint)dateBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(e1 + 8, 4), stringOffset);

        dateBytes.CopyTo(tiff, (int)stringOffset);

        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8, 0xFF, 0xE1]);
        ushort segmentLength = (ushort)(2 + 6 + tiff.Length);
        Span<byte> lenBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lenBuf, segmentLength);
        ms.Write(lenBuf);
        ms.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
        ms.Write(tiff);
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    private static byte[] BuildMinimalMp4WithMvhd(DateTime creationUtc)
    {
        var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        uint seconds = (uint)(creationUtc - epoch).TotalSeconds;

        // mvhd version 0: 8 header + 4 version/flags + 4 creation + 4 mod = 20 bytes
        byte[] mvhd = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(0, 4), (uint)mvhd.Length);
        Encoding.ASCII.GetBytes("mvhd").CopyTo(mvhd, 4);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12, 4), seconds);

        // moov box wrapping mvhd
        byte[] moov = new byte[8 + mvhd.Length];
        BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(0, 4), (uint)moov.Length);
        Encoding.ASCII.GetBytes("moov").CopyTo(moov, 4);
        mvhd.CopyTo(moov, 8);
        return moov;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
