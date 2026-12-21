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
/// A packed setup is three files with the same name, next to each other:
///
/// - "Name setup.exe": this program, with the icon of the recipe.
/// - "Name setup.zip": the data archive. It has the payload files that the
///   recipe places as links, which an install never changes, such as game
///   files and mods, with "manifest.txt" and "README.txt".
/// - "Name setup.user.zip": the user archive. It has the recipe folder under
///   "recipe/", the payload files that the recipe copies, such as settings
///   and saves, and "user-manifest.txt".
///
/// Each manifest has the SHA-256 of every other entry of its archive. Each
/// archive ends with our 32 bytes as its zip comment: where the archive
/// starts in its file, its length and a marker.
///
/// Packing onto an existing setup updates it. We write the program and the
/// user archive again, because they are small, and update the data archive
/// in place: new and changed files go after its end, followed by a new
/// central directory that leaves out the files that are gone or replaced.
/// Their bytes stay in the archive as unused space. When the unused space
/// passes a quarter of the archive and 16 MB, or with --compact, we copy the
/// entries in use into a new archive. An update only writes after the old end of the
/// archive, and we keep the old length in "Name setup.zip.update" while it
/// runs. When it fails, we cut the archive back to that length, and the next
/// pack does the same after an update that was killed.
///
/// Setups packed before version 0.3 have one archive, with the marker
/// APPRECIPES-PACK1: the program followed by the archive in one file, or the
/// program and the archive as "Name setup.zip". We still read them, and the
/// convert command writes them as three files.
/// </summary>
static class Pack
{
    const string OldMarker = "APPRECIPES-PACK1";
    const string Marker = "APPRECIPES-PACK2";
    const int TrailerLength = 32;
    const double CompactShare = 0.25;
    const long CompactMinimum = 16L << 20;
    public const string ManifestName = "manifest.txt";
    public const string UserManifestName = "user-manifest.txt";
    public const string ReadmeName = "README.txt";

    /// <summary>
    /// The text file at the top of the data archive. Anyone who opens the
    /// setup with a zip tool sees it first, so the setup explains how to get
    /// its files out, even without this program or its repository.
    /// </summary>
    static string Readme(Recipe recipe) => $@"{recipe.Name}

This is the data archive of an {ProductInfo.Name} setup. A setup is three
files with the same name: the program (setup.exe), this archive
(setup.zip) with the files that the install places and never changes,
and the user archive (setup.user.zip) with the recipe and the files that
the install copies, such as settings and saves. Running the program
installs the files with the steps in recipe\recipe.json. You can also
get the files out without installing anything.

Getting the files out
- With the setup: run  setup.exe --extract <new folder>  in a command
  prompt. It unpacks both archives into the new folder and checks every
  file against manifest.txt and user-manifest.txt. It installs nothing.
- Without running the setup: open both .zip files with any zip tool,
  for example 7-Zip, or run  tar -xf <file> -C <folder>  for each with
  the tar.exe that comes with Windows 10 and later.

What is inside
- recipe\recipe.json, in the user archive: the recipe, in plain text
  (JSON). Its ""steps"" say where each folder of the payload goes.
  {{Payload}} means the payload folder, and the ""variables"" give the
  other folders.
- recipe\: other files of the recipe, such as scripts.
- payload\: the files that the install places, in both archives.
- manifest.txt and user-manifest.txt: the SHA-256 of every file of each
  archive, one per line. Check a file with
  certutil -hashfile <file> SHA256  in a command prompt.
- README.txt: this file.

Installing by hand
Follow the steps in recipe\recipe.json in their order. A ""files"" step
copies everything from ""from"" to ""to"". Steps with ""when"" belong to an
option and can be left out. ""notes"" lists what to do by hand after the
install.

Packed on {DateTime.Now:yyyy-MM-dd}.
";

    public static string DataArchive(string program) => Path.ChangeExtension(program, ".zip");
    public static string UserArchive(string program) => Path.ChangeExtension(program, ".user.zip");

