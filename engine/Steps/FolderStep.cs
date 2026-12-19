using System.IO;

namespace AppRecipes;

/// <summary>Create an empty folder when it does not exist, for example as the target of a junction.</summary>
sealed class FolderStep : Step
{
    readonly string path;

    public FolderStep(JsonObject node) : base(StepKind.Folder, node)
    {
        path = node.RequiredString("path");
    }

    public override void Run(InstallContext context)
    {
        var folder = context.WritablePath(path);
        if (Directory.Exists(folder))
        {
            context.Log.Skip($"folder {folder}: already exists");
            return;
        }
        if (File.Exists(folder)) throw new RecipeException($"{folder} is a file, not a folder.");
        context.Log.Change($"folder {folder}{(context.DryRun ? " (would create)" : "")}");
        if (!context.DryRun) Directory.CreateDirectory(folder);
    }
}
