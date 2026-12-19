using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>
/// Copy the saves and settings that a recipe lists into a new folder, and
/// check every copy.
///
/// We only read from the save locations, and never follow a junction or
/// symbolic link inside them. We list a link in the log and skip it. We
/// only write inside a new folder named after the time and the recipe,
/// which must not exist yet and must not be inside a save location. We
/// compare the SHA-256 of every copy with its original, and write the
/// hashes to manifest.txt in the backup.
/// </summary>
static class SaveBackup
{
    /// <summary>Return the recipe's default backup folder with its variables filled in, or null when it has none.</summary>
    public static string? DefaultFolder(Recipe recipe, IReadOnlyDictionary<string, string> variables)
    {
        if (recipe.SaveBackupFolder == null) return null;
        using var quiet = new Log(null, (_, _) => { });
        try
        {
            return new InstallContext(recipe, "", variables, Array.Empty<string>(), dryRun: true, quiet).ExpandPath(recipe.SaveBackupFolder);
        }
        catch (RecipeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Back up the save locations into a new folder and return it. Throws when
    /// a copy does not match. With a part, we back up the save locations of
    /// that part and those that every part shares, into a folder named after
    /// the part. Without a part, we back up everything, and when the recipe
    /// has parts, each part gets its own folder in the backup, and the shared
    /// saves the folder Shared.
    /// </summary>
    public static string Run(Recipe recipe, IReadOnlyDictionary<string, string> variables, string? destinationRoot, Log log, string? partId = null)
    {
        if (recipe.SaveLocations.Count == 0) throw new RecipeException("The recipe lists no save locations.");
        using var quiet = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, "", variables, Array.Empty<string>(), dryRun: true, quiet);

        var rootText = destinationRoot ?? recipe.SaveBackupFolder
            ?? throw new RecipeException("Give a backup folder with --to, or set \"saveBackupFolder\" in the recipe.");
        var root = context.ExpandPath(rootText);
        if (PathSafety.IsForbiddenRoot(root)) throw new RecipeException($"{root} is a protected folder. Choose a folder inside it.");
        if (PathSafety.HasLinkInAncestors(root)) throw new RecipeException($"{root} is, or is inside, a junction or symbolic link.");

        var part = partId == null ? null
            : recipe.Parts.FirstOrDefault(p => p.Id.Equals(partId, StringComparison.OrdinalIgnoreCase))
              ?? throw new RecipeException($"The recipe has no part \"{partId}\".");
        var safeName = Regex.Replace(recipe.Name, "[^A-Za-z0-9]+", "-").Trim('-');
        var backup = Path.Combine(root, $"{DateTime.Now:yyyyMMdd_HHmmss}_{safeName}" + (part == null ? "" : $" - {FolderName(part.Label)}"));
        if (Directory.Exists(backup) || File.Exists(backup)) throw new RecipeException($"{backup} already exists.");

        var locations = recipe.SaveLocations
            .Where(l => part == null || l.Part == null || l.Part.Equals(part.Id, StringComparison.OrdinalIgnoreCase))
            .Select(l => (Location: l, Path: context.ExpandPath(l.Path))).ToList();
        foreach (var (location, path) in locations)
        {
            if (PathSafety.IsInside(backup, path))
                throw new RecipeException($"The backup folder {backup} is inside the save location {location.Label} ({path}).");
        }

        log.Info($"Backing up to {backup}");
        var manifest = new StringBuilder();
        int copied = 0, locationsFound = 0;
        foreach (var (location, path) in locations)
        {
            log.Info($"{location.Label}: {path}");
            if (!Directory.Exists(path))
            {
                log.Skip("  not found, nothing to back up");
                continue;
            }
            locationsFound++;
            var patterns = location.Include.Select(GlobToRegex).ToList();
            var count = 0;
            foreach (var file in FilesWithoutFollowingLinks(path, log))
            {
                var relative = file.Substring(path.TrimEnd('\\').Length + 1);
                if (patterns.Count > 0 && !patterns.Any(p => p.IsMatch(relative))) continue;

                var folder = SubFolder(recipe, location, part != null);
                var target = Path.Combine(backup, folder, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
                File.SetAttributes(target, FileAttributes.Normal);
                var hash = InstallRecord.HashFile(file);
                if (InstallRecord.HashFile(target) != hash)
                    throw new RecipeException($"The copy of {file} does not match the original. The backup in {backup} is incomplete.");
                manifest.AppendLine($"{hash}  {folder}\\{relative}");
                count++;
            }
            copied += count;
            if (count > 0) log.Change($"  {count} files copied and checked");
            else log.Skip("  no matching files");
        }

        if (copied == 0)
        {
            if (Directory.Exists(backup)) throw new RecipeException($"No files were copied, but {backup} exists.");
            throw new RecipeException(locationsFound == 0 ? "None of the save locations exist." : "The save locations contain no matching files.");
        }
        File.WriteAllText(Path.Combine(backup, "manifest.txt"), manifest.ToString());
        log.Change($"Backed up {copied} files to {backup}");
        return backup;
    }

    /// <summary>
    /// The folder of a save location in a backup: its id, inside the folder of
    /// its part, or of Shared, when we back up every part of a recipe with parts.
    /// </summary>
    static string SubFolder(Recipe recipe, SaveLocation location, bool onePart)
    {
        if (onePart || recipe.Parts.Count == 0) return location.Id;
        var part = recipe.Parts.FirstOrDefault(p => p.Id.Equals(location.Part, StringComparison.OrdinalIgnoreCase));
        return Path.Combine(part == null ? "Shared" : FolderName(part.Label), location.Id);
    }

    /// <summary>A label as a folder name: characters that Windows does not allow in names become dashes.</summary>
    static string FolderName(string label) =>
        new string(label.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');

    /// <summary>List the files under a folder. A junction or symbolic link is listed in the log and skipped, never followed.</summary>
    static IEnumerable<string> FilesWithoutFollowingLinks(string folder, Log log)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    log.Skip($"  {entry}: link, not followed");
                    continue;
                }
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else yield return entry;
            }
        }
    }

    /// <summary>Turn a pattern such as "plugins\*.ini" into a regular expression for relative paths.</summary>
    static Regex GlobToRegex(string glob)
    {
        var pattern = Regex.Escape(glob.Replace('/', '\\'))
            .Replace(@"\*\*\\", "(.*\\\\)?")
            .Replace(@"\*", @"[^\\]*")
            .Replace(@"\?", @"[^\\]");
        return new Regex("^" + pattern + "$", RegexOptions.IgnoreCase);
    }
}
