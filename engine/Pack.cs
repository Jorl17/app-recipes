using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AppRecipes;

/// <summary>
/// A packed setup is this program and a zip archive, in one of two forms.
///
/// - One file: the program, then the archive. Windows loads only the
///   program part when it starts the file. As in self-extracting archives,
///   the positions inside the archive count from the start of the file, so
///   zip tools such as 7-Zip, Windows tar and Python open the setup file as
///   a zip archive without running it.
/// - Two files: setup.exe, the plain program, and setup.zip next to it with
///   the same name. Windows does not start a program file larger than 4 GB,
///   so we use this form when one file could reach that size.
///
/// In both forms, the archive comment is 32 bytes: the offset and length of
/// the archive in its file and a marker, so the program finds the archive.
///
/// The archive contains the recipe folder under "recipe/", with the recipe
/// itself as "recipe/recipe.json", the payload under "payload/", and
/// "manifest.txt" with the SHA-256 of every other entry. We leave out the
/// recipe's "private" folder and log files.
/// </summary>
static class Pack
{
    const string Marker = "APPRECIPES-PACK1";

    /// <summary>Windows does not start a program file of 4 GiB or more. We stay well below it, counting the files before compression.</summary>
    const long SingleFileLimit = 4_000_000_000;
    const int TrailerLength = 32;
    const int EndRecordLength = 22;
    const uint EndRecordSignature = 0x06054b50;
    public const string ManifestName = "manifest.txt";
    public const string ReadmeName = "README.txt";

    /// <summary>
    /// The text file at the top of every setup archive. Anyone who opens the
    /// setup file with a zip tool sees it first, so the setup explains how to
    /// get its files out, even without this program or its repository.
    /// </summary>
    static string Readme(Recipe recipe) => $@"{recipe.Name}

This is the archive of an {ProductInfo.Name} setup. A small setup is one
Windows program file that contains this archive. A large setup is a
program file, setup.exe, next to a .zip file with the same name, which
is this archive. Running the program installs the files with the steps
in recipe\recipe.json. You can also get the files out without
installing anything.

Getting the files out
- With the setup: run  setup.exe --extract <new folder>  in a command
  prompt. It unpacks everything into the new folder and checks every
  file against manifest.txt. It installs nothing.
- Without running the setup: open the .zip file, or the single setup
  file, with any zip tool. For example, open it in 7-Zip (rename a
  single setup file to .zip first), or run
  tar -xf <file> -C <folder>  with the tar.exe that comes with
  Windows 10 and later.

What is inside
- recipe\recipe.json: the recipe, in plain text (JSON). Its ""steps"" say
  where each folder of the payload goes. {{Payload}} means the payload
  folder of this archive, and the ""variables"" give the other folders.
- recipe\: other files of the recipe, such as scripts.
- payload\: the files that the install places.
- manifest.txt: the SHA-256 of every file, one per line. Check a file
  with  certutil -hashfile <file> SHA256  in a command prompt.
- README.txt: this file.

Installing by hand
Follow the steps in recipe\recipe.json in their order. A ""files"" step
copies everything from ""from"" to ""to"". Steps with ""when"" belong to an
option and can be left out. ""notes"" lists what to do by hand after the
install.

Packed on {DateTime.Now:yyyy-MM-dd}.
";

    /// <summary>Files that are compressed already. Compressing them again takes time and saves almost nothing.</summary>
    /// <summary>
    /// Choose how to store a file in the archive. We compress the first
    /// megabyte with the fast level, and store the file uncompressed when that
    /// saves less than a tenth, as for music, video and archives. Compressing
    /// such files costs time and saves almost nothing.
    /// </summary>
    static CompressionLevel CompressionFor(string file)
    {
        const int SampleSize = 1 << 20;
        var sample = new byte[SampleSize];
        int read;
        using (var input = File.OpenRead(file)) read = input.Read(sample, 0, SampleSize);
        if (read == 0) return CompressionLevel.NoCompression;
        var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(sample, 0, read);
        return compressed.Length > read * 0.9 ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
    }

