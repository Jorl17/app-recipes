using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AppRecipes;

/// <summary>
/// Writes the entries of a zip archive into a stream whose position 0 is the
/// start of the archive, then the central directory and the end records. Every
/// entry we write has zip64 sizes and offsets, so an archive of any size has
/// one layout. Entries of an existing archive can be kept by their central
/// directory record, which leaves their data where it is: that is how we
/// update an archive in place.
/// </summary>
sealed class ZipWriter
{
    const uint LocalSignature = 0x04034b50;
    const uint CentralSignature = 0x02014b50;
    const uint Zip64EndSignature = 0x06064b50;
    const uint Zip64LocatorSignature = 0x07064b50;
    const uint EndSignature = 0x06054b50;
    const ushort Zip64Version = 45;
    const ushort Utf8Flag = 0x0800;
    const ushort Zip64ExtraId = 0x0001;

    readonly Stream stream;
    readonly List<byte[]> central = new();

    public ZipWriter(Stream stream) => this.stream = stream;

    /// <summary>Keep an entry of the archive as it is, by its central directory record.</summary>
    public void Keep(ZipDirectoryEntry entry) => central.Add(entry.Record);

    /// <summary>
    /// Write one entry at the current position: its local header, then the
    /// data that "writeData" writes, which must be exactly compressedSize bytes.
    /// </summary>
    public void Add(string name, uint crc, long size, long compressedSize, bool deflated, DateTime time, Action<Stream> writeData)
    {
        var offset = stream.Position;
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var (dosTime, dosDate) = DosTime(time);
        var method = (ushort)(deflated ? 8 : 0);

        var local = new BinaryWriter(new MemoryStream());
        local.Write(LocalSignature);
        local.Write(Zip64Version);
        local.Write(Utf8Flag);
        local.Write(method);
        local.Write(dosTime);
        local.Write(dosDate);
        local.Write(crc);
        local.Write(uint.MaxValue);
        local.Write(uint.MaxValue);
        local.Write((ushort)nameBytes.Length);
        local.Write((ushort)20);
        local.Write(nameBytes);
        local.Write(Zip64ExtraId);
        local.Write((ushort)16);
        local.Write(size);
        local.Write(compressedSize);
        var header = ((MemoryStream)local.BaseStream).ToArray();
        stream.Write(header, 0, header.Length);

        var dataStart = stream.Position;
        writeData(stream);
        if (stream.Position - dataStart != compressedSize)
            throw new InvalidOperationException($"{name}: wrote {stream.Position - dataStart} bytes of data instead of {compressedSize}.");

        var record = new BinaryWriter(new MemoryStream());
        record.Write(CentralSignature);
        record.Write(Zip64Version);
        record.Write(Zip64Version);
        record.Write(Utf8Flag);
        record.Write(method);
        record.Write(dosTime);
        record.Write(dosDate);
        record.Write(crc);
        record.Write(uint.MaxValue);
        record.Write(uint.MaxValue);
        record.Write((ushort)nameBytes.Length);
        record.Write((ushort)28);
        record.Write((ushort)0); // comment
        record.Write((ushort)0); // disk
        record.Write((ushort)0); // internal attributes
        record.Write(0u);        // external attributes
        record.Write(uint.MaxValue);
        record.Write(nameBytes);
        record.Write(Zip64ExtraId);
        record.Write((ushort)24);
        record.Write(size);
        record.Write(compressedSize);
        record.Write(offset);
        central.Add(((MemoryStream)record.BaseStream).ToArray());
    }

