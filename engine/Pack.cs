using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AppRecipes;

/// <summary>
/// A packed setup is one file: this program, then a zip archive, then a
/// trailer of 32 bytes with the offset and length of the archive and a
/// marker. Windows loads only the program part when it starts the file.
///
/// The archive contains the recipe folder under "recipe/", with the recipe
/// itself as "recipe/recipe.json", the payload under "payload/", and
/// "manifest.txt" with the SHA-256 of every other entry. We leave out the
/// recipe's "private" folder and log files.
/// </summary>
static class Pack
{
    const string Marker = "APPRECIPES-PACK1";
    const int TrailerLength = 32;
    public const string ManifestName = "manifest.txt";

    /// <summary>Files that are compressed already. Compressing them again takes time and saves almost nothing.</summary>
    static readonly HashSet<string> StoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".cab", ".png", ".jpg", ".jpeg", ".mp3", ".ogg", ".mp4", ".webm", ".bik", ".usm", ".xwb",
    };

    /// <summary>Write a packed setup for the recipe and its payload to the output path.</summary>
    public static void Create(Recipe recipe, string recipePath, string payload, string output, Log log)
    {
        output = Path.GetFullPath(output);
        if (File.Exists(output) || Directory.Exists(output)) throw new RecipeException($"{output} already exists.");
        if (!Directory.Exists(payload)) throw new RecipeException($"The payload folder {payload} does not exist.");
        if (PathSafety.IsInside(output, recipe.RecipeDirectory) || PathSafety.IsInside(output, payload))
            throw new RecipeException("The packed setup must not be inside the recipe or the payload folder.");

        var entries = new List<(string Name, string File)> { ("recipe/recipe.json", recipePath) };
        foreach (var file in PathSafety.FilesWithoutFollowingLinks(recipe.RecipeDirectory))
        {
            var relative = file.Substring(recipe.RecipeDirectory.TrimEnd('\\').Length + 1);
            var top = relative.Split('\\')[0];
            if (top.Equals("private", StringComparison.OrdinalIgnoreCase)) continue;
            if (PathSafety.IsInside(file, payload)) continue;
            if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(recipePath), StringComparison.OrdinalIgnoreCase)) continue;
            if (relative.Equals("recipe.json", StringComparison.OrdinalIgnoreCase)) continue;
            entries.Add(("recipe/" + relative.Replace('\\', '/'), file));
        }
        foreach (var file in PathSafety.FilesWithoutFollowingLinks(payload))
            entries.Add(("payload/" + file.Substring(payload.TrimEnd('\\').Length + 1).Replace('\\', '/'), file));

        var program = ThisProgram.FilePath();
        if (ReadTrailer(program) != null) throw new RecipeException("Run pack with the plain AppRecipes.exe, not with a packed setup.");

        var totalBytes = entries.Sum(e => new FileInfo(e.File).Length);
        log.Info($"Packing {entries.Count:N0} files ({totalBytes / 1048576.0:N0} MB) into {output}");
        var temporary = output + ".partial";
        if (File.Exists(temporary)) throw new RecipeException($"{temporary} already exists, probably from a pack that stopped. Delete it first.");
        try
        {
            long zipStart, zipLength;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                using (var programStream = File.OpenRead(program)) programStream.CopyTo(stream);
                zipStart = stream.Position;
                var manifest = new StringBuilder();
                using (var window = new WindowStream(stream, zipStart, null))
                using (var archive = new ZipArchive(window, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var done = 0;
                    foreach (var (name, file) in entries)
                    {
                        var level = StoredExtensions.Contains(Path.GetExtension(file)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                        var entry = archive.CreateEntry(name, level);
                        entry.LastWriteTime = File.GetLastWriteTime(file);
                        using (var input = File.OpenRead(file))
                        using (var entryStream = entry.Open())
                            manifest.AppendLine($"{CopyAndHash(input, entryStream)}  {name}");
                        if (++done % 500 == 0) log.Info($"  {done:N0} of {entries.Count:N0} files");
                    }
                    var manifestEntry = archive.CreateEntry(ManifestName, CompressionLevel.Optimal);
                    using var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false));
                    writer.Write(manifest.ToString());
                }
                zipLength = stream.Length - zipStart;
                stream.Seek(0, SeekOrigin.End);
                var trailer = new BinaryWriter(stream);
                trailer.Write(zipStart);
                trailer.Write(zipLength);
                trailer.Write(Encoding.ASCII.GetBytes(Marker));
            }
            File.Move(temporary, output);
        }
        catch
        {
            if (File.Exists(temporary)) NativeFiles.DeleteLink(temporary);
            throw;
        }
        log.Change($"Packed setup: {output} ({new FileInfo(output).Length / 1048576.0:N0} MB)");
    }

    /// <summary>Return the packed setup in this program's own file, or null when this program is not one.</summary>
    public static PackedSetup? OpenSelf()
    {
        var program = ThisProgram.FilePath();
        var trailer = ReadTrailer(program);
        return trailer == null ? null : new PackedSetup(program, trailer.Value.Start, trailer.Value.Length);
    }

    static (long Start, long Length)? ReadTrailer(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < TrailerLength) return null;
        stream.Seek(-TrailerLength, SeekOrigin.End);
        var reader = new BinaryReader(stream);
        var start = reader.ReadInt64();
        var length = reader.ReadInt64();
        var marker = Encoding.ASCII.GetString(reader.ReadBytes(16));
        if (marker != Marker) return null;
        if (start <= 0 || length <= 0 || start + length + TrailerLength != stream.Length)
            throw new RecipeException($"{path} has a damaged setup trailer.");
        return (start, length);
    }

    /// <summary>Copy a stream and return the SHA-256 of what we copied, as upper-case hex.</summary>
    public static string CopyAndHash(Stream input, Stream output)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[1 << 20];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha.TransformBlock(buffer, 0, read, null, 0);
            output.Write(buffer, 0, read);
        }
        sha.TransformFinalBlock(buffer, 0, 0);
        return BitConverter.ToString(sha.Hash).Replace("-", "");
    }
}

