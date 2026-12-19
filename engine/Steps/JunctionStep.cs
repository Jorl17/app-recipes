using System;
using System.IO;

namespace AppRecipes;

/// <summary>
/// Make "path" a junction to "target". An existing junction is pointed at the
/// new target. A real folder at "path" is an error, because replacing it
/// could lose data.
/// </summary>
sealed class JunctionStep : Step
{
    readonly string path;
    readonly string target;

    public JunctionStep(JsonObject node) : base(StepKind.Junction, node)
    {
        path = node.RequiredString("path");
        target = node.RequiredString("target");
    }

    public override void Run(InstallContext context)
    {
        var link = context.WritablePath(path, lastPartMayBeLink: true);
        var destination = context.ExpandPath(target);
        if (!Directory.Exists(destination))
        {
            if (!context.DryRun) throw new RecipeException($"The junction target {destination} does not exist.");
            context.Log.Warning($"{destination} does not exist yet. The plan assumes an earlier step creates it.");
        }

        if (Directory.Exists(link) || File.Exists(link))
        {
            if (!NativeFiles.IsReparsePoint(link))
                throw new RecipeException($"{link} is a real folder or file, not a junction. Move it away by hand first.");
            if (Directory.Exists(destination)
                && string.Equals(NativeFiles.ResolveFinalPath(link), NativeFiles.ResolveFinalPath(destination), StringComparison.OrdinalIgnoreCase))
            {
                context.Log.Skip($"junction {link} -> {destination}: already in place");
                return;
            }
            if (!context.DryRun) NativeFiles.RemoveJunction(link);
        }

        if (!context.DryRun)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            NativeFiles.CreateJunction(link, destination);
        }
        context.Log.Change($"junction {link} -> {destination}{(context.DryRun ? " (would create)" : "")}");
    }
}
