using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppRecipes;

/// <summary>
/// Make every file in a folder read-only, for example the clean Base of a
/// build, so that nothing changes it by accident. Hard links share this
/// flag, so the linked files in a build become read-only too.
///
/// We write the files that were not read-only before into a list in the
/// record's backup folder. The uninstall clears the flag on exactly those
/// files. A link inside the folder stops the step, because we never follow
/// links.
/// </summary>
sealed class ReadOnlyStep : Step
{
    readonly string path;

    public ReadOnlyStep(JsonObject node) : base(StepKind.ReadOnly, node)
    {
        path = node.RequiredString("path");
    }

    public override void Run(InstallContext context)
    {
        var folder = context.WritablePath(path);
        if (!Directory.Exists(folder))
        {
            if (!context.DryRun) throw new RecipeException($"{folder} does not exist.");
            context.Log.Skip($"{folder}: created by an earlier step");
            return;
        }

        var writable = PathSafety.FilesWithoutFollowingLinks(folder)
            .Where(f => (File.GetAttributes(f) & FileAttributes.ReadOnly) == 0)
            .ToList();
        if (writable.Count == 0)
        {
            context.Log.Skip($"{folder}: every file is already read-only");
            return;
        }
        context.Log.Change($"{folder}: {writable.Count:N0} files to make read-only{(context.DryRun ? " (would change)" : "")}");
        if (context.DryRun) return;

        var list = context.Record!.NewBackupPath(Path.Combine(folder, "read-only-files.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        File.WriteAllLines(list, writable);
        context.RecordChange(new Change { Kind = nameof(ChangeKind.FilesMadeReadOnly), Path = folder, Backup = list });
        foreach (var file in writable) File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
    }
}