/// <summary>
/// The contents of a packed setup, unpacked into a folder of its own in
/// %LOCALAPPDATA%\AppRecipes\unpack. We first unpack only the recipe, so
/// the window can open at once, and the payload when it is needed.
/// Dispose deletes the folder: one file or empty folder at a time, through
/// the verified delete, never following a link.
/// </summary>
sealed class PackedSetup : IDisposable
{
    readonly string program;
    readonly long zipStart;
    readonly long zipLength;
    bool payloadReady;

    public PackedSetup(string program, long zipStart, long zipLength)
    {
        this.program = program;
        this.zipStart = zipStart;
        this.zipLength = zipLength;
        Folder = Path.Combine(InstallRecord.StateDirectory, "unpack", $"{DateTime.Now:yyyyMMdd_HHmmss}_{System.Diagnostics.Process.GetCurrentProcess().Id}");
        if (Directory.Exists(Folder)) throw new RecipeException($"{Folder} already exists.");
        if (PathSafety.HasLinkInAncestors(Path.GetDirectoryName(Folder)!))
            throw new RecipeException($"{Folder} is inside a junction or symbolic link.");
        Directory.CreateDirectory(Folder);
        try
        {
            Extract("recipe/", null, null);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string Folder { get; }
    public string RecipePath => Path.Combine(Folder, "recipe", "recipe.json");
    public string PayloadDirectory => Path.Combine(Folder, "payload");

    /// <summary>Unpack the payload and check every file against the manifest. Does nothing the second time.</summary>
    public void ExtractPayload(Log log, Action<int, int>? progress)
    {
        if (payloadReady) return;
        log.Info($"Unpacking to {Folder}");
        var count = Extract("payload/", log, progress);
        Directory.CreateDirectory(PayloadDirectory);
        log.Change($"Unpacked and checked {count:N0} files");
        payloadReady = true;
    }

    /// <summary>Unpack the entries under one top folder of the archive. A damaged archive stops with a RecipeException.</summary>
    int Extract(string prefix, Log? log, Action<int, int>? progress)
    {
        try
        {
            return ExtractUnchecked(prefix, log, progress);
        }
        catch (InvalidDataException error)
        {
            throw new RecipeException($"The setup file is damaged: {error.Message}");
        }
    }

    int ExtractUnchecked(string prefix, Log? log, Action<int, int>? progress)
    {
        using var file = new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var window = new WindowStream(file, zipStart, zipLength);
        using var archive = new ZipArchive(window, ZipArchiveMode.Read);
        var expected = ReadManifest(archive);
        var entries = archive.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal) && !e.FullName.EndsWith("/", StringComparison.Ordinal)).ToList();
        var missing = expected.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Except(entries.Select(e => e.FullName)).FirstOrDefault();
        if (missing != null) throw new RecipeException($"{missing} is in the manifest but not in the setup. The setup file is damaged.");
        var done = 0;
        foreach (var entry in entries)
        {
            if (!expected.TryGetValue(entry.FullName, out var hash))
                throw new RecipeException($"{entry.FullName} is in the setup but not in its manifest. The setup file is damaged.");
            var target = Path.GetFullPath(Path.Combine(Folder, entry.FullName.Replace('/', '\\')));
            if (!PathSafety.IsInside(target, Folder) || target.TrimEnd('\\').Length <= Folder.TrimEnd('\\').Length)
                throw new RecipeException($"The setup contains the path {entry.FullName}, which points outside its folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string actual;
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                actual = Pack.CopyAndHash(input, output);
            if (actual != hash) throw new RecipeException($"{entry.FullName} does not match its hash in the manifest. The setup file is damaged.");
            File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
            done++;
            progress?.Invoke(done, entries.Count);
            if (log != null && done % 500 == 0) log.Info($"  {done:N0} of {entries.Count:N0} files");
        }
        return done;
    }

    static Dictionary<string, string> ReadManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(Pack.ManifestName) ?? throw new RecipeException("The setup has no manifest. The setup file is damaged.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var parts = line.Split(new[] { "  " }, 2, StringSplitOptions.None);
            if (parts.Length == 2) result[parts[1]] = parts[0];
        }
        return result;
    }

