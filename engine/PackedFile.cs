using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;

namespace AppRecipes;

/// <summary>
/// One file of a setup archive, prepared for SharpZipLib: compressed with
/// deflate, or stored as it is when compressing saves little, with its CRC-32
/// for the zip format and its SHA-256 for our manifest. Large compressed data
/// waits in a work folder next to the setup, small data in memory.
/// </summary>
sealed class PackedFile : IDisposable
{
    /// <summary>Compressed data up to this size stays in memory.</summary>
    const long InMemoryLimit = 32L << 20;

    /// <summary>At most this much uncompressed data is in preparation at once, which limits the size of the work folder.</summary>
    const long InPreparationLimit = 4L << 30;

    public string Name { get; private set; } = "";
    public long Size { get; private set; }
    public string Sha256 { get; private set; } = "";
    long crc;
    DateTime time;
    bool stored;
    string? source;
    byte[]? data;
    string? dataFile;
    long compressedSize;

    /// <summary>
    /// Prepare the files on every processor core and return them in their
    /// order, each as soon as it and the files before it are ready.
    /// </summary>
    public static IEnumerable<PackedFile> InParallel(List<(string Name, string File)> entries, string workFolder)
    {
        var running = new Queue<(Task<PackedFile> Task, long Size)>();
        var cores = Math.Max(1, Environment.ProcessorCount);
        long inPreparation = 0;
        var next = 0;
        try
        {
            while (next < entries.Count || running.Count > 0)
            {
                while (next < entries.Count && running.Count < cores * 2 && (running.Count < cores || inPreparation < InPreparationLimit))
                {
                    var (name, file) = entries[next];
                    var size = new FileInfo(file).Length;
                    var number = next++;
                    running.Enqueue((Task.Run(() => FromFile(name, file, Path.Combine(workFolder, number.ToString()))), size));
                    inPreparation += size;
                }
                var (task, taskSize) = running.Dequeue();
                inPreparation -= taskSize;
                yield return Await(task);
            }
        }
        finally
        {
            // When writing stops early, we let the other files finish and
            // delete what they prepared.
            foreach (var (task, _) in running)
            {
                try { task.Result.Dispose(); }
                catch (AggregateException) { }
            }
        }
    }

    static PackedFile Await(Task<PackedFile> task)
    {
        try
        {
            return task.Result;
        }
        catch (AggregateException error)
        {
            throw error.InnerException!;
        }
    }

    static PackedFile FromFile(string name, string file, string dataFile)
    {
        var packed = new PackedFile { Name = name, Size = new FileInfo(file).Length, time = File.GetLastWriteTime(file), source = file };
        var compress = WorthCompressing(file);
        Stream? target = null;
        if (compress)
        {
            target = packed.Size <= InMemoryLimit ? new MemoryStream() : CreateDataFile(dataFile);
            if (target is FileStream) packed.dataFile = dataFile;
        }
        var crc = new Crc32();
        using (var sha = SHA256.Create())
        using (var input = File.OpenRead(file))
        {
            var deflate = target == null ? null : new DeflateStream(target, CompressionLevel.Optimal, leaveOpen: true);
            var buffer = new byte[1 << 20];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                crc.Update(new ArraySegment<byte>(buffer, 0, read));
                sha.TransformBlock(buffer, 0, read, null, 0);
                deflate?.Write(buffer, 0, read);
            }
            sha.TransformFinalBlock(buffer, 0, 0);
            deflate?.Dispose();
            packed.Sha256 = BitConverter.ToString(sha.Hash).Replace("-", "");
        }
        packed.crc = crc.Value;
        if (target == null || target.Length >= packed.Size)
        {
            // Stored: we copy the file itself into the archive.
            target?.Dispose();
            packed.DeleteDataFile();
            packed.stored = true;
            packed.compressedSize = packed.Size;
        }
        else
        {
            packed.compressedSize = target.Length;
            if (target is MemoryStream memory) packed.data = memory.ToArray();
            target.Dispose();
        }
        return packed;
    }

    /// <summary>Prepare a small file that we have in memory, such as the manifest.</summary>
    public static PackedFile FromBytes(string name, byte[] contents)
    {
        var crc = new Crc32();
        crc.Update(contents);
        using var sha = SHA256.Create();
        var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(contents, 0, contents.Length);
        return new PackedFile
        {
            Name = name, Size = contents.Length, time = DateTime.Now, crc = crc.Value,
            Sha256 = BitConverter.ToString(sha.ComputeHash(contents)).Replace("-", ""),
            data = compressed.ToArray(), compressedSize = compressed.Length,
        };
    }

    /// <summary>
    /// Compress the first megabyte with the fast level, and leave the file
    /// uncompressed when that saves less than a tenth, as for music, video
    /// and archives.
    /// </summary>
    static bool WorthCompressing(string file)
    {
        const int SampleSize = 1 << 20;
        var sample = new byte[SampleSize];
        int read;
        using (var input = File.OpenRead(file)) read = input.Read(sample, 0, SampleSize);
        if (read == 0) return false;
        var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(sample, 0, read);
        return compressed.Length <= read * 0.9;
    }

    static FileStream CreateDataFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
    }

    /// <summary>Write the entry into the archive: its header with the sizes and the CRC, then the prepared data.</summary>
    public void WriteTo(ZipOutputStream zip)
    {
        var entry = new ZipEntry(Name)
        {
            DateTime = time,
            Size = Size,
            CompressedSize = compressedSize,
            Crc = crc,
            CompressionMethod = stored ? CompressionMethod.Stored : CompressionMethod.Deflated,
            IsUnicodeText = true,
        };
        // SharpZipLib takes data that is already compressed only for deflated
        // entries. It writes a stored entry itself, from the file.
        if (stored) zip.PutNextEntry(entry);
        else zip.PutNextPassthroughEntry(entry);
        if (data != null) zip.Write(data, 0, data.Length);
        else
        {
            using var input = File.OpenRead(stored ? source! : dataFile!);
            input.CopyTo(zip, 1 << 20);
        }
        zip.CloseEntry();
    }

    void DeleteDataFile()
    {
        if (dataFile != null && File.Exists(dataFile)) File.Delete(dataFile);
        dataFile = null;
    }

    public void Dispose() => DeleteDataFile();
}
