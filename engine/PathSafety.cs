using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppRecipes;

/// <summary>Rules about which folders a recipe may never write to.</summary>
static class PathSafety
{
    /// <summary>
    /// Return true for the root of a drive, the Windows folder, the Program
    /// Files folders themselves, and the user profile folder itself. Folders
    /// inside Program Files and inside the profile, such as one game's Steam
    /// folder or the Desktop, are allowed when a recipe lists them.
    /// </summary>
    public static bool IsForbiddenRoot(string path)
    {
        // We compare full paths with a backslash at the end. Without it, "C:"
        // would mean the current folder on drive C, not the drive root.
        var full = WithTrailingSeparator(path);
        if (string.Equals(full, WithTrailingSeparator(Path.GetPathRoot(full)!), StringComparison.OrdinalIgnoreCase)) return true;

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (IsInside(path, windows)) return true;

        var exactlyForbidden = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        };
        return exactlyForbidden.Where(f => f.Length > 0)
            .Any(f => string.Equals(WithTrailingSeparator(f), full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Throw when the root, or any existing folder or file between the root
    /// and the path, is a junction or symbolic link. With lastPartMayBeLink,
    /// the path itself may be a link, for a step that replaces the link.
    /// </summary>
    public static void EnsureNoLinksOnPath(string root, string path, bool lastPartMayBeLink)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd('\\');
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (HasLinkInAncestors(rootFull))
            throw new RecipeException($"The write root {rootFull} is, or is inside, a junction or symbolic link.");

        var current = rootFull;
        var parts = full.Length > rootFull.Length
            ? full.Substring(rootFull.Length + 1).Split('\\')
            : Array.Empty<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            if (!File.Exists(current) && !Directory.Exists(current)) return;
            var isLast = i == parts.Length - 1;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0 && !(isLast && lastPartMayBeLink))
                throw new RecipeException($"{path} goes through the link {current}. We never write through links.");
        }
    }

    /// <summary>Return true when the folder itself or any folder above it is a junction or symbolic link.</summary>
    public static bool HasLinkInAncestors(string folder)
    {
        for (var current = new DirectoryInfo(folder); current != null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    /// <summary>
    /// List the files under a folder without following junctions or symbolic
    /// links. A link inside the folder is an error, because we cannot tell
    /// whether its contents belong to the recipe.
    /// </summary>
    public static IEnumerable<string> FilesWithoutFollowingLinks(string folder)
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
                    throw new RecipeException($"{entry} is a junction or symbolic link. Source folders must not contain links.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else yield return entry;
            }
        }
    }

    /// <summary>Turn C:\Games\X\file.txt into C\Games\X\file.txt, for a path inside the backup folder.</summary>
    public static string RelativeBackupName(string path) =>
        Path.GetFullPath(path).Replace(":", "");

    /// <summary>
    /// Return where an archive entry goes inside a folder. An entry name with
    /// ".." or a drive that would put it outside the folder is an error.
    /// </summary>
    public static string ArchiveEntryPath(string folder, string entryName)
    {
        var target = Path.GetFullPath(Path.Combine(folder, entryName.Replace('/', '\\')));
        if (!IsInside(target, folder) || target.TrimEnd('\\').Length <= folder.TrimEnd('\\').Length)
            throw new RecipeException($"The archive contains the path {entryName}, which points outside its folder.");
        return target;
    }

    public static bool IsInside(string path, string folder)
    {
        var full = WithTrailingSeparator(path);
        var root = WithTrailingSeparator(folder);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Return the full path with exactly one backslash at the end, so "C:\\" stays the drive root.</summary>
    static string WithTrailingSeparator(string path) =>
        Path.GetFullPath(path).TrimEnd('\\') + "\\";
}