    public void Dispose()
    {
        if (!Directory.Exists(Folder)) return;
        var folders = new List<string> { Folder };
        var pending = new Stack<string>();
        pending.Push(Folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new RecipeException($"{entry} is a link. We did not create it, so we leave {Folder} in place.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    folders.Add(entry);
                    pending.Push(entry);
                }
                else NativeFiles.DeleteLink(entry);
            }
        }
        foreach (var folder in folders.OrderByDescending(f => f.Length)) NativeFiles.RemoveEmptyFolder(folder);
    }
}

/// <summary>
/// A part of another stream, from a start offset, so that a zip archive
/// inside a larger file sees positions that start at zero. With a length,
/// the part ends there. Without one, it grows with the underlying stream.
/// </summary>
sealed class WindowStream : Stream
{
    readonly Stream inner;
    readonly long start;
    readonly long? length;

    public WindowStream(Stream inner, long start, long? length)
    {
        this.inner = inner;
        this.start = start;
        this.length = length;
        inner.Position = start;
    }

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite && length == null;
    public override long Length => length ?? inner.Length - start;

    public override long Position
    {
        get => inner.Position - start;
        set => inner.Position = start + value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var left = Length - Position;
        if (left <= 0) return 0;
        return inner.Read(buffer, offset, (int)Math.Min(count, left));
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (!CanWrite) throw new NotSupportedException();
        inner.Write(buffer, offset, count);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };
        return Position;
    }

    public override void SetLength(long value)
    {
        if (!CanWrite) throw new NotSupportedException();
        inner.SetLength(start + value);
    }

    public override void Flush() => inner.Flush();
}

static class ThisProgram
{
    public static string FilePath() => System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName;
}
