using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;

namespace MediaOrganizerNAS.Services;

/// <summary>
/// Estrae la data di scatto o creazione dai metadati di foto e video,
/// con fallback sicuro a LastWriteTime del file.
/// </summary>
public static class CaptureDateReader
{
    private static readonly DateTime QuickTimeEpochUtc = new(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MinValidDate = new(1990, 1, 1);

    private static readonly HashSet<string> JpegExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg"
    };

    private static readonly HashSet<string> IsoBmffVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".3gp"
    };

    public static (DateTime Date, string Source) Read(string filePath)
    {
        var info = new FileInfo(filePath);
        string ext = info.Extension;

        try
        {
            if (JpegExtensions.Contains(ext) && TryReadJpegExifDate(filePath, out DateTime jpegDate))
            {
                return (jpegDate, "EXIF");
            }

            if (IsoBmffVideoExtensions.Contains(ext) && TryReadQuickTimeCreationDate(filePath, out DateTime videoDate))
            {
                return (videoDate, "QuickTime mvhd");
            }

            if (TryReadWicDateTaken(filePath, out DateTime wicDate))
            {
                return (wicDate, "WIC Metadata");
            }
        }
        catch
        {
            // Qualsiasi file malformato o privo di codec ricade su LastWriteTime.
        }

        return (info.LastWriteTime, "LastWriteTime");
    }

    public static bool TryReadJpegExifDate(string filePath, out DateTime date)
    {
        date = default;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs);

        if (fs.Length < 4 || br.ReadByte() != 0xFF || br.ReadByte() != 0xD8)
        {
            return false;
        }

        while (fs.Position + 4 <= fs.Length)
        {
            byte prefix = br.ReadByte();
            if (prefix != 0xFF)
            {
                break;
            }

            byte marker = br.ReadByte();
            while (marker == 0xFF && fs.Position < fs.Length)
            {
                marker = br.ReadByte();
            }

            // Start of Scan o End of Image: i metadati precedono sempre lo stream immagine.
            if (marker == 0xDA || marker == 0xD9)
            {
                break;
            }

            if (fs.Position + 2 > fs.Length)
            {
                break;
            }

            ushort segmentLength = ReadUInt16BigEndian(br);
            if (segmentLength < 2 || fs.Position + segmentLength - 2 > fs.Length)
            {
                break;
            }

            long nextSegment = fs.Position + segmentLength - 2;
            if (marker == 0xE1 && segmentLength >= 8)
            {
                byte[] header = br.ReadBytes(6);
                if (header.Length == 6 &&
                    header[0] == (byte)'E' && header[1] == (byte)'x' && header[2] == (byte)'i' &&
                    header[3] == (byte)'f' && header[4] == 0 && header[5] == 0)
                {
                    byte[] tiffBytes = br.ReadBytes(segmentLength - 8);
                    if (TryParseTiffExifDate(tiffBytes, out date))
                    {
                        return true;
                    }
                }
            }

            fs.Position = nextSegment;
        }

        return false;
    }

    public static bool TryReadQuickTimeCreationDate(string filePath, out DateTime date)
    {
        date = default;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return TryFindAtomAndReadMvhd(fs, 0, fs.Length, depth: 0, out date);
    }

    private static bool TryFindAtomAndReadMvhd(
        Stream stream,
        long start,
        long end,
        int depth,
        out DateTime date)
    {
        date = default;
        if (depth > 4)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];
        long pos = start;

        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (stream.Read(header) != 8)
            {
                break;
            }

            long boxSize = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            string boxType = Encoding.ASCII.GetString(header[4..8]);
            long payloadStart = pos + 8;

            if (boxSize == 1)
            {
                if (stream.Read(extSize) != 8)
                {
                    break;
                }

                ulong largeSize = BinaryPrimitives.ReadUInt64BigEndian(extSize);
                if (largeSize < 16 || largeSize > long.MaxValue)
                {
                    break;
                }

                boxSize = (long)largeSize;
                payloadStart = pos + 16;
            }
            else if (boxSize == 0)
            {
                boxSize = end - pos;
            }

            if (boxSize < 8 || pos + boxSize > end)
            {
                break;
            }

            long boxEnd = pos + boxSize;

            if (boxType == "moov")
            {
                if (TryFindAtomAndReadMvhd(stream, payloadStart, boxEnd, depth + 1, out date))
                {
                    return true;
                }
            }
            else if (boxType == "mvhd" && boxEnd - payloadStart >= 12)
            {
                stream.Position = payloadStart;
                int version = stream.ReadByte();
                stream.Seek(3, SeekOrigin.Current); // flags

                ulong secondsSince1904;
                if (version == 0)
                {
                    Span<byte> buf = stackalloc byte[4];
                    if (stream.Read(buf) != 4)
                    {
                        return false;
                    }

                    secondsSince1904 = BinaryPrimitives.ReadUInt32BigEndian(buf);
                }
                else if (version == 1 && boxEnd - payloadStart >= 20)
                {
                    Span<byte> buf = stackalloc byte[8];
                    if (stream.Read(buf) != 8)
                    {
                        return false;
                    }

                    secondsSince1904 = BinaryPrimitives.ReadUInt64BigEndian(buf);
                }
                else
                {
                    return false;
                }

                if (secondsSince1904 > 0 && secondsSince1904 < 10_000_000_000UL)
                {
                    DateTime candidate = QuickTimeEpochUtc.AddSeconds(secondsSince1904).ToLocalTime();
                    if (IsPlausibleDate(candidate))
                    {
                        date = candidate;
                        return true;
                    }
                }

                return false;
            }

            pos = boxEnd;
        }

        return false;
    }

    private static bool TryParseTiffExifDate(ReadOnlySpan<byte> tiff, out DateTime date)
    {
        date = default;
        if (tiff.Length < 8)
        {
            return false;
        }

        bool littleEndian = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        bool bigEndian = tiff[0] == (byte)'M' && tiff[1] == (byte)'M';
        if (!littleEndian && !bigEndian)
        {
            return false;
        }

        if (ReadUInt16(tiff[2..4], littleEndian) != 42)
        {
            return false;
        }

        uint ifd0Offset = ReadUInt32(tiff[4..8], littleEndian);
        if (ifd0Offset >= tiff.Length)
        {
            return false;
        }

        DateTime? ifd0DateTime = null;
        uint exifIfdOffset = 0;

        int entryCount = ReadUInt16(tiff.Slice((int)ifd0Offset, 2), littleEndian);
        int entriesStart = (int)ifd0Offset + 2;
        for (int i = 0; i < entryCount; i++)
        {
            int entryOffset = entriesStart + i * 12;
            if (entryOffset + 12 > tiff.Length)
            {
                break;
            }

            ushort tag = ReadUInt16(tiff.Slice(entryOffset, 2), littleEndian);
            ushort type = ReadUInt16(tiff.Slice(entryOffset + 2, 2), littleEndian);
            uint count = ReadUInt32(tiff.Slice(entryOffset + 4, 4), littleEndian);

            if (tag == 0x8769 && type == 4 && count == 1)
            {
                exifIfdOffset = ReadUInt32(tiff.Slice(entryOffset + 8, 4), littleEndian);
            }
            else if (tag == 0x0132 && type == 2 && TryReadExifAsciiDate(tiff, entryOffset, count, littleEndian, out DateTime dt))
            {
                ifd0DateTime = dt;
            }
        }

        if (exifIfdOffset > 0 && exifIfdOffset + 2 <= tiff.Length)
        {
            DateTime? digitized = null;
            int exifCount = ReadUInt16(tiff.Slice((int)exifIfdOffset, 2), littleEndian);
            int exifStart = (int)exifIfdOffset + 2;

            for (int i = 0; i < exifCount; i++)
            {
                int entryOffset = exifStart + i * 12;
                if (entryOffset + 12 > tiff.Length)
                {
                    break;
                }

                ushort tag = ReadUInt16(tiff.Slice(entryOffset, 2), littleEndian);
                ushort type = ReadUInt16(tiff.Slice(entryOffset + 2, 2), littleEndian);
                uint count = ReadUInt32(tiff.Slice(entryOffset + 4, 4), littleEndian);

                if (type != 2)
                {
                    continue;
                }

                if (tag == 0x9003 && TryReadExifAsciiDate(tiff, entryOffset, count, littleEndian, out DateTime original))
                {
                    date = original;
                    return true;
                }

                if (tag == 0x9004 && TryReadExifAsciiDate(tiff, entryOffset, count, littleEndian, out DateTime dig))
                {
                    digitized = dig;
                }
            }

            if (digitized.HasValue)
            {
                date = digitized.Value;
                return true;
            }
        }

        if (ifd0DateTime.HasValue)
        {
            date = ifd0DateTime.Value;
            return true;
        }

        return false;
    }

    private static bool TryReadExifAsciiDate(
        ReadOnlySpan<byte> tiff,
        int entryOffset,
        uint count,
        bool littleEndian,
        out DateTime date)
    {
        date = default;
        if (count < 19 || count > 64)
        {
            return false;
        }

        uint valueOffset = ReadUInt32(tiff.Slice(entryOffset + 8, 4), littleEndian);
        if (valueOffset + count > tiff.Length)
        {
            return false;
        }

        string raw = Encoding.ASCII.GetString(tiff.Slice((int)valueOffset, (int)count)).TrimEnd('\0', ' ');
        if (DateTime.TryParseExact(
                raw,
                ["yyyy:MM:dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out DateTime parsed) &&
            IsPlausibleDate(parsed))
        {
            date = parsed;
            return true;
        }

        return false;
    }

    private static bool TryReadWicDateTaken(string filePath, out DateTime date)
    {
        date = default;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames.Count > 0 && decoder.Frames[0].Metadata is BitmapMetadata metadata)
        {
            if (!string.IsNullOrWhiteSpace(metadata.DateTaken) &&
                DateTime.TryParse(metadata.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out DateTime parsed) &&
                IsPlausibleDate(parsed))
            {
                date = parsed;
                return true;
            }
        }

        return false;
    }

    private static bool IsPlausibleDate(DateTime date) =>
        date >= MinValidDate && date <= DateTime.Now.AddDays(2);

    private static ushort ReadUInt16BigEndian(BinaryReader br) =>
        (ushort)((br.ReadByte() << 8) | br.ReadByte());

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
