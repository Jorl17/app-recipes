using System;
using System.IO;

namespace AppRecipes;

/// <summary>
/// Move a real folder to a new path on the same drive, for example the
/// game folder of a store install that becomes the clean Base of a build.
/// A move on one drive renames the folder, so no file is copied. Both paths
/// must be inside the write roots, and neither may go through a link.
///
/// The step is already in place when "to" exists and "from" is missing or
/// a junction, for example a junction that a later step created. When both
/// are real folders, we stop, because we cannot tell which one to keep.
/// </summary>
sealed class MoveFolderStep : Step
{
    readonly string from;
    readonly string to;

    public MoveFolderStep(JsonObject node) : base(StepKind.MoveFolder, node)
    {
        from = node.RequiredString("from");
        to = node.RequiredString("to");
    }

    public override void Run(InstallContext context)
    {
        var source = context.WritablePath(from, lastPartMayBeLink: true);
        var destination = context.WritablePath(to);
        var sourceIsLink = Directory.Exists(source) && NativeFiles.IsReparsePoint(source);
        var sourceIsFolder = Directory.Exists(source) && !sourceIsLink;

        if (Directory.Exists(destination))
        {
            if (sourceIsFolder) throw new RecipeException($"{source} and {destination} are both real folders. Move one of them away by hand first.");
            context.Log.Skip($"{destination}: already in place{(sourceIsLink ? $", and {source} is a link" : "")}");
            return;
        }
        if (File.Exists(destination)) throw new RecipeException($"{destination} is a file.");
        if (!sourceIsFolder)
        {
            var problem = sourceIsLink ? $"{source} is a link, not a real folder" : $"{source} does not exist";
            if (!context.DryRun) throw new RecipeException($"{problem}, so we cannot move it to {destination}.");
            context.Log.Warning($"{problem}. The install would stop here.");
            return;
        }
        if (!NativeFiles.OnSameVolume(source, Path.GetDirectoryName(destination)!))
            throw new RecipeException($"{source} and {destination} are on different drives. We only move folders within one drive.");

        if (context.DryRun) context.PlanMoveAway(source);
        else
        {
            context.CreateFolders(Path.GetDirectoryName(destination)!);
            Directory.Move(source, destination);
            context.RecordChange(new Change { Kind = nameof(ChangeKind.FolderMoved), Path = destination, Target = source });
        }
        context.Log.Change($"move {source} -> {destination}{(context.DryRun ? " (would move)" : "")}");
    }
}
