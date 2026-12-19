using System;
using SharpCompress.Archives;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>How a download that a recipe needs stands at the moment.</summary>
enum DownloadState
{
    /// <summary>Downloaded and checked before. Nothing to do.</summary>
    Ready,
    /// <summary>We download it during the install.</summary>
    Automatic,
    /// <summary>The person chose a file, and its SHA-256 matches.</summary>
    Found,
    /// <summary>Only the person can get this file, and they have not chosen it yet.</summary>
    Missing,
    /// <summary>The person chose a file, but its SHA-256 differs.</summary>
    WrongVersion,
}

/// <summary>One download of a recipe, for the list that the person sees before the install.</summary>
sealed class DownloadInfo
{
    public DownloadInfo(string? title, string fileName, string? url, string? page, bool manualOnly, string? chosenFile, DownloadState state)
    {
        Title = title;
        FileName = fileName;
        Url = url;
        Page = page;
        ManualOnly = manualOnly;
        ChosenFile = chosenFile;
        State = state;
    }

    public string? Title { get; }
    public string FileName { get; }
    public string? Url { get; }
    public string? Page { get; }
    public bool ManualOnly { get; }
    public string? ChosenFile { get; }
    public DownloadState State { get; }

    public bool IsReady => State is DownloadState.Ready or DownloadState.Automatic or DownloadState.Found;

    /// <summary>The address where a person gets the file: the page when the recipe has one, otherwise the file itself.</summary>
    public string? Address => Page ?? Url;
}

/// <summary>
/// Get a file that the recipe needs, check its SHA-256, unpack it when it
/// is a zip archive, and save the folder with the result in a variable for
/// later steps. A files step then places the files, so the install record
/// has every file.
///
/// A file comes from one of two places. We download it from "url", or the
/// person downloads it and chooses it. With "manual": true, only the
/// person can get it, for example a file behind a sign-in. The person can
/// choose a file for any other download too, and then we do not download
/// it. The name of the chosen file does not matter, because we check its
/// SHA-256. We copy the file into %LOCALAPPDATA%\AppRecipes\downloads, in
/// a folder named after its SHA-256, so a second install reuses it. A file
/// that does not match the hash stops the install.
/// </summary>
sealed class DownloadStep : Step
{
    static readonly Regex Sha256 = new("^[0-9a-fA-F]{64}$");

    readonly string? url;
    readonly string? page;
    readonly bool manualOnly;
    readonly string sha256;
    readonly string fileName;
    readonly bool extract;
    readonly string saveAs;

