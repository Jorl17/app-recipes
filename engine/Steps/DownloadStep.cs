using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>
/// Download a file once into %LOCALAPPDATA%\AppRecipes\downloads, check
/// its SHA-256 against the recipe, unpack it when it is a zip archive, and
/// save the folder with the result in a variable for later steps. A files
/// step then places the files, so the install record has every file.
///
/// We keep each download in a folder named after its SHA-256, so a second
/// install reuses it. A download that does not match the hash is deleted
/// and stops the install.
/// </summary>
sealed class DownloadStep : Step
{
    static readonly Regex Sha256 = new("^[0-9a-fA-F]{64}$");

    readonly string url;
    readonly string sha256;
    readonly string fileName;
    readonly bool extract;
    readonly string saveAs;

    public DownloadStep(JsonObject node) : base(StepKind.Download, node)
    {
        url = node.RequiredString("url");
        sha256 = node.RequiredString("sha256").ToUpperInvariant();
        saveAs = node.RequiredString("saveAs");
        if (!Sha256.IsMatch(sha256)) throw new RecipeException($"\"sha256\" for {url} must be 64 hexadecimal digits.");
        var uri = new Uri(url);
        if (uri.Scheme is not ("https" or "http" or "file"))
            throw new RecipeException($"{url} must be an https, http or file address.");
        fileName = node.OptionalString("fileName") ?? Uri.UnescapeDataString(uri.Segments.Last());
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new RecipeException($"Give a \"fileName\" for {url}.");
        extract = node.OptionalBool("extract") ?? fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    public override void Run(InstallContext context)
    {
        var folder = Path.Combine(InstallRecord.StateDirectory, "downloads", sha256);
        if (PathSafety.HasLinkInAncestors(folder)) throw new RecipeException($"{folder} is, or is inside, a junction or symbolic link.");
        var downloaded = Path.Combine(folder, "download", fileName);
        var result = extract ? Path.Combine(folder, "files") : Path.GetDirectoryName(downloaded)!;
        context.SetVariable(saveAs, result);

        var haveFile = File.Exists(downloaded) && InstallRecord.HashFile(downloaded) == sha256;
        if (haveFile && (!extract || Directory.Exists(result)))
        {
            context.Log.Skip($"{fileName}: downloaded before, SHA-256 checked ({result})");
            return;
        }
        if (context.DryRun)
        {
            context.Log.Change(haveFile ? $"{fileName}: would unpack into {result}" : $"{url}: would download and check its SHA-256");
            return;
        }

        if (!haveFile) Download(downloaded, context.Log);
        if (extract) Extract(downloaded, result, context.Log);
    }

    void Download(string downloaded, Log log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(downloaded)!);
        var partial = downloaded + ".partial";
        if (File.Exists(partial)) NativeFiles.DeleteLink(partial);
        if (File.Exists(downloaded)) NativeFiles.DeleteLink(downloaded);

        log.Info($"Downloading {url}");
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        var request = WebRequest.Create(url);
        if (request is HttpWebRequest http) http.UserAgent = "AppRecipes";
        string actual;
        using (var response = request.GetResponse())
        using (var input = response.GetResponseStream()!)
        using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            actual = Pack.CopyAndHash(input, output);
        if (actual != sha256)
        {
            NativeFiles.DeleteLink(partial);
            throw new RecipeException($"{url} does not match the recipe. Expected SHA-256 {sha256}, got {actual}. We deleted the download.");
        }
        File.Move(partial, downloaded);
        log.Change($"{fileName}: downloaded, SHA-256 matches ({new FileInfo(downloaded).Length / 1048576.0:N1} MB)");
    }

    static void Extract(string archivePath, string result, Log log)
    {
        var partial = result + ".partial";
        NativeFiles.DeleteOwnFolder(partial);
        Directory.CreateDirectory(partial);
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            var count = 0;
            foreach (var entry in archive.Entries)
            {
                var target = PathSafety.ArchiveEntryPath(partial, entry.FullName);
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target);
                count++;
            }
            Directory.Move(partial, result);
            log.Change($"Unpacked {count:N0} files into {result}");
        }
        catch (InvalidDataException error)
        {
            NativeFiles.DeleteOwnFolder(partial);
            throw new RecipeException($"{archivePath} is not a readable zip archive: {error.Message}");
        }
        catch
        {
            NativeFiles.DeleteOwnFolder(partial);
            throw;
        }
    }
}