    /// <summary>
    /// Write a packed setup for the recipe and its payload to the output
    /// path, which must end in .exe. When one file could reach 4 GB, or when
    /// separateArchive is true, we write the archive next to it as a .zip
    /// file with the same name.
    /// </summary>
    public static void Create(Recipe recipe, string recipePath, string payload, string output, bool separateArchive, Log log)
    {
        output = Path.GetFullPath(output);
        if (!output.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new RecipeException($"The setup file must end in .exe: {output}");
        var archivePath = SiblingArchive(output);
        if (File.Exists(output) || Directory.Exists(output)) throw new RecipeException($"{output} already exists.");
        if (File.Exists(archivePath) || Directory.Exists(archivePath)) throw new RecipeException($"{archivePath} already exists.");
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

        var plainProgram = ThisProgram.FilePath();
        if (ReadTrailer(plainProgram) != null) throw new RecipeException("Run pack with the plain AppRecipes.exe, not with a packed setup.");
        // A setup shows the icon of its recipe in Explorer, so we change the
        // icon in a copy of the program.
        var program = plainProgram;
        if (recipe.IconPath != null)
        {
            program = output + ".program.partial";
            File.Copy(plainProgram, program, overwrite: true);
            ProgramIcon.Replace(program, recipe.IconPath);
        }
        try
        {
            var totalBytes = entries.Sum(e => new FileInfo(e.File).Length);
            var separate = separateArchive || new FileInfo(program).Length + totalBytes >= SingleFileLimit;
            log.Info($"Packing {entries.Count:N0} files ({totalBytes / 1048576.0:N0} MB) into {(separate ? archivePath : output)}");
            if (separate)
            {
                WriteFile(archivePath, stream => WriteArchive(stream, entries, recipe, log));
                WriteFile(output, stream =>
                {
                    using var programStream = File.OpenRead(program);
                    programStream.CopyTo(stream);
                });
                log.Change($"Packed setup: {output} ({new FileInfo(output).Length / 1024:N0} KB) and {archivePath} ({new FileInfo(archivePath).Length / 1048576.0:N0} MB)");
            }
            else
            {
                WriteFile(output, stream =>
                {
                    using (var programStream = File.OpenRead(program)) programStream.CopyTo(stream);
                    WriteArchive(stream, entries, recipe, log);
                });
                log.Change($"Packed setup: {output} ({new FileInfo(output).Length / 1048576.0:N0} MB)");
            }
        }
        finally
        {
            if (program != plainProgram && File.Exists(program)) NativeFiles.DeleteLink(program);
        }
    }

    /// <summary>Return the path of the archive that belongs next to a setup program: the same name with .zip.</summary>
    public static string SiblingArchive(string program) => Path.ChangeExtension(program, ".zip");

    /// <summary>Write a file through a temporary .partial file, which we delete when writing fails.</summary>
    static void WriteFile(string path, Action<FileStream> write)
    {
        var temporary = path + ".partial";
        if (File.Exists(temporary)) throw new RecipeException($"{temporary} already exists, probably from a pack that stopped. Delete it first.");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite)) write(stream);
            File.Move(temporary, path);
        }
        catch
        {
            if (File.Exists(temporary)) NativeFiles.DeleteLink(temporary);
            throw;
        }
    }

    /// <summary>Write the zip archive from the current position of the stream, and our 32 bytes as its comment.</summary>
    static void WriteArchive(Stream stream, List<(string Name, string File)> entries, Recipe recipe, Log log)
    {
        var zipStart = stream.Position;
        var manifest = new StringBuilder();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var progress = new DataProgress(entries.Sum(e => new FileInfo(e.File).Length), log);
            foreach (var (name, file) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionFor(file));
                entry.LastWriteTime = File.GetLastWriteTime(file);
                using (var input = File.OpenRead(file))
                using (var entryStream = entry.Open())
                    manifest.AppendLine($"{CopyAndHash(input, entryStream)}  {name}");
                progress.Add(new FileInfo(file).Length);
            }
            var readmeEntry = archive.CreateEntry(ReadmeName, CompressionLevel.Optimal);
            var readme = Encoding.UTF8.GetBytes(Readme(recipe).Replace("\n", "\r\n"));
            using (var readmeStream = readmeEntry.Open())
                manifest.AppendLine($"{CopyAndHash(new MemoryStream(readme), readmeStream)}  {ReadmeName}");
            var manifestEntry = archive.CreateEntry(ManifestName, CompressionLevel.Optimal);
            using var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false));
            writer.Write(manifest.ToString());
        }
        var zipLength = stream.Length - zipStart;
        // The end of central directory record is the last 22 bytes of an
        // archive without a comment. Its last two bytes are the length of the
        // comment, which becomes our 32 bytes.
        stream.Seek(-EndRecordLength, SeekOrigin.End);
        var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != EndRecordSignature) throw new RecipeException("The zip archive does not end as expected.");
        stream.Seek(-2, SeekOrigin.End);
        var trailer = new BinaryWriter(stream);
        trailer.Write((ushort)TrailerLength);
        trailer.Write(zipStart);
        trailer.Write(zipLength);
        trailer.Write(Encoding.ASCII.GetBytes(Marker));
        trailer.Flush();
    }

    /// <summary>Return the length of the program part of a file: all of a plain program, or the part before the archive of a packed setup.</summary>
    public static long ProgramLength(string path) => ReadTrailer(path)?.Start ?? new FileInfo(path).Length;

    /// <summary>
    /// Return the packed setup of this program: the archive in its own file,
    /// or the .zip file with the same name next to it. Returns null when
    /// there is neither.
    /// </summary>
    public static PackedSetup? OpenSelf()
    {
        var program = ThisProgram.FilePath();
        if (ReadTrailer(program) != null) return new PackedSetup(program);
        var sibling = SiblingArchive(program);
        return File.Exists(sibling) && ReadTrailer(sibling) != null ? new PackedSetup(sibling) : null;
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
        if (start < 0 || length <= 0 || start + length + TrailerLength != stream.Length)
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
///
/// While the folder is in use, we keep its file ".lock" open with no
/// sharing. Windows closes it when the program ends in any way, killed or
/// crashed included, so a later start of AppRecipes can open the lock file
/// exactly when no running program uses the folder, and delete the folder.
/// </summary>
sealed class PackedSetup : IDisposable
{
    const string LockName = ".lock";

    /// <summary>The file with the archive: the setup program itself, or the .zip file next to it.</summary>
    readonly string archiveFile;
    readonly FileStream folderLock;
    bool payloadReady;

    static string UnpackRoot => Path.Combine(InstallRecord.StateDirectory, "unpack");

    /// <summary>
    /// Delete unpack folders that no running program uses: those whose lock
    /// file we can open, and those older than a day without a lock file. We
    /// leave a folder in place when deleting it fails, and try again at the
    /// next start.
    /// </summary>
    public static void RemoveStaleFolders(Log? log)
    {
        if (!Directory.Exists(UnpackRoot) || PathSafety.HasLinkInAncestors(UnpackRoot)) return;
        foreach (var folder in Directory.EnumerateDirectories(UnpackRoot))
        {
            if (NativeFiles.IsReparsePoint(folder)) continue;
            var lockFile = Path.Combine(folder, LockName);
            if (File.Exists(lockFile))
            {
                try
                {
                    using (new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                }
                catch (IOException)
                {
                    continue;
                }
            }
            else if (Directory.GetCreationTime(folder) > DateTime.Now.AddDays(-1))
            {
                continue;
            }
            try
            {
                NativeFiles.DeleteOwnFolder(folder);
                log?.Info($"Removed {folder}, left by a setup that did not finish");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or RecipeException)
            {
            }
        }
    }

    public PackedSetup(string archiveFile)
    {
        this.archiveFile = archiveFile;
        Folder = Path.Combine(InstallRecord.StateDirectory, "unpack", $"{DateTime.Now:yyyyMMdd_HHmmss}_{System.Diagnostics.Process.GetCurrentProcess().Id}");
        if (Directory.Exists(Folder)) throw new RecipeException($"{Folder} already exists.");
        if (PathSafety.HasLinkInAncestors(Path.GetDirectoryName(Folder)!))
            throw new RecipeException($"{Folder} is inside a junction or symbolic link.");
        Directory.CreateDirectory(Folder);
        folderLock = new FileStream(Path.Combine(Folder, LockName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            Extract("recipe/", Folder, null, null, CancellationToken.None);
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

    /// <summary>Return the size of the payload before compression, read from the archive without unpacking it.</summary>
    public long PayloadBytes()
    {
        using var file = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        return archive.Entries.Where(e => e.FullName.StartsWith("payload/", StringComparison.Ordinal)).Sum(e => e.Length);
    }

    public bool PayloadReady => payloadReady;

    /// <summary>
    /// Unpack the payload and check every file against the manifest. Does
    /// nothing the second time. A cancelled or failed unpack leaves part of
    /// the payload, which the next attempt deletes first.
    /// </summary>
    public void ExtractPayload(Log log, Action<int, int>? progress, CancellationToken cancel = default)
    {
        if (payloadReady) return;
        NativeFiles.DeleteOwnFolder(PayloadDirectory);
        log.Info($"Unpacking to {Folder}");
        var count = Extract("payload/", Folder, log, progress, cancel);
        Directory.CreateDirectory(PayloadDirectory);
        log.Change($"Unpacked and checked {count:N0} files");
        payloadReady = true;
    }

    /// <summary>
    /// Unpack the whole setup into a new folder without installing anything:
    /// the recipe, the payload and the manifest, each file checked.
    /// </summary>
    public void ExtractAllTo(string folder, Log log)
    {
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) || File.Exists(folder)) throw new RecipeException($"{folder} already exists. We only extract into a new folder.");
        if (PathSafety.IsForbiddenRoot(folder)) throw new RecipeException($"{folder} is a protected folder.");
        if (PathSafety.HasLinkInAncestors(Path.GetDirectoryName(folder)!)) throw new RecipeException($"{folder} is inside a junction or symbolic link.");
        Directory.CreateDirectory(folder);
        log.Info($"Extracting to {folder}");
        var count = Extract("", folder, log, null, CancellationToken.None);
        using (var file = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
            archive.GetEntry(Pack.ManifestName)!.ExtractToFile(Path.Combine(folder, Pack.ManifestName));
        log.Change($"Extracted and checked {count:N0} files. Nothing was installed.");
    }

    /// <summary>Unpack the entries whose names start with the prefix. A damaged archive stops with a RecipeException.</summary>
    int Extract(string prefix, string root, Log? log, Action<int, int>? progress, CancellationToken cancel)
    {
        try
        {
            return ExtractUnchecked(prefix, root, log, progress, cancel);
        }
        catch (InvalidDataException error)
        {
            throw new RecipeException($"The setup file is damaged: {error.Message}");
        }
    }

    int ExtractUnchecked(string prefix, string root, Log? log, Action<int, int>? progress, CancellationToken cancel)
    {
        using var file = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var expected = ReadManifest(archive);
        var entries = archive.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)
            && !e.FullName.EndsWith("/", StringComparison.Ordinal) && e.FullName != Pack.ManifestName).ToList();
        var missing = expected.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Except(entries.Select(e => e.FullName)).FirstOrDefault();
        if (missing != null) throw new RecipeException($"{missing} is in the manifest but not in the setup. The setup file is damaged.");
        var done = 0;
        var data = new DataProgress(entries.Sum(e => e.Length), log);
        foreach (var entry in entries)
        {
            cancel.ThrowIfCancellationRequested();
            if (!expected.TryGetValue(entry.FullName, out var hash))
                throw new RecipeException($"{entry.FullName} is in the setup but not in its manifest. The setup file is damaged.");
            var target = PathSafety.ArchiveEntryPath(root, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string actual;
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                actual = Pack.CopyAndHash(input, output);
            if (actual != hash) throw new RecipeException($"{entry.FullName} does not match its hash in the manifest. The setup file is damaged.");
            File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
            done++;
            progress?.Invoke(done, entries.Count);
            data.Add(entry.Length);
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
        folderLock?.Dispose();
        NativeFiles.DeleteOwnFolder(Folder);
    }
}

/// <summary>Write progress through a known amount of data to the log, every 5 percent.</summary>
sealed class DataProgress
{
    readonly long total;
    readonly Log? log;
    long done;
    int lastStep;

    public DataProgress(long total, Log? log)
    {
        this.total = total;
        this.log = log;
    }

    public void Add(long bytes)
    {
        done += bytes;
        if (log == null || total <= 0) return;
        var step = (int)(done * 20 / total);
        if (step <= lastStep) return;
        lastStep = step;
        log.Info($"  {step * 5}% ({done / 1073741824.0:N1} of {total / 1073741824.0:N1} GB)");
    }
}

static class ThisProgram
{
    public static string FilePath() => System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName;
}
