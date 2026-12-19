using System;
using System.IO;

namespace AppRecipes;

/// <summary>
/// Make "path" a junction to "target". An existing junction is pointed at the
/// new target, unless "keepExisting" is true, for a junction that the person
/// switches between targets. A real folder at "path" is an error, because
/// replacing it could lose data.
/// </summary>
sealed class JunctionStep : Step
{
    readonly string path;
    readonly string target;
    readonly bool keepExisting;

    public JunctionStep(JsonObject node) : base(StepKind.Junction, node)
    {
        path = node.RequiredString("path");
        target = node.RequiredString("target");
        keepExisting = node.OptionalBool("keepExisting") ?? false;
    }

    public override void Run(InstallContext context)
    {
        var link = context.WritablePath(path, lastPartMayBeLink: true);
        var destination = context.ExpandPath(target);
        if (!Directory.Exists(destination))
        {
            if (!context.DryRun) throw new RecipeException($"The junction target {destination} does not exist.");
            context.Log.Skip($"{destination}: created by an earlier step");
        }

        string? previousTarget = null;
        if (context.Occupied(link))
        {
            if (!NativeFiles.IsReparsePoint(link))
                throw new RecipeException($"{link} is a real folder or file, not a junction. Move it away by hand first.");
            if (Directory.Exists(destination)
                && string.Equals(NativeFiles.ResolveFinalPath(link), NativeFiles.ResolveFinalPath(destination), StringComparison.OrdinalIgnoreCase))
            {
                context.Log.Skip($"junction {link} -> {destination}: already in place");
                return;
            }
            if (keepExisting)
            {
                context.Log.Skip($"junction {link} -> {NativeFiles.ReadJunctionTarget(link)}: kept");
                return;
            }
            if (!context.DryRun)
            {
                previousTarget = NativeFiles.ReadJunctionTarget(link);
                NativeFiles.RemoveJunction(link);
            }
        }

        if (!context.DryRun)
        {
            context.CreateFolders(Path.GetDirectoryName(link)!);
            NativeFiles.CreateJunction(link, destination);
            context.RecordChange(new Change
            {
                Kind = nameof(ChangeKind.JunctionCreated), Path = link, Target = destination, PreviousTarget = previousTarget,
            });
        }
        context.Log.Change($"junction {link} -> {destination}{(context.DryRun ? " (would create)" : "")}");
    }
}