    /// <summary>
    /// Write a packed setup for the recipe and its payload to the output
    /// path, which must end in .exe, with its two archives next to it. When
    /// the setup exists, we update it.
    /// </summary>
    public static void Create(Recipe recipe, string recipePath, string payload, string output, bool compact, Log log)
    {
        output = Path.GetFullPath(output);
        if (!output.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new RecipeException($"The setup file must end in .exe: {output}");
        if (!Directory.Exists(payload)) throw new RecipeException($"The payload folder {payload} does not exist.");
        if (PathSafety.IsInside(output, recipe.RecipeDirectory) || PathSafety.IsInside(output, payload))
            throw new RecipeException("The packed setup must not be inside the recipe or the payload folder.");
        var dataPath = DataArchive(output);
        var userPath = UserArchive(output);
        if (File.Exists(dataPath)) RecoverUpdate(dataPath, log);
        var update = File.Exists(dataPath);
        if (update ? ReadTrailer(dataPath)?.Marker != Marker : File.Exists(output) || File.Exists(userPath))
            throw new RecipeException($"{output} or an archive next to it already exists, and it is not a setup that we can update. " +
                "Convert a setup of an older version with the convert command, or choose another name.");
        foreach (var path in new[] { output, dataPath, userPath })
            if (Directory.Exists(path)) throw new RecipeException($"{path} is a folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        var plainProgram = ThisProgram.FilePath();
        if (ReadTrailer(plainProgram) != null) throw new RecipeException("Run pack with the plain AppRecipes.exe, not with a packed setup.");
        var entries = Entries(recipe, recipePath, payload);
        var copied = CopiedFolders(recipe);
        var userEntries = entries.Where(e => IsUserEntry(e.Name, copied)).ToList();
        var dataEntries = entries.Where(e => !IsUserEntry(e.Name, copied)).ToList();
        log.Info($"Packing {entries.Count:N0} files ({entries.Sum(e => new FileInfo(e.File).Length) / 1048576.0:N0} MB): " +
            $"{dataEntries.Count:N0} into {dataPath} and {userEntries.Count:N0} into {userPath}");

        if (update) UpdateDataArchive(dataPath, dataEntries, recipe, compact, log);
        else WriteNewFile(dataPath, stream => WriteArchive(stream, dataEntries, Readme(recipe), ManifestName, log));
        ReplaceFile(userPath, stream => WriteArchive(stream, userEntries, null, UserManifestName, log));
        WriteProgram(recipe.IconPath, output);
        log.Change($"Packed setup: {output} ({new FileInfo(output).Length / 1024:N0} KB), {dataPath} ({new FileInfo(dataPath).Length / 1048576.0:N0} MB) " +
            $"and {userPath} ({new FileInfo(userPath).Length / 1048576.0:N1} MB)");
    }

    /// <summary>
    /// Write a setup of an older version, with one archive, as the three files
    /// of a setup of this version. We copy the compressed data of each entry
    /// as it is, and the program is this one, with the icon of the recipe.
    /// </summary>
    public static void Convert(string oldSetup, string output, Log log)
    {
        oldSetup = Path.GetFullPath(oldSetup);
        output = Path.GetFullPath(output);
        if (!output.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new RecipeException($"The setup file must end in .exe: {output}");
        var dataPath = DataArchive(output);
        var userPath = UserArchive(output);
        foreach (var path in new[] { output, dataPath, userPath })
            if (File.Exists(path) || Directory.Exists(path)) throw new RecipeException($"{path} already exists.");
        var (archiveFile, start) = OldArchive(oldSetup)
            ?? throw new RecipeException($"{oldSetup} is not a setup of an older version, with one archive.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        using var packed = new PackedSetup(new[] { new SetupArchive(archiveFile, ManifestName) });
        var recipe = Recipe.Load(packed.RecipePath);
        var copied = CopiedFolders(recipe);
        using var file = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ArchiveWindow(file, start, leaveOpen: true);
        var (entries, _) = ZipDirectory.Read(zip);
        var hashes = ReadManifest(zip, entries, ManifestName);
        var files = entries.Where(e => e.Name != ManifestName && e.Name != ReadmeName && !e.Name.EndsWith("/", StringComparison.Ordinal)).ToList();
        var userEntries = files.Where(e => IsUserEntry(e.Name, copied)).ToList();
        var dataEntries = files.Where(e => !IsUserEntry(e.Name, copied)).ToList();
        log.Info($"Converting {files.Count:N0} files: {dataEntries.Count:N0} into {dataPath} and {userEntries.Count:N0} into {userPath}");

        WriteNewFile(dataPath, stream => CopyArchive(zip, dataEntries, hashes, stream, Readme(recipe), ManifestName, log));
        WriteNewFile(userPath, stream => CopyArchive(zip, userEntries, hashes, stream, null, UserManifestName, log));
        WriteProgram(recipe.IconPath, output);
        log.Change($"Converted setup: {output}, {dataPath} ({new FileInfo(dataPath).Length / 1048576.0:N0} MB) and {userPath}");
    }

    /// <summary>The recipe folder and the payload, as archive entry names with their files.</summary>
    static List<(string Name, string File)> Entries(Recipe recipe, string recipePath, string payload)
    {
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
        return entries;
    }

    /// <summary>
    /// The payload folders whose files the recipe copies, such as "saves/":
    /// the folders of the files steps with "mode": "copy". Their files change
    /// often, so they go into the user archive.
    /// </summary>
    static List<string> CopiedFolders(Recipe recipe)
    {
        const string PayloadVariable = "{Payload}";
        return recipe.Steps.OfType<FilesStep>()
            .Where(step => step.Mode == PlaceMode.Copy && step.From.StartsWith(PayloadVariable, StringComparison.OrdinalIgnoreCase))
            .Select(step => step.From.Substring(PayloadVariable.Length).Trim('\\').Replace('\\', '/'))
            .Select(folder => folder.Length == 0 ? "" : folder + "/")
            .ToList();
    }

    static bool IsUserEntry(string name, List<string> copiedFolders) =>
        name.StartsWith("recipe/", StringComparison.Ordinal)
        || (name.StartsWith("payload/", StringComparison.Ordinal)
            && copiedFolders.Any(folder => name.Substring("payload/".Length).StartsWith(folder, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Write this program to the output path, with the icon of the recipe when it has one.</summary>
    static void WriteProgram(string? iconPath, string output)
    {
        var temporary = output + ".program.partial";
        if (File.Exists(temporary)) NativeFiles.DeleteLink(temporary);
        File.Copy(ThisProgram.FilePath(), temporary);
        try
        {
            if (iconPath != null) ProgramIcon.Replace(temporary, iconPath);
            if (File.Exists(output)) NativeFiles.DeleteLink(output);
            File.Move(temporary, output);
        }
        finally
        {
            if (File.Exists(temporary)) NativeFiles.DeleteLink(temporary);
        }
    }

    /// <summary>Write a new file through a temporary .partial file, which we delete when writing fails.</summary>
    static void WriteNewFile(string path, Action<FileStream> write)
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

    /// <summary>Write a file through a temporary .partial file, then put it in place of the old one.</summary>
    static void ReplaceFile(string path, Action<FileStream> write)
    {
        var temporary = path + ".partial";
        if (File.Exists(temporary)) NativeFiles.DeleteLink(temporary);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite)) write(stream);
            if (File.Exists(path)) NativeFiles.DeleteLink(path);
            File.Move(temporary, path);
        }
        catch
        {
            if (File.Exists(temporary)) NativeFiles.DeleteLink(temporary);
            throw;
        }
    }

    /// <summary>A folder on this PC for compressed data that waits to be written, also when the setup goes to a network share.</summary>
    static string NewWorkFolder() => Path.Combine(Path.GetTempPath(), "AppRecipes-pack-" + Guid.NewGuid().ToString("N").Substring(0, 8));

    /// <summary>
    /// Write a new archive from the start of the stream: the files, README.txt
    /// when given, the manifest and our comment. We compress the files in
    /// parallel, on every processor core, and write them in order.
    /// </summary>
    static void WriteArchive(FileStream stream, List<(string Name, string File)> entries, string? readme, string manifestName, Log log)
    {
        var manifest = new StringBuilder();
        var zip = new ZipWriter(stream);
        WriteFiles(zip, entries, manifest, log);
        Finish(zip, stream, manifest, readme, manifestName);
    }

    static void WriteFiles(ZipWriter zip, List<(string Name, string File)> entries, StringBuilder manifest, Log log)
    {
        var workFolder = NewWorkFolder();
        var progress = new DataProgress(entries.Sum(e => new FileInfo(e.File).Length), log);
        try
        {
            foreach (var packed in PackedFile.InParallel(entries, workFolder))
            {
                using (packed) packed.WriteTo(zip);
                manifest.AppendLine($"{packed.Sha256}  {packed.Name}");
                progress.Add(packed.Size);
            }
        }
        finally
        {
            if (Directory.Exists(workFolder)) NativeFiles.DeleteOwnFolder(workFolder);
        }
    }

    /// <summary>Write README.txt when given, the manifest, the central directory and our comment.</summary>
    static void Finish(ZipWriter zip, Stream stream, StringBuilder manifest, string? readme, string manifestName)
    {
        if (readme != null)
        {
            var readmeEntry = PackedFile.FromBytes(ReadmeName, Encoding.UTF8.GetBytes(readme.Replace("\n", "\r\n")));
            readmeEntry.WriteTo(zip);
            manifest.AppendLine($"{readmeEntry.Sha256}  {ReadmeName}");
        }
        PackedFile.FromBytes(manifestName, new UTF8Encoding(false).GetBytes(manifest.ToString())).WriteTo(zip);
        zip.Finish(TrailerLength, length => Trailer(0, length - TrailerLength, Marker));
    }

    /// <summary>Copy entries of an archive, with their compressed data as it is, into a new archive with its manifest.</summary>
    static void CopyArchive(Stream source, List<ZipDirectoryEntry> entries, Dictionary<string, string> hashes, FileStream stream,
        string? readme, string manifestName, Log log)
    {
        var manifest = new StringBuilder();
        var zip = new ZipWriter(stream);
        var progress = new DataProgress(entries.Sum(e => e.CompressedSize), log);
        foreach (var entry in entries)
        {
            if (!hashes.TryGetValue(entry.Name, out var hash)) throw new RecipeException($"{entry.Name} is not in the manifest. The setup file is damaged.");
            zip.Add(entry.Name, entry.Crc, entry.Size, entry.CompressedSize, entry.Deflated, entry.Time, output => entry.CopyDataTo(source, output));
            manifest.AppendLine($"{hash}  {entry.Name}");
            progress.Add(entry.CompressedSize);
        }
        Finish(zip, stream, manifest, readme, manifestName);
    }

    /// <summary>
    /// Update the data archive in place: keep the entries whose file is
    /// unchanged, add the new and changed files after the end of the archive,
    /// then write a new central directory and our comment.
    /// </summary>
    static void UpdateDataArchive(string path, List<(string Name, string File)> entries, Recipe recipe, bool compact, Log log)
    {
        var kept = new List<ZipDirectoryEntry>();
        var added = new List<(string Name, string File)>();
        var manifest = new StringBuilder();
        int removed;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var (old, _) = ZipDirectory.Read(stream);
            var hashes = ReadManifest(stream, old, ManifestName);
            var byName = old.ToDictionary(e => e.Name, StringComparer.Ordinal);
            foreach (var (name, file) in entries)
            {
                if (byName.TryGetValue(name, out var entry) && hashes.TryGetValue(name, out var hash)
                    && entry.Size == new FileInfo(file).Length && HashFile(file) == hash)
                {
                    kept.Add(entry);
                    manifest.AppendLine($"{hash}  {name}");
                }
                else added.Add((name, file));
            }
            var wanted = new HashSet<string>(entries.Select(e => e.Name), StringComparer.Ordinal);
            removed = old.Count(e => e.Name != ManifestName && e.Name != ReadmeName && !wanted.Contains(e.Name));
            if (added.Count == 0 && removed == 0 && !compact)
            {
                log.Skip($"{path}: every file is unchanged");
                return;
            }

            log.Info($"Updating {path} in place: {kept.Count:N0} files unchanged, {added.Count:N0} new or changed, {removed:N0} removed");
            var oldLength = stream.Length;
            File.WriteAllText(UpdateMarkerPath(path), oldLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                stream.Position = oldLength;
                var zip = new ZipWriter(stream);
                foreach (var entry in kept) zip.Keep(entry);
                WriteFiles(zip, added, manifest, log);
                Finish(zip, stream, manifest, Readme(recipe), ManifestName);
            }
            catch
            {
                stream.SetLength(oldLength);
                stream.Flush();
                throw;
            }
            finally
            {
                File.Delete(UpdateMarkerPath(path));
            }
        }

        var (now, directoryStart) = ReadDirectory(path);
        var unused = directoryStart - now.Sum(e => e.StoredLength);
        if (compact || (unused > directoryStart * CompactShare && unused > CompactMinimum))
        {
            log.Info($"{path} has {unused / 1048576.0:N0} MB of unused space; copying the entries in use into a new archive");
            ReplaceFile(path, stream =>
            {
                using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var hashes = ReadManifest(source, now, ManifestName);
                CopyArchive(source, now.Where(e => e.Name != ManifestName && e.Name != ReadmeName).ToList(), hashes, stream, Readme(recipe), ManifestName, log);
            });
        }
    }

    static (List<ZipDirectoryEntry> Entries, long DirectoryStart) ReadDirectory(string path)
    {
        using var stream = File.OpenRead(path);
        return ZipDirectory.Read(stream);
    }

    static string UpdateMarkerPath(string archive) => archive + ".update";

    /// <summary>After an update that was killed, cut the archive back to the length it had before the update.</summary>
    static void RecoverUpdate(string path, Log log)
    {
        var marker = UpdateMarkerPath(path);
        if (!File.Exists(marker)) return;
        var length = long.Parse(File.ReadAllText(marker).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            if (stream.Length > length) stream.SetLength(length);
        File.Delete(marker);
        log.Info($"{path}: an earlier update did not finish, so we cut the archive back to its {length:N0} bytes from before it");
    }

    /// <summary>Read a manifest of an archive: the SHA-256 of each entry, by entry name.</summary>
    static Dictionary<string, string> ReadManifest(Stream zip, List<ZipDirectoryEntry> entries, string manifestName)
    {
        var entry = entries.FirstOrDefault(e => e.Name == manifestName)
            ?? throw new RecipeException($"The setup has no {manifestName}. The setup file is damaged.");
        var compressed = new MemoryStream();
        entry.CopyDataTo(zip, compressed);
        compressed.Position = 0;
        using var data = entry.Deflated ? (Stream)new DeflateStream(compressed, CompressionMode.Decompress) : compressed;
        return PackedSetup.ParseManifest(new StreamReader(data, Encoding.UTF8));
    }

    static string HashFile(string file)
    {
        using var input = File.OpenRead(file);
        return CopyAndHash(input, Stream.Null);
    }

    static byte[] Trailer(long start, long length, string marker)
    {
        var bytes = new byte[TrailerLength];
        BitConverter.GetBytes(start).CopyTo(bytes, 0);
        BitConverter.GetBytes(length).CopyTo(bytes, 8);
        Encoding.ASCII.GetBytes(marker).CopyTo(bytes, 16);
        return bytes;
    }

    /// <summary>Return where the archive starts in a setup file or in an archive file.</summary>
    public static long ArchiveStart(string path) => ReadTrailer(path)?.Start ?? throw new RecipeException($"{path} is not a setup archive.");

    /// <summary>Return the length of the program part of a file: all of a plain program, or the part before the archive of a one-file setup of an older version.</summary>
    public static long ProgramLength(string path) => ReadTrailer(path) is { Marker: OldMarker } trailer ? trailer.Start : new FileInfo(path).Length;

    /// <summary>Return the packed setup of this program, or null when it is a plain program.</summary>
    public static PackedSetup? OpenSelf() => Open(ThisProgram.FilePath());

    /// <summary>
    /// Return the packed setup of a setup program: its two archives next to
    /// it, or the one archive of a setup of an older version. Returns null when
    /// there is none.
    /// </summary>
    public static PackedSetup? Open(string program)
    {
        if (OldArchive(program) is { } old) return new PackedSetup(new[] { new SetupArchive(old.File, ManifestName) });
        var data = DataArchive(program);
        var user = UserArchive(program);
        if (File.Exists(data) && ReadTrailer(data)?.Marker == Marker && File.Exists(user) && ReadTrailer(user)?.Marker == Marker)
            return new PackedSetup(new[] { new SetupArchive(user, UserManifestName), new SetupArchive(data, ManifestName) });
        return null;
    }

    /// <summary>The archive of a setup of an older version: in the program file itself, or in the .zip file next to it.</summary>
    static (string File, long Start)? OldArchive(string program)
    {
        if (ReadTrailer(program) is { Marker: OldMarker } inside) return (program, inside.Start);
        var sibling = DataArchive(program);
        if (File.Exists(sibling) && ReadTrailer(sibling) is { Marker: OldMarker } beside) return (sibling, beside.Start);
        return null;
    }

    static (long Start, long Length, string Marker)? ReadTrailer(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < TrailerLength) return null;
        stream.Seek(-TrailerLength, SeekOrigin.End);
        var reader = new BinaryReader(stream);
        var start = reader.ReadInt64();
        var length = reader.ReadInt64();
        var marker = Encoding.ASCII.GetString(reader.ReadBytes(16));
        if (marker != Marker && marker != OldMarker) return null;
        if (start < 0 || length <= 0 || start + length + TrailerLength != stream.Length)
            throw new RecipeException($"{path} has a damaged setup trailer.");
        return (start, length, marker);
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

/// <summary>One archive of a packed setup, with the name of its manifest.</summary>
sealed class SetupArchive
{
    public SetupArchive(string file, string manifestName)
    {
        File = file;
        ManifestName = manifestName;
    }

    public string File { get; }
    public string ManifestName { get; }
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

    /// <summary>The archives of the setup: the user archive and the data archive, or the one archive of an older version.</summary>
    readonly IReadOnlyList<SetupArchive> archives;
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

    public PackedSetup(IReadOnlyList<SetupArchive> archives)
    {
        this.archives = archives;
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
    public long PayloadBytes() => archives.Sum(setupArchive =>
    {
        using var archive = OpenArchive(setupArchive);
        return archive.Entries.Where(e => e.FullName.StartsWith("payload/", StringComparison.Ordinal)).Sum(e => e.Length);
    });

    /// <summary>Open an archive for reading, through a view that starts where the archive starts in its file.</summary>
    static ZipArchive OpenArchive(SetupArchive setupArchive)
    {
        var start = Pack.ArchiveStart(setupArchive.File);
        var file = new FileStream(setupArchive.File, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new ZipArchive(new ArchiveWindow(file, start), ZipArchiveMode.Read);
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
        foreach (var setupArchive in archives)
        {
            using var archive = OpenArchive(setupArchive);
            archive.GetEntry(setupArchive.ManifestName)!.ExtractToFile(Path.Combine(folder, setupArchive.ManifestName));
        }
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
        var opened = archives.Select(OpenArchive).ToList();
        try
        {
            var work = new List<(ZipArchiveEntry Entry, string Hash)>();
            foreach (var (setupArchive, archive) in archives.Zip(opened, (a, b) => (a, b)))
            {
                var expected = ReadManifest(archive, setupArchive.ManifestName);
                var entries = archive.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)
                    && !e.FullName.EndsWith("/", StringComparison.Ordinal) && e.FullName != setupArchive.ManifestName).ToList();
                var missing = expected.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Except(entries.Select(e => e.FullName)).FirstOrDefault();
                if (missing != null) throw new RecipeException($"{missing} is in the manifest but not in the setup. The setup file is damaged.");
                foreach (var entry in entries)
                {
                    if (!expected.TryGetValue(entry.FullName, out var hash))
                        throw new RecipeException($"{entry.FullName} is in the setup but not in its manifest. The setup file is damaged.");
                    work.Add((entry, hash));
                }
            }
            return ExtractEntries(work, root, log, progress, cancel);
        }
        finally
        {
            foreach (var archive in opened) archive.Dispose();
        }
    }

    static int ExtractEntries(List<(ZipArchiveEntry Entry, string Hash)> work, string root, Log? log, Action<int, int>? progress, CancellationToken cancel)
    {
        var done = 0;
        var data = new DataProgress(work.Sum(w => w.Entry.Length), log);
        foreach (var (entry, hash) in work)
        {
            cancel.ThrowIfCancellationRequested();
            var target = PathSafety.ArchiveEntryPath(root, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string actual;
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                actual = Pack.CopyAndHash(input, output);
            if (actual != hash) throw new RecipeException($"{entry.FullName} does not match its hash in the manifest. The setup file is damaged.");
            File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
            done++;
            progress?.Invoke(done, work.Count);
            data.Add(entry.Length);
        }
        return done;
    }

    static Dictionary<string, string> ReadManifest(ZipArchive archive, string manifestName)
    {
        var entry = archive.GetEntry(manifestName) ?? throw new RecipeException($"The setup has no {manifestName}. The setup file is damaged.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return ParseManifest(reader);
    }

    /// <summary>Read the lines of a manifest, "SHA-256  name", into the SHA-256 of each name.</summary>
    public static Dictionary<string, string> ParseManifest(TextReader reader)
    {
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