    /// <summary>
    /// Write the central directory and the end records at the current
    /// position, and cut the stream there. The archive comment has
    /// "commentLength" bytes, which "comment" returns for the length of the
    /// whole archive.
    /// </summary>
    public void Finish(int commentLength, Func<long, byte[]> comment)
    {
        var directoryStart = stream.Position;
        foreach (var record in central) stream.Write(record, 0, record.Length);
        var directoryLength = stream.Position - directoryStart;
        var zip64End = stream.Position;

        var end = new BinaryWriter(new MemoryStream());
        end.Write(Zip64EndSignature);
        end.Write(44L);
        end.Write(Zip64Version);
        end.Write(Zip64Version);
        end.Write(0u);
        end.Write(0u);
        end.Write((long)central.Count);
        end.Write((long)central.Count);
        end.Write(directoryLength);
        end.Write(directoryStart);
        end.Write(Zip64LocatorSignature);
        end.Write(0u);
        end.Write(zip64End);
        end.Write(1u);
        end.Write(EndSignature);
        end.Write((ushort)0);
        end.Write((ushort)0);
        end.Write(ushort.MaxValue);
        end.Write(ushort.MaxValue);
        end.Write(uint.MaxValue);
        end.Write(uint.MaxValue);
        end.Write((ushort)commentLength);
        var total = stream.Position + end.BaseStream.Length + commentLength;
        var commentBytes = comment(total);
        if (commentBytes.Length != commentLength) throw new InvalidOperationException("The archive comment has the wrong length.");
        end.Write(commentBytes);
        var bytes = ((MemoryStream)end.BaseStream).ToArray();
        stream.Write(bytes, 0, bytes.Length);
        stream.SetLength(stream.Position);
        stream.Flush();
    }

    static (ushort Time, ushort Date) DosTime(DateTime time)
    {
        if (time.Year < 1980) time = new DateTime(1980, 1, 1);
        return ((ushort)((time.Hour << 11) | (time.Minute << 5) | (time.Second / 2)),
                (ushort)(((time.Year - 1980) << 9) | (time.Month << 5) | time.Day));
    }
}

/// <summary>One entry of a zip archive, as its central directory record describes it.</summary>
sealed class ZipDirectoryEntry
{
    public string Name { get; set; } = "";
    public byte[] Record { get; set; } = Array.Empty<byte>();
    public long LocalOffset { get; set; }
    public long CompressedSize { get; set; }
    public long Size { get; set; }
    public uint Crc { get; set; }
    public bool Deflated { get; set; }
    public DateTime Time { get; set; }

    /// <summary>The bytes this entry takes in the archive before the central directory, close enough to count unused space.</summary>
    public long StoredLength => 30 + Encoding.UTF8.GetByteCount(Name) + 20 + CompressedSize;

    /// <summary>Copy the compressed data of this entry from its archive, which starts at position 0 of "zip".</summary>
    public void CopyDataTo(Stream zip, Stream output)
    {
        var header = new byte[30];
        zip.Position = LocalOffset;
        ReadExactly(zip, header);
        if (BitConverter.ToUInt32(header, 0) != 0x04034b50) throw new InvalidDataException($"{Name} has no local header where the central directory says.");
        zip.Position = LocalOffset + 30 + BitConverter.ToUInt16(header, 26) + BitConverter.ToUInt16(header, 28);
        var buffer = new byte[1 << 20];
        var left = CompressedSize;
        while (left > 0)
        {
            var read = zip.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read <= 0) throw new InvalidDataException($"{Name} ends before its data does.");
            output.Write(buffer, 0, read);
            left -= read;
        }
    }

    static void ReadExactly(Stream stream, byte[] buffer)
    {
        var done = 0;
        while (done < buffer.Length)
        {
            var read = stream.Read(buffer, done, buffer.Length - done);
            if (read <= 0) throw new InvalidDataException("The archive ends too early.");
            done += read;
        }
    }
}

