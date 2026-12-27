using System;
using System.Collections.Generic;
using System.IO;

namespace AppRecipes;

/// <summary>The files and links under a folder, as paths relative to it. We never follow a link.</summary>
sealed class FolderTree
{
    public List<string> Files { get; } = new();
    public HashSet<string> FileSet { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Junctions { get; } = new();
    public List<string> SymbolicLinks { get; } = new();

    public static FolderTree Read(string root)
    {
        var tree = new FolderTree();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var relative = entry.Substring(root.TrimEnd('\\').Length + 1);
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (NativeFiles.ReadJunctionTarget(entry) != null) tree.Junctions.Add(relative);
                    else tree.SymbolicLinks.Add(relative);
                }
                else if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else
                {
                    tree.Files.Add(relative);
                    tree.FileSet.Add(relative);
                }
            }
        }
        tree.Files.Sort(StringComparer.OrdinalIgnoreCase);
        return tree;
    }
}