    public DownloadStep(JsonObject node) : base(StepKind.Download, node)
    {
        url = node.OptionalString("url");
        page = node.OptionalString("page");
        manualOnly = node.OptionalBool("manual") ?? false;
        sha256 = node.RequiredString("sha256").ToUpperInvariant();
        saveAs = node.RequiredString("saveAs");
        if (url == null && !manualOnly) throw new RecipeException("A download step needs \"url\", or \"manual\": true with a \"page\".");
        if (manualOnly && page == null && url == null) throw new RecipeException("A manual download step needs a \"page\" where people get the file.");
        foreach (var address in new[] { url, page }.Where(a => a != null))
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "file"))
                throw new RecipeException($"{address} must be an https, http or file address.");
        }
        fileName = node.OptionalString("fileName") ?? (url == null ? "" : Uri.UnescapeDataString(new Uri(url).Segments.Last()));
        if (!Sha256.IsMatch(sha256)) throw new RecipeException($"\"sha256\" for {fileName} must be 64 hexadecimal digits.");
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new RecipeException($"Give a \"fileName\" for the download {url ?? page}.");
        extract = node.OptionalBool("extract") ?? ArchiveExtensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }

    public string FileName => fileName;

    string CacheFolder => Path.Combine(InstallRecord.StateDirectory, "downloads", sha256);
    string CachedFile => Path.Combine(CacheFolder, "download", fileName);
    string Result => extract ? Path.Combine(CacheFolder, "files") : Path.Combine(CacheFolder, "download");

    /// <summary>Return how this download stands, without changing anything.</summary>
    public DownloadInfo Check(InstallContext context)
    {
        var chosen = context.ChosenFiles.TryGetValue(fileName, out var path) ? Path.GetFullPath(path) : null;
        var state = chosen != null
            ? (File.Exists(chosen) && FileHashes.Of(chosen) == sha256 ? DownloadState.Found : DownloadState.WrongVersion)
            : IsCached() ? DownloadState.Ready
            : manualOnly ? DownloadState.Missing
            : DownloadState.Automatic;
        return new DownloadInfo(Title, fileName, url, page, manualOnly, chosen, state);
    }

    bool IsCached() =>
        File.Exists(CachedFile) && FileHashes.Of(CachedFile) == sha256 && (!extract || Directory.Exists(Result));

    public override void Run(InstallContext context)
    {
        if (PathSafety.HasLinkInAncestors(CacheFolder)) throw new RecipeException($"{CacheFolder} is, or is inside, a junction or symbolic link.");
        context.SetVariable(saveAs, Result);
        var info = Check(context);
        var chosen = info.ChosenFile;
        switch (info.State)
        {
            case DownloadState.Ready:
                context.Log.Skip($"{fileName}: downloaded before, SHA-256 checked ({Result})");
                return;
            case DownloadState.Missing:
                var missing = $"Download {fileName} from {info.Address}, then choose it.";
                if (!context.DryRun) throw new RecipeException(missing);
                context.Log.Warning(missing);
                return;
            case DownloadState.WrongVersion:
                var wrong = File.Exists(chosen) ? $"{chosen} is not the file that the recipe expects. Its SHA-256 should be {sha256}."
                    : $"{chosen} does not exist.";
                if (!context.DryRun) throw new RecipeException(wrong);
                context.Log.Warning(wrong);
                return;
        }

        var haveFile = File.Exists(CachedFile) && FileHashes.Of(CachedFile) == sha256;
        if (context.DryRun)
        {
            context.Log.Change(haveFile ? $"{fileName}: would unpack into {Result}"
                : info.State == DownloadState.Found ? $"{fileName}: would use {chosen}, SHA-256 matches"
                : $"{url}: would download and check its SHA-256");
            return;
        }
        if (!haveFile)
        {
            if (info.State == DownloadState.Found) CopyFromHand(chosen!, context.Log);
            else Download(context.Log);
        }
        if (extract) Extract(CachedFile, Result, context.Log);
    }

    /// <summary>Copy the file that the person chose into our download folder. We never change or delete their file.</summary>
    void CopyFromHand(string handFile, Log log)
    {
        var partial = PreparePartial();
        string actual;
        using (var input = File.OpenRead(handFile))
        using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            actual = Pack.CopyAndHash(input, output);
        Finish(partial, actual, handFile);
        log.Change($"{fileName}: copied from {handFile}, SHA-256 matches");
    }

    void Download(Log log)
    {
        var partial = PreparePartial();
        log.Info($"Downloading {url}");
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        var request = WebRequest.Create(url);
        if (request is HttpWebRequest http) http.UserAgent = "AppRecipes";
        string actual;
        using (var response = request.GetResponse())
        using (var input = response.GetResponseStream()!)
        using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            actual = Pack.CopyAndHash(input, output);
        Finish(partial, actual, url!);
        log.Change($"{fileName}: downloaded, SHA-256 matches ({new FileInfo(CachedFile).Length / 1048576.0:N1} MB)");
    }

    string PreparePartial()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachedFile)!);
        var partial = CachedFile + ".partial";
        if (File.Exists(partial)) NativeFiles.DeleteLink(partial);
        if (File.Exists(CachedFile)) NativeFiles.DeleteLink(CachedFile);
        return partial;
    }

    void Finish(string partial, string actual, string source)
    {
        if (actual != sha256)
        {
            NativeFiles.DeleteLink(partial);
            throw new RecipeException($"{source} does not match the recipe. Expected SHA-256 {sha256}, got {actual}.");
        }
        File.Move(partial, CachedFile);
    }

    /// <summary>The archive formats that we unpack by default, by the end of the file name.</summary>
    static readonly string[] ArchiveExtensions = { ".zip", ".7z", ".rar" };

    /// <summary>
    /// Unpack a zip, 7z or RAR archive with SharpCompress into a new folder.
    /// An entry that points outside the folder stops the unpacking, and we
    /// delete what we unpacked so far.
    /// </summary>
    static void Extract(string archivePath, string result, Log log)
    {
        var partial = result + ".partial";
        NativeFiles.DeleteOwnFolder(partial);
        Directory.CreateDirectory(partial);
        try
        {
            using var archive = ArchiveFactory.OpenArchive(archivePath);
            var count = 0;
            foreach (var entry in archive.Entries)
            {
                var target = PathSafety.ArchiveEntryPath(partial, entry.Key!.Replace('\\', '/'));
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var input = entry.OpenEntryStream())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                    input.CopyTo(output);
                count++;
            }
            Directory.Move(partial, result);
            log.Change($"Unpacked {count:N0} files into {result}");
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or SharpCompress.Common.ArchiveException or IOException && error is not RecipeException)
        {
            NativeFiles.DeleteOwnFolder(partial);
            throw new RecipeException($"{archivePath} is not an archive that we can unpack (zip, 7z or RAR): {error.Message}");
        }
        catch
        {
            NativeFiles.DeleteOwnFolder(partial);
            throw;
        }
    }
}

/// <summary>
/// SHA-256 of files, remembered by path, size and time of the last change,
/// so checking the same large download again does not read it again.
/// </summary>
static class FileHashes
{
    static readonly Dictionary<(string, long, DateTime), string> known = new();

    public static string Of(string path)
    {
        var info = new FileInfo(path);
        var key = (info.FullName.ToLowerInvariant(), info.Length, info.LastWriteTimeUtc);
        lock (known)
        {
            if (known.TryGetValue(key, out var hash)) return hash;
        }
        var computed = InstallRecord.HashFile(path);
        lock (known) known[key] = computed;
        return computed;
    }
}