/// <summary>Reads the central directory of a zip archive, zip64 included.</summary>
static class ZipDirectory
{
    /// <summary>
    /// Return the entries of the archive that starts at position 0 of "zip",
    /// and where its central directory starts.
    /// </summary>
    public static (List<ZipDirectoryEntry> Entries, long DirectoryStart) Read(Stream zip)
    {
        var reader = new BinaryReader(zip, Encoding.UTF8, leaveOpen: true);
        var endPosition = FindEnd(zip);
        zip.Position = endPosition + 10;
        long count = reader.ReadUInt16();
        long directoryLength = reader.ReadUInt32();
        long directoryStart = reader.ReadUInt32();
        if (count == ushort.MaxValue || directoryLength == uint.MaxValue || directoryStart == uint.MaxValue)
        {
            zip.Position = endPosition - 20;
            if (reader.ReadUInt32() != 0x07064b50) throw new InvalidDataException("The archive has no zip64 end locator.");
            reader.ReadUInt32();
            zip.Position = reader.ReadInt64();
            if (reader.ReadUInt32() != 0x06064b50) throw new InvalidDataException("The archive has no zip64 end record.");
            zip.Position += 8 + 2 + 2 + 4 + 4 + 8;
            count = reader.ReadInt64();
            directoryLength = reader.ReadInt64();
            directoryStart = reader.ReadInt64();
        }

        zip.Position = directoryStart;
        var directory = reader.ReadBytes(checked((int)directoryLength));
        var entries = new List<ZipDirectoryEntry>();
        var at = 0;
        for (long i = 0; i < count; i++)
        {
            if (BitConverter.ToUInt32(directory, at) != 0x02014b50) throw new InvalidDataException("The central directory is damaged.");
            var flags = BitConverter.ToUInt16(directory, at + 8);
            var method = BitConverter.ToUInt16(directory, at + 10);
            var dosTime = BitConverter.ToUInt16(directory, at + 12);
            var dosDate = BitConverter.ToUInt16(directory, at + 14);
            var crc = BitConverter.ToUInt32(directory, at + 16);
            long compressed = BitConverter.ToUInt32(directory, at + 20);
            long size = BitConverter.ToUInt32(directory, at + 24);
            var nameLength = BitConverter.ToUInt16(directory, at + 28);
            var extraLength = BitConverter.ToUInt16(directory, at + 30);
            var commentLength = BitConverter.ToUInt16(directory, at + 32);
            long offset = BitConverter.ToUInt32(directory, at + 42);
            var encoding = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.GetEncoding(437);
            var name = encoding.GetString(directory, at + 46, nameLength);

            // Zip64 sizes and offset, in this order, for each field that is all ones.
            var extra = at + 46 + nameLength;
            var extraEnd = extra + extraLength;
            while (extra + 4 <= extraEnd)
            {
                var id = BitConverter.ToUInt16(directory, extra);
                var length = BitConverter.ToUInt16(directory, extra + 2);
                if (id == 0x0001)
                {
                    var field = extra + 4;
                    if (size == uint.MaxValue) { size = BitConverter.ToInt64(directory, field); field += 8; }
                    if (compressed == uint.MaxValue) { compressed = BitConverter.ToInt64(directory, field); field += 8; }
                    if (offset == uint.MaxValue) offset = BitConverter.ToInt64(directory, field);
                }
                extra += 4 + length;
            }

            var recordLength = 46 + nameLength + extraLength + commentLength;
            var record = new byte[recordLength];
            Array.Copy(directory, at, record, 0, recordLength);
            entries.Add(new ZipDirectoryEntry
            {
                Name = name, Record = record, LocalOffset = offset, CompressedSize = compressed, Size = size, Crc = crc,
                Deflated = method == 8, Time = FromDosTime(dosTime, dosDate),
            });
            at += recordLength;
        }
        return (entries, directoryStart);
    }

    /// <summary>Find the end of central directory record: the last one whose comment reaches exactly the end of the archive.</summary>
    static long FindEnd(Stream zip)
    {
        var tailLength = (int)Math.Min(zip.Length, 22 + 0xFFFF);
        var tail = new byte[tailLength];
        zip.Position = zip.Length - tailLength;
        var done = 0;
        while (done < tailLength)
        {
            var read = zip.Read(tail, done, tailLength - done);
            if (read <= 0) throw new InvalidDataException("The archive ends too early.");
            done += read;
        }
        for (var at = tailLength - 22; at >= 0; at--)
        {
            if (BitConverter.ToUInt32(tail, at) == 0x06054b50 && at + 22 + BitConverter.ToUInt16(tail, at + 20) == tailLength)
                return zip.Length - tailLength + at;
        }
        throw new InvalidDataException("The archive has no end of central directory record.");
    }

    static DateTime FromDosTime(ushort time, ushort date)
    {
        try
        {
            return new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 15), Math.Max(1, date & 31),
                time >> 11, (time >> 5) & 63, (time & 31) * 2);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new DateTime(1980, 1, 1);
        }
    }
}
